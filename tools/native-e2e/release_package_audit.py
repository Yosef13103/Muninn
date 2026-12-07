"""Offline Personal release evidence validator. No build, extraction, launch or publication.
A separately reviewed manifest SHA-256 is mandatory; passing means byte/contract consistency,
not legal clearance, authenticity, installer behavior or authorization to publish.
"""
import argparse
import hashlib
import json
import os
import re
import stat
import sys
import zipfile
from pathlib import Path

ROOT = next(p for p in Path(__file__).absolute().parents if (p / "WORKSPACE.md").is_file())
BLOCKERS = tuple(f"PUB-{i:02d}" for i in range(1, 10))
POLICY = {
    "recipe": "8e1c712c79f75ee6bfb4f1303ce6bc5e21e667ed7d8b4ecb30bcf26789e255f6",
    "archives": {
        "ffmpeg": "33e50d43c978337588f143f1b8e88d332173827934d664eb960db30a7de8037c",
        "libmpv": "f07b97a72f2394a7798d6e1d36d952bbfd63577e25cef051f716751ea5dc9688",
        "innosetup": "f780898e402ff80612cc8d9fcb8c6e02932bd1cb4c900ffdaa31f9341cfb49f4",
        "obs": "18a68c325adbda6f6082d5281021a8d1e35a6432842800618e8690b71925c107",
    },
    "obs": {
        "manifestSha256": "83e7555bf4a9852cf65fca832b8a5aa4f8d5b084358ff90a7cf6202e0cc01117",
        "sourceSha256": "784879e4ce0c5cc69a34bb6ae0ed7f0a7c5fad59950ba04c3b43614f1df41a0c",
        "licenseSha256": "8177f97513213526df2cf6184d8ff986c675afb514d4e68a404010521b880643",
        "runtimeCount": 114,
    },
}
OBS_PREFIX = "obs-trial/"
OBS_RUNTIME = OBS_PREFIX + "runtime/"
OBS_HOST = OBS_PREFIX + "host/"
OBS_MANIFEST = OBS_PREFIX + "obs-runtime-33.0.3.json"
OBS_LICENSE = OBS_PREFIX + "OBS-33.0.3-COPYING.txt"
OBS_NOTICE = OBS_PREFIX + "obs-bundled-runtime.md"
OBS_HOST_APP = {OBS_HOST + "Muninn.ObsHost." + ext for ext in ("exe", "dll", "deps.json", "runtimeconfig.json")}
OBS_HOST_RUNTIME = {OBS_HOST + name for name in ("coreclr.dll", "hostfxr.dll", "hostpolicy.dll",
                                                  "System.Private.CoreLib.dll")}
