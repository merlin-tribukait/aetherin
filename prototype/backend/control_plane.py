#!/usr/bin/env python3
"""Aetherin control plane — pure decision logic, no HTTP.

Port of the tested C# contracts (parity, not copy):

- ``app/Aetherin.Fleet/Fleet.cs``   — backend pool, policies, utility pick
- ``app/Aetherin.Fleet/Planner.cs`` — fit plans over llama.cpp flags
- ``app/Aetherin.Engine/Router.cs``  — big vs router model decision
- ``app/Aetherin.Routing/RoutingService.cs`` — model + backend decision
- ``app/Aetherin.Fleet/AuditLog.cs`` — bounded audit ring

Plus the PocketFleet worker protocol (register / heartbeat / lease /
complete), which is not implemented anywhere else in the repo yet.

Stdlib only. All I/O (HTTP probing, classifier calls) is injected, so the
module is unit-testable with ``python -m unittest``.
"""
from __future__ import annotations

import json
import sqlite3
import threading
import time
from dataclasses import dataclass, field
from pathlib import Path

try:  # Python 3.11+
    import tomllib
except ModuleNotFoundError:  # pragma: no cover
    tomllib = None

# ---------------------------------------------------------------- fleet

# Selection policies, mirroring PocketFleet's POLICIES.
POLICIES = ["auto", "balanced", "fast", "quality", "green", "private", "spread"]

# Policy weights: (quality, latency, energy, cost, privacy, cloud).
PROFILES = {
    "quality":  (3.0, 0.2, 0.2, 0.5, 0.0, 0.5),
    "balanced": (2.0, 1.0, 0.5, 1.0, 0.5, 4.0),
    "fast":     (1.0, 3.0, 0.5, 0.5, 0.0, 1.0),
    "green":    (1.0, 0.5, 3.0, 0.5, 0.0, 3.0),
    "private":  (2.0, 1.0, 0.3, 0.5, 3.0, 999.0),
    "auto":     (2.0, 1.0, 0.5, 1.0, 0.5, 4.0),
}

_DEFAULT_SPEED = {
    "gpu_full": 30.0, "gpu_dual": 20.0, "expert_tier": 12.0,
    "stream": 4.0, "remote": 8.0, "worker": 20.0, "cpu": 2.0,
    "cloud": 40.0,
}


def default_speed(kind: str) -> float:
    return _DEFAULT_SPEED.get(kind, 10.0)


def plan_kind(cfg: "BackendCfg") -> str:
    """Map a backend's tags/device onto a planner tier name."""
    tags = {t.lower() for t in cfg.tags}
    device = cfg.device.lower()
    if cfg.is_cloud:
        return "cloud"
    if tags & {"remote", "lan", "mesh"}:
        return "remote"
    if "dual" in tags:
        return "gpu_dual"
    if "npu" in tags or "npu" in device:
        return "worker"
    if "igpu" in tags or "gpu.0" in device or "integrated" in device:
        return "worker"
    if "expert" in tags:
        return "expert_tier"
    return "gpu_full"


def backend_speed(cfg: "BackendCfg") -> float:
    return cfg.speed if cfg.speed > 0 else default_speed(plan_kind(cfg))


def endpoint(base_url: str, path: str) -> str:
    """Join a base URL and an OpenAI path, tolerating a trailing ``/v1``."""
    base = base_url.rstrip("/")
    p = path if path.startswith("/") else "/" + path
    if base.endswith("/v1") and p.startswith("/v1"):
        return base + p[3:]
    return base + p


def utility(state: "BackendState", weights: tuple[float, ...]) -> float:
    q, lat, energy, cost, privacy, cloud = weights
    latency = 256.0 / max(state.speed, 0.1)
    en = state.cfg.watts / 100.0
    c = state.cfg.cost_per_1k * 25.6
    queue = 8.0 * (state.inflight / max(state.cfg.limit, 1))
    return (q * state.cfg.quality - lat * latency - energy * en - cost * c
            - privacy * (1.0 if state.cfg.is_cloud else 0.0)
            - (6.0 if state.cfg.is_cloud else 0.0) - queue)


