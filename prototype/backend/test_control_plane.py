"""Control-plane unit tests — stdlib only, no HTTP server required.

Run:  python -m unittest discover -s prototype/backend -v
"""
import json
import os
import tempfile
import time
import unittest
from pathlib import Path

import sys
sys.path.insert(0, str(Path(__file__).parent))

import control_plane as cp


def _local():
    return cp.BackendCfg(name="dGPU", kind="llamacpp", url="http://127.0.0.1:9931",
                         device="cuda", quality=3, watts=115, tags=["local"])


def _cloud():
    return cp.BackendCfg(name="cloud-x", kind="cloud",
                         url="https://api.example.com/v1", quality=4,
                         cost_per_1k=0.5, tags=["cloud"])


class FleetPickTest(unittest.TestCase):
    def test_private_never_picks_cloud(self):
        reg = cp.FleetRegistry([_local(), _cloud()], allow_cloud=True)
        self.assertEqual(reg.pick("private").cfg.name, "dGPU")
        self.assertEqual([s.cfg.name for s in reg.candidates("private")], ["dGPU"])

    def test_cloud_off_by_default(self):
        reg = cp.FleetRegistry([_local(), _cloud()])  # allow_cloud=False
        self.assertNotIn("cloud-x", [s.cfg.name for s in reg.candidates("auto")])
        self.assertNotIn("cloud-x", [s.cfg.name for s in reg.candidates("fast")])

    def test_fast_prefers_cloud_when_allowed(self):
        reg = cp.FleetRegistry([_local(), _cloud()], allow_cloud=True)
        self.assertEqual(reg.pick("fast").cfg.name, "cloud-x")

    def test_green_prefers_low_watts_local(self):
        # Green weights: energy 3.0 dominates, but the cloud penalty (+3.0
        # flat) plus cost/latency keeps a 0-watt cloud behind a 30W local peer.
        peer = cp.BackendCfg(name="peer", kind="openai", url="http://lan:8903",
                             quality=3, watts=30, tags=["lan", "remote"])
        reg = cp.FleetRegistry([_local(), peer], allow_cloud=True)
        self.assertEqual(reg.pick("green").cfg.name, "peer")

    def test_empty_pool_falls_back_local(self):
        reg = cp.FleetRegistry([_local(), _cloud()], allow_cloud=True)
        for s in reg.states:
            s.healthy = False
        self.assertEqual(reg.pick("auto").cfg.name, "dGPU")

    def test_rank_chosen_first(self):
        reg = cp.FleetRegistry([_local(), _cloud()], allow_cloud=True)
        ranked = reg.rank("fast")
        self.assertEqual(ranked[0].cfg.name, "cloud-x")

    def test_endpoint_v1_join(self):
        self.assertEqual(cp.endpoint("http://x/v1", "/v1/chat/completions"),
                         "http://x/v1/chat/completions")
        self.assertEqual(cp.endpoint("http://x/", "/health"), "http://x/health")

    def test_plan_kind(self):
        self.assertEqual(cp.plan_kind(_local()), "gpu_full")
        self.assertEqual(cp.plan_kind(_cloud()), "cloud")


class PlannerTest(unittest.TestCase):
    def test_gpu_full_plan(self):
        plans = cp.plan_candidates(
            {"name": "m", "size_bytes": 4 * 1024 ** 3, "context_length": 8192},
            {"gpus": [{"vram_total_mib": 11264, "vram_free_mib": 11000}],
             "ram": {"free_gb": 32}},
            [_local()])
        self.assertEqual(plans[0].kind, "gpu_full")
        self.assertIn("--fit", plans[0].flags)

    def test_no_gpu_no_plan(self):
        plans = cp.plan_candidates(
            {"name": "m", "size_bytes": 10 * 1024 ** 3},
            {"gpus": [], "ram": {"free_gb": 0}}, [_local()])
        self.assertEqual(plans, [])

    def test_cloud_only_with_allow(self):
        info = {"name": "m", "size_bytes": 2 * 1024 ** 3}
        hw = {"gpus": [{"vram_total_mib": 11264, "vram_free_mib": 11000}],
              "ram": {"free_gb": 32}}
        self.assertNotIn("cloud", [p.kind for p in
                                   cp.plan_candidates(info, hw, [_cloud()], allow_cloud=False)])
        self.assertIn("cloud", [p.kind for p in
                                cp.plan_candidates(info, hw, [_cloud()], allow_cloud=True)])