# Mandatory current runtime component identities; additional components allowed,
# but every actual payload file must be owned by one explicitly reviewed component.
REQUIRED_COMPONENTS = {
    "muninn", "ffmpeg", "libmpv", "dotnet-runtime", "onnx-runtime",
    "webview2", "sqlite", "assets", "obs",
}
REQUIRED_FILES = {
    "Muninn.exe": "muninn", "Muninn.dll": "muninn",
    "QuickClipCapture.dll": "muninn", "libmpv-2.dll": "libmpv",
    "ffmpeg/ffmpeg.exe": "ffmpeg", "ffmpeg/ffprobe.exe": "ffmpeg",
    "LICENSE": "muninn", "THIRD-PARTY-NOTICES.md": "muninn",
    "quickclip-install-files.txt": "muninn",
    "coreclr.dll": "dotnet-runtime", "hostfxr.dll": "dotnet-runtime",
    "hostpolicy.dll": "dotnet-runtime", "Microsoft.Data.Sqlite.dll": "sqlite",
    "onnxruntime.dll": "onnx-runtime", "Microsoft.ML.OnnxRuntime.dll": "onnx-runtime",
    "onnxruntime_providers_shared.dll": "onnx-runtime",
    "Microsoft.Web.WebView2.Core.dll": "webview2",
    "Microsoft.Web.WebView2.Wpf.dll": "webview2",
    "SQLitePCLRaw.core.dll": "sqlite", "SQLitePCLRaw.provider.e_sqlite3.dll": "sqlite",
    "SQLitePCLRaw.batteries_v2.dll": "sqlite",
    "ffmpeg/avcodec-63.dll": "ffmpeg", "ffmpeg/avdevice-63.dll": "ffmpeg",
    "ffmpeg/avfilter-12.dll": "ffmpeg", "ffmpeg/avformat-63.dll": "ffmpeg",
    "ffmpeg/avutil-61.dll": "ffmpeg", "ffmpeg/swresample-7.dll": "ffmpeg",
    "ffmpeg/swscale-10.dll": "ffmpeg",
    "licenses/ONNX-Runtime-LICENSE.txt": "onnx-runtime",
    "licenses/ONNX-Runtime-ThirdPartyNotices.txt": "onnx-runtime",
}
REQUIRED_FILES.update({p: "muninn" for p in OBS_HOST_APP})
REQUIRED_FILES.update({p: "dotnet-runtime" for p in OBS_HOST_RUNTIME})
REQUIRED_FILES.update({p: "obs" for p in (OBS_MANIFEST, OBS_LICENSE, OBS_NOTICE)})
NATIVE_SOURCE = {"ffmpeg", "libmpv", "muninn", "obs"}
PINNED_VERSIONS = {
    "ffmpeg": "n9.0.2-48-gd4070a14ce",
    "libmpv": "a61f6c3abd",
    "onnx-runtime": "1.30.0",
    "webview2": "1.0.4314.35",
    "sqlite": "10.0.14",
    "obs": "33.0.3",
}
MAX_FILE = 4 * 1024**3
MAX_TOTAL = 8 * 1024**3
MAX_ENTRIES = 20000

class AuditError(ValueError):
    pass

def require(ok, code):
    if not ok:
        raise AuditError(code)

def digest(p):
    with p.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()

def fields(v, keys, code):
    require(type(v) is dict and set(v) == set(keys.split()), code)

def hash_value(v):
    require(type(v) is str and re.fullmatch(r"[a-f0-9]{64}", v), "invalid_sha256")
    return v

def safe_relative(v):
    require(type(v) is str and 0 < len(v) <= 240, "invalid_relative_path")
    for part in v.split("/"):
        require(bool(re.fullmatch(r"[A-Za-z0-9._ -]+", part))
                and part not in (".", "..") and not part.endswith((".", " "))
                and not part.startswith(" "), "unsafe_path_component")
        require(not re.fullmatch(r"(?i)(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:[.].*)?", part),
                "reserved_windows_path")
    return v

def payload_path(v):
    v = safe_relative(v)
    parts = v.lower().split("/")
    deny = {".git", ".ai", ".env", "models", "fixtures", "test-media", "testresults",
            "profiles", "userdata", "logs", "node_modules", ".quickclip-local"}
    require(not any(p in deny or p.startswith((".env.", "credentials.", "secrets.")) for p in parts),
            "forbidden_payload_path")
    require(not re.search(r"(?i)[.](onnx|pdb|mp4|mkv|mov|avi|webm|db|sqlite3?|log|trx|dmp|pfx|p12|pem|key|har|zip|7z|nupkg)$", v),
            "forbidden_payload_extension")
    require(parts[-1] not in {"settings.json", "appsettings.json", "credentials", "secrets",
                             "id_rsa", "id_ed25519"}, "forbidden_payload_filename")
    return v

def ordinary(p, directory=False):
    info = p.lstat()
    require(not (stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & 0x400),
            "reparse_path")
    require(stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode),
            "not_ordinary_directory" if directory else "not_ordinary_file")
    if not directory:
        require(info.st_nlink == 1, "hardlinked_file")
    return info

def contained_bundle(path):
    # abspath does not follow symlinks. Check every existing ancestor explicitly.
    p = Path(os.path.abspath(path))
    allowed = (ROOT / "7. Evidence", ROOT / "5. Data" / "Fixtures")
    require(any(p != base and p.is_relative_to(base) for base in allowed), "bundle_outside_owned_scope")
    for q in reversed((p, *p.parents)):
        ordinary(q, directory=True)
    return p