@dataclass
class BackendCfg:
    """Static backend configuration (PocketFleet ``BackendCfg``)."""
    name: str
    kind: str = "openai"
    url: str = ""
    model: str = ""
    device: str = ""
    ctx: int = 8192
    limit: int = 1
    quality: int = 3
    speed: float = 0.0
    watts: float = 0.0
    cost_per_1k: float = 0.0
    api_key_env: str = ""
    enabled: bool = True
    tags: list[str] = field(default_factory=list)
    timeout_seconds: float = 600.0

    @property
    def is_cloud(self) -> bool:
        return any(t.lower() == "cloud" for t in self.tags) \
            or self.kind.lower() == "cloud"


@dataclass
class BackendState:
    cfg: BackendCfg
    inflight: int = 0
    total: int = 0
    errors: int = 0
    healthy: bool | None = None
    last_error: str = ""
    last_checked: float = 0.0
    last_latency_ms: float = 0.0

    @property
    def kind(self) -> str:
        return plan_kind(self.cfg)

    @property
    def speed(self) -> float:
        return backend_speed(self.cfg)

    @property
    def busy(self) -> bool:
        return self.inflight >= max(self.cfg.limit, 1)


def load_fleet_toml(path: str | Path) -> tuple[list[BackendCfg], bool, str]:
    """Read ``fleet.toml``. Missing/unreadable → empty, defaults, warn."""
    if tomllib is None:  # pragma: no cover
        return [], False, "tomllib unavailable (Python < 3.11)"
    try:
        with open(path, "rb") as f:
            doc = tomllib.load(f)
    except FileNotFoundError:
        return [], False, ""
    except Exception as exc:  # bad TOML: keep running, say so
        return [], False, f"fleet.toml parse error: {exc}"
    backends = []
    for raw in doc.get("backend", []):
        try:
            backends.append(BackendCfg(
                name=str(raw["name"]), kind=str(raw.get("kind", "openai")),
                url=str(raw.get("url", "")), model=str(raw.get("model", "")),
                device=str(raw.get("device", "")), ctx=int(raw.get("ctx", 8192)),
                limit=int(raw.get("limit", 1)), quality=int(raw.get("quality", 3)),
                speed=float(raw.get("speed", 0)), watts=float(raw.get("watts", 0)),
                cost_per_1k=float(raw.get("cost_per_1k", 0)),
                api_key_env=str(raw.get("api_key_env", "")),
                enabled=bool(raw.get("enabled", True)),
                tags=[str(t) for t in raw.get("tags", [])],
                timeout_seconds=float(raw.get("timeout_seconds", 600)),
            ))
        except (KeyError, TypeError, ValueError):
            continue
    general = doc.get("general", {})
    return backends, bool(general.get("allow_cloud", False)), \
        str(general.get("default_policy", "auto"))


class FleetRegistry:
    """Configured backends plus the selection policy."""

    def __init__(self, configs: list[BackendCfg], allow_cloud: bool = False,
                 policy: str = "auto"):
        self.allow_cloud = allow_cloud
        self.policy = policy if policy in POLICIES else "auto"
        self._states = [BackendState(c) for c in configs if c.enabled]
        self._lock = threading.Lock()

    @property
    def states(self) -> list[BackendState]:
        with self._lock:
            return list(self._states)

    def get(self, name: str) -> BackendState | None:
        with self._lock:
            return next((s for s in self._states if s.cfg.name == name), None)

    def by_model(self, model: str) -> BackendState | None:
        with self._lock:
            return next((s for s in self._states
                         if s.cfg.model.lower() == model.lower()), None)

    def candidates(self, policy: str | None = None) -> list[BackendState]:
        policy = policy or self.policy
        cloud_ok = self.allow_cloud and policy.lower() != "private"
        online = [s for s in self.states if s.healthy is not False]
        pool = [s for s in online if cloud_ok or not s.cfg.is_cloud]
        if not pool:
            local = [s for s in self.states if not s.cfg.is_cloud]
            pool = local if local else ([s for s in self.states] if cloud_ok else [])
        return pool

    def pick(self, policy: str | None = None) -> BackendState | None:
        policy = (policy or self.policy).lower()
        pool = self.candidates(policy)
        if not pool:
            return None
        if policy == "spread":
            return min(pool, key=lambda s: (s.inflight / max(s.cfg.limit, 1),
                                            -s.cfg.quality))
        if policy == "fast":
            return max(pool, key=lambda s: (s.speed, -s.inflight))
        if policy == "quality":
            return max(pool, key=lambda s: (s.cfg.quality, s.speed))
        if policy == "green":
            return min(pool, key=lambda s: (s.cfg.watts or 999.0, -s.cfg.quality))
        weights = PROFILES.get(policy, PROFILES["balanced"])
        return max(pool, key=lambda s: utility(s, weights))

    def rank(self, policy: str | None = None) -> list[BackendState]:
        chosen = self.pick(policy)
        rest = [s for s in self.candidates(policy) if s is not chosen]
        rest.sort(key=lambda s: (-s.cfg.quality, -s.speed))
        return ([chosen, *rest] if chosen is not None else rest)

    def check(self, state: BackendState, probe) -> None:
        """Probe ``/health`` via injected ``probe(url) -> (ok, latency_ms)``."""
        started = time.time()
        try:
            ok, _lat = probe(endpoint(state.cfg.url, "/health"))
            state.healthy = ok
            state.last_error = "" if ok else f"HTTP >= 500"
        except Exception as exc:  # noqa: BLE001 — health probe must not raise
            state.healthy = False
            state.last_error = str(exc)[:200]
        state.last_latency_ms = (time.time() - started) * 1000.0
        state.last_checked = time.time()

    def check_all(self, probe) -> None:
        for s in self.states:
            self.check(s, probe)

    def acquire(self, state: BackendState) -> bool:
        with self._lock:
            if state.busy:
                return False
            state.inflight += 1
            return True

    def release(self, state: BackendState, ok: bool = True) -> None:
        with self._lock:
            state.inflight = max(0, state.inflight - 1)
            state.total += 1
            if not ok:
                state.errors += 1


