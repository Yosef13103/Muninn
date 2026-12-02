"""Negative evidence tests for protocol-2 sampled quiet guard."""
import copy
import json
import tempfile
import unittest
from datetime import datetime, timedelta, timezone
from pathlib import Path
import candidate_pin as pin
from performance_report import quiet_evidence

class QuietEvidence(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory(prefix="quiet-contract-",dir=pin.EVIDENCE)
        self.owned=Path(self.temp.name)
        self.manifest=self.owned/"quiet-infrastructure.json"
        self.manifest.write_text(json.dumps(dict(schema=1,mainReview="test Main",qaReview="test QA",processes=[
            dict(pid=42,startTicks=123,name="node",imagePath=r"C:\fixture\node.exe",
                 commandSha256="A"*64,role="repowise-dashboard")])),encoding="utf8")
        self.roster=[dict(pid=42,startTicks=123,role="repowise-dashboard",cpuTicks=99)]
        self.events=[]
        self.base=datetime(2026,11,30,tzinfo=timezone.utc)
        self.sequence=0
        self.samples=[]
        self.sample(0)
        for t in range(250,2001,250):self.sample(t)
        self.phase("before-fixture",2000)
        self.sample(2250);self.phase("before-launch",2250)
        self.event("startup_window",2300,{})
        self.sample(2500);self.phase("resource-sample",2500)
        self.samples.append(dict(utc=self.utc(2505)))
        self.sample(2750);self.sample(3000);self.phase("after-workload",3000)
        self.sample(3250);self.event("shutdown_latency",3300,{})
        self.sample(3500);self.phase("after-shutdown",3500)
    def tearDown(self):self.temp.cleanup()
    def utc(self,t):return (self.base+timedelta(milliseconds=t)).isoformat()
    def event(self,kind,t,data):self.events.append(dict(kind=kind,utc=self.utc(t),data=data))
    def sample(self,t):
        self.sequence+=1
        self.event("benchmark_quiet_sample",t,dict(protocol=2,sequence=self.sequence,elapsedMs=t,infrastructure=copy.deepcopy(self.roster)))
    def phase(self,phase,t):
        self.event("benchmark_quiet_check",t,dict(protocol=2,phase=phase,workers=0,cooperative=True,
            infrastructure=len(self.roster),manifestSha256=pin.sha(self.manifest),sequence=self.sequence,elapsedMs=t))
    def result(self):return quiet_evidence(self.events,self.samples,self.owned)
    def reject(self):self.assertEqual((False,[]),self.result())
    def test_valid(self):self.assertEqual((True,["repowise-dashboard"]),self.result())
    def test_empty_roster(self):
        self.manifest.unlink()
        for e in self.events:
            if e["kind"]=="benchmark_quiet_sample":e["data"]["infrastructure"]=[]
            elif e["kind"]=="benchmark_quiet_check":e["data"].update(infrastructure=0,manifestSha256=None)
        self.assertEqual((True,[]),self.result())
    def test_legacy_phase_only(self):
        self.events=[e for e in self.events if e["kind"]!="benchmark_quiet_sample"];self.reject()
    def test_monitor_gap(self):
        self.events[-2]["data"]["elapsedMs"]=9000;self.reject()
    def test_sequence_gap(self):
        self.events.pop(2);self.reject()
    def test_activity(self):
        self.events[-2]["data"]["infrastructure"][0]["cpuTicks"]+=1;self.reject()
    def test_new_identity(self):
        self.events[-2]["data"]["infrastructure"][0]["startTicks"]+=1;self.reject()
    def test_missing_final_check(self):
        self.events.pop();self.reject()
    def test_changed_manifest(self):
        self.manifest.write_text("{}",encoding="utf8");self.reject()
    def test_missing_qa_review(self):
        data=json.loads(self.manifest.read_text());data["qaReview"]="";self.manifest.write_text(json.dumps(data))
        for e in self.events:
            if e["kind"]=="benchmark_quiet_check":e["data"]["manifestSha256"]=pin.sha(self.manifest)
        self.reject()
    def test_detached_final_sample(self):
        self.events.pop(-2);self.reject()
    def test_contamination(self):
        self.event("benchmark_contamination",3600,{});self.reject()
    def test_missing_resource_check(self):
        self.events=[e for e in self.events if e["data"].get("phase")!="resource-sample"];self.reject()
    def test_resource_outside_monitor(self):
        self.samples[0]["utc"]=self.utc(5000);self.reject()
    def test_preflight_short(self):
        next(e for e in self.events if e["data"].get("phase")=="before-fixture")["data"]["elapsedMs"]=1999;self.reject()
    def test_shutdown_before_final_check(self):
        self.events=[e for e in self.events if e["kind"]!="shutdown_latency"];self.reject()

if __name__=="__main__":unittest.main()
