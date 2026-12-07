"""Owner requirement coverage, deliberately independent of broad scenario passes.
Run against the live checklist. Mapping does not qualify an item."""
import argparse, json, re, hashlib
from pathlib import Path

HERE=Path(__file__).resolve().parent
ROOT=next(p for p in HERE.parents if (p/"WORKSPACE.md").is_file())
CHECKLIST=ROOT/"6. Research/Native-Frontend-20261128/PhaseIV/OWNER-CORE38-ACCEPTANCE-CHECKLIST-20261129.md"
LINKS=json.loads("{\"G0-01\":\"shell.lifecycle visual.motion\",\"G0-02\":\"shell.lifecycle visual.motion\",\"G0-03\":\"shell.jobs-keys visual.motion\",\"G0-04\":\"editor.transport-detail shell.lifecycle visual.motion\",\"G0-05\":\"gallery.search shell.lifecycle\",\"G0-06\":\"gallery.cards release.migration\",\"G0-07\":\"shell.lifecycle recovery.conflicts visual.motion\",\"C-01\":\"gallery.cards settings.storage\",\"C-02\":\"gallery.hover visual.motion\",\"C-03\":\"gallery.cards visual.motion\",\"C-04\":\"gallery.cards games.catalogue visual.motion\",\"C-05\":\"gallery.cards settings.appearance visual.motion\",\"C-06\":\"gallery.cards visual.motion performance.workloads\",\"C-07\":\"gallery.cards visual.motion\",\"C-08\":\"gallery.cards gallery.search visual.motion\",\"C-09\":\"gallery.cards visual.motion\",\"C-10\":\"gallery.cards gallery.hover visual.motion\",\"C-11\":\"gallery.search gallery.watcher recovery.overlap-montage visual.motion performance.workloads\",\"C-12\":\"recovery.trash-restore recovery.conflicts visual.motion\",\"C-13\":\"recovery.trash-restore recovery.conflicts settings.storage\",\"C-14\":\"recovery.conflicts settings.storage\",\"C-15\":\"gallery.cards settings.storage\",\"C-16\":\"gallery.cards\",\"C-17\":\"gallery.cards games.management release.migration\",\"C-18\":\"recovery.overlap-montage jobs.operations\",\"P-01\":\"editor.transport-detail editor.transport-export\",\"P-02\":\"editor.transport-detail editor.audio\",\"P-03\":\"editor.transport-detail visual.motion\",\"P-04\":\"editor.transport-detail visual.motion\",\"P-05\":\"editor.transport-detail visual.motion\",\"P-06\":\"editor.transport-detail visual.motion\",\"E-01\":\"editor.ranges\",\"E-02\":\"editor.ranges editor.transport-detail export.options-share\",\"E-03\":\"editor.ranges\",\"E-04\":\"editor.ranges\",\"E-05\":\"editor.ranges editor.transport-detail\",\"E-06\":\"editor.transport-detail\",\"E-07\":\"editor.ranges visual.motion\",\"E-08\":\"editor.audio editor.transport-export\",\"E-09\":\"editor.audio\",\"E-10\":\"editor.transport-detail settings.general\",\"E-11\":\"editor.transport-detail shell.lifecycle\",\"E-12\":\"editor.transport-detail visual.motion\",\"E-13\":\"export.options-share recovery.conflicts\",\"E-14\":\"export.options-share settings.general\",\"E-15\":\"export.options-share settings.sharing release.migration\",\"E-16\":\"editor.transport-detail\",\"Q-01\":\"editor.ranges\",\"Q-02\":\"editor.transport-detail editor.ranges\",\"Q-03\":\"editor.transport-detail\",\"Q-04\":\"editor.ranges editor.transport-detail export.options-share\",\"A-01\":\"editor.ranges editor.transport-detail export.options-share\",\"A-02\":\"editor.transport-detail gallery.cards\",\"A-03\":\"editor.transport-detail visual.motion\",\"A-04\":\"editor.transport-detail gallery.cards\",\"A-05\":\"editor.ranges export.options-share jobs.operations\",\"A-06\":\"editor.ranges export.options-share\",\"A-07\":\"editor.transport-detail visual.motion\",\"A-08\":\"editor.ranges export.options-share\",\"GM-01\":\"games.catalogue visual.motion\",\"GM-02\":\"games.catalogue visual.motion\",\"GM-03\":\"games.management recording.capture settings.audio\",\"GM-04\":\"games.stores visual.motion\",\"GM-05\":\"games.stores games.catalogue\",\"GM-06\":\"games.stores visual.motion\",\"GM-07\":\"games.management visual.motion\",\"GM-08\":\"games.management visual.motion\",\"GM-09\":\"games.management visual.motion performance.workloads\",\"GM-10\":\"games.management games.catalogue\",\"GM-11\":\"games.management recording.capture\",\"GM-12\":\"games.management recording.capture\",\"GM-13\":\"games.management recording.capture\",\"GM-14\":\"games.management recording.capture\",\"S-01\":\"settings.session-mutations settings.recording settings.quality settings.capture settings.audio settings.camera settings.hotkeys settings.notifications settings.storage settings.sharing settings.general settings.appearance settings.diagnostics\",\"S-02\":\"settings.audio recording.capture\",\"S-03\":\"settings.audio recording.capture\",\"S-04\":\"settings.audio recording.capture\",\"S-05\":\"settings.navigation-themes games.catalogue\",\"S-06\":\"settings.appearance gallery.cards\",\"S-07\":\"settings.appearance release.migration\",\"S-08\":\"settings.notifications recording.capture release.migration\",\"S-09\":\"settings.general settings.sharing settings.storage settings.appearance games.management release.migration\",\"R-01\":\"recording.capture recording.preview-isolation editor.transport-export\",\"R-02\":\"shell.lifecycle settings.hotkeys onboarding editor.external-player performance.workloads visual.motion\",\"R-03\":\"recording.preview-isolation performance.workloads\",\"R-04\":\"release.migration\",\"R-05\":\"visual.motion performance.workloads release.migration\"}")
# Additional executable subchecks; existing 87-ID mapping remains intact.
for _ids,_contract in (
    (("C-01","C-11"),"gallery.badge-cohorts"),
    (("C-11","C-14","C-18","E-01"),"gallery.c18-services"),
    (("G0-07","C-17","A-02","A-03","A-04"),"gallery.metadata-restart"),
    (("P-01","P-02","E-03","E-04","E-12","Q-01","Q-02","Q-03","Q-04","A-07","A-08","R-01","R-05"),"editor.offscreen-continuity"),
):
    for _id in _ids:LINKS[_id]+=" "+_contract
