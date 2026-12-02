"""Fixture-only QA02 staging. No app launch, settings, discovery, or cleanup.

The reviewed manifest is an allowlist, not a directory to copy recursively.
Windows handles reject reparse points and pin source identities while copying.
A fresh run directory is the reservation; a failure leaves partial evidence,
never a success receipt. Validate is a pre-launch, read-only operation.
"""
import argparse
import contextlib
import ctypes as C
from ctypes import wintypes as W
from datetime import datetime, timezone
import hashlib
import json
import msvcrt
import os
from pathlib import Path
import re
import shutil
import sys

from candidate_pin import ROOT, contained

FIXTURES = ROOT / "5. Data/Fixtures"
BASE = FIXTURES / "qa02-matched"
SOURCE = FIXTURES / "Media/native-core-preview-2b09846535744f8c985be79692af9f22"
MANIFEST = ROOT / "7. Evidence/v5-perf-worker/QA02-matched-admission/fixture-manifest.json"
MANIFEST_SHA = "5D0BF459F21FF494E8CEF0AE0B4ED570C1CFD8D0E58CF855249BCDC3A9821EA1"
EXPECTED = {
    "fixture-a.mp4", "fixture-b.mp4", "Practice Arena/Ultrawide sweep.mp4",
    "Practice-2026-11-27.mp4", "Training Lab/Color calibration.mp4",
    "Training Lab/Portrait framing.mp4", "Vertical-2026-11-26.mp4",
} | {f"qa-perf/qa-perf-{i:03}.mp4" for i in range(128)}
VARIANTS = ("native", "original")
RECEIPT = "fixture-receipt.json"
TOTAL = 62_332_880
K = C.WinDLL("kernel32", use_last_error=True)
READ, WRITE, ATTR = 0x80000000, 0x40000000, 0x80
SHARE_READ, SHARE_WRITE = 1, 2
OPEN, NEW = 3, 1
REPARSE, DIRECTORY = 0x400, 0x10
NO_FOLLOW = 0x00200000 | 0x02000000
INVALID = C.c_void_p(-1).value

class Info(C.Structure):
    _fields_ = [("attrs", W.DWORD), ("created", W.FILETIME), ("accessed", W.FILETIME),
                ("modified", W.FILETIME), ("volume", W.DWORD), ("size_hi", W.DWORD),
                ("size_lo", W.DWORD), ("links", W.DWORD), ("id_hi", W.DWORD), ("id_lo", W.DWORD)]

K.CreateFileW.argtypes = [W.LPCWSTR, W.DWORD, W.DWORD, W.LPVOID, W.DWORD, W.DWORD, W.HANDLE]
K.CreateFileW.restype = W.HANDLE
K.GetFileInformationByHandle.argtypes = [W.HANDLE, C.POINTER(Info)]
K.GetFileInformationByHandle.restype = W.BOOL
K.SetFileTime.argtypes = [W.HANDLE, C.POINTER(W.FILETIME), C.POINTER(W.FILETIME), C.POINTER(W.FILETIME)]
K.SetFileTime.restype = W.BOOL
K.CloseHandle.argtypes = [W.HANDLE]
K.CloseHandle.restype = W.BOOL

def require(ok, message):
    if not ok:
        raise ValueError(message)

def win(ok):
    if not ok:
        raise C.WinError(C.get_last_error())

def open_handle(path, access, share, disposition=OPEN):
    handle = K.CreateFileW(str(path), access, share, None, disposition, NO_FOLLOW, None)
    if handle == INVALID:
        raise C.WinError(C.get_last_error())
    return handle

def ticks(ft):
    return (ft.dwHighDateTime << 32) | ft.dwLowDateTime

def identity(i):
    return [int(i.volume), (i.id_hi << 32) | i.id_lo]

def stamp(h, directory=False):
    i = Info()
    win(K.GetFileInformationByHandle(h, C.byref(i)))
    require(not i.attrs & REPARSE and bool(i.attrs & DIRECTORY) == directory,
            "Reparse or unexpected file type")
    require(identity(i)[1] != 0, "Missing file identity")
    if not directory:
        require(i.links == 1, "Hardlinked file refused")
    return dict(identity=identity(i), bytes=(i.size_hi << 32) | i.size_lo,
                creationTicks=ticks(i.created), lastWriteTicks=ticks(i.modified))

def utc_ticks(value):
    require(isinstance(value, str) and re.fullmatch(r"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{7}Z", value),
            "Invalid exact UTC timestamp")
    start = datetime(1601, 1, 1, tzinfo=timezone.utc)
    dt = datetime.fromisoformat(value[:19] + "+00:00")
    delta = dt - start
    return (delta.days * 86400 + delta.seconds) * 10_000_000 + int(value[20:27])

def ft(t):
    return W.FILETIME(t & 0xffffffff, t >> 32)

def set_times(h, created, modified):
    a, b = ft(created), ft(modified)
    win(K.SetFileTime(h, C.byref(a), None, C.byref(b)))

