"""Negative pairing contract checks; actual Windows admission tested separately."""
import copy,unittest
from unittest.mock import patch
import verify_concurrent as v

def sample(case,n):
    return dict(case="concurrent.isolation-"+case,sourceHead=f"head-{n}",
        identity=dict(Pid=n,RunnerPid=n+100,Package=f"package-{n}",Head=f"head-{n}",
                      ManifestSha=f"manifest-{n}",LauncherSha=f"launcher-{n}",Profile=f"profile-{n}",
                      Media=f"media-{n}",Database=f"db-{n}",Pipe=f"pipe-{n}",Evidence=f"evidence-{n}"),
        fileIdentities=[[1,n]],outputSha256=f"output-{n}",
        registeredUtc=f"2026-11-29T00:00:0{n}+00:00",mutationUtc="2026-11-29T00:00:05+00:00",
        exportStartUtc="2026-11-29T00:00:06+00:00",exportEndUtc="2026-11-29T00:00:07+00:00",
        outcomeUtc=f"2026-11-29T00:00:{10*n:02}+00:00",quitUtc=f"2026-11-29T00:00:{10*n+1:02}+00:00",
        admittedPeers=[])
class PairContract(unittest.TestCase):
    def setUp(self):
        self.a=sample("a",1);self.b=sample("b",2)
        self.b["admittedPeers"]=[dict(Pid=1,Head="head-1",Profile="profile-1")]
    def pair(self):
        with patch.object(v,"verify",side_effect=[copy.deepcopy(self.a),copy.deepcopy(self.b)]):
            return v.pair("a","b")
    def test_complementary_pair(self):
        p=self.pair();self.assertTrue(p["independentShutdown"]);self.assertEqual(9,p["overlapSeconds"])
    def test_reject_duplicate_identity(self):
        for key in ("Pid","RunnerPid","Package","Head","ManifestSha","LauncherSha","Profile","Media","Database","Pipe","Evidence"):
            with self.subTest(key=key):
                saved=self.b["identity"][key];self.b["identity"][key]=self.a["identity"][key]
                with self.assertRaises(ValueError):self.pair()
                self.b["identity"][key]=saved
    def test_reject_hardlinked_data(self):
        self.b["fileIdentities"]=self.a["fileIdentities"]
        with self.assertRaises(ValueError):self.pair()
    def test_reject_missing_live_admission(self):
        self.b["admittedPeers"]=[]
        with self.assertRaises(ValueError):self.pair()
    def test_reject_sequential_mutations(self):
        self.b["mutationUtc"]="2026-11-29T00:00:15+00:00"
        with self.assertRaises(ValueError):self.pair()
    def test_reject_missing_post_shutdown_outcome(self):
        self.b["outcomeUtc"]="2026-11-29T00:00:09+00:00"
        with self.assertRaises(ValueError):self.pair()
if __name__=="__main__":unittest.main()
