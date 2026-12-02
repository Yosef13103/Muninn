"""Offline regressions for owned resource trace integrity; no app launch."""
import copy
import unittest
from datetime import datetime, timedelta, timezone
from performance_report import validate_resource_samples, fixture_signature


class ResourceTraceContracts(unittest.TestCase):
    def setUp(self):
        self.started = datetime(2026, 12, 1, tzinfo=timezone.utc)
        epoch = datetime(1, 1, 1, tzinfo=timezone.utc)
        delta = self.started - epoch
        ticks = (delta.days * 86400 + delta.seconds) * 10000000
        self.peer = [{"Pid": 42, "StartTicks": ticks + 7}]
        self.rows = [
            dict(pid=42, startedUtc="2026-12-01T00:00:00.0000007Z",
                 logicalProcessors=12, elapsedSeconds=float(i+1),
                 utc=(self.started+timedelta(seconds=i+1)).isoformat(),
                 intervalSeconds=None if i==0 else 1.0,
                 cpuSeconds=i*.25, privateBytes=100, workingSetBytes=200,
                 handles=3, threads=2)
            for i in range(3)]

    def validate(self):
        return validate_resource_samples(self.rows, self.peer)

    def test_valid(self):
        self.assertEqual(self.validate(), dict(peerVerified=True, sampleCount=3,
            spanSeconds=2.0, maxIntervalSeconds=1.0))

    def test_legacy_without_peer(self):
        self.peer=[]
        self.assertFalse(self.validate()["peerVerified"])

    def test_wrong_lifetime(self):
        self.peer[0]["StartTicks"] += 1
        with self.assertRaises(ValueError): self.validate()

    def test_duplicate_peer(self):
        self.peer.append(copy.deepcopy(self.peer[0]))
        with self.assertRaises(ValueError): self.validate()

    def test_sample_identity_drift(self):
        for key,value in [("pid",43),("startedUtc","2026-12-01T00:00:01Z"),
                          ("logicalProcessors",16)]:
            with self.subTest(key=key):
                original=self.rows[1][key]
                self.rows[1][key]=value
                with self.assertRaises(ValueError): self.validate()
                self.rows[1][key]=original

    def test_invalid_counters(self):
        for key,value in [("cpuSeconds",float("nan")),("cpuSeconds",-.1),
                          ("privateBytes",-1),("handles",True),
                          ("elapsedSeconds",float("inf")),("intervalSeconds",.5)]:
            with self.subTest(key=key):
                original=self.rows[1][key]
                self.rows[1][key]=value
                with self.assertRaises(ValueError): self.validate()
                self.rows[1][key]=original

    def test_reversed_cpu(self):
        self.rows[2]["cpuSeconds"]=0
        with self.assertRaises(ValueError): self.validate()

    def test_duplicate_time(self):
        self.rows[1]["elapsedSeconds"]=self.rows[0]["elapsedSeconds"]
        with self.assertRaises(ValueError): self.validate()

    def test_reversed_wall_clock(self):
        self.rows[1]["utc"]=self.rows[0]["utc"]
        with self.assertRaises(ValueError): self.validate()

    def test_long_gap_preserved_not_inferred(self):
        self.rows[2]["elapsedSeconds"]=6.0
        self.rows[2]["intervalSeconds"]=4.0
        self.rows[2]["utc"]=(self.started+timedelta(seconds=6)).isoformat()
        self.assertEqual(self.validate()["maxIntervalSeconds"],4.0)

    def test_empty(self):
        self.rows=[]
        with self.assertRaises(ValueError): self.validate()

class FixtureSignatureContracts(unittest.TestCase):
    def setUp(self):
        self.entries = [dict(path="calibration.mp4", sha256="a"*64, bytes=100),
                        dict(path="fixture-a.mp4", sha256="b"*64, bytes=200)]

    def test_order_independent(self):
        self.assertEqual(fixture_signature(self.entries), fixture_signature(self.entries[::-1]))

    def test_editor_source_change(self):
        before = fixture_signature(self.entries)
        self.entries[1]["sha256"] = "c"*64
        self.assertNotEqual(before, fixture_signature(self.entries))

    def test_duplicate_casefold(self):
        self.entries.append(dict(path="FIXTURE-A.MP4",sha256="b"*64,bytes=200))
        with self.assertRaises(ValueError): fixture_signature(self.entries)

    def test_invalid_size(self):
        self.entries[0]["bytes"] = 0
        with self.assertRaises(ValueError): fixture_signature(self.entries)

if __name__=="__main__":
    unittest.main()