def file_ref(root, ref):
    fields(ref, "path sha256 bytes", "invalid_file_reference")
    path = safe_relative(ref["path"])
    h = hash_value(ref["sha256"])
    n = ref["bytes"]
    require(type(n) is int and 0 < n <= MAX_FILE, "invalid_evidence_size")
    p = root
    ordinary(p, directory=True)
    for part in path.split("/")[:-1]:
        p = p / part
        ordinary(p, directory=True)
    p = p / path.split("/")[-1]
    before = ordinary(p)
    require(before.st_size == n and digest(p) == h, "evidence_bytes_mismatch")
    after = ordinary(p)
    require((before.st_size, before.st_mtime_ns, before.st_ino) ==
            (after.st_size, after.st_mtime_ns, after.st_ino), "evidence_changed")
    return p

def unique_json(p):
    def pairs(items):
        out = {}
        for k, v in items:
            require(k not in out, "duplicate_json_key")
            out[k] = v
        return out
    require(ordinary(p).st_size <= 16 * 1024**2, "manifest_too_large")
    return json.loads(p.read_text(encoding="utf-8-sig"), object_pairs_hook=pairs,
                      parse_constant=lambda _: (_ for _ in ()).throw(AuditError("invalid_json_constant")))

def register_path(seen, path):
    key = path.casefold()
    require(key not in seen, "duplicate_or_case_colliding_path")
    seen.add(key)

def inventory(root):
    ordinary(root, directory=True)
    seen, files = set(), {}
    total = 0
    def walk(folder, prefix=""):
        nonlocal total
        for p in folder.iterdir():
            rel = payload_path(prefix + p.name)
            register_path(seen, rel)
            require(len(seen) <= MAX_ENTRIES, "too_many_payload_entries")
            i = p.lstat()
            if stat.S_ISDIR(i.st_mode):
                ordinary(p, directory=True)
                walk(p, rel + "/")
            else:
                i = ordinary(p)
                require(i.st_size <= MAX_FILE, "payload_file_too_large")
                total += i.st_size
                require(total <= MAX_TOTAL, "payload_too_large")
                h = digest(p)
                j = ordinary(p)
                require((i.st_size, i.st_mtime_ns, i.st_ino) ==
                        (j.st_size, j.st_mtime_ns, j.st_ino), "payload_changed")
                files[rel] = (i.st_size, h)
    walk(root)
    return files

def manifest_inventory(rows):
    require(type(rows) is list and 0 < len(rows) <= MAX_ENTRIES, "invalid_inventory")
    seen, files, owners = set(), {}, {}
    total = 0
    for row in rows:
        fields(row, "path sha256 bytes component", "invalid_inventory_entry")
        path = payload_path(row["path"])
        register_path(seen, path)
        n = row["bytes"]
        require(type(n) is int and 0 <= n <= MAX_FILE, "invalid_payload_size")
        total += n
        require(total <= MAX_TOTAL, "payload_too_large")
        require(type(row["component"]) is str, "invalid_component_id")
        files[path] = (n, hash_value(row["sha256"]))
        owners[path] = row["component"]
    for path, owner in REQUIRED_FILES.items():
        require(path in files and owners[path] == owner and files[path][0] > 0,
                "required_payload_file_missing_or_wrong_owner")
    for path, owner in owners.items():
        if path.startswith("ffmpeg/"):
            require(owner == "ffmpeg", "ffmpeg_owner_mismatch")
        if path.startswith("web/"):
            require(owner == "web", "web_owner_mismatch")
        if path.casefold().startswith(OBS_PREFIX):
            if path.startswith(OBS_RUNTIME) or path in (OBS_MANIFEST, OBS_LICENSE, OBS_NOTICE):
                require(owner == "obs", "obs_owner_mismatch")
            elif path.startswith(OBS_HOST):
                require(owner == ("muninn" if path in OBS_HOST_APP else "dotnet-runtime"),
                        "obs_host_owner_mismatch")
            else:
                raise AuditError("unexpected_obs_payload")
        if owner == "obs":
            require(path.startswith(OBS_RUNTIME) or path in (OBS_MANIFEST, OBS_LICENSE, OBS_NOTICE),
                    "unexpected_obs_component_file")
    return files, owners

