"""Offline negative tests; fixture/pin scratch stays inside an owned evidence directory."""
import json, tempfile, unittest
from pathlib import Path
import candidate_pin as pin
import owner_coverage as coverage
import verify_backend as backend

class Coverage(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.source=coverage.CHECKLIST.read_text(encoding="utf-8-sig")
        cls.registry=coverage.load(coverage.HERE/"acceptance_registry.json")
    def test_every_id_pending(self):
        rows=coverage.requirements(self.source,coverage.LINKS,self.registry)
        self.assertEqual(87,len(rows))
        self.assertFalse(any(r["accepted"] for r in rows))
        self.assertTrue(all(r["contracts"] and r["required"] and r["blocker"] for r in rows))
    def test_resolved_decisions_and_overlap_do_not_claim_acceptance(self):
        rows={r["id"]:r for r in coverage.requirements(self.source,coverage.LINKS,self.registry)}
        for id in ("E-01","E-03","E-04","R-01","R-05"):
            self.assertFalse(rows[id]["accepted"])
            self.assertNotIn("Core38 range model rejects",rows[id]["blocker"])
        self.assertIn("Owner decision recorded",rows["E-01"]["blocker"])
        self.assertNotIn("Explicit design disposition required",rows["E-01"]["blocker"])
        self.assertIn("64/63/10/5",rows["E-01"]["blocker"])
        self.assertIn("4 to 5",rows["E-01"]["blocker"])
        self.assertIn("Historical ten-part closure is superseded",rows["E-01"]["blocker"])
        self.assertIn("not a live recording",rows["R-01"]["blocker"])
        self.assertIn("hardware",rows["R-01"]["required"])
        self.assertIn("owner-recheck",rows["R-05"]["required"])
        self.assertIn("gallery.c18-services",{c["id"] for c in rows["E-01"]["contracts"]})
        self.assertIn("editor.offscreen-continuity",{c["id"] for c in rows["Q-01"]["contracts"]})
        self.assertEqual({"visual"},set(rows["G0-03"]["required"]))
        self.assertIn("physical",rows["S-05"]["required"])
    def test_owner_checkbox_not_auto_evidence(self):
        rows=coverage.requirements(self.source.replace("- [ ] G0-01","- [x] G0-01"),coverage.LINKS,self.registry)
        row=next(r for r in rows if r["id"]=="G0-01")
        self.assertTrue(row["ownerChecked"])
        self.assertFalse(row["accepted"])
    def test_missing_id(self):
        with self.assertRaises(ValueError):
            coverage.requirements(self.source.replace("G0-01","G0-99"),coverage.LINKS,self.registry)
    def test_duplicate_id(self):
        with self.assertRaises(ValueError):
            coverage.requirements(self.source.replace("G0-02","G0-01"),coverage.LINKS,self.registry)
    def test_unknown_contract(self):
        links=dict(coverage.LINKS,**{"G0-01":"not-a-contract"})
        with self.assertRaises(ValueError): coverage.requirements(self.source,links,self.registry)

class Pin(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory(prefix="qa-pin-test-",dir=pin.EVIDENCE)
        self.path=Path(self.temp.name)/"pin.json"
        self.data=json.loads(pin.DEFAULT.read_text())
    def tearDown(self):self.temp.cleanup()
    def write(self):
        self.path.write_text(json.dumps(self.data),encoding="utf8")
        return self.path
    def test_default(self):
        _,package,data=pin.load(pin.DEFAULT)
        self.assertEqual("0d3a1354742b7b78e16f99428c3e3cf850c00f51",data["head"])
        self.assertTrue(package.is_dir())
    def test_wrong_head(self):
        self.data["head"]="0"*40
        with self.assertRaises(ValueError):pin.load(self.write())
    def test_wrong_hash(self):
        self.data["manifestSha256"]="0"*64
        with self.assertRaises(ValueError):pin.load(self.write())
    def test_wrong_launcher(self):
        self.data["launcherSha256"]="0"*64
        with self.assertRaises(ValueError):pin.load(self.write())
    def test_absolute_package(self):
        self.data["package"]=str(pin.ROOT)
        with self.assertRaises(ValueError):pin.load(self.write())
    def test_escape(self):
        self.data["package"]="7. Evidence/../5. Data"
        with self.assertRaises(ValueError):pin.load(self.write())
    def test_output_outside_evidence(self):
        with self.assertRaises(ValueError):pin.contained(pin.ROOT/"5. Data"/"probe",pin.EVIDENCE,False)
    def test_old_core(self):
        with self.assertRaises(ValueError):backend.select_core(37)
    def test_bad_profile(self):
        with self.assertRaises(RuntimeError):backend.profile_paths(pin.ROOT/"5. Data"/"Development")
if __name__=="__main__":unittest.main()