# Narrow executable probes are coverage leads, not whole-ID acceptance.
for _ids,_contract in (
    (("G0-05",),"shell.clips-search-scope"),
    (("C-05",),"gallery.preset-geometry"),
    (("C-08",),"gallery.favorite-continuity"),
    (("GM-05",),"games.store-filter"),
    (("E-08","E-09"),"editor.gain-controls"),
    (("E-02","E-05","E-06","A-01","A-05","A-06","A-08"),"editor.v3-parts"),
    (("G0-04","E-11","E-12"),"editor.v3-navigation"),
):
    for _id in _ids:LINKS[_id]+=" "+_contract
# Dec 5 owner instruction restores the ten-part addition cap.
CURRENT_ADD_LIMIT=10
LINKS["R-03"]="qa.acceptance-accounting"
LINKS["R-02"]+=" editor.audio"
H5_SOURCE=ROOT/"6. Research/ChatGPT-Project-20261129/Tasks/OWNER-WAVE5-HANDS-ON-20261129.md"
HISTORICAL_ACCEPTED=frozenset(("G0-05","A-06"))
def hands_on(registry,owner_rows,source_text):
    # Do not accept supplemental coverage that is absent from the live owner record.
    ids=set(re.findall(r"^H5-(\d{2})(?: [^:\r\n]+)?:",source_text,re.M))
    expected={"H5-%02d"%i for i in range(1,23)}
    if {"H5-"+i for i in ids}!=expected:raise ValueError("Live H5 ID drift")
    if registry.get("handsOnRegistry")!="hands_on_registry.json":raise ValueError("Missing permanent H5 registry")
    h5=load(HERE/registry["handsOnRegistry"])
    rows=h5["requirements"]
    if h5["schema"]!=1 or len(rows)!=22 or {r["id"] for r in rows}!=expected:raise ValueError("Incomplete/duplicate H5 registry")
    owner={r["id"] for r in owner_rows};contracts={r["id"] for r in registry["features"]}
    for r in rows:
        if not r["ownerIds"] or set(r["ownerIds"])-owner or not r["contracts"] or set(r["contracts"])-contracts:
            raise ValueError("Unknown owner ID or feature in "+r["id"])
        if r.get("accepted") is not False or not r["gates"] or not r["historicalEvidence"]:
            raise ValueError("Invalid H5 disposition "+r["id"])
        modalities=[g["modality"] for g in r["gates"]]
        if len(modalities)!=len(set(modalities)) or "semantic" not in modalities:raise ValueError("Invalid H5 modalities")
        for g in r["gates"]:
            if g["state"] not in ("pending","blocked") or not g["oracle"]:raise ValueError("Invalid gate")
            if g["modality"] in ("physical","visual","hardware","performance","owner-recheck") and g["state"]!="blocked":raise ValueError("Unauthorized gate disposition")
    return rows

ROW=re.compile(r"^- \[([ xX])\] ([A-Z0-9]+-\d{2}) \[([^\]]+)\] (.+)$",re.M)