# ---------------------------------------------------------------- planner

@dataclass
class Plan:
    kind: str
    backend: str | None
    model: str
    ctx: int
    flags: list[str]
    quality: int
    watts: float
    est_tok_s: float
    reason: str
    vram_mib: int = 0
    ram_gib: float = 0.0
    notes: list[str] = field(default_factory=list)


TTFT = {"gpu_full": 0.05, "gpu_dual": 0.08, "expert_tier": 0.12,
        "stream": 0.20, "remote": 0.15, "cpu": 0.10, "cloud": 0.10}


def plan_score(plan: Plan, weights: tuple[float, ...]) -> float:
    q, lat, energy, cost, privacy, cloud = weights
    latency = 256.0 / max(plan.est_tok_s, 0.1) + TTFT.get(plan.kind, 0.2)
    return (q * plan.quality - lat * latency - energy * (plan.watts / 100.0)
            - cost * (plan.cost_per_1k if hasattr(plan, "cost_per_1k") else 0.0) * 0.256 * 100.0
            - privacy * (1.0 if plan.kind == "cloud" else 0.0)
            - cloud * (1.0 if plan.kind == "cloud" else 0.0))


def plan_candidates(info: dict, hw: dict, backends: list[BackendCfg],
                    allow_cloud: bool = False, margin: float = 0.9) -> list[Plan]:
    """Enumerate fit plans for a model on this machine (PocketFleet planner)."""
    model_mib = float(info.get("size_bytes", 0)) / 1024.0 / 1024.0
    gpus = hw.get("gpus", [])
    vulkan = hw.get("vulkan", [])
    vram_total = sum(g.get("vram_total_mib", 0) for g in gpus)
    vram_free = sum(g.get("vram_free_mib", 0) for g in gpus) or vram_total
    ram_free_mib = float(hw.get("ram", {}).get("free_gb", 0)) * 1024.0
    ctx = int(info.get("context_length") or 8192)
    is_moe = bool(info.get("is_moe"))
    name = str(info.get("name", ""))
    out: list[Plan] = []

    def pick(*tags: str) -> BackendCfg | None:
        return next((b for b in backends
                     if b.enabled and all(t.lower() in (x.lower() for x in b.tags)
                                          for t in tags)), None)

    def pick_kind(kind: str) -> BackendCfg | None:
        return next((b for b in backends
                     if b.enabled and b.kind.lower() == kind.lower()), None)

    def pick_cloud() -> BackendCfg | None:
        return next((b for b in backends if b.enabled and b.is_cloud), None)

    def pick_remote() -> BackendCfg | None:
        return next((b for b in backends if b.enabled
                     and any(t.lower() in ("remote", "lan", "mesh")
                             for t in b.tags)), None)

    def pick_local() -> BackendCfg | None:
        return pick_kind("llamacpp") or pick_kind("local")

    # 1. everything fits in the discrete GPU
    if vram_free > 0 and model_mib <= vram_free * margin:
        b = pick_kind("cuda") or pick_kind("gpu")
        out.append(Plan("gpu_full", b.name if b else None, name, ctx,
                        ["-ngl", "99", "-fa", "on", "--fit", "on"], 5,
                        (b.watts if b else 115), default_speed("gpu_full"),
                        f"{model_mib:0.0f} MiB fits in {vram_free} MiB free VRAM",
                        vram_mib=int(model_mib * 1.05)))
    # 2. one model, two Vulkan GPUs
    if len(vulkan) >= 2:
        total = sum(g.get("vram_total_mib", 0) for g in vulkan)
        if model_mib <= total * margin * 0.95:
            b = pick("dual")
            v0 = vulkan[0].get("vram_total_mib", 0)
            v1 = vulkan[1].get("vram_total_mib", 0)
            ts = 0.5 if v0 == 0 else v0 / (v0 + v1)
            out.append(Plan("gpu_dual", b.name if b else None, name, ctx,
                            ["-dev", "Vulkan0,Vulkan1", "-ts", f"{ts:.2f},{1 - ts:.2f}",
                             "-ngl", "99", "-fa", "on", "--fit", "on"], 4,
                            (b.watts if b else 130), default_speed("gpu_dual"),
                            f"{model_mib:0.0f} MiB across Vulkan0+Vulkan1 ({total} MiB)",
                            vram_mib=int(total),
                            notes=["Vulkan build required"]))
    # 3. MoE: experts in RAM, attention on GPU
    if is_moe and (vram_free + ram_free_mib * 0.75) > model_mib * 0.9:
        b = pick_local()
        out.append(Plan("expert_tier", b.name if b else None, name, ctx,
                        ["-ngl", "99", "-fa", "on", "--fit", "on"], 4,
                        (b.watts if b else 125), default_speed("expert_tier"),
                        "MoE: attention on GPU, experts in RAM",
                        vram_mib=int(vram_free),
                        ram_gib=round(max(0.0, model_mib - vram_free) / 1024.0, 1)))
    # 4. stream from RAM / mmap when nothing fits
    if ram_free_mib > 1024:
        b = pick_local()
        out.append(Plan("stream", b.name if b else None, name, min(ctx, 8192),
                        ["-ngl", "99", "-fa", "on", "--fit", "on", "-lm", "mmap"],
                        3, (b.watts if b else 120), default_speed("stream"),
                        "model exceeds VRAM; mmap keeps pressure low",
                        vram_mib=int(vram_free),
                        ram_gib=round(min(model_mib, ram_free_mib) / 1024.0, 1)))
    # 5. a peer machine
    remote = pick_remote()
    if remote is not None:
        out.append(Plan("remote", remote.name,
                        remote.model or name, remote.ctx, [], remote.quality,
                        0.0, default_speed("remote"),
                        "a LAN peer advertises this capability"))
    # 6. cloud escape hatch
    if allow_cloud and (cloud := pick_cloud()) is not None:
        out.append(Plan("cloud", cloud.name, cloud.model or name, cloud.ctx,
                        [], cloud.quality, 0.0, default_speed("cloud"),
                        "cloud escape hatch (allow_cloud is on)"))
    return out


