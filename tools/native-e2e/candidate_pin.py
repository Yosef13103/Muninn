"""Explicit, separately reviewed package pin. No auto-discovery of latest builds."""
import hashlib,json,os,re
from pathlib import Path
HERE=Path(__file__).resolve().parent
ROOT=next(p for p in HERE.parents if (p/"WORKSPACE.md").is_file())
EVIDENCE=ROOT/"7. Evidence"
DEFAULT=HERE/"candidate-default.json"
ENV="MUNINN_QA_PIN"

def sha(p):
    with p.open("rb") as f:return hashlib.file_digest(f,"sha256").hexdigest().upper()

def contained(path, parent, must_exist=True):
    p=Path(os.path.abspath(path))
    if not p.is_relative_to(parent) or p==parent:raise ValueError("Path outside owned scope: "+str(p))
    for q in (p,*p.parents):
        if q.is_symlink() or q.is_junction():raise ValueError("Reparse path: "+str(q))
    if must_exist and not p.exists():raise ValueError("Missing path: "+str(p))
    return p

def load(pin_path=None):
    pin=contained(pin_path or os.environ.get(ENV,DEFAULT),ROOT)
    data=json.loads(pin.read_text(encoding="utf-8-sig"))
    if data.get("schema")!=1 or not re.fullmatch("[0-9a-f]{40}",data.get("head","")):
        raise ValueError("Invalid candidate schema/source SHA")
    for key in ("manifestSha256","launcherSha256"):
        if not re.fullmatch("[A-F0-9]{64}",data.get(key,"")):raise ValueError("Invalid "+key)
    rel=Path(data["package"])
    if rel.is_absolute() or ".." in rel.parts:raise ValueError("Package must be workspace-relative")
    package=contained(ROOT/rel,EVIDENCE)
    for name,key in (("manifest.json","manifestSha256"),("Prepare-Contained.ps1","launcherSha256")):
        file=contained(package/name,package)
        if sha(file)!=data[key]:raise ValueError("Candidate "+name+" mismatch")
    m=json.loads((package/"manifest.json").read_text(encoding="utf-8-sig"))
    if m.get("head")!=data["head"]:raise ValueError("Manifest/source mismatch")
    return pin,package,data