def load(path): return json.loads(path.read_text(encoding="utf-8-sig"))
def requirements(text, links, registry):
    rows=ROW.findall(text)
    ids=[r[1] for r in rows]
    if len(ids)!=87 or len(set(ids))!=87 or set(ids)!=set(links):
        raise ValueError("Checklist count/IDs differ; review mapping, never silently drop items")
    contracts={f["id"]:f for f in registry["features"]}
    if len(contracts)!=len(registry["features"]): raise ValueError("Duplicate feature contract")
    report=[]
    for checked,id,tags,oracle in rows:
        refs=links[id].split()
        if not refs or set(refs)-contracts.keys(): raise ValueError("Unknown contract for "+id)
        modalities=set()
        if "V" in tags: modalities.add("visual")
        # Static glyph centering does not intrinsically require pointer input.
        if "V" in tags and id!="G0-03": modalities.add("physical")
        if "P" in tags: modalities.add("semantic")
        if "B" in tags: modalities.add("backend")
        if "D" in tags: modalities.add("owner-decision")
        if id in ("E-08","E-09","A-05","A-06","C-18","R-01","S-03","S-04"): modalities.add("media")
        if id in ("R-01","R-02","GM-03","GM-11","GM-12","GM-13","GM-14","S-03","S-04"): modalities.add("hardware")
        if "performance.workloads" in refs: modalities.add("performance")
        if id in ("R-04","R-05"): modalities.add("release")
        if id=="R-05": modalities.add("owner-recheck")
        blocker="No individual current-candidate outcome evidence; linked scenarios are only coverage leads."
        if id in ("C-01","C-12","C-13","C-17","C-18","A-02","A-04","G0-06","R-03"): blocker+=" Historical root-admission failure was corrected; require exact current-candidate feature evidence."
        if id in ("E-02","E-03","E-04","E-05","E-06","A-05","A-06"): blocker+=" Independent overlapping parts are implemented; require applicable exact-pin range, persistence, playback/export and visual outcomes."
        if id=="E-01": blocker+=" Latest owner decision (2026-12-05): new adds capped at 10, preserve valid larger legacy drafts. Verify truthful above-cap feedback, unchanged rejection at 64/63/11/10, and 9 to 10 addition. Exact candidate proof required."
        if id=="R-01": blocker+=" Generated/imported fixture playback/export and publication/index subchecks are not a live recording. Require an authorized isolated record/save/index/watch/edit/export/restart journey."
        if id=="R-03": blocker+=" Registry/scenario/source inventory and exact d89f1c9 skip inventory are reconciled engineering subchecks; full current-candidate acceptance remains open."
        if id=="R-05": blocker+=" Exact candidate qualification and owner hands-on review required; separate physical/display, live capture, performance and release gates."
        if id in ("E-08","E-09"): blocker+=" Core38 audio defect has an integrated mixer correction; require current-candidate decoded output and UI/owner evidence."
        if id=="R-04": blocker+=" Offline staging, portable activation, persisted SQLite/media identity and quarantine rollback tested; generated-PE switch/restore fixture is not an installed migration. Real historical bridge, registration, interruption/restart, update feed and release qualification remain open."
        if id in ("S-01","S-09","R-02"): blocker+=" Session mutations do not prove disk/restart persistence."
        if "owner-decision" in modalities:
            if "Owner decision (" in oracle: blocker+=" Owner decision recorded; verify its implementation, not another design decision."
            else: blocker+=" Explicit design disposition required."
        if "hardware" in modalities: blocker+=" Authorized isolated hardware/capture execution required where applicable."
        if "physical" in modalities: blocker+=" Physical interaction/visual recheck not qualified."
        report.append(dict(id=id,ownerChecked=checked.lower()=="x",requirement=oracle,tags=tags,
            contracts=[dict(id=k,scenario=contracts[k]["scenario"],implementation=contracts[k]["implementation"]) for k in refs],
            required={m:"pending" for m in sorted(modalities)},blocker=blocker,accepted=False,
            historicalOwnerAccepted=checked.lower()=="x" and id in HISTORICAL_ACCEPTED))
    return report

def main():
    p=argparse.ArgumentParser();p.add_argument("--out",type=Path,required=True);p.add_argument("--release",action="store_true");a=p.parse_args()
    raw=CHECKLIST.read_bytes()
    registry=load(HERE/"acceptance_registry.json")
    rows=requirements(raw.decode("utf-8-sig"),LINKS,registry)
    h5=hands_on(registry,rows,H5_SOURCE.read_text(encoding="utf-8-sig"))
    historical=sum(r["historicalOwnerAccepted"] for r in rows)
    out=a.out.resolve()
    if not out.is_relative_to(ROOT/"7. Evidence"): raise ValueError("Output outside evidence root")
    with out.open("x",encoding="utf8") as f:
        json.dump(dict(checklistSha256=hashlib.sha256(raw).hexdigest(),mapped=len(rows),accepted=0,historicalOwnerAccepted=historical,h5Mapped=len(h5),h5Accepted=0,releaseReady=False,requirements=rows,handsOn=h5),f,indent=2)
    print(json.dumps(dict(mapped=len(rows),accepted=0,historicalOwnerAccepted=historical,h5Mapped=len(h5),h5Accepted=0,releaseReady=False)))
    return 1 if a.release else 0

if __name__=="__main__": raise SystemExit(main())