def verify_obs_delivery(payload, files, policy=POLICY):
    """Check the exact independent runtime pin set, not a self-described manifest.
    Host application bytes are build-specific, not official OBS archive members.
    """
    for path in (OBS_MANIFEST, OBS_LICENSE, OBS_NOTICE, *OBS_HOST_APP, *OBS_HOST_RUNTIME):
        require(path in files and files[path][0] > 0, "missing_obs_delivery_file")
    n, h = files[OBS_MANIFEST]
    require(h == policy["obs"]["manifestSha256"], "obs_runtime_manifest_pin_mismatch")
    manifest_path = file_ref(payload, dict(path=OBS_MANIFEST, bytes=n, sha256=h))
    m = unique_json(manifest_path)
    fields(m, "version platform archive archiveSha256 files", "invalid_obs_runtime_manifest")
    require(m["version"] == PINNED_VERSIONS["obs"] and m["platform"] == "win-x64" and
            m["archive"] == "OBS-Studio-33.0.3-Windows-x64.zip" and
            m["archiveSha256"] == policy["archives"]["obs"], "obs_runtime_archive_binding_mismatch")
    require(type(m["files"]) is list and len(m["files"]) == policy["obs"]["runtimeCount"],
            "obs_runtime_pin_count_mismatch")
    pins, seen = {}, set()
    for row in m["files"]:
        fields(row, "path sha256 bytes", "invalid_obs_runtime_pin")
        path = payload_path(OBS_RUNTIME + safe_relative(row["path"]))
        register_path(seen, path)
        n = row["bytes"]
        require(type(n) is int and 0 < n <= MAX_FILE, "invalid_obs_runtime_size")
        require(type(row["sha256"]) is str and re.fullmatch(r"[A-F0-9]{64}", row["sha256"]),
                "invalid_obs_runtime_hash")
        pins[path] = (n, row["sha256"].lower())
    delivered = {p: v for p, v in files.items() if p.casefold().startswith(OBS_RUNTIME)}
    require(delivered.keys() == pins.keys(), "obs_runtime_inventory_mismatch")
    require(delivered == pins, "obs_runtime_file_pin_mismatch")
    require(files[OBS_LICENSE][1] == policy["obs"]["licenseSha256"], "obs_license_pin_mismatch")
    return {p[len(OBS_RUNTIME):]: v for p, v in pins.items()}

def verify_obs_archive(archive, pins):
    """Stream only the approved members from the pinned upstream ZIP."""
    with zipfile.ZipFile(archive) as z:
        entries = {}
        keys = {p.casefold() for p in pins}
        for info in z.infolist():
            key = info.filename.casefold()
            if key in keys:
                require(key not in entries, "obs_archive_duplicate_member")
                entries[key] = info
        for path, (n, h) in pins.items():
            info = entries.get(path.casefold())
            require(info is not None and info.filename == path and not info.is_dir(),
                    "obs_archive_member_missing")
            require(info.file_size == n and not info.flag_bits & 1 and
                    stat.S_IFMT(info.external_attr >> 16) in (0, stat.S_IFREG) and
                    not info.external_attr & 0x400, "obs_archive_member_invalid")
            with z.open(info) as stream:
                d = hashlib.sha256()
                remaining = n
                while remaining:
                    block = stream.read(min(remaining, 1024**2))
                    require(bool(block), "obs_archive_member_truncated")
                    remaining -= len(block)
                    d.update(block)
                require(not stream.read(1) and d.hexdigest() == h, "obs_archive_member_pin_mismatch")

def payload_digest(files):
    canonical = json.dumps(sorted((p, n, h) for p, (n, h) in files.items()),
                           ensure_ascii=True, separators=(",", ":")).encode("ascii")
    return hashlib.sha256(canonical).hexdigest()