class Guard:
    """Keep ancestor directory handles open without delete sharing."""
    def __init__(self, stack):
        self.stack, self.dirs = stack, {}

    def directory(self, path):
        path = Path(path)
        if path in self.dirs:
            return self.dirs[path]
        require(path.is_absolute() and (path == ROOT or path.is_relative_to(ROOT)
                or path in ROOT.parents), "Directory outside workspace ancestry")
        if path.parent != path:
            self.directory(path.parent)
        h = open_handle(path, ATTR, SHARE_READ | SHARE_WRITE)
        self.stack.callback(K.CloseHandle, h)
        s = stamp(h, directory=True)
        self.dirs[path] = s["identity"]
        return s["identity"]

    def mkdir(self, path, existing=False):
        self.directory(path.parent)
        try:
            path.mkdir()
        except FileExistsError:
            if not existing:
                raise
        return self.directory(path)

    def recheck(self):
        # Detect an unexpected identity/path change before certifying a tree.
        for path, expected in self.dirs.items():
            h = open_handle(path, ATTR, SHARE_READ | SHARE_WRITE)
            try:
                require(stamp(h, directory=True)["identity"] == expected, "Directory identity changed")
            finally:
                K.CloseHandle(h)

@contextlib.contextmanager
def file(guard, path, create=False):
    guard.directory(path.parent)
    h = open_handle(path, READ | WRITE if create else READ,
                    0 if create else SHARE_READ, NEW if create else OPEN)
    try:
        stamp(h)
        fd = msvcrt.open_osfhandle(h, os.O_BINARY | (os.O_RDWR if create else os.O_RDONLY))
    except BaseException:
        K.CloseHandle(h)
        raise
    with os.fdopen(fd, "w+b" if create else "rb") as stream:
        yield h, stream

def check_entry(h, stream, entry, destination=False):
    before = stamp(h)
    require(before["bytes"] == entry["bytes"], "File size mismatch: " + entry["relativePath"])
    stream.seek(0)
    digest = hashlib.file_digest(stream, "sha256").hexdigest().upper()
    require(digest == entry["sha256"], "File hash mismatch: " + entry["relativePath"])
    require(stamp(h) == before, "File changed during read")
    if destination:
        require(before["creationTicks"] == utc_ticks(entry["stagedCreationUtc"])
                and before["lastWriteTicks"] == utc_ticks(entry["stagedLastWriteUtc"]),
                "Timestamp mismatch: " + entry["relativePath"])
    return dict(before, sha256=digest)

def load_manifest(guard):
    # Reuse the existing lexical containment check; handle checks additionally
    # reject every reparse attribute (not just symlink/junction).
    contained(MANIFEST, ROOT)
    with file(guard, MANIFEST) as (_, stream):
        data = stream.read()
    require(hashlib.sha256(data).hexdigest().upper() == MANIFEST_SHA, "Reviewed manifest hash mismatch")
    m = json.loads(data.decode("utf-8-sig"))
    require(m["schema"] == 1 and Path(m["sourceMedia"]) == SOURCE, "Unexpected manifest source")
    entries = [x for x in m["entries"] if x["common"] is True]
    paths = [x["relativePath"] for x in entries]
    require(len(paths) == 135 and set(paths) == EXPECTED and sum(x["bytes"] for x in entries) == TOTAL,
            "Unexpected ordinary-media allowlist")
    require(m["commonEntries"] == 135 and m["commonBytes"] == TOTAL, "Unexpected manifest totals")
    for x in entries:
        require(type(x["bytes"]) is int and x["bytes"] > 0 and re.fullmatch("[A-F0-9]{64}", x["sha256"]),
                "Invalid manifest entry")
        utc_ticks(x["stagedCreationUtc"]); utc_ticks(x["stagedLastWriteUtc"])
    return entries

def run_path(run_id):
    require(isinstance(run_id, str) and re.fullmatch(r"[a-z0-9][a-z0-9-]{0,47}", run_id),
            "Run ID must be 1-48 lowercase ASCII letters/digits/hyphens")
    require(run_id not in {"con", "prn", "aux", "nul"} and not re.fullmatch(r"(com|lpt)[1-9]", run_id),
            "Reserved Windows name")
    return BASE / run_id

def expected_tree(entries):
    tree = {Path("."): set()}
    for e in entries:
        p = Path(e["relativePath"])
        tree.setdefault(p.parent, set()).add(p.name)
        while p.parent != Path("."):
            p = p.parent
            tree.setdefault(p.parent, set()).add(p.name)
    return tree

def exact_names(guard, directory, expected):
    guard.directory(directory)
    require(set(os.listdir(directory)) == set(expected), "Unexpected or missing entries: " + str(directory))

def read_sources(stack, guard, entries):
    result = {}
    ids = set()
    for e in entries:
        rel = e["relativePath"]
        h, stream = stack.enter_context(file(guard, SOURCE / rel))
        s = check_entry(h, stream, e)
        key = tuple(s["identity"])
        require(key not in ids, "Source identity reused")
        ids.add(key)
        result[rel] = (h, stream, s)
    return result, ids

