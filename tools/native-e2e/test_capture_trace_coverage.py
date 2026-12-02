"""Synthetic structural tests only; no runtime/capture."""
import copy
import unittest
from inspect_capture_trace import CONFIG, audit

def fixture():
    rows=[dict(kind="configuration",**CONFIG)]
    def e(kind,cycle=None):
        row=dict(kind=kind)
        if cycle is not None: row["cycle"]=cycle
        rows.append(row)
    def s(phase,cycle,tick,running):
        rows.append(dict(kind="sample",phase=phase,cycle=cycle,tick=tick,missed=0,
            pid=42,startedUtc="2026-12-01T00:00:00Z",logicalProcessors=12,
            stats=dict(Running=running),gpu=dict(available=False),ring=None))
    def p(name,cycle,n,running):
        for t in range(1,n+1): s(name,cycle,t,running)
    s("host-before-window",0,0,0);p("host-before-window",0,5,0);p("window-only",0,5,0)
    for c in range(1,4):
        e("start",c);p("capture",c,30,1);e("capture-diagnostics",c)
        if c==3: s("before-save",c,0,1);e("save",c);s("after-save",c,0,1)
        e("stop",c);s("stopped",c,0,0);p("after-stop",c,10,0)
    p("after-window-close",0,5,0);e("saved-presentation-pacing");e("complete")
    return rows

class Coverage(unittest.TestCase):
    def test_complete_is_never_qualified(self):
        r=audit(fixture())
        self.assertTrue(r["structuralComplete"])
        self.assertFalse(r["qualification"])
        self.assertEqual([1,2,3],r["observedCompletedCycles"])
        self.assertEqual(5,r["coverage"]["host-before-window:0"]["samples"])
        self.assertEqual(0,r["coverage"]["capture:1"]["gpuAvailable"])
    def test_aborted_second_cycle(self):
        rows=fixture()
        i=next(i for i,r in enumerate(rows) if r.get("phase")=="capture" and r.get("cycle")==2 and r["tick"]==19)
        result=audit(rows[:i])
        self.assertFalse(result["structuralComplete"])
        self.assertEqual([1],result["observedCompletedCycles"])
    def test_terminal_tick_required(self):
        rows=[r for r in fixture() if not (r.get("phase")=="capture" and r.get("cycle")==1 and r.get("tick")==30)]
        self.assertFalse(audit(rows)["structuralComplete"])
    def test_legal_missing_tick(self):
        rows=[r for r in fixture() if not (r.get("phase")=="capture" and r.get("cycle")==1 and r.get("tick")==2)]
        next(r for r in rows if r.get("phase")=="capture" and r.get("cycle")==1 and r.get("tick")==3)["missed"]=1
        self.assertTrue(audit(rows)["structuralComplete"])
    def test_duplicate_and_trailing(self):
        rows=fixture()
        for extra in (copy.deepcopy(rows[-1]),dict(kind="unknown")):
            self.assertFalse(audit(rows+[extra])["structuralComplete"])
    def test_process_drift(self):
        rows=fixture();rows[2]["pid"]=999
        self.assertFalse(audit(rows)["structuralComplete"])
    def test_missing_save(self):
        self.assertFalse(audit([r for r in fixture() if r["kind"]!="save"])["structuralComplete"])
    def test_reordered_event(self):
        rows=fixture();i=next(i for i,r in enumerate(rows) if r["kind"]=="start")
        rows[i],rows[i+1]=rows[i+1],rows[i]
        self.assertFalse(audit(rows)["structuralComplete"])

if __name__=="__main__":
    unittest.main()