def install_inventory(root, files):
    p = root / "quickclip-install-files.txt"
    require(files[p.name][0] <= 4 * 1024**2, "install_inventory_too_large")
    seen = set()
    listed = set()
    for line in p.read_text(encoding="utf-8-sig").splitlines():
        path = payload_path(line.replace(chr(92), "/"))
        register_path(seen, path)
        listed.add(path)
    # The existing package recipe deliberately inventories files before writing
    # the inventory itself. Both portable and installer must now include it.
    require(listed == set(files) - {p.name}, "install_inventory_mismatch")

def zip_inventory(path, expected):
    seen, files = set(), {}
    with zipfile.ZipFile(path) as z:
        entries = z.infolist()
        require(len(entries) <= MAX_ENTRIES, "too_many_zip_entries")
        for info in entries:
            name = info.orig_filename
            require(name == info.filename and chr(0) not in name, "invalid_zip_name")
            is_dir = info.is_dir()
            name = name[:-1] if is_dir else name
            safe_relative(name)
            register_path(seen, name)
            mode = stat.S_IFMT(info.external_attr >> 16)
            require(mode in (0, stat.S_IFDIR if is_dir else stat.S_IFREG)
                    and not info.external_attr & 0x400, "zip_special_entry")
            require(not info.flag_bits & 1, "encrypted_zip_entry")
            if name == "Muninn":
                require(is_dir, "invalid_zip_root")
                continue
            require(name.startswith("Muninn/"), "invalid_zip_root")
            rel = payload_path(name[len("Muninn/"):])
            if is_dir:
                require(info.file_size == 0 and any(p.startswith(rel + "/") for p in expected),
                        "unexpected_zip_directory")
                continue
            require(rel in expected, "unexpected_zip_payload")
            n, h = expected[rel]
            require(info.file_size == n, "zip_payload_size_mismatch")
            with z.open(info) as stream:
                d = hashlib.sha256()
                remaining = n
                while remaining:
                    block = stream.read(min(remaining, 1024**2))
                    require(bool(block), "truncated_zip_payload")
                    remaining -= len(block)
                    d.update(block)
                require(not stream.read(1), "oversized_zip_payload")
            require(d.hexdigest() == h, "zip_payload_hash_mismatch")
            files[rel] = (n, h)
    require(files == expected, "zip_inventory_mismatch")

def verify_notice_texts(payload, rows, files):
    # Presence and byte identity are not enough to accept a blank/binary notice.
    # This deliberately checks text shape only, never legal sufficiency.
    for component in rows:
        for path in component["licenses"] + component["notices"]:
            n, h = files[path]
            p = file_ref(payload, dict(path=path, bytes=n, sha256=h))
            raw = p.read_bytes()
            try:
                text = raw.decode("utf-16" if raw.startswith((bytes((255, 254)), bytes((254, 255))))
                                  else "utf-8-sig")
            except UnicodeError:
                raise AuditError("invalid_notice_text") from None
            require(bool(text.strip()) and not any(ord(c) < 32 and ord(c) not in (9, 10, 13)
                                                  for c in text), "invalid_notice_text")