def copy_one(guard, path, entry, source):
    h, stream, before = source
    require(stamp(h) == {k:v for k,v in before.items() if k != "sha256"}, "Source stamp drift")
    stream.seek(0)
    with file(guard, path, create=True) as (out, dest):
        shutil.copyfileobj(stream, dest, length=1024*1024)
        dest.flush()
        os.fsync(dest.fileno())
        set_times(out, utc_ticks(entry["stagedCreationUtc"]), utc_ticks(entry["stagedLastWriteUtc"]))
    # Independent readback after close, not just a digest of copied input.
    with file(guard, path) as (out, dest):
        return check_entry(out, dest, entry, destination=True)

def inspect_pair(guard, run, entries, sources, ids, receipt_present):
    exact_names(guard, run, set(VARIANTS) | ({RECEIPT} if receipt_present else set()))
    data = {}
    directory_ids = set()
    tree = expected_tree(entries)
    for variant in VARIANTS:
        arm = run / variant
        exact_names(guard, arm, {"profile", "media", "temp"})
        roots = {}
        for part in ("profile", "media", "temp"):
            p = arm / part
            roots[part] = guard.directory(p)
            if part != "media":
                exact_names(guard, p, set())
        dirs = {"arm": guard.directory(arm), **roots}
        for relative, children in tree.items():
            exact_names(guard, arm / "media" / relative, children)
            if relative != Path("."):
                dirs["media/" + relative.as_posix()] = guard.directory(arm / "media" / relative)
        for value in dirs.values():
            key = tuple(value)
            require(key not in directory_ids, "Directory identity reused across arms")
            directory_ids.add(key)
        records = {}
        for e in entries:
            rel = e["relativePath"]
            with file(guard, arm / "media" / rel) as (h, stream):
                s = check_entry(h, stream, e, destination=True)
            key = tuple(s["identity"])
            require(key not in ids, "File identity reused across source or arms")
            ids.add(key)
            records[rel] = s
        data[variant] = dict(directoryIdentities=dirs, files=records)
    for e in entries:
        h, stream, old = sources[e["relativePath"]]
        require(check_entry(h, stream, e) == old, "Source changed")
    guard.recheck()
    return dict(schema=1, status="FIXTURE_ONLY_VERIFIED_NOT_ADMITTED",
                manifestSha256=MANIFEST_SHA, run=str(run), source=str(SOURCE),
                commonFiles=135, commonBytes=TOTAL, runIdentity=guard.directory(run),
                sourceFiles={rel: s for rel, (_, _, s) in sources.items()}, arms=data)

def stage(run_id):
    run = run_path(run_id)
    with contextlib.ExitStack() as stack:
        guard = Guard(stack)
        entries = load_manifest(guard)
        # No owner paths or arbitrary manifest/source override. Preflight every
        # listed source before creating any destination, and keep reads pinned.
        sources, ids = read_sources(stack, guard, entries)
        guard.mkdir(BASE, existing=True)
        require(shutil.disk_usage(BASE).free >= 2 * TOTAL + 64 * 1024 * 1024, "Insufficient free space")
        guard.mkdir(run)  # atomic reservation; existing run is always refused
        for variant in VARIANTS:
            arm = run / variant
            guard.mkdir(arm)
            for part in ("profile", "media", "temp"):
                guard.mkdir(arm / part)
            for relative in sorted(expected_tree(entries), key=lambda p: len(p.parts)):
                if relative != Path("."):
                    guard.mkdir(arm / "media" / relative)
            for entry in entries:
                rel = entry["relativePath"]
                s = copy_one(guard, arm / "media" / rel, entry, sources[rel])
                require(tuple(s["identity"]) not in ids, "Copy shares source identity")
        result = inspect_pair(guard, run, entries, sources, ids, False)
        with file(guard, run / RECEIPT, create=True) as (_, out):
            out.write((json.dumps(result, indent=2, sort_keys=True) + "\n").encode("utf-8"))
            out.flush()
            os.fsync(out.fileno())
        return result

def validate(run_id):
    run = run_path(run_id)
    with contextlib.ExitStack() as stack:
        guard = Guard(stack)
        entries = load_manifest(guard)
        sources, ids = read_sources(stack, guard, entries)
        with file(guard, run / RECEIPT) as (_, stream):
            expected = json.load(stream)
        actual = inspect_pair(guard, run, entries, sources, ids, True)
        require(actual == expected, "Fixture receipt identity or metadata drift")
        return actual

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("stage", "validate"))
    parser.add_argument("run_id")
    args = parser.parse_args()
    try:
        data = (stage if args.action == "stage" else validate)(args.run_id)
        print(json.dumps(dict(status=data["status"], run=data["run"], filesPerArm=135,
                              bytesPerArm=TOTAL, receipt=str(Path(data["run"]) / RECEIPT))))
        return 0
    except (OSError, ValueError, KeyError, TypeError) as ex:
        print("REFUSED: " + str(ex), file=sys.stderr)
        return 1

if __name__ == "__main__":
    sys.exit(main())