def choose_plan(plans: list[Plan], policy: str = "auto") -> Plan | None:
    if not plans:
        return None
    weights = PROFILES.get(policy.lower(), PROFILES["balanced"])
    return max(plans, key=lambda p: plan_score(p, weights))


# ---------------------------------------------------------------- routing

CODE_KEYWORDS = ["code", "python", "javascript", "function", "bug", "fix",
                 "refactor", "regex", "api", "rust", "script", "implement"]
CHAT_KEYWORDS = ["hi", "hello", "hey", "who are you", "what can you do"]


def _word_match(text: str, keyword: str) -> bool:
    """Word-boundary, case-insensitive match (mirrors the JS ``\\b`` checks)."""
    t = text.lower()
    k = keyword.lower()
    start = 0
    while True:
        idx = t.find(k, start)
        if idx < 0:
            return False
        before_ok = idx == 0 or not t[idx - 1].isalnum()
        end = idx + len(k)
        after_ok = end >= len(t) or not t[end].isalnum()
        if before_ok and after_ok:
            return True
        start = idx + 1


@dataclass
class ModelCandidate:
    id: str
    name: str
    role: str  # "big" | "router"
    is_loaded: bool = False


@dataclass
class Decision:
    model_id: str | None
    display: str
    via: str
    note: str


