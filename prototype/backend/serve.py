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
import os
import signal
import subprocess
import sys
import threading
import time
import urllib.request
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import control_plane as cp  # noqa: E402

ROOT = Path(__file__).resolve().parent.parent.parent  # repo root
PROTO = ROOT / "prototype"
ASSETS = ROOT / "assets"
FLEET_TOML = PROTO / "backend" / "fleet.toml"
STATE_DB = PROTO / "backend" / "state.db"

DEFAULT_SETTINGS = {
    "classifier": True, "forcedKeywords": True, "allowCloud": False,
    "autostart": True, "temperature": 0.3, "maxHistory": 40, "policy": "auto",
}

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

# ---- control plane state (single process, loopback only) ----------------
STORE = cp.Store(STATE_DB)
AUDIT = cp.AuditLog()
WORKERS = cp.WorkerRegistry()
FLEET: cp.FleetRegistry | None = None
FLEET_WARN = ""
CP_LOCK = threading.Lock()

def _probe(url: str) -> tuple[bool, float]:
    import urllib.error
    t0 = time.time()
    try:
        with urllib.request.urlopen(url, timeout=3) as r:
            return (r.status < 500, (time.time() - t0) * 1000.0)
    except Exception:
        return (False, (time.time() - t0) * 1000.0)

def _default_backends() -> list[cp.BackendCfg]:
    """Default pool when fleet.toml is absent: this machine's router."""
    return [cp.BackendCfg(
        name="dGPU", kind="llamacpp", url="http://127.0.0.1:9931",
        device="cuda", quality=3, watts=115, tags=["local", "gpu_full"])]

def _cfg_from_dict(d: dict) -> cp.BackendCfg:
    return cp.BackendCfg(
        name=str(d.get("name", "")), kind=str(d.get("kind", "openai")),
        url=str(d.get("url", "")), model=str(d.get("model", "")),
        device=str(d.get("device", "")), ctx=int(d.get("ctx", 8192)),
        limit=int(d.get("limit", 1)), quality=int(d.get("quality", 3)),
        speed=float(d.get("speed", 0)), watts=float(d.get("watts", 0)),
        cost_per_1k=float(d.get("cost_per_1k", 0)),
        api_key_env=str(d.get("api_key_env", "")),
        enabled=bool(d.get("enabled", True)),
        tags=[str(t) for t in d.get("tags", [])],
        timeout_seconds=float(d.get("timeout_seconds", 600)))

def _cfg_to_dict(c: cp.BackendCfg) -> dict:
    return {"name": c.name, "kind": c.kind, "url": c.url, "model": c.model,
            "device": c.device, "ctx": c.ctx, "limit": c.limit,
            "quality": c.quality, "speed": c.speed, "watts": c.watts,
            "cost_per_1k": c.cost_per_1k, "api_key_env": c.api_key_env,
            "enabled": c.enabled, "tags": list(c.tags),
            "timeout_seconds": c.timeout_seconds}

def load_fleet():
    """fleet.toml first, then SQLite overlay backends; settings override."""
    global FLEET, FLEET_WARN
    with CP_LOCK:
        configs, allow_cloud, policy = cp.load_fleet_toml(FLEET_TOML)
        if not configs:
            configs = _default_backends()
            if not FLEET_TOML.exists():
                FLEET_WARN = "no fleet.toml — using default local backend"
        for blob in STORE.list_blobs("backends"):
            try:
                configs = [c for c in configs if c.name != blob.get("name")]
                configs.append(_cfg_from_dict(blob))
            except Exception:
                pass
        settings = get_settings()
        allow_cloud = bool(settings.get("allowCloud", allow_cloud))
        FLEET = cp.FleetRegistry(configs, allow_cloud=allow_cloud,
                                 policy=settings.get("policy", policy))
        return FLEET

def get_settings() -> dict:
    saved = STORE.get_setting("settings", None)
    return {**DEFAULT_SETTINGS, **(saved or {})}

def _state_snapshot(st: cp.BackendState) -> dict:
    return {"name": st.cfg.name, "kind": st.cfg.kind, "url": st.cfg.url,
            "model": st.cfg.model, "device": st.cfg.device, "ctx": st.cfg.ctx,
            "limit": st.cfg.limit, "quality": st.cfg.quality, "speed": st.speed,
            "watts": st.cfg.watts, "cost_per_1k": st.cfg.cost_per_1k,
            "enabled": st.cfg.enabled, "tags": list(st.cfg.tags),
            "is_cloud": st.cfg.is_cloud, "plan_kind": st.kind,
            "inflight": st.inflight, "total": st.total, "errors": st.errors,
            "healthy": st.healthy, "last_error": st.last_error,
            "last_checked": st.last_checked, "last_latency_ms": st.last_latency_ms,
            "busy": st.busy}

