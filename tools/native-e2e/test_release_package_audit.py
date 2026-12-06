"""Synthetic contract tests only; all disposable inputs remain under Muninn Fixtures."""
import json
import os
from pathlib import Path
import shutil
import stat
import subprocess
import sys
import tempfile
import unittest
import warnings
import zipfile
import release_package_audit as audit

def put(root, path, content):
    p = root / path
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_bytes(content if isinstance(content, bytes) else content.encode("utf-8"))
    return p

def ref(root, path):
    p = root / path
    return dict(path=path, bytes=p.stat().st_size, sha256=audit.digest(p))

def json_put(root, path, data):
    put(root, path, json.dumps(data, sort_keys=True))
    return ref(root, path)

class Bundle:
    def __init__(self, root):
        self.root = root
        self.payload = root / "payload"
        self.installed = root / "installer-payload"
        self.evidence = root / "evidence"
        self.owners = dict(audit.REQUIRED_FILES)
        self.owners.pop("quickclip-install-files.txt")
        self.owners.update({"ffmpeg/LICENSE.txt": "ffmpeg",
                            "licenses/libmpv-LICENSE.txt": "libmpv",
                            "asset-rights.txt": "assets"})
        self.components = []
        for name in sorted(audit.REQUIRED_COMPONENTS):
            license = next((p for p, owner in self.owners.items()
                            if owner == name and ("LICENSE" in p or p == "asset-rights.txt")), None)
            if license is None:
                license = "licenses/" + name + "-LICENSE.txt"
                self.owners[license] = name
            notice = next((p for p, owner in self.owners.items()
                           if owner == name and ("NOTICES" in p or "Notices" in p)), None)
            if notice is None:
                notice = "licenses/" + name + "-NOTICES.txt"
                self.owners[notice] = name
            self.components.append(dict(id=name, version=audit.PINNED_VERSIONS.get(name, "synthetic-v1"),
                                        licenses=[license], notices=[notice], provenance=None,
                                        correspondingSource=None, buildRecipe=None))
        for path in self.owners:
            put(self.payload, path, "SYNTHETIC ONLY - no redistribution evidence: " + path)
        put(self.payload, "quickclip-install-files.txt", "\n".join(sorted(self.owners)))
        self.owners["quickclip-install-files.txt"] = "muninn"
        self.recipe = self.ev("get-deps.ps1", "synthetic recipe, not the production pin")
        self.archives = {name: self.ev(name + ".archive", "synthetic archive " + name)
                         for name in audit.POLICY["archives"]}
        self.policy = dict(recipe=self.recipe["sha256"],
                           archives={k: v["sha256"] for k, v in self.archives.items()})
        self.manifest = dict(schema=1, profile="Personal", head="1"*40, version="0.0.1-test",
                             recipe=self.recipe, archives=self.archives, files=[], components=self.components,
                             packagingRecipe=self.ev("package.ps1", "synthetic packaging recipe"),
                             installerRecipe=self.ev("installer.iss", "synthetic installer recipe"),
                             buildLog=self.ev("build.log", "synthetic build log"),
                             extractionLog=self.ev("extract.log", "synthetic extraction log"),
                             buildReceipt=None, installerReceipt=None, portable=None, installer=None)
        put(self.root, "installer.exe", "SYNTHETIC NOT AN INSTALLER")
        self.rebuild()

    def ev(self, name, value):
        put(self.evidence, name, value)
        return ref(self.evidence, name)

    def rebuild(self):
        m = self.manifest
        m["files"] = [dict(ref(self.payload, p), component=owner) for p, owner in sorted(self.owners.items())]
        files = {r["path"]: (r["bytes"], r["sha256"]) for r in m["files"]}
        for c in self.components:
            name = c["id"]
            subset = {p:v for p,v in files.items() if self.owners[p] == name}
            c["provenance"] = json_put(self.evidence, name + "-provenance.json",
                dict(component=name, version=c["version"], payloadDigest=audit.payload_digest(subset),
                     inputArchiveSha256=self.policy["archives"].get(name)))
            if name in audit.NATIVE_SOURCE:
                c["correspondingSource"] = self.ev(name + "-source.fixture", "SYNTHETIC SOURCE PLACEHOLDER")
                c["buildRecipe"] = self.ev(name + "-build.fixture", "SYNTHETIC BUILD PLACEHOLDER")
        if self.installed.exists():
            shutil.rmtree(self.installed)
        shutil.copytree(self.payload, self.installed)
        self.zip()
        m["installer"] = ref(self.root, "installer.exe")
        digest = audit.payload_digest(files)
        m["buildReceipt"] = json_put(self.evidence, "build.json", dict(
            head=m["head"], profile=m["profile"], version=m["version"],
            recipeSha256=self.policy["recipe"], packagingRecipeSha256=m["packagingRecipe"]["sha256"],
            installerRecipeSha256=m["installerRecipe"]["sha256"], buildLogSha256=m["buildLog"]["sha256"],
            archiveSha256=self.policy["archives"], payloadDigest=digest))
        m["installerReceipt"] = json_put(self.evidence, "installer.json", dict(
            installerSha256=m["installer"]["sha256"], payloadDigest=digest,
            method="SYNTHETIC directory copy, never installer execution",
            extractionLogSha256=m["extractionLog"]["sha256"]))
        self.pin()

    def zip(self, omit=None, extras=(), replacement=None):
        with zipfile.ZipFile(self.root / "portable.zip", "w", zipfile.ZIP_DEFLATED) as z:
            for path in sorted(self.owners):
                if path == omit:
                    continue
                name = "Muninn/" + path
                if replacement and path == replacement[0]:
                    z.writestr(name, replacement[1])
                else:
                    z.write(self.payload / path, name)
            for name, data in extras:
                z.writestr(name, data)
        self.manifest["portable"] = ref(self.root, "portable.zip")

    def pin(self):
        return json_put(self.root, "manifest.json", self.manifest)["sha256"]

    def component(self, name):
        return next(c for c in self.components if c["id"] == name)