def route_heuristic(text: str, models: list[ModelCandidate]) -> Decision:
    big = next((m for m in models if m.role == "big"), None) or (models[0] if models else None)
    router = next((m for m in models if m.role == "router"), None)
    if any(_word_match(text, kw) for kw in CODE_KEYWORDS):
        pick = big
        note = "code keyword matched"
    elif any(_word_match(text, kw) for kw in CHAT_KEYWORDS):
        pick = router or big
        note = "short conversational turn"
    else:
        pick = big
        note = "router confidence 0.87"
    if pick is None:
        return Decision(None, "big · BIG", "llm-router+keyword", note)
    return Decision(pick.id, f"{pick.name} · {pick.role.upper()}",
                    "llm-router+keyword", note)


def decide_route(text: str, models: list[ModelCandidate], settings: dict,
                 classifier=None) -> Decision:
    """Forced keywords → LLM classifier (injected) → heuristic.

    ``settings``: ``{"forcedKeywords": bool, "classifier": bool}``.
    ``classifier``: callable(text) -> "CODE" | "CHAT" | "GENERAL" | None.
    """
    if settings.get("forcedKeywords", True):
        if any(_word_match(text, kw) for kw in CODE_KEYWORDS):
            big = next((m for m in models if m.role == "big"), None) or (models[0] if models else None)
            if big is not None:
                return Decision(big.id, f"{big.name} · BIG",
                                "llm-router+keyword", "forced keyword: code")
        if any(_word_match(text, kw) for kw in CHAT_KEYWORDS):
            router = next((m for m in models if m.role == "router" and m.is_loaded), None) \
                or next((m for m in models if m.role == "router"), None)
            big = next((m for m in models if m.role == "big"), None) or (models[0] if models else None)
            pick = router or big
            if pick is not None:
                return Decision(pick.id, f"{pick.name} · {pick.role.upper()}",
                                "llm-router+keyword", "forced keyword: greeting")
    if settings.get("classifier", True) and classifier is not None:
        try:
            label = (classifier(text) or "").strip().upper()
        except Exception:  # noqa: BLE001 — classifier must never break chat
            label = ""
        big = next((m for m in models if m.role == "big"), None) or (models[0] if models else None)
        router = next((m for m in models if m.role == "router" and m.is_loaded), None) \
            or next((m for m in models if m.role == "router"), None)
        if label.startswith("CODE") and big is not None:
            return Decision(big.id, f"{big.name} · BIG", "llm-classifier", "classifier: CODE")
        if label.startswith("CHAT") and router is not None:
            return Decision(router.id, f"{router.name} · ROUTER", "llm-classifier", "classifier: CHAT")
        if label and big is not None:
            return Decision(big.id, f"{big.name} · BIG", "llm-classifier", f"classifier: {label}")
    return route_heuristic(text, models)


# ---------------------------------------------------------------- audit

@dataclass
class AuditEntry:
    time: float
    requested: str
    backend: str
    model: str
    policy: str
    privacy: str = "cloud-allowed"
    cloud: bool = False
    status: int = 0
    latency_ms: float = 0.0
    blocked: str = ""


class AuditLog:
    """Bounded ring, newest last (capacity 1000, like PocketFleet)."""

    def __init__(self, capacity: int = 1000):
        self._capacity = max(1, capacity)
        self._entries: list[AuditEntry] = []
        self._lock = threading.Lock()

    def record(self, requested: str, backend: str, model: str, policy: str,
               privacy: str = "cloud-allowed", cloud: bool = False, status: int = 0,
               latency_ms: float = 0.0, blocked: str = "") -> None:
        with self._lock:
            self._entries.append(AuditEntry(time.time(), requested, backend,
                                             model, policy, privacy, cloud,
                                             status, latency_ms, blocked))
            if len(self._entries) > self._capacity:
                del self._entries[:len(self._entries) - self._capacity]

    def recent(self, limit: int = 50) -> list[AuditEntry]:
        limit = max(1, min(1000, limit))
        with self._lock:
            return list(reversed(self._entries[-limit:]))

    def clear(self) -> None:
        with self._lock:
            self._entries.clear()

    @property
    def count(self) -> int:
        with self._lock:
            return len(self._entries)


# ---------------------------------------------------------------- workers

