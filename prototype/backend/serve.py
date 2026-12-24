#!/usr/bin/env python3
"""Aetherin prototype backend bridge.

Serves the prototype (prototype/index.html + shared assets/) and proxies
/api/* to the llama-server router (default 127.0.0.1:9931). Same-origin, so
the page needs no CORS handling and no API key.

Usage:
    python prototype/backend/serve.py [--port 8903] [--llama http://127.0.0.1:9931]

If the llama server is not running yet, the bridge starts it (router mode
over ~/.llama/models) and waits for /health. Ctrl-C stops both.
"""
from __future__ import annotations

import argparse
import http.server
import json
import signal
import sqlite3
import subprocess
import sys
import threading
import time
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent.parent  # repo root
PROTO = ROOT / "prototype"
ASSETS = ROOT / "assets"

# /api/<path> -> llama-server /<path>, streamed byte-for-byte (SSE-safe).
API_MAP = {
    "health": "/health",
    "models": "/models",
    "models/load": "/models/load",
    "models/unload": "/models/unload",
    "v1/chat/completions": "/v1/chat/completions",
    "v1/models": "/v1/models",
    "slots": "/slots",
    "props": "/props",
}

# Download manager: {download_id: {"status": "downloading"|"completed"|"error", "progress": 0-100, "path": str, "error": str|None}}
DOWNLOADS: dict[str, dict] = {}
DOWNLOAD_LOCK = threading.Lock()
MODELS_DIR = Path.home() / ".llama" / "models"

# Persistent state (settings + loaded-model state) in a local SQLite DB.
# The frontend uses it when the bridge is live; localStorage is the demo fallback.
STATE_DB = PROTO / "backend" / "state.db"
STATE_LOCK = threading.Lock()

DEFAULT_SETTINGS = {
    "classifier": True, "forcedKeywords": True, "allowCloud": False,
    "autostart": True, "temperature": 0.3, "maxHistory": 40, "tier": "medium",
}

def _state_conn():
    conn = sqlite3.connect(STATE_DB, timeout=10)
    conn.row_factory = sqlite3.Row
    conn.execute("PRAGMA journal_mode=WAL")
    conn.execute("CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT NOT NULL)")
    conn.execute("CREATE TABLE IF NOT EXISTS state (key TEXT PRIMARY KEY, value TEXT NOT NULL)")
    # Provider API keys live server-side only — never in the browser.
    conn.execute("CREATE TABLE IF NOT EXISTS secrets (provider TEXT PRIMARY KEY, api_key TEXT NOT NULL, updated_at TEXT NOT NULL)")
    conn.execute("CREATE TABLE IF NOT EXISTS catalog (id TEXT PRIMARY KEY, fetched_at TEXT NOT NULL, payload TEXT NOT NULL)")
    return conn

# --- Cloud catalog (models.dev) -------------------------------------------------
# Cached in SQLite, refreshed on demand (TTL 24h). Only providers with an
# OpenAI-compatible base URL are usable through the bridge proxy.
MODELS_DEV_URL = "https://models.dev/api.json"
CATALOG_TTL = 24 * 3600

def _catalog_fresh():
    with STATE_LOCK, _state_conn() as conn:
        row = conn.execute("SELECT fetched_at, payload FROM catalog WHERE id='models.dev'").fetchone()
    if not row:
        return None
    try:
        import time as _t
        if _t.time() - float(row["fetched_at"]) > CATALOG_TTL:
            return None
        return json.loads(row["payload"])
    except Exception:
        return None

def _catalog_fetch():
    cached = _catalog_fresh()
    if cached:
        return cached
    # models.dev rejects urllib's default UA with 403; send a browser-like one.
    req = urllib.request.Request(MODELS_DEV_URL, headers={"User-Agent": "AetherinBridge/1.0"})
    with urllib.request.urlopen(req, timeout=30) as r:
        raw = r.read()
    data = json.loads(raw)
    with STATE_LOCK, _state_conn() as conn:
        conn.execute("INSERT INTO catalog(id, fetched_at, payload) VALUES('models.dev', ?, ?) "
                     "ON CONFLICT(id) DO UPDATE SET fetched_at=excluded.fetched_at, payload=excluded.payload",
                     (str(time.time()), raw.decode("utf-8", "replace")))
        conn.commit()
    return data