def _record_audit(entry: cp.AuditEntry) -> None:
    AUDIT.record(entry.requested, entry.backend, entry.model, entry.policy,
                 privacy=entry.privacy, cloud=entry.cloud, status=entry.status,
                 latency_ms=entry.latency_ms, blocked=entry.blocked)
    try:
        STORE.audit_append(entry)
    except Exception:
        pass

def _models_from_llama() -> list[dict]:
    try:
        with urllib.request.urlopen("http://127.0.0.1:9931/models", timeout=5) as r:
            data = json.load(r)
        out = []
        for m in data.get("data", []):
            mid = m.get("id", "")
            out.append({"id": mid, "name": mid,
                        "role": "router" if ("1.2B" in mid or "LFM" in mid.upper()) else "big",
                        "serverStatus": (m.get("status") or {}).get("value")})
        return out
    except Exception:
        return []

def _fleet_chat_proxy(backend: cp.BackendState, body: dict, wfile, send_response, send_header, end_headers) -> int:
    """Proxy a chat request to one backend, streaming SSE. Returns HTTP status."""
    payload = dict(body)
    payload["model"] = backend.cfg.model or payload.get("model", "")
    data = json.dumps(payload).encode()
    req = urllib.request.Request(
        cp.endpoint(backend.cfg.url, "/v1/chat/completions"), data=data,
        method="POST", headers={"Content-Type": "application/json"})
    if backend.cfg.api_key_env:
        key = os.environ.get(backend.cfg.api_key_env, "")
        if key:
            req.add_header("Authorization", f"Bearer {key}")
    try:
        with urllib.request.urlopen(req, timeout=backend.cfg.timeout_seconds) as resp:
            send_response(resp.status)
            for k, v in resp.headers.items():
                if k.lower() not in ("transfer-encoding", "connection", "content-length"):
                    send_header(k, v)
            end_headers()
            while True:
                chunk = resp.read(8192)
                if not chunk:
                    break
                wfile.write(chunk)
            return resp.status
    except urllib.error.HTTPError as e:
        try:
            send_response(e.code)
            end_headers()
            wfile.write(e.read())
        except Exception:
            pass
        return e.code
    except Exception as e:
        return 502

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
            elif key.startswith("fleet") or key.startswith("workers") or key.startswith("tasks") or key in ("settings", "keys"):
                self._fleet_get(key, self.path)
            else:
                self._send_json(404, {"error": f"unknown api path: /api/{key}"})
        else:
            self._static(self.path)

    def _fleet_get(self, key: str, path: str):
        """Control-plane GETs: fleet, audit, workers, tasks, settings, keys."""
        from urllib.parse import parse_qs
        qs = parse_qs(path.split("?", 1)[1] if "?" in path else "")
        if key == "fleet":
            if FLEET is not None:
                FLEET.check_all(_probe)
            self._send_json(200, {
                "backends": [_state_snapshot(s) for s in (FLEET.states if FLEET else [])],
                "allow_cloud": bool(FLEET.allow_cloud if FLEET else False),
                "policy": FLEET.policy if FLEET else get_settings().get("policy", "auto"),
                "warning": FLEET_WARN,
            })
        elif key == "fleet/audit":
            limit = int(qs.get("limit", [50])[0] or 50)
            rows = STORE.audit_recent(limit)
            if not rows:
                rows = [{"time": e.time, "requested": e.requested, "backend": e.backend,
                         "model": e.model, "policy": e.policy, "privacy": e.privacy,
                         "cloud": e.cloud, "status": e.status, "latency_ms": e.latency_ms,
                         "blocked": e.blocked} for e in AUDIT.recent(limit)]
            self._send_json(200, {"audit": rows})
        elif key == "workers":
            self._send_json(200, {"workers": [
                {"id": w.id, "name": w.name, "kind": w.kind,
                 "capabilities": list(w.capabilities), "url": w.url,
                 "last_seen": w.last_seen, "online": w.online}
                for w in WORKERS.workers()]})
        elif key == "tasks":
            self._send_json(200, {"tasks": [
                {"id": t.id, "kind": t.kind, "payload": t.payload, "state": t.state,
                 "worker": t.worker, "attempts": t.attempts, "progress": t.progress,
                 "result": t.result, "error": t.error} for t in WORKERS.tasks()]})
        elif key == "settings":
            self._send_json(200, {"settings": get_settings()})
        elif key == "keys":
            # Presence only — values never leave the server.
            self._send_json(200, {"keys": STORE.secret_keys()})
        else:
            self._send_json(404, {"error": f"unknown api path: /api/{key}"})

    def _fleet_post(self, key: str):
        """Control-plane POSTs: fleet reload/backends, decide/chat, workers/tasks, settings, keys."""
        length = int(self.headers.get("Content-Length") or 0)
        data = json.loads(self.rfile.read(length)) if length else {}
        if key == "fleet/reload":
            load_fleet()
            self._send_json(200, {"ok": True, "warning": FLEET_WARN})
        elif key == "fleet/backends":
            try:
                cfg = _cfg_from_dict(data)
            except Exception as e:
                return self._send_json(400, {"error": str(e)})
            if not cfg.name:
                return self._send_json(400, {"error": "name required"})
            STORE.put_blob("backends", cfg.name, _cfg_to_dict(cfg))
            load_fleet()
            self._send_json(200, {"ok": True, "backend": _state_snapshot(FLEET.get(cfg.name)) if FLEET and FLEET.get(cfg.name) else _cfg_to_dict(cfg)})
        elif key == "fleet/decide":
            self._fleet_decide(data)
        elif key == "fleet/chat":
            self._fleet_chat(data)
        elif key == "workers":
            w = WORKERS.register(str(data.get("name", "worker")),
                                 [str(c) for c in data.get("capabilities", [])],
                                 str(data.get("kind", "openai")),
                                 str(data.get("url", "")))
            self._send_json(200, {"id": w.id, "name": w.name, "capabilities": list(w.capabilities)})
        elif key.startswith("workers/") and key.endswith("/heartbeat"):
            wid = key[len("workers/"):-len("/heartbeat")].strip("/")
            self._send_json(200, {"ok": WORKERS.heartbeat(wid)})
        elif key == "tasks":
            t = WORKERS.submit(str(data.get("kind", "")), data.get("payload", {}) or {})
            self._send_json(200, {"id": t.id, "kind": t.kind, "state": t.state})
        elif key == "tasks/lease":
            t = WORKERS.lease(str(data.get("worker", "")), data.get("kind") or None)
            if t is None:
                return self._send_json(404, {"error": "no leaseable task"})
            self._send_json(200, {"id": t.id, "kind": t.kind, "payload": t.payload, "state": t.state})
        elif key.startswith("tasks/") and key.endswith("/complete"):
            tid = key[len("tasks/"):-len("/complete")].strip("/")
            self._send_json(200, {"ok": WORKERS.complete(tid, str(data.get("worker", "")), data.get("result"), float(data.get("progress", 100)))})
        elif key.startswith("tasks/") and key.endswith("/fail"):
            tid = key[len("tasks/"):-len("/fail")].strip("/")
            self._send_json(200, {"ok": WORKERS.fail(tid, str(data.get("worker", "")), str(data.get("error", "")))})
        elif key == "settings":
            merged = {**get_settings(), **{k: v for k, v in data.items() if k in DEFAULT_SETTINGS}}
            STORE.set_setting("settings", merged)
            load_fleet()
            self._send_json(200, {"settings": merged})
        elif key == "keys":
            name = str(data.get("key", "")).strip()
            if not name:
                return self._send_json(400, {"error": "key required"})
            if "value" in data:
                STORE.set_secret(name, str(data["value"]))
            else:
                STORE.delete_secret(name)
            self._send_json(200, {"keys": STORE.secret_keys()})
        else:
            self._send_json(404, {"error": f"unknown api path: /api/{key}"})

    def _fleet_decide(self, data: dict):
        """Dry-run decision: model pick + backend pick, no proxying."""
        settings = get_settings()
        prompt = str(data.get("prompt", ""))
        policy = str(data.get("policy", settings.get("policy", "auto")))
        models = [cp.ModelCandidate(m["id"], m["name"], m["role"], m.get("serverStatus") == "loaded")
                  for m in _models_from_llama()]
        if not models:
            models = [cp.ModelCandidate("big", "Qwopus 9B Coder", "big", False),
                      cp.ModelCandidate("router", "LFM 1.2B", "router", False)]
        dec = cp.decide_route(prompt, models, settings)
        chosen = FLEET.pick(policy) if FLEET else None
        blocked = ""
        if chosen is None:
            blocked = "no backend available"
        if chosen and chosen.cfg.is_cloud and policy.lower() == "private":
            blocked = "cloud excluded under private policy"
        entry = cp.AuditEntry(time.time(), prompt[:80], chosen.cfg.name if chosen else "",
                              dec.model_id or "", policy,
                              "private" if policy.lower() == "private" else "cloud-allowed",
                              bool(chosen and chosen.cfg.is_cloud), 0, 0.0, blocked)
        _record_audit(entry)
        self._send_json(200, {"model": dec.model_id, "display": dec.display,
                              "via": dec.via, "note": dec.note,
                              "backend": chosen.cfg.name if chosen else None,
                              "backend_kind": chosen.kind if chosen else None,
                              "policy": policy, "blocked": blocked})

    def _fleet_chat(self, data: dict):
        """Decide, then stream SSE from the chosen backend. Audited."""
        settings = get_settings()
        prompt = str(data.get("prompt", ""))
        policy = str(data.get("policy", settings.get("policy", "auto")))
        models = [cp.ModelCandidate(m["id"], m["name"], m["role"], m.get("serverStatus") == "loaded")
                  for m in _models_from_llama()]
        if not models:
            models = [cp.ModelCandidate("big", "Qwopus 9B Coder", "big", False),
                      cp.ModelCandidate("router", "LFM 1.2B", "router", False)]
        dec = cp.decide_route(prompt, models, settings)
        chosen = FLEET.pick(policy) if FLEET else None
        if chosen is None:
            entry = cp.AuditEntry(time.time(), prompt[:80], "", dec.model_id or "", policy,
                                 blocked="no backend available")
            _record_audit(entry)
            return self._send_json(503, {"error": "no backend available"})
        if chosen.cfg.is_cloud and policy.lower() == "private":
            entry = cp.AuditEntry(time.time(), prompt[:80], chosen.cfg.name, dec.model_id or "", policy,
                                 privacy="private", cloud=True, blocked="cloud excluded under private policy")
            _record_audit(entry)
            return self._send_json(403, {"error": "cloud excluded under private policy"})
        body = dict(data.get("body", {}) or {})
        if "messages" not in body:
            body["messages"] = [{"role": "user", "content": prompt}]
        body.setdefault("stream", True)
        body.setdefault("temperature", settings.get("temperature", 0.3))
        body["model"] = dec.model_id or body.get("model", "")
        t0 = time.time()
        if not FLEET.acquire(chosen):
            entry = cp.AuditEntry(time.time(), prompt[:80], chosen.cfg.name, body.get("model", ""), policy,
                                  cloud=chosen.cfg.is_cloud, blocked="backend busy")
            _record_audit(entry)
            return self._send_json(503, {"error": "backend busy"})
        try:
            status = _fleet_chat_proxy(chosen, body, self.wfile, self.send_response,
                                       self.send_header, self.end_headers)
        except Exception as e:
            status = 502
            try:
                self._send_json(502, {"error": str(e)})
            except Exception:
                pass
        finally:
            FLEET.release(chosen, ok=200 <= status < 400)
        _record_audit(cp.AuditEntry(time.time(), prompt[:80], chosen.cfg.name,
                                    body.get("model", ""), policy,
                                    cloud=chosen.cfg.is_cloud, status=status,
                                    latency_ms=(time.time() - t0) * 1000.0))
    def do_POST(self):
        if self.path.startswith("/api/"):
            key = self.path[5:].split("?")[0]
            if key.startswith("fleet") or key.startswith("workers") or key.startswith("tasks") or key in ("settings", "keys"):
                self._fleet_post(key)
            elif key in API_MAP:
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
    load_fleet()
    def shutdown(signum, frame):
        print("\nshutting down"); httpd.shutdown()
        if proc: proc.terminate()
    signal.signal(signal.SIGINT, shutdown)
    print(f"bridge: http://127.0.0.1:{args.port}/  ->  llama {args.llama}")
    httpd.serve_forever()

if __name__ == "__main__":
    main()