WORKER_TTL = 30.0    # heartbeat freshness
LEASE_TTL = 60.0     # lease expiry (renewable)


@dataclass
class Worker:
    id: str
    name: str
    kind: str = "openai"
    capabilities: list[str] = field(default_factory=list)
    url: str = ""
    last_seen: float = 0.0
    online: bool = False


@dataclass
class Task:
    id: str
    kind: str
    payload: dict = field(default_factory=dict)
    state: str = "queued"  # queued | leased | running | done | failed
    worker: str | None = None
    attempts: int = 0
    progress: float = 0.0
    result: object = None
    error: str = ""
    leased_until: float = 0.0


class WorkerRegistry:
    """Register / heartbeat / lease. Lease expiry is lazy (checked on use)."""

    def __init__(self, ttl: float = WORKER_TTL, lease_ttl: float = LEASE_TTL):
        self.ttl = ttl
        self.lease_ttl = lease_ttl
        self._workers: dict[str, Worker] = {}
        self._tasks: dict[str, Task] = {}
        self._lock = threading.Lock()
        self._seq = 0

    # -- workers -----------------------------------------------------------
    def register(self, name: str, capabilities: list[str] | None = None,
                 kind: str = "openai", url: str = "") -> Worker:
        with self._lock:
            self._seq += 1
            w = Worker(id=f"w{self._seq}", name=name, kind=kind,
                       capabilities=list(capabilities or []), url=url,
                       last_seen=time.time(), online=True)
            self._workers[w.id] = w
            return w

    def heartbeat(self, worker_id: str) -> bool:
        with self._lock:
            w = self._workers.get(worker_id)
            if w is None:
                return False
            w.last_seen = time.time()
            w.online = True
            return True

    def workers(self) -> list[Worker]:
        now = time.time()
        with self._lock:
            out = []
            for w in self._workers.values():
                w.online = (now - w.last_seen) <= self.ttl
                out.append(w)
            return out

    # -- tasks -------------------------------------------------------------
    def submit(self, kind: str, payload: dict | None = None) -> Task:
        with self._lock:
            self._seq += 1
            t = Task(id=f"t{self._seq}", kind=kind, payload=dict(payload or {}))
            self._tasks[t.id] = t
            return t

    def tasks(self) -> list[Task]:
        now = time.time()
        with self._lock:
            out = []
            for t in self._tasks.values():
                if t.state == "leased" and now > t.leased_until:
                    t.state = "queued"
                    t.worker = None
                    t.attempts += 1
                out.append(t)
            return out

    def lease(self, worker_id: str, kind: str | None = None) -> Task | None:
        """Lease the next queued task a worker can do. ``kind=None``: any."""
        now = time.time()
        with self._lock:
            w = self._workers.get(worker_id)
            if w is None:
                return None
            w.last_seen = now
            for t in sorted(self._tasks.values(), key=lambda x: x.id):
                if t.state != "queued":
                    continue
                if kind and t.kind != kind:
                    continue
                if w.capabilities and t.kind not in w.capabilities:
                    continue
                t.state = "leased"
                t.worker = worker_id
                t.leased_until = now + self.lease_ttl
                return t
            return None

    def complete(self, task_id: str, worker_id: str, result=None,
                 progress: float = 100.0) -> bool:
        with self._lock:
            t = self._tasks.get(task_id)
            if t is None or t.worker != worker_id or t.state not in ("leased", "running"):
                return False
            t.state = "done"
            t.result = result
            t.progress = progress
            return True

    def fail(self, task_id: str, worker_id: str, error: str = "") -> bool:
        with self._lock:
            t = self._tasks.get(task_id)
            if t is None or t.worker != worker_id or t.state not in ("leased", "running"):
                return False
            t.state = "failed"
            t.error = error
            return True


# ---------------------------------------------------------------- store

SCHEMA = """
CREATE TABLE IF NOT EXISTS settings (key TEXT PRIMARY KEY, value TEXT);
CREATE TABLE IF NOT EXISTS secrets (key TEXT PRIMARY KEY, value TEXT);
CREATE TABLE IF NOT EXISTS audit (
  id INTEGER PRIMARY KEY AUTOINCREMENT, t REAL, requested TEXT, backend TEXT,
  model TEXT, policy TEXT, privacy TEXT, cloud INTEGER, status INTEGER,
  latency_ms REAL, blocked TEXT);
CREATE TABLE IF NOT EXISTS backends (
  name TEXT PRIMARY KEY, cfg TEXT);
CREATE TABLE IF NOT EXISTS workers (
  id TEXT PRIMARY KEY, cfg TEXT);
CREATE TABLE IF NOT EXISTS tasks (
  id TEXT PRIMARY KEY, cfg TEXT);
"""