def validate_components(rows, files, owners, evidence, policy, used_evidence):
    require(type(rows) is list and 0 < len(rows) <= MAX_ENTRIES, "invalid_components")
    components = set()
    def evidence_ref(ref):
        p = file_ref(evidence, ref)
        key = ref["path"].casefold()
        require(key not in used_evidence, "reused_component_evidence")
        used_evidence.add(key)
        return p
    for row in rows:
        fields(row, "id version licenses notices provenance correspondingSource buildRecipe",
               "invalid_component")
        name = row["id"]
        require(type(name) is str and re.fullmatch(r"[a-z0-9][a-z0-9.-]{0,79}", name)
                and name not in components, "invalid_or_duplicate_component")
        require(type(row["version"]) is str and 0 < len(row["version"].strip()) <= 160,
                "missing_component_version")
        if name in PINNED_VERSIONS:
            require(row["version"] == PINNED_VERSIONS[name], "component_version_pin_mismatch")
        components.add(name)
        roles = set()
        for role in ("licenses", "notices"):
            values = row[role]
            require(type(values) is list and 0 < len(values) <= 100, "missing_component_notice_or_license")
            for value in values:
                p = payload_path(value)
                require(p in files and owners[p] == name and 0 < files[p][0] <= 16 * 1024**2,
                        "component_notice_missing_or_wrong_owner")
                require(p not in roles, "duplicate_component_notice")
                roles.add(p)
                require(p.lower().endswith((".txt", ".md", "/license")) or p == "LICENSE",
                        "invalid_notice_file_type")
        provenance = unique_json(evidence_ref(row["provenance"]))
        fields(provenance, "component version payloadDigest inputArchiveSha256", "invalid_provenance_receipt")
        subset = {p: v for p, v in files.items() if owners[p] == name}
        require(provenance == dict(component=name, version=row["version"],
                                   payloadDigest=payload_digest(subset),
                                   inputArchiveSha256=policy["archives"].get(name)),
                "component_provenance_binding_mismatch")
        if name in NATIVE_SOURCE:
            require(row["correspondingSource"] is not None and row["buildRecipe"] is not None,
                    "missing_corresponding_source_or_recipe")
        for role in ("correspondingSource", "buildRecipe"):
            if row[role] is not None:
                evidence_ref(row[role])
        if name == "obs":
            require(OBS_LICENSE in row["licenses"] and OBS_NOTICE in row["notices"],
                    "obs_license_or_notice_missing")
            require(row["correspondingSource"]["sha256"] == policy["obs"]["sourceSha256"],
                    "obs_source_archive_pin_mismatch")
        if name == "ffmpeg":
            require("ffmpeg/LICENSE.txt" in row["licenses"], "ffmpeg_license_missing")
        if name == "libmpv":
            require("licenses/libmpv-LICENSE.txt" in row["licenses"], "libmpv_license_missing")
        if name == "onnx-runtime":
            require("licenses/ONNX-Runtime-LICENSE.txt" in row["licenses"] and
                    "licenses/ONNX-Runtime-ThirdPartyNotices.txt" in row["notices"],
                    "onnx_notices_missing")
    require(REQUIRED_COMPONENTS <= components, "required_component_missing")
    require(components == set(owners.values()), "unowned_payload_or_unused_component")

