"""Create one optional Muninn release asset using Python 3.10+ and local packages.

    python scripts/make-update-delta.py prev/Muninn-0.5.0-setup.exe dist/Muninn-0.6.0-setup.exe
    python scripts/make-update-delta.py prev/Muninn-0.5.0-win-x64.zip dist/Muninn-0.6.0-win-x64.zip

Use the exact published previous bytes and final signed target bytes. Publish the
result beside the full package on the target GitHub release. Repeat for each
supported previous version. GitHub supplies the asset digests. No network access.
An existing delta is never overwritten. Savings under 5% produce no delta.
"""

import argparse
import hashlib
import re
import struct
from pathlib import Path

VERSION = r"((?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))"
PACKAGE = re.compile(r"Muninn-" + VERSION + r"-(setup\.exe|win-x64\.zip)")
MIN_BLOCK = 16 * 1024
MAX_BLOCK = 128 * 1024


def identify(path):
    match = PACKAGE.fullmatch(path.name)
    if not match or not path.is_file() or not 0 < path.stat().st_size <= 2**31:
        raise ValueError(f"expected a canonical 1 byte to 2 GiB Muninn package: {path}")
    version = tuple(map(int, match[1].split(".")))
    if max(version) > 2**31 - 1:
        raise ValueError(f"invalid version: {path.name}")
    return version, match[2]


def chunks(stream):
    # A marker in the compressed byte stream lets boundaries resynchronize after
    # an insertion. Min/max sizes bound the index, record count and working set.
    pending = b""
    while True:
        pending += stream.read(MAX_BLOCK - len(pending))
        if not pending:
            return
        marker = pending.find(b"\x00\x00", MIN_BLOCK - 2)
        end = marker + 2 if marker >= 0 else len(pending)
        yield pending[:end]
        pending = pending[end:]


def generate(previous, target):
    old, kind = identify(previous)
    new, target_kind = identify(target)
    if kind != target_kind or not old < new:
        raise ValueError("expected the same package kind and a newer target")
    version = ".".join(map(str, old))
    delta = target.with_name(f"{target.name}.from-{version}.delta")
    base_hash = hashlib.sha256()
    index = {}
    offset = 0
    with previous.open("rb") as source:
        for block in chunks(source):
            base_hash.update(block)
            index[hashlib.sha256(block).digest()] = offset
            offset += len(block)

    size = target.stat().st_size
    with target.open("rb") as source, delta.open("xb") as output:
        try:
            # PackageDelta.cs reads this fixed header, followed by copy or literal records.
            output.write(struct.pack("<8sq32s", b"MUNDEL01", offset, base_hash.digest()))
            for block in chunks(source):
                start = index.get(hashlib.sha256(block).digest(), -1)
                output.write(struct.pack("<ii", start, len(block)))
                if start == -1:
                    output.write(block)
                if output.tell() * 100 > size * 95:
                    break
            length = output.tell()
            output.flush()
        except BaseException:
            output.close()
            delta.unlink()
            raise
    if length * 100 > size * 95:
        delta.unlink()
        print(f"Skipped {delta.name} (less than 5% savings)")
        return None
    print(f"{delta}: {length:,} / {size:,} bytes ({1 - length / size:.1%} saved)")
    return delta


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("previous", type=Path)
    parser.add_argument("target", type=Path)
    args = parser.parse_args()
    try:
        generate(args.previous, args.target)
    except (OSError, ValueError) as exc:
        parser.error(str(exc))