# Providers whose models.dev entry has no explicit `api` but serve the
# OpenAI-compatible chat endpoint at the canonical host. Verified against
# the provider docs; keep this small and explicit rather than guessing.
OPENAI_COMPAT_FALLBACK = {
    "mistral": "https://api.mistral.ai/v1",
    "deepseek": "https://api.deepseek.com/v1",
    "openrouter": "https://openrouter.ai/api/v1",
}

def cloud_providers():
    """Return usable (OpenAI-compatible) providers from the cached catalog."""
    data = _catalog_fetch()
    out = []
    for pid, p in sorted(data.items()):
        api = p.get("api")
        if not api or not api.startswith("http"):
            api = OPENAI_COMPAT_FALLBACK.get(pid)
            if not api:
                continue  # SDK-only providers (Anthropic, Google, ...) need adapters
        models = p.get("models") or {}
        out.append({"id": pid, "name": p.get("name") or pid, "api": api,
                    "env": (p.get("env") or [None])[0], "model_count": len(models),
                    "models": [{"id": mid, "name": m.get("name") or mid,
                                "context": (m.get("limit") or {}).get("context"),
                                "cost": m.get("cost")} for mid, m in list(models.items())[:200]]})
    return out

def get_secret(provider: str):
    with STATE_LOCK, _state_conn() as conn:
        row = conn.execute("SELECT api_key FROM secrets WHERE provider=?", (provider,)).fetchone()
    return row["api_key"] if row else None

def set_secret(provider: str, api_key: str):
    if not provider or not api_key:
        raise ValueError("provider and api_key required")
    with STATE_LOCK, _state_conn() as conn:
        conn.execute("INSERT INTO secrets(provider, api_key, updated_at) VALUES(?, ?, ?) "
                     "ON CONFLICT(provider) DO UPDATE SET api_key=excluded.api_key, updated_at=excluded.updated_at",
                     (provider, api_key, str(time.time())))
        conn.commit()
    return True

def list_secrets():
    with STATE_LOCK, _state_conn() as conn:
        return [{"provider": r["provider"], "has_key": bool(r["api_key"]), "updated_at": r["updated_at"]}
                for r in conn.execute("SELECT provider, api_key, updated_at FROM secrets ORDER BY provider")]

def get_settings() -> dict:
    with STATE_LOCK, _state_conn() as conn:
        rows = {r["key"]: r["value"] for r in conn.execute("SELECT key, value FROM settings")}
    out = dict(DEFAULT_SETTINGS)
    for k, v in rows.items():
        try:
            out[k] = json.loads(v)
        except Exception:
            out[k] = v
    return out

def set_settings(patch: dict) -> dict:
    if not isinstance(patch, dict):
        raise ValueError("settings must be an object")
    with STATE_LOCK, _state_conn() as conn:
        for k, v in patch.items():
            conn.execute("INSERT INTO settings(key, value) VALUES(?, ?) "
                         "ON CONFLICT(key) DO UPDATE SET value=excluded.value",
                         (k, json.dumps(v)))
        conn.commit()
    return get_settings()

def get_state() -> dict:
    with STATE_LOCK, _state_conn() as conn:
        rows = {r["key"]: r["value"] for r in conn.execute("SELECT key, value FROM state")}
    out = {"loaded": None, "loadedIds": []}
    for k, v in rows.items():
        try:
            out[k] = json.loads(v)
        except Exception:
            out[k] = v
    return out

def set_state(patch: dict) -> dict:
    if not isinstance(patch, dict):
        raise ValueError("state must be an object")
    with STATE_LOCK, _state_conn() as conn:
        for k, v in patch.items():
            conn.execute("INSERT INTO state(key, value) VALUES(?, ?) "
                         "ON CONFLICT(key) DO UPDATE SET value=excluded.value",
                         (k, json.dumps(v)))
        conn.commit()
    return get_state()