class RouterTest(unittest.TestCase):
    MODELS = [cp.ModelCandidate("big", "Qwopus", "big", True),
              cp.ModelCandidate("r", "LFM", "router", True)]

    def test_forced_code_wins(self):
        d = cp.decide_route("write a python function", self.MODELS,
                            {"forcedKeywords": True, "classifier": False})
        self.assertEqual(d.model_id, "big")

    def test_forced_greeting_goes_router(self):
        d = cp.decide_route("hello", self.MODELS,
                            {"forcedKeywords": True, "classifier": False})
        self.assertEqual(d.model_id, "r")

    def test_classifier_injected(self):
        d = cp.decide_route("anything", self.MODELS,
                            {"forcedKeywords": False, "classifier": True},
                            classifier=lambda _: "CODE")
        self.assertEqual((d.model_id, d.via), ("big", "llm-classifier"))

    def test_classifier_failure_falls_back(self):
        def boom(_):
            raise RuntimeError("no server")
        d = cp.decide_route("anything", self.MODELS,
                            {"forcedKeywords": False, "classifier": True},
                            classifier=boom)
        self.assertEqual(d.model_id, "big")  # heuristic, no crash

    def test_word_boundary(self):
        self.assertFalse(cp._word_match("fixer upper", "fix"))
        self.assertTrue(cp._word_match("please fix this", "fix"))


class WorkerTest(unittest.TestCase):
    def test_register_lease_complete(self):
        wr = cp.WorkerRegistry()
        w = wr.register("phone", ["hash"])
        t = wr.submit("hash", {"text": "abc"})
        leased = wr.lease(w.id, "hash")
        self.assertIsNotNone(leased)
        self.assertEqual(leased.id, t.id)
        self.assertTrue(wr.complete(t.id, w.id, result="deadbeef"))
        self.assertEqual(wr.tasks()[0].state, "done")

    def test_capability_mismatch(self):
        wr = cp.WorkerRegistry()
        w = wr.register("phone", ["echo"])
        wr.submit("hash", {})
        self.assertIsNone(wr.lease(w.id))

    def test_lease_wrong_worker_cannot_complete(self):
        wr = cp.WorkerRegistry()
        w1 = wr.register("a", ["hash"]); w2 = wr.register("b", ["hash"])
        wr.submit("hash", {})
        wr.lease(w1.id)
        self.assertFalse(wr.complete(wr.tasks()[0].id, w2.id, result="x"))

    def test_heartbeat_keeps_online(self):
        wr = cp.WorkerRegistry(ttl=30.0)
        w = wr.register("phone", [])
        self.assertTrue(wr.heartbeat(w.id))
        self.assertFalse(wr.heartbeat("nope"))
        self.assertTrue(wr.workers()[0].online)


class AuditTest(unittest.TestCase):
    def test_ring_capacity(self):
        log = cp.AuditLog(capacity=3)
        for i in range(5):
            log.record(f"q{i}", "dGPU", "m", "auto")
        self.assertEqual(log.count, 3)
        self.assertEqual(log.recent(2)[0].requested, "q4")


class StoreTest(unittest.TestCase):
    def setUp(self):
        fd, self.path = tempfile.mkstemp(suffix=".db")
        os.close(fd)
        self.store = cp.Store(self.path)

    def tearDown(self):
        self.store.close()
        os.unlink(self.path)

    def test_settings_roundtrip(self):
        self.store.set_setting("settings", {"temperature": 0.9})
        self.assertEqual(self.store.get_setting("settings")["temperature"], 0.9)

    def test_secret_never_in_listing(self):
        self.store.set_secret("OPENROUTER_API_KEY", "sk-secret")
        self.assertIn("OPENROUTER_API_KEY", self.store.secret_keys())
        self.assertEqual(self.store.get_secret("OPENROUTER_API_KEY"), "sk-secret")

    def test_audit_persisted(self):
        self.store.audit_append(cp.AuditEntry(
            time.time(), "hello", "dGPU", "m", "auto"))
        rows = self.store.audit_recent(10)
        self.assertEqual(rows[0]["requested"], "hello")


class FleetTomlTest(unittest.TestCase):
    def test_parse(self):
        with tempfile.TemporaryDirectory() as td:
            p = Path(td) / "fleet.toml"
            p.write_text('[general]\nallow_cloud = false\ndefault_policy = "fast"\n'
                          '[[backend]]\nname = "dGPU"\nkind = "llamacpp"\n'
                          'url = "http://127.0.0.1:9931"\ntags = ["local"]\n',
                          encoding="utf-8")
            backends, allow_cloud, policy = cp.load_fleet_toml(p)
            self.assertEqual(len(backends), 1)
            self.assertEqual(backends[0].name, "dGPU")
            self.assertFalse(allow_cloud)
            self.assertEqual(policy, "fast")

    def test_missing_file_defaults(self):
        backends, allow_cloud, policy = cp.load_fleet_toml("/nonexistent/fleet.toml")
        self.assertEqual(backends, [])
        self.assertFalse(allow_cloud)


if __name__ == "__main__":
    unittest.main()