class Store:
    """SQLite persistence for settings / secrets / audit / backends.

    One persistent connection under a lock (``with conn`` commits but does
    not close; on Windows that leaks the file handle, so the connection is
    held for the process lifetime instead).
    """

    def __init__(self, path: str | Path):
        self.path = str(path)
        self._lock = threading.Lock()
        Path(self.path).parent.mkdir(parents=True, exist_ok=True)
        self._conn = sqlite3.connect(self.path, check_same_thread=False)
        self._conn.row_factory = sqlite3.Row
        self._conn.executescript(SCHEMA)
        self._conn.commit()

    def close(self) -> None:
        with self._lock:
            self._conn.close()

    def _tx(self):
        """Context manager: lock + commit/rollback on the shared connection."""
        import contextlib

        @contextlib.contextmanager
        def _cm():
            with self._lock:
                try:
                    yield self._conn
                    self._conn.commit()
                except Exception:
                    self._conn.rollback()
                    raise

        return _cm()

    # settings (JSON blobs)
    def get_setting(self, key: str, default=None):
        with self._tx() as conn:
            row = conn.execute("SELECT value FROM settings WHERE key=?", (key,)).fetchone()
        return default if row is None else json.loads(row[0])

    def set_setting(self, key: str, value) -> None:
        with self._tx() as conn:
            conn.execute("INSERT INTO settings(key,value) VALUES(?,?) "
                         "ON CONFLICT(key) DO UPDATE SET value=excluded.value",
                         (key, json.dumps(value)))

    # secrets — values never leave the server; API returns presence only
    def set_secret(self, key: str, value: str) -> None:
        with self._tx() as conn:
            conn.execute("INSERT INTO secrets(key,value) VALUES(?,?) "
                         "ON CONFLICT(key) DO UPDATE SET value=excluded.value",
                         (key, value))

    def get_secret(self, key: str) -> str | None:
        with self._tx() as conn:
            row = conn.execute("SELECT value FROM secrets WHERE key=?", (key,)).fetchone()
        return row[0] if row else None

    def secret_keys(self) -> list[str]:
        with self._tx() as conn:
            return [r[0] for r in conn.execute("SELECT key FROM secrets ORDER BY key")]

    def delete_secret(self, key: str) -> bool:
        with self._tx() as conn:
            cur = conn.execute("DELETE FROM secrets WHERE key=?", (key,))
        return cur.rowcount > 0

    # audit (persisted mirror of AuditLog)
    def audit_append(self, entry: AuditEntry) -> None:
        with self._tx() as conn:
            conn.execute(
                "INSERT INTO audit(t,requested,backend,model,policy,privacy,cloud,"
                "status,latency_ms,blocked) VALUES(?,?,?,?,?,?,?,?,?,?)",
                (entry.time, entry.requested, entry.backend, entry.model,
                 entry.policy, entry.privacy, 1 if entry.cloud else 0,
                 entry.status, entry.latency_ms, entry.blocked))

    def audit_recent(self, limit: int = 50) -> list[dict]:
        limit = max(1, min(1000, limit))
        with self._tx() as conn:
            rows = conn.execute(
                "SELECT t,requested,backend,model,policy,privacy,cloud,status,"
                "latency_ms,blocked FROM audit ORDER BY id DESC LIMIT ?",
                (limit,)).fetchall()
        return [dict(r) for r in rows]

    # JSON-overlay blobs (backends / workers / tasks)
    def put_blob(self, table: str, key: str, obj) -> None:
        if table not in ("backends", "workers", "tasks"):
            raise ValueError(table)
        with self._tx() as conn:
            conn.execute(f"INSERT INTO {table}(name,cfg) VALUES(?,?) "
                         "ON CONFLICT(name) DO UPDATE SET cfg=excluded.cfg",
                         (key, json.dumps(obj)))

    def list_blobs(self, table: str) -> list[dict]:
        if table not in ("backends", "workers", "tasks"):
            raise ValueError(table)
        with self._tx() as conn:
            return [json.loads(r[0]) for r in
                    conn.execute(f"SELECT cfg FROM {table} ORDER BY rowid")]