def _run_hf_download(repo_id: str, filename: str, download_id: str):
    """Run huggingface_hub download in a thread; update DOWNLOADS status."""
    try:
        from huggingface_hub import hf_hub_download
    except ImportError:
        with DOWNLOAD_LOCK:
            DOWNLOADS[download_id] = {"status": "error", "progress": 0, "path": "", "error": "huggingface_hub not installed (pip install huggingface_hub)"}
        return
    target_dir = MODELS_DIR / repo_id.replace("/", "_")
    target_dir.mkdir(parents=True, exist_ok=True)
    with DOWNLOAD_LOCK:
        DOWNLOADS[download_id] = {"status": "downloading", "progress": 0, "path": str(target_dir / filename), "error": None}
    try:
        # Mark 50% when download starts
        with DOWNLOAD_LOCK:
            DOWNLOADS[download_id]["progress"] = 50
        local_path = hf_hub_download(
            repo_id=repo_id,
            filename=filename,
            local_dir=str(target_dir),
            local_dir_use_symlinks=False,
            resume_download=True
        )
        with DOWNLOAD_LOCK:
            DOWNLOADS[download_id]["status"] = "completed"
            DOWNLOADS[download_id]["progress"] = 100
            DOWNLOADS[download_id]["path"] = local_path
    except Exception as e:
        with DOWNLOAD_LOCK:
            DOWNLOADS[download_id]["status"] = "error"
            DOWNLOADS[download_id]["error"] = str(e)

def llama_up(llama_url):
    try:
        with urllib.request.urlopen(llama_url + "/health", timeout=3) as r:
            return r.status == 200
    except Exception:
        return False

def start_llama(llama_url):
    """Spawn llama-server in router mode; return the Popen handle or None."""
    exe = subprocess.run(["which", "llama-server"], capture_output=True, text=True)
    if exe.returncode != 0:
        print("llama-server not on PATH; bridge will proxy only", file=sys.stderr)
        return None
    port = llama_url.rsplit(":", 1)[-1] if ":" in llama_url else "9931"
    log = open(PROTO / "backend" / "server.log", "wb")
    proc = subprocess.Popen(
        ["llama-server",
         "--models-dir", str(Path.home() / ".llama" / "models"),
         "--models-max", "2", "--models-memory-margin", "1024",
         "--host", "127.0.0.1", "--port", port,
         "--ctx-size", "8192", "--jinja", "--no-ui",
         "--log-file", str(PROTO / "backend" / "server.log")],
        stdout=log, stderr=subprocess.STDOUT)
    for _ in range(30):
        if llama_up(llama_url):
            print(f"llama-server up on {llama_url}")
            return proc
        time.sleep(2)
    print("llama-server did not become healthy in 60s", file=sys.stderr)
    return proc

class Bridge(http.server.ThreadingHTTPServer):
    daemon_threads = True

