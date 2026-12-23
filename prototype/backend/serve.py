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

import argparse, http.server, json, os, signal, subprocess, sys, time, urllib.request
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
            if key in API_MAP:
                self._proxy(self.server.llama_url + API_MAP[key] + ("?" + self.path.split("?", 1)[1] if "?" in self.path else ""), "GET")
            else:
                self._send_json(404, {"error": f"unknown api path: /api/{key}"})
        else:
            self._static(self.path)
    def do_POST(self):
        if self.path.startswith("/api/"):
            key = self.path[5:].split("?")[0]
            if key in API_MAP:
                self._proxy(self.server.llama_url + API_MAP[key], "POST")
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
