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
            if name == "obs":
                license = audit.OBS_LICENSE
            if license is None:
                license = "licenses/" + name + "-LICENSE.txt"
                self.owners[license] = name
            notice = next((p for p, owner in self.owners.items()
                           if owner == name and ("NOTICES" in p or "Notices" in p)), None)
            if name == "obs":
                notice = audit.OBS_NOTICE
            if notice is None:
                notice = "licenses/" + name + "-NOTICES.txt"
                self.owners[notice] = name
            self.components.append(dict(id=name, version=audit.PINNED_VERSIONS.get(name, "synthetic-v1"),
                                        licenses=[license], notices=[notice], provenance=None,
                                        correspondingSource=None, buildRecipe=None))
        for path in self.owners:
            put(self.payload, path, "SYNTHETIC ONLY - no redistribution evidence: " + path)
        self.obs_files = ("bin/64bit/obs.dll", "core/win-capture/win-capture.dll")
        for rel in self.obs_files:
            path = audit.OBS_RUNTIME + rel
            self.owners[path] = "obs"
            put(self.payload, path, b"SYNTHETIC OBS runtime fixture")
        put(self.payload, "quickclip-install-files.txt", "\n".join(sorted(self.owners)))
        self.owners["quickclip-install-files.txt"] = "muninn"
        self.recipe = self.ev("get-deps.ps1", "synthetic recipe, not the production pin")
        self.archives = {name: self.ev(name + ".archive", "synthetic archive " + name)
                         for name in audit.POLICY["archives"]}
        # Only the in-process test policy permits synthetic archive and pin bytes.
        with zipfile.ZipFile(self.evidence / self.archives["obs"]["path"], "w") as z:
            for rel in self.obs_files:
                z.write(self.payload / (audit.OBS_RUNTIME + rel), rel)
        self.archives["obs"] = ref(self.evidence, self.archives["obs"]["path"])
        self.obs_source = self.ev("obs-upstream-source.fixture", "SYNTHETIC SOURCE ARCHIVE")
        obs_manifest = dict(version="33.0.3", platform="win-x64",
                            archive="OBS-Studio-33.0.3-Windows-x64.zip",
                            archiveSha256=self.archives["obs"]["sha256"],
                            files=[dict(path=p, bytes=(self.payload / (audit.OBS_RUNTIME + p)).stat().st_size,
                                        sha256=audit.digest(self.payload / (audit.OBS_RUNTIME + p)).upper())
                                   for p in self.obs_files])
        obs_ref = json_put(self.payload, audit.OBS_MANIFEST, obs_manifest)
        self.policy = dict(recipe=self.recipe["sha256"],
                           archives={k: v["sha256"] for k, v in self.archives.items()},
                           obs=dict(manifestSha256=obs_ref["sha256"], sourceSha256=self.obs_source["sha256"],
                                    licenseSha256=audit.digest(self.payload / audit.OBS_LICENSE),
                                    runtimeCount=len(self.obs_files)))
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
            if name == "obs":
                c["correspondingSource"] = self.obs_source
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

    def refresh_inventory(self):
        put(self.payload, "quickclip-install-files.txt",
            "\n".join(sorted(set(self.owners) - {"quickclip-install-files.txt"})))
        self.rebuild()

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
        self.assertEqual(audit.POLICY["obs"]["runtimeCount"], len(actual))
        self.assertEqual(audit.POLICY["obs"]["manifestSha256"],
                         audit.digest(checkout / "scripts/obs-runtime-33.0.3.json"))
        self.assertEqual(audit.POLICY["archives"]["obs"], manifest["archiveSha256"])
        self.assertEqual(audit.POLICY["obs"]["licenseSha256"],
                         audit.digest(checkout / "licenses/OBS-33.0.3-COPYING.txt"))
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

    def test_obs_component_missing_even_with_consistent_payload(self):
        self.b.components.remove(self.b.component("obs"))
        self.b.rebuild()
        self.rejects("required_component_missing")

    def test_obs_entire_delivery_omitted_and_receipts_regenerated(self):
        for p in list(self.b.owners):
            if p.startswith(audit.OBS_PREFIX):
                (self.b.payload / p).unlink()
                del self.b.owners[p]
        self.b.components.remove(self.b.component("obs"))
        self.b.refresh_inventory()
        self.rejects("required_payload_file_missing_or_wrong_owner")

    def test_obs_runtime_wrong_owner_even_with_regenerated_provenance(self):
        self.b.owners[audit.OBS_RUNTIME + self.b.obs_files[0]] = "muninn"
        self.b.rebuild()
        self.rejects("obs_owner_mismatch")

    def test_obs_host_application_and_dotnet_ownership_separate(self):
        p = audit.OBS_HOST + "Muninn.ObsHost.exe"
        self.b.owners[p] = "obs"
        self.b.rebuild()
        self.rejects("required_payload_file_missing_or_wrong_owner")

    def test_obs_host_nonanchor_runtime_cannot_be_assigned_to_obs(self):
        p = audit.OBS_HOST + "System.Extra.dll"
        self.b.owners[p] = "obs"
        put(self.b.payload, p, "SYNTHETIC")
        self.b.refresh_inventory()
        self.rejects("obs_host_owner_mismatch")

    def test_obs_component_cannot_claim_unrelated_payload(self):
        p = "unrelated-obs.dll"
        self.b.owners[p] = "obs"
        put(self.b.payload, p, "SYNTHETIC")
        self.b.refresh_inventory()
        self.rejects("unexpected_obs_component_file")

    def test_obs_runtime_missing_even_with_regenerated_receipts(self):
        p = audit.OBS_RUNTIME + self.b.obs_files[0]
        (self.b.payload / p).unlink()
        del self.b.owners[p]
        self.b.refresh_inventory()
        self.rejects("obs_runtime_inventory_mismatch")

    def test_obs_extra_runtime_even_with_regenerated_receipts(self):
        p = audit.OBS_RUNTIME + "extra.dll"
        self.b.owners[p] = "obs"
        put(self.b.payload, p, "SYNTHETIC")
        self.b.refresh_inventory()
        self.rejects("obs_runtime_inventory_mismatch")

    def test_obs_substituted_same_size_runtime_even_with_regenerated_receipts(self):
        p = audit.OBS_RUNTIME + self.b.obs_files[0]
        put(self.b.payload, p, b"x" * (self.b.payload / p).stat().st_size)
        self.b.rebuild()
        self.rejects("obs_runtime_file_pin_mismatch")

    def test_obs_substituted_runtime_and_self_manifest_rejected(self):
        p = audit.OBS_RUNTIME + self.b.obs_files[0]
        put(self.b.payload, p, b"x" * (self.b.payload / p).stat().st_size)
        m = json.loads((self.b.payload / audit.OBS_MANIFEST).read_text())
        m["files"][0]["sha256"] = audit.digest(self.b.payload / p).upper()
        json_put(self.b.payload, audit.OBS_MANIFEST, m)
        self.b.rebuild()
        self.rejects("obs_runtime_manifest_pin_mismatch")

    def test_obs_version_mismatch(self):
        self.b.component("obs")["version"] = "32.2.2"
        self.b.rebuild()
        self.rejects("component_version_pin_mismatch")

    def test_obs_license_substitution_even_with_regenerated_receipts(self):
        put(self.b.payload, audit.OBS_LICENSE, "Different nonblank license")
        self.b.rebuild()
        self.rejects("obs_license_pin_mismatch")

    def test_obs_notice_and_license_specific_roles_required(self):
        p = "licenses/obs-alternative.txt"
        self.b.owners[p] = "obs"
        put(self.b.payload, p, "SYNTHETIC")
        # This extra path must not be accepted as an arbitrary OBS-owned file.
        self.b.component("obs")["licenses"] = [p]
        self.b.refresh_inventory()
        self.rejects("unexpected_obs_component_file")

    def test_obs_license_and_notice_cannot_swap_roles(self):
        c = self.b.component("obs")
        c["licenses"], c["notices"] = c["notices"], c["licenses"]
        self.rejects("obs_license_or_notice_missing")

    def test_obs_host_required_binary_missing_even_with_regenerated_receipts(self):
        p = audit.OBS_HOST + "Muninn.ObsHost.exe"
        (self.b.payload / p).unlink()
        del self.b.owners[p]
        self.b.refresh_inventory()
        self.rejects("required_payload_file_missing_or_wrong_owner")

    def test_obs_provenance_cannot_claim_null_archive(self):
        c = self.b.component("obs")
        p = c["provenance"]["path"]
        j = json.loads((self.b.evidence / p).read_text())
        j["inputArchiveSha256"] = None
        c["provenance"] = json_put(self.b.evidence, p, j)
        self.rejects("component_provenance_binding_mismatch")

    def test_obs_source_reference_missing(self):
        self.b.component("obs")["correspondingSource"] = None
        self.rejects("missing_corresponding_source_or_recipe")

    def test_obs_build_recipe_missing(self):
        self.b.component("obs")["buildRecipe"] = None
        self.rejects("missing_corresponding_source_or_recipe")

    def test_obs_source_archive_repinned_to_unapproved_bytes(self):
        self.b.component("obs")["correspondingSource"] = self.b.ev("fake-obs-source.tar.gz", "fake")
        self.rejects("obs_source_archive_pin_mismatch")

    def test_obs_binary_archive_missing(self):
        del self.b.manifest["archives"]["obs"]
        self.rejects("missing_or_unknown_dependency_archive")

    def test_obs_binary_archive_repinned_to_unapproved_bytes(self):
        self.b.manifest["archives"]["obs"] = self.b.ev("fake-obs.zip", "fake")
        self.rejects("dependency_archive_pin_mismatch")

    def test_obs_archive_member_substitution_rejected(self):
        p = self.b.obs_files[0]
        n = (self.b.payload / (audit.OBS_RUNTIME + p)).stat().st_size
        h = audit.digest(self.b.payload / (audit.OBS_RUNTIME + p))
        archive = self.b.root / "bad-upstream.zip"
        with zipfile.ZipFile(archive, "w") as z:
            z.writestr(p, b"x" * n)
        with self.assertRaisesRegex(audit.AuditError, "^obs_archive_member_pin_mismatch$"):
            audit.verify_obs_archive(archive, {p: (n, h)})

    def test_obs_archive_member_absent_or_duplicate(self):
        p = self.b.obs_files[0]
        content = (self.b.payload / (audit.OBS_RUNTIME + p)).read_bytes()
        pins = {p: (len(content), audit.digest(self.b.payload / (audit.OBS_RUNTIME + p)))}
        archive = self.b.root / "bad-upstream.zip"
        with zipfile.ZipFile(archive, "w") as z:
            z.writestr("wrong.dll", content)
        with self.assertRaisesRegex(audit.AuditError, "^obs_archive_member_missing$"):
            audit.verify_obs_archive(archive, pins)
        with zipfile.ZipFile(archive, "w") as z:
            z.writestr(p, content)
            z.writestr(p.upper(), content)
        with self.assertRaisesRegex(audit.AuditError, "^obs_archive_duplicate_member$"):
            audit.verify_obs_archive(archive, pins)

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