class Handler(http.server.BaseHTTPRequestHandler):
    server_version = "AetherinBridge/1.0"
    def log_message(self, fmt, *args):
        print(f"{self.address_string()} {fmt % args}", flush=True)
    def _send_json(self, code, obj):
        body = json.dumps(obj).encode()
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers(); self.wfile.write(body)
    def _proxy(self, target, method):
        length = int(self.headers.get("Content-Length") or 0)
        data = self.rfile.read(length) if length else None
        req = urllib.request.Request(target, data=data, method=method,
                                     headers={"Content-Type": "application/json"})
        try:
            with urllib.request.urlopen(req, timeout=300) as resp:
                self.send_response(resp.status)
                for k, v in resp.headers.items():
                    if k.lower() not in ("transfer-encoding", "connection", "content-length"):
                        self.send_header(k, v)
                self.end_headers()
                while True:
                    chunk = resp.read(8192)
                    if not chunk: break
                    self.wfile.write(chunk)
        except urllib.error.HTTPError as e:
            self.send_response(e.code)
            self.end_headers()
            try: self.wfile.write(e.read())
            except Exception: pass
        except Exception as e:
            self._send_json(502, {"error": f"llama-server unreachable at {self.server.llama_url}: {e}"})
    def _proxy_cloud(self, provider: str, model: str, data: bytes):
        """Proxy an OpenAI-compatible chat request to a cloud provider.

        Keys are read from the secrets table only. The response is streamed
        byte-for-byte (SSE-safe), exactly like the local llama proxy.
        """
        api_key = get_secret(provider)
        if not api_key:
            return self._send_json(401, {"error": f"no API key for provider {provider!r} — add one in Settings"})
        try:
            provider_info = next((p for p in cloud_providers() if p["id"] == provider), None)
        except Exception as e:
            return self._send_json(502, {"error": f"catalog unavailable: {e}"})
        if not provider_info:
            return self._send_json(404, {"error": f"unknown provider {provider!r}"})
        try:
            body = json.loads(data.decode("utf-8")) if data else {}
        except Exception:
            return self._send_json(400, {"error": "invalid JSON body"})
        body["model"] = model  # never trust a client-supplied model for a keyed provider
        url = provider_info["api"].rstrip("/") + "/chat/completions"
        req = urllib.request.Request(
            url, data=json.dumps(body).encode(), method="POST",
            headers={"Content-Type": "application/json", "Authorization": f"Bearer {api_key}"})
        try:
            with urllib.request.urlopen(req, timeout=300) as resp:
                self.send_response(resp.status)
                for k, v in resp.headers.items():
                    if k.lower() not in ("transfer-encoding", "connection", "content-length"):
                        self.send_header(k, v)
                self.end_headers()
                while True:
                    chunk = resp.read(8192)
                    if not chunk:
                        break
                    self.wfile.write(chunk)
        except urllib.error.HTTPError as e:
            self.send_response(e.code)
            self.end_headers()
            try:
                self.wfile.write(e.read())
            except Exception:
                pass
        except Exception as e:
            self._send_json(502, {"error": f"cloud provider {provider!r} unreachable: {e}"})

    @staticmethod
    def _pid_alive(pid_str):
        try:
            import os as _os
            _os.kill(int(pid_str), 0)
            return True
        except Exception:
            return False

    def _static(self, path):
        # prototype/ and assets/ only; no directory listing, no repo root.
        rel = path.lstrip("/")
        if rel in ("", "prototype", "prototype/", "index.html"):
            rel = "prototype/index.html"
        elif rel.startswith("prototype/") or rel.startswith("assets/"):
            pass
        else:
            return self._send_json(404, {"error": "not found"})
        f = (ROOT / rel).resolve()
        if not str(f).startswith(str(ROOT.resolve())) or not f.is_file():
            return self._send_json(404, {"error": "not found"})
        types = {".html": "text/html; charset=utf-8", ".css": "text/css", ".js": "text/javascript",
                 ".svg": "image/svg+xml", ".png": "image/png", ".woff2": "font/woff2"}
        body = f.read_bytes()
        self.send_response(200)
        self.send_header("Content-Type", types.get(f.suffix, "application/octet-stream"))
        self.send_header("Content-Length", str(len(body)))
        self.end_headers(); self.wfile.write(body)
    def do_GET(self):
        if self.path.startswith("/api/"):
            key = self.path[5:].split("?")[0]
            if key == "settings":
                self._send_json(200, get_settings())
                return
            if key == "state":
                self._send_json(200, get_state())
                return
            if key == "cloud/providers":
                try:
                    self._send_json(200, {"providers": cloud_providers(), "keys": list_secrets()})
                except Exception as e:
                    self._send_json(502, {"error": f"catalog unavailable: {e}"})
                return
            if key == "service":
                # Supervisor status: the bridge itself is up; whether a
                # supervisor (tools/service.py) owns it is a marker file.
                marker = PROTO / "backend" / ".service.pid"
                running = marker.exists() and self._pid_alive(marker.read_text().strip())
                self._send_json(200, {"running": running,
                                      "bridge": f"http://127.0.0.1:{self.server.server_port}",
                                      "llama": self.server.llama_url,
                                      "llama_up": llama_up(self.server.llama_url)})
                return
            if key in API_MAP:
                self._proxy(self.server.llama_url + API_MAP[key] + ("?" + self.path.split("?", 1)[1] if "?" in self.path else ""), "GET")
            elif key == "download":
                # Poll download status: ?id=download_id
                from urllib.parse import parse_qs
                qs = parse_qs(self.path.split("?", 1)[1] if "?" in self.path else "")
                download_id = qs.get("id", [None])[0]
                if not download_id:
                    return self._send_json(400, {"error": "id query param required"})
                with DOWNLOAD_LOCK:
                    status = DOWNLOADS.get(download_id)
                if status:
                    self._send_json(200, status)
                else:
                    self._send_json(404, {"error": "download not found"})
            else:
                self._send_json(404, {"error": f"unknown api path: /api/{key}"})
        else:
            self._static(self.path)
    def do_POST(self):
        if self.path.startswith("/api/"):
            key = self.path[5:].split("?")[0]
            if key == "cloud/chat":
                # Body: {provider, model, messages, stream, ...} — provider
                # must have a stored key and allowCloud must be enabled.
                try:
                    length = int(self.headers.get("Content-Length") or 0)
                    data = json.loads(self.rfile.read(length)) if length else {}
                except Exception:
                    return self._send_json(400, {"error": "invalid JSON body"})
                if not get_settings().get("allowCloud"):
                    return self._send_json(403, {"error": "cloud models disabled (allow_cloud=false) — enable in Settings"})
                provider, model = data.get("provider"), data.get("model")
                if not provider or not model:
                    return self._send_json(400, {"error": "provider and model required"})
                # Providers reject unknown fields; `provider` is routing metadata,
                # not part of the OpenAI chat payload.
                data.pop("provider", None)
                self._proxy_cloud(provider, model, json.dumps(data).encode())
                return
            if key == "cloud/key":
                try:
                    length = int(self.headers.get("Content-Length") or 0)
                    data = json.loads(self.rfile.read(length)) if length else {}
                except Exception:
                    return self._send_json(400, {"error": "invalid JSON body"})
                try:
                    set_secret(data.get("provider", ""), data.get("api_key", ""))
                    self._send_json(200, {"ok": True, "provider": data["provider"]})
                except ValueError as e:
                    self._send_json(400, {"error": str(e)})
                return
            if key in ("settings", "state"):
                try:
                    length = int(self.headers.get("Content-Length") or 0)
                    data = json.loads(self.rfile.read(length)) if length else {}
                except Exception:
                    return self._send_json(400, {"error": "invalid JSON body"})
                try:
                    self._send_json(200, set_settings(data) if key == "settings" else set_state(data))
                except ValueError as e:
                    self._send_json(400, {"error": str(e)})
                return
            if key in API_MAP:
                self._proxy(self.server.llama_url + API_MAP[key], "POST")
            elif key == "download":
                # Start a download: {"repo_id": "...", "filename": "..."}
                length = int(self.headers.get("Content-Length") or 0)
                data = json.loads(self.rfile.read(length)) if length else {}
                repo_id = data.get("repo_id")
                filename = data.get("filename")
                if not repo_id or not filename:
                    return self._send_json(400, {"error": "repo_id and filename required"})
                import uuid
                download_id = str(uuid.uuid4())
                threading.Thread(target=_run_hf_download, args=(repo_id, filename, download_id), daemon=True).start()
                self._send_json(200, {"download_id": download_id})
            else:
                self._send_json(404, {"error": f"unknown api path: /api/{key}"})
        else:
            self._send_json(404, {"error": "POST only to /api/*"})

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--port", type=int, default=8903)
    ap.add_argument("--llama", default="http://127.0.0.1:9931")
    ap.add_argument("--no-start-llama", action="store_true")
    args = ap.parse_args()
    proc = None
    if not args.no_start_llama and not llama_up(args.llama):
        proc = start_llama(args.llama)
    httpd = Bridge(("127.0.0.1", args.port), Handler)
    httpd.llama_url = args.llama
    def shutdown(signum, frame):
        print("\nshutting down"); httpd.shutdown()
        if proc: proc.terminate()
    signal.signal(signal.SIGINT, shutdown)
    print(f"bridge: http://127.0.0.1:{args.port}/  ->  llama {args.llama}")
    httpd.serve_forever()

if __name__ == "__main__":
    main()
