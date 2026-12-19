"""Offline contracts for explicit overlay-qualification packages. No package is built here."""
import re, sys, tempfile, unittest
from pathlib import Path
from unittest import mock
import candidate_pin as pin
import package_overlay as overlay
import reviewed_candidate

class OverlayPackage(unittest.TestCase):
    def test_reviewed_application_gate_rejects_overlay_pins(self):
        for info in ({"sourceKind":overlay.KIND,"sourcePinSha256":"A"*64,"head":"0"*40},
                     {"sourcePinSha256":"A"*64,"head":"0"*40}):
            with self.assertRaisesRegex(ValueError,"overlay application pin cannot qualify"):
                reviewed_candidate.verify_review("0"*40,info,pin.EVIDENCE/"never",None)

    def test_launcher_template_is_hash_bound_and_disposable_only(self):
        text=overlay.LAUNCHER
        self.assertEqual(1,text.count("__MANIFEST_SHA256__"))
        code="\n".join(l for l in text.splitlines() if not l.lstrip().startswith("#"))
        self.assertNotIn("Get-FileHash",code)   # PS 5.1 child may inherit a PS 7 PSModulePath
        self.assertIn("(Get-Sha256 $manifestPath) -cne '__MANIFEST_SHA256__'",code)
        self.assertIn("if(!$VerifyOnly -and !$PrepareOnly){throw",text)
        self.assertIn("$manifest.sourceKind -cne 'overlay-qualification'",text)
        self.assertIn('"RecordingEnabled":false',text)
        self.assertIn("Disposable profile collision",text)
        self.assertNotRegex(text,r"(?i)remove-item|appdata|muninn_data_dir|quickclip_personal_data_dir")

    def test_archived_seed_sets_agree_and_cover_every_seed(self):
        signature,count,snapshot=overlay.seed_rows()
        self.assertGreaterEqual(count,1)
        self.assertEqual(sorted(overlay.SEEDS),sorted(r[0] for r in signature))
        self.assertRegex(snapshot,"^[A-F0-9]{64}$")
        for _,digest,size,_ in signature:
            blob=overlay.SNAPSHOT/"blobs"/digest
            self.assertTrue(blob.is_file())
            self.assertEqual(size,blob.stat().st_size)

    def _main(self,output):
        argv=["package_overlay.py","--checkout",str(pin.ROOT/"3. Branches/integration-unqualified"),
              "--head","0"*40,"--build-log",str(pin.EVIDENCE/"missing.log"),"--output",str(output)]
        with mock.patch.object(sys,"argv",argv),mock.patch.object(overlay,"active_checkout",lambda p:Path(p)):
            overlay.main()

    def test_output_must_stay_inside_evidence(self):
        with self.assertRaisesRegex(ValueError,"outside owned scope"):
            self._main(pin.ROOT/"5. Data/overlay-package-test")

    def test_existing_output_or_pin_is_never_overwritten(self):
        with tempfile.TemporaryDirectory(dir=pin.EVIDENCE) as scratch:
            existing=Path(scratch)/"package"
            existing.mkdir()
            with self.assertRaisesRegex(RuntimeError,"New package directory required"):
                self._main(existing)
            existing.rmdir()
            existing.with_name("package.pin.json").write_text("{}",encoding="utf-8")
            with self.assertRaisesRegex(RuntimeError,"New package directory required"):
                self._main(existing)
            self.assertFalse(existing.exists())
        with self.assertRaises(ValueError):
            self._main(pin.EVIDENCE)                     # the evidence root itself is never a package

    def test_stale_source_after_build_is_rejected(self):
        source=Path(overlay.__file__).read_text(encoding="utf-8")
        self.assertIn('"Source changed after the strict build: "',source)
        self.assertIn('"Source overlay drifted during packaging"',source)
        self.assertTrue(re.search(r'require\(git\(work,"rev-parse","HEAD"\)==head',source))

if __name__=="__main__":unittest.main()