def validate(bundle, manifest_sha, policy=POLICY):
    bundle = contained_bundle(bundle)
    hash_value(manifest_sha)
    manifest = bundle / "manifest.json"
    ordinary(manifest)
    require(digest(manifest) == manifest_sha, "manifest_pin_mismatch")
    m = unique_json(manifest)
    fields(m, "schema profile head version recipe packagingRecipe installerRecipe archives files components buildReceipt buildLog installerReceipt extractionLog portable installer",
           "invalid_manifest_fields")
    require(type(m["schema"]) is int and m["schema"] == 1 and m["profile"] == "Personal",
            "unsupported_manifest_schema_or_profile")
    require(type(m["head"]) is str and re.fullmatch(r"[a-f0-9]{40}", m["head"]), "invalid_head")
    require(type(m["version"]) is str and re.fullmatch(r"[0-9]+[.][0-9]+[.][0-9]+(?:-[A-Za-z0-9.-]+)?",
                                                       m["version"]), "invalid_version")
    evidence = bundle / "evidence"
    recipe = file_ref(evidence, m["recipe"])
    require(digest(recipe) == policy["recipe"], "dependency_recipe_pin_mismatch")
    file_ref(evidence, m["packagingRecipe"])
    file_ref(evidence, m["installerRecipe"])
    file_ref(evidence, m["buildLog"])
    file_ref(evidence, m["extractionLog"])
    fields(m["archives"], " ".join(policy["archives"]), "missing_or_unknown_dependency_archive")
    for name, pin in policy["archives"].items():
        ref = m["archives"][name]
        file_ref(evidence, ref)
        require(ref["sha256"] == pin, "dependency_archive_pin_mismatch")
    top_refs = [m[k] for k in ("recipe", "packagingRecipe", "installerRecipe", "buildReceipt",
                                "buildLog", "installerReceipt", "extractionLog")] + list(m["archives"].values())
    ref_paths = [safe_relative(ref["path"]).casefold() for ref in top_refs]
    require(len(ref_paths) == len(set(ref_paths)), "reused_top_level_evidence")
    files, owners = manifest_inventory(m["files"])
    validate_components(m["components"], files, owners, evidence, policy, set(ref_paths))
    payload = bundle / "payload"
    pins = verify_obs_delivery(payload, files, policy)
    verify_obs_archive(file_ref(evidence, m["archives"]["obs"]), pins)
    installed = bundle / "installer-payload"
    require(inventory(payload) == files, "staged_payload_mismatch")
    require(inventory(installed) == files, "installer_payload_mismatch")
    verify_notice_texts(payload, m["components"], files)
    install_inventory(payload, files)
    require(type(m["portable"]) is dict and type(m["installer"]) is dict and
            m["portable"].get("path") == "portable.zip" and m["installer"].get("path") == "installer.exe",
            "invalid_artifact_paths")
    portable = file_ref(bundle, m["portable"])
    installer = file_ref(bundle, m["installer"])
    zip_inventory(portable, files)
    expected = payload_digest(files)
    build = unique_json(file_ref(evidence, m["buildReceipt"]))
    fields(build, "head profile version recipeSha256 packagingRecipeSha256 installerRecipeSha256 buildLogSha256 payloadDigest archiveSha256", "invalid_build_receipt")
    require(build == dict(head=m["head"], profile=m["profile"], version=m["version"],
                          recipeSha256=policy["recipe"], packagingRecipeSha256=m["packagingRecipe"]["sha256"],
                          installerRecipeSha256=m["installerRecipe"]["sha256"], buildLogSha256=m["buildLog"]["sha256"],
                          payloadDigest=expected, archiveSha256=policy["archives"]),
            "build_receipt_binding_mismatch")
    receipt = unique_json(file_ref(evidence, m["installerReceipt"]))
    fields(receipt, "installerSha256 payloadDigest method extractionLogSha256", "invalid_installer_receipt")
    require(receipt["installerSha256"] == m["installer"]["sha256"] and
            receipt["payloadDigest"] == expected and receipt["extractionLogSha256"] == m["extractionLog"]["sha256"] and type(receipt["method"]) is str and
            bool(receipt["method"].strip()), "installer_receipt_binding_mismatch")
    require(digest(manifest) == manifest_sha, "manifest_changed")
    # Final artifact checks bracket ZIP reads; caller must supply quiescent inputs.
    require(digest(portable) == m["portable"]["sha256"] and
            digest(installer) == m["installer"]["sha256"], "artifact_changed")
    return {"status": "evidence_consistent", "head": m["head"], "version": m["version"],
            "manifestSha256": manifest_sha, "payloadDigest": expected,
            "files": len(files), "components": len(m["components"]),
            "publicationAuthorized": False, "legalClearance": False,
            "openPublicationBlockers": list(BLOCKERS)}

def main(argv=None):
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--bundle", type=Path, required=True)
    p.add_argument("--manifest-sha256", required=True)
    a = p.parse_args(argv)
    try:
        result = validate(a.bundle, a.manifest_sha256)
    except AuditError as exc:
        result = {"status": "rejected", "reason": str(exc)}
    except (OSError, ValueError, TypeError, KeyError, UnicodeError, RuntimeError, zipfile.BadZipFile,
            OverflowError, NotImplementedError):
        # Never print arbitrary paths, exception strings, JSON contents or secret values.
        result = {"status": "rejected", "reason": "invalid_or_unreadable_evidence"}
    if result["status"] != "evidence_consistent":
        result.update(publicationAuthorized=False, legalClearance=False,
                      openPublicationBlockers=list(BLOCKERS))
    print(json.dumps(result, sort_keys=True))
    return 0 if result["status"] == "evidence_consistent" else 1

if __name__ == "__main__":
    sys.exit(main())