class ObsDeliveryInventoryTests(unittest.TestCase):
    def test_current_runtime_manifest_matches_host_and_release_policy(self):
        checkout = Path(__file__).resolve().parents[2]
        manifest = json.loads((checkout / "scripts/obs-runtime-33.0.3.json").read_text(encoding="utf-8-sig"))
        import re
        source = (checkout / "src/QuickClip.ObsHost/ObsTrialPins.cs").read_text(encoding="utf-8-sig")
        compiled = re.findall(r'\("([^"]+)", "([A-F0-9]{64})"\)', source)
        actual = [(entry["path"], entry["sha256"]) for entry in manifest["files"]]
        self.assertEqual(manifest["version"], "33.0.3")
        self.assertEqual(len(actual), 114)
        self.assertEqual(len(dict(actual)), len(actual))
        self.assertEqual(len(compiled), len(dict(compiled)))
        self.assertEqual(dict(actual), dict(compiled))
        for path, _ in actual:
            self.assertEqual(audit.payload_path("obs-trial/runtime/" + path), "obs-trial/runtime/" + path)

class ReleaseAuditTests(unittest.TestCase):
    def setUp(self):
        base = audit.ROOT / "5. Data" / "Fixtures"
        for p in reversed((base, *base.parents)):
            audit.ordinary(p, directory=True)
        self.temp = tempfile.TemporaryDirectory(prefix="qa04-validator-", dir=base)
        self.addCleanup(self.temp.cleanup)
        self.b = Bundle(Path(self.temp.name))

    def validate(self):
        return audit.validate(self.b.root, self.b.pin(), self.b.policy)

    def rejects(self, code):
        with self.assertRaisesRegex(audit.AuditError, "^" + code + "$"):
            self.validate()

    def test_positive_synthetic_only_never_clears_publication(self):
        v = self.validate()
        self.assertEqual(v["status"], "evidence_consistent")
        self.assertEqual(v["openPublicationBlockers"], list(audit.BLOCKERS))
        self.assertFalse(v["publicationAuthorized"])
        self.assertFalse(v["legalClearance"])

    def test_production_policy_rejects_synthetic_archives(self):
        with self.assertRaisesRegex(audit.AuditError, "dependency_recipe_pin_mismatch"):
            audit.validate(self.b.root, self.b.pin())

    def test_manifest_requires_separate_pin(self):
        with self.assertRaisesRegex(audit.AuditError, "manifest_pin_mismatch"):
            audit.validate(self.b.root, "0"*64, self.b.policy)

    def test_duplicate_json_key_rejected(self):
        p = self.b.root / "manifest.json"
        p.write_text('{"schema": 1, "schema": 1}', encoding="utf-8")
        with self.assertRaisesRegex(audit.AuditError, "duplicate_json_key"):
            audit.validate(self.b.root, audit.digest(p), self.b.policy)

    def test_unknown_manifest_field(self):
        self.b.manifest["publicationAuthorized"] = True
        self.rejects("invalid_manifest_fields")

    def test_archive_changed(self):
        put(self.b.evidence, self.b.archives["ffmpeg"]["path"], "different bytes")
        self.rejects("evidence_bytes_mismatch")

    def test_archive_repinned_to_unapproved_bytes(self):
        self.b.manifest["archives"]["ffmpeg"] = self.b.ev("other.zip", "unapproved bytes")
        self.rejects("dependency_archive_pin_mismatch")

    def test_missing_native_component_license(self):
        self.b.component("ffmpeg")["licenses"] = []
        self.rejects("missing_component_notice_or_license")

    def test_wrong_component_license(self):
        self.b.component("ffmpeg")["licenses"] = ["LICENSE"]
        self.rejects("component_notice_missing_or_wrong_owner")

    def test_missing_corresponding_source(self):
        self.b.component("libmpv")["correspondingSource"] = None
        self.rejects("missing_corresponding_source_or_recipe")

    def test_wrong_version(self):
        self.b.component("libmpv")["version"] = "other"
        self.rejects("component_version_pin_mismatch")

    def test_provenance_wrong_archive(self):
        c = self.b.component("ffmpeg")
        p = c["provenance"]["path"]
        j = json.loads((self.b.evidence / p).read_text())
        j["inputArchiveSha256"] = "0"*64
        c["provenance"] = json_put(self.b.evidence, p, j)
        self.rejects("component_provenance_binding_mismatch")

    def test_provenance_wrong_payload(self):
        c = self.b.component("libmpv")
        p = c["provenance"]["path"]
        j = json.loads((self.b.evidence / p).read_text())
        j["payloadDigest"] = "0"*64
        c["provenance"] = json_put(self.b.evidence, p, j)
        self.rejects("component_provenance_binding_mismatch")

    def test_missing_required_binary(self):
        self.b.manifest["files"] = [v for v in self.b.manifest["files"] if v["path"] != "libmpv-2.dll"]
        self.rejects("required_payload_file_missing_or_wrong_owner")

    def test_unlisted_payload(self):
        put(self.b.payload, "surprise.dll", b"unexpected")
        self.rejects("staged_payload_mismatch")

    def test_stale_model_even_if_manifested(self):
        self.b.manifest["files"].append(dict(path="models/voice/model.onnx",
            bytes=1, sha256="0"*64, component="muninn"))
        self.rejects("forbidden_payload_path")

    def test_changed_staged_binary(self):
        put(self.b.payload, "Muninn.exe", b"changed")
        self.rejects("staged_payload_mismatch")

    def test_installer_payload_mismatch(self):
        put(self.b.installed, "Muninn.dll", b"changed")
        self.rejects("installer_payload_mismatch")

    def test_portable_missing_install_inventory(self):
        self.b.zip(omit="quickclip-install-files.txt")
        self.rejects("zip_inventory_mismatch")

    def test_zip_unexpected_entry(self):
        self.b.zip(extras=[("Muninn/unlisted.dll", b"x")])
        self.rejects("unexpected_zip_payload")

    def test_zip_slip(self):
        self.b.zip(extras=[("Muninn/../escape.dll", b"x")])
        self.rejects("unsafe_path_component")

    def test_zip_case_collision(self):
        self.b.zip(extras=[("Muninn/MUNINN.EXE", b"x")])
        self.rejects("duplicate_or_case_colliding_path")

    def test_zip_duplicate(self):
        with warnings.catch_warnings():
            warnings.simplefilter("ignore", UserWarning)
            self.b.zip(extras=[("Muninn/Muninn.exe", b"x")])
        self.rejects("duplicate_or_case_colliding_path")

    def test_zip_symlink(self):
        z = zipfile.ZipInfo("Muninn/link.dll")
        z.create_system = 3
        z.external_attr = (stat.S_IFLNK | 0o777) << 16
        self.b.zip(extras=[(z, b"target")])
        self.rejects("zip_special_entry")

    def test_zip_wrong_equal_size_bytes(self):
        n = (self.b.payload / "Muninn.exe").stat().st_size
        self.b.zip(replacement=("Muninn.exe", b"x"*n))
        self.rejects("zip_payload_hash_mismatch")

    def test_blank_license_rejected_even_with_consistent_hashes(self):
        put(self.b.payload, "ffmpeg/LICENSE.txt", "   ")
        self.b.rebuild()
        self.rejects("invalid_notice_text")

    def test_binary_notice_rejected_even_with_consistent_hashes(self):
        put(self.b.payload, "licenses/libmpv-LICENSE.txt", bytes((0, 1, 2)))
        self.b.rebuild()
        self.rejects("invalid_notice_text")

    def test_missing_archive_rejected(self):
        (self.b.evidence / self.b.archives["libmpv"]["path"]).unlink()
        with self.assertRaises(FileNotFoundError):
            self.validate()

    def test_outside_owned_bundle_rejected_before_reads(self):
        with self.assertRaisesRegex(audit.AuditError, "bundle_outside_owned_scope"):
            audit.validate(audit.ROOT / "2. Development", self.b.pin(), self.b.policy)

    def test_evidence_path_traversal(self):
        self.b.manifest["recipe"]["path"] = "../installer.exe"
        self.rejects("unsafe_path_component")

    def test_install_inventory_bad_even_when_other_hashes_consistent(self):
        put(self.b.payload, "quickclip-install-files.txt", "Muninn.exe")
        self.b.rebuild()
        self.rejects("install_inventory_mismatch")

    def test_build_receipt_binding(self):
        p = self.b.manifest["buildReceipt"]["path"]
        j = json.loads((self.b.evidence / p).read_text())
        j["head"] = "2"*40
        self.b.manifest["buildReceipt"] = json_put(self.b.evidence, p, j)
        self.rejects("build_receipt_binding_mismatch")

    def test_installer_receipt_binding(self):
        p = self.b.manifest["installerReceipt"]["path"]
        j = json.loads((self.b.evidence / p).read_text())
        j["installerSha256"] = "0"*64
        self.b.manifest["installerReceipt"] = json_put(self.b.evidence, p, j)
        self.rejects("installer_receipt_binding_mismatch")

    def test_path_safety(self):
        for value in ("../x", "C:/x", "/x", "a//b", "a:stream", "a\\b", "CON.txt", "a/..", "a."):
            with self.subTest(value=value), self.assertRaises(audit.AuditError):
                audit.safe_relative(value)

    def test_hardlink_rejected(self):
        p = self.b.payload / "Muninn.exe"
        os.link(p, self.b.root / "alias")
        self.rejects("hardlinked_file")

    def test_cli_fails_closed_without_emitting_path_or_value(self):
        v = subprocess.run([sys.executable, "-B", str(Path(audit.__file__)),
                            "--bundle", str(self.b.root), "--manifest-sha256", self.b.pin()],
                           capture_output=True, text=True)
        self.assertEqual(v.returncode, 1)
        self.assertEqual(v.stderr, "")
        result = json.loads(v.stdout)
        self.assertEqual(result["reason"], "dependency_recipe_pin_mismatch")
        self.assertEqual(result["openPublicationBlockers"], list(audit.BLOCKERS))
        self.assertNotIn(str(self.b.root), v.stdout)

if __name__ == "__main__":
    unittest.main(verbosity=2)
