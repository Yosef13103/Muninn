"""Recorder/QA supervisor contract. No OS capture, enumeration or input here.

A trusted QA adapter must acquire the actual exclusive RuntimeAdmission handle
AND explicit isolated desktop/audio authorization. A plan is NOT permission.
Contract tests exercise inert fixtures, never live capture.
"""
from dataclasses import dataclass
from pathlib import Path
import hashlib
import re
import stat
from typing import Callable, ContextManager, Protocol

MODES = {"desktop": "ManualDesktop", "auto-game": "GameTriggered",
         "explicit-game": "GameTriggered", "utility": "Utility", "discord": "Companion"}
TONES = {440, 880, 1320}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def digest(path):
    with path.open("rb") as file:
        return hashlib.file_digest(file, "sha256").hexdigest()


def contained(path, root):
    path, root = Path(path), Path(root)
    require(path.is_absolute() and root.is_absolute(), "Absolute fixture paths required")
    require(".." not in path.parts and ".." not in root.parts, "Traversal denied")
    require(path.is_relative_to(root), "Path outside disposable root")
    for item in (path, *path.parents):
        info = item.lstat()
        require(not stat.S_ISLNK(info.st_mode) and
                not (getattr(info, "st_file_attributes", 0) & 0x400), "Redirected fixture path")
    require(path.resolve(strict=True).is_relative_to(root.resolve(strict=True)), "Resolved path escapes root")
    return path


@dataclass(frozen=True)
class Route:
    name: str
    source: str  # generated fixture alias, not arbitrary executable or window
    tones: tuple[int, ...]
    seconds: int
    hotkey: bool = False

    def validate(self):
        require(self.name in MODES, "Unsupported route")
        require(re.fullmatch(r"fixture-[a-z0-9-]{1,40}", self.source), "Generated fixture alias required")
        require(type(self.seconds) is int and 2 <= self.seconds <= 30 and type(self.hotkey) is bool, "Bounded replay duration and explicit action required")
        require(len(self.tones) <= 3 and set(self.tones) <= TONES and
                len(set(self.tones)) == len(self.tones) and all(type(t) is int for t in self.tones), "Distinct fixture tones required")


@dataclass(frozen=True)
class Plan:
    workspace: Path
    session_id: str
    candidate_head: str
    profile: Path
    media: Path
    evidence: Path
    routes: tuple[Route, ...]

    def validate(self):
        require(re.fullmatch(r"[a-f0-9]{32}", self.session_id), "Unique session ID required")
        require(re.fullmatch(r"[a-f0-9]{40}", self.candidate_head), "Exact candidate HEAD required")
        base = self.workspace / "5. Data" / "Fixtures" / ("capture-" + self.session_id)
        require(self.profile == base / "profile" and self.media == base / "media",
                "Dedicated disposable profile/media required")
        for path, root in ((self.profile, base), (self.media, base),
                           (self.evidence, self.workspace / "7. Evidence")):
            contained(path, root)
            require(path.is_dir() and not any(path.iterdir()), "Fresh empty session directory required")
        require(self.evidence.name == "capture-" + self.session_id, "Dedicated evidence required")
        require(1 <= len(self.routes) <= 12, "Bounded route count required")
        for route in self.routes:
            route.validate()


@dataclass(frozen=True)
class Ready:
    mode: str
    source: str
    epoch: int


@dataclass(frozen=True)
class Receipt:
    mode: str
    source: str
    epoch: int
    clip: Path
    original_sha256: str
    gallery_id: str
    editor_source_sha256: str
    exported: Path
    export_sha256: str
    save_via: str


class Lease(Protocol):
    def require_current(self, route: Route, phase: str) -> None: ...


class Driver(Protocol):
    def prepare(self, plan: Plan, route: Route, lease: Lease) -> None: ...
    def wait_ready(self, plan: Plan, route: Route, lease: Lease) -> Ready: ...
    def save_index_edit_export(self, plan: Plan, route: Route, ready: Ready, lease: Lease) -> Receipt: ...
    def verify_decoded_media(self, plan: Plan, route: Route, receipt: Receipt, lease: Lease) -> None: ...
    def stop_and_verify(self, plan: Plan, route: Route, lease: Lease) -> None: ...
    def cleanup_owned(self, plan: Plan) -> None: ...


def verify_receipt(plan, route, ready, receipt):
    require((receipt.mode, receipt.source, receipt.epoch) == (ready.mode, ready.source, ready.epoch),
            "Save did not belong to admitted replay epoch")
    require(receipt.save_via == ("global-hotkey" if route.hotkey else "native-ui"), "Wrong Save Clip action")
    require(bool(receipt.gallery_id), "Missing Gallery identity")
    clip = contained(receipt.clip, plan.media)
    exported = contained(receipt.exported, plan.media)
    require(clip.is_file() and exported.is_file() and not clip.samefile(exported), "Separate derivative required")
    require(clip.stat().st_nlink == 1 and exported.stat().st_nlink == 1, "Linked media not admitted")
    require(clip.stat().st_size > 0 and exported.stat().st_size > 0, "Empty output")
    require(digest(clip) == receipt.original_sha256 == receipt.editor_source_sha256,
            "Original or Editor source identity changed")
    require(digest(exported) == receipt.export_sha256, "Export identity changed")


def supervise(plan: Plan, acquire: Callable[[Plan], ContextManager[Lease]], driver: Driver):
    """Trusted adapters only. No live adapter or command-line entry point here.
    Acquire must verify actual candidate, isolation, scope and lease; retain the
    same runtime handle through cleanup. Driver must enforce bounded waits and
    throw on timeout, source mismatch or independent media oracle failure.
    Return receipts, not a release/hardware acceptance assertion.
    """
    plan.validate()
    receipts, epochs, paths = [], set(), set()
    with acquire(plan) as lease:
        try:
            for route in plan.routes:
                lease.require_current(route, "prepare")
                driver.prepare(plan, route, lease)
                lease.require_current(route, "ready")
                ready = driver.wait_ready(plan, route, lease)
                require(ready.mode == MODES[route.name] and ready.source == route.source
                        and ready.epoch > 0 and ready.epoch not in epochs,
                        "Wrong source/mode, stale or invalid replay epoch")
                epochs.add(ready.epoch)
                lease.require_current(route, "save")
                receipt = driver.save_index_edit_export(plan, route, ready, lease)
                lease.require_current(route, "decode")
                verify_receipt(plan, route, ready, receipt)
                outputs = {receipt.clip.resolve(strict=True), receipt.exported.resolve(strict=True)}
                require(len(outputs) == 2 and not (outputs & paths), "Reused route media path")
                paths.update(outputs)
                driver.verify_decoded_media(plan, route, receipt, lease)
                verify_receipt(plan, route, ready, receipt)
                lease.require_current(route, "stop")
                driver.stop_and_verify(plan, route, lease)
                receipts.append(receipt)
                # Later transitions must not mutate any earlier captured original.
                for prior_route, prior in zip(plan.routes, receipts):
                    verify_receipt(plan, prior_route, Ready(prior.mode, prior.source, prior.epoch), prior)
        finally:
            driver.cleanup_owned(plan)
    return tuple(receipts)

# The following checks validate normalized evidence from a future authenticated
# adapter. They are NOT an isolation authority, and never launch any process.
@dataclass(frozen=True)
class SourceIdentity:
    pid: int
    start_ticks: int
    image: Path
    sha256: str
    parent_pid: int
    parent_start_ticks: int
    os_session: int
    hwnd: int
    marker: int


def verify_source_identity(expected: SourceIdentity, observed: SourceIdentity, root: Path):
    require(isinstance(expected, SourceIdentity) and isinstance(observed, SourceIdentity),
            "Trusted source observations required")
    require(expected == observed, "Owned source PID/start/image/parent/session/window/marker drift")
    require(all(type(x) is int and x > 0 for x in
                (observed.pid, observed.start_ticks, observed.parent_pid, observed.parent_start_ticks,
                 observed.hwnd, observed.marker)) and type(observed.os_session) is int and observed.os_session >= 0
            and observed.pid != observed.parent_pid and observed.parent_start_ticks <= observed.start_ticks
            and observed.marker <= 65535, "Invalid owned source identity")
    image = contained(observed.image, root)
    require(image.is_file() and image.stat().st_nlink == 1 and
            re.fullmatch(r"[a-f0-9]{64}", observed.sha256) and digest(image) == observed.sha256,
            "Owned source executable pin drift")


def verify_publication_evidence(plan, route, ready, receipt, observation, db):
    """Validate normalized receipt fields and independently read the retained index.

    Adapter must obtain these fields through owned authenticated production IPC,
    actual recorder receipts and restart, never a fabricated JSON grant. This
    function alone cannot prove which process supplied the observations.
    """
    import math
    import sqlite3
    import uuid
    from contextlib import closing
    verify_receipt(plan, route, ready, receipt)
    require(isinstance(observation, dict), "Missing production observation")
    def guid(value):
        try:return str(uuid.UUID(value))
        except (ValueError, TypeError, AttributeError):raise ValueError("Invalid receipt identity")
    session = guid(observation.get("sessionId"))
    require(session != str(uuid.UUID(int=0)), "Missing recorder session")
    require(observation.get("mode") == ready.mode and observation.get("source") == ready.source and
            observation.get("epoch") == ready.epoch, "Production route/epoch mismatch")
    first, last = observation.get("firstSourceId"), observation.get("lastSourceId")
    require(type(first) is int and first > 0 and first == last == observation.get("readySourceId"),
            "Foreign/mixed replay source")
    require(observation.get("requestedSeconds") == route.seconds, "Wrong requested save duration")
    start,end,actual,available = (observation.get(x) for x in
                                  ("firstFrameSeconds","lastFrameSeconds","actualVideoSeconds","availableVideoSeconds"))
    require(all(type(x) in (int,float) and math.isfinite(x) for x in (start,end,actual,available)) and
            0 <= start < end and 0 < actual <= route.seconds+.5 and available+.2 >= actual and
            abs((end-start)-actual)<=.25, "Invalid replay interval/duration")
    gid=guid(receipt.gallery_id)
    require(gid != str(uuid.UUID(int=0)), "Empty Gallery identity")
    for stage in ("publication","watch","editor","restart"):
        row=observation.get(stage)
        require(isinstance(row,dict) and guid(row.get("galleryId"))==gid and
                row.get("sha256")==receipt.original_sha256, "Missing/wrong "+stage+" identity")
    require(observation.get("exportSha256")==receipt.export_sha256 and
            observation.get("captureStopped") is True and observation.get("cleanupVerified") is True,
            "Missing export/stop/cleanup evidence")
    db=contained(db,plan.profile)
    require(db.is_file() and db.stat().st_nlink==1,"Invalid owned index")
    with closing(sqlite3.connect(db.as_uri()+"?mode=ro",uri=True,timeout=3)) as conn:
        conn.execute("PRAGMA query_only=ON")
        require(conn.execute("PRAGMA quick_check").fetchall()==[("ok",)],"Owned index integrity failure")
        roots=conn.execute("SELECT path FROM roots").fetchall()
        require(len(roots)==1,"Exactly one disposable indexed root required")
        for row in roots:
            # Future adapter must use only this disposable media root.
            require(Path(row[0])==plan.media,"Unexpected indexed root")
        rows=conn.execute("SELECT id,path,bytes,availability FROM clips").fetchall()
        for _,path,_,_ in rows:
            require(Path(path).is_relative_to(plan.media),"Indexed path escapes session")
        for path,expected_id in ((receipt.clip,gid),(receipt.exported,None)):
            matched=[r for r in rows if Path(r[1])==path and r[3]==0]
            require(len(matched)==1 and matched[0][2]==path.stat().st_size,"Published media not indexed exactly once")
            actual_id=guid(matched[0][0])
            require(actual_id==expected_id if expected_id else actual_id!=gid,"Wrong indexed clip identity")
    verify_receipt(plan,route,ready,receipt)
    return dict(sessionId=session,sourceId=first,firstFrameSeconds=start,lastFrameSeconds=end,
                galleryId=gid,epoch=ready.epoch,originalSha256=receipt.original_sha256,clipPath=str(receipt.clip),
                scope="Normalized production evidence + independent retained bytes/index; provenance must be authenticated by live broker")


def verify_replay_pair(first, second, first_media, second_media, overlap_oracle):
    """Join two normalized, already-verified save receipts to decoded overlap."""
    require(first["sessionId"]==second["sessionId"] and first["sourceId"]==second["sourceId"],
            "Replay pair crosses recorder session/source")
    require(type(first.get("epoch")) is int and first["epoch"]>0 and first["epoch"]==second.get("epoch"),
            "Replay pair crosses ready epoch")
    require(first["galleryId"]!=second["galleryId"] and first.get("clipPath") and second.get("clipPath")
            and Path(first["clipPath"])!=Path(second["clipPath"]),"Second Save reused Gallery or media identity")
    require(first.get("originalSha256") and second.get("originalSha256") and
            first["originalSha256"]!=second["originalSha256"],"Second Save reused or omitted original digest")
    offset=second["firstFrameSeconds"]-first["firstFrameSeconds"]
    require(0<offset and first["firstFrameSeconds"]<second["firstFrameSeconds"]<
            first["lastFrameSeconds"]<second["lastFrameSeconds"],"Second save does not advance overlapping interval")
    for receipt,media in ((first,first_media),(second,second_media)):
        require(abs(receipt["lastFrameSeconds"]-receipt["firstFrameSeconds"]-media["duration"])<=.25,
                "Decoded duration differs from recorder interval")
        require(media.get("passed") is True and media.get("sha256","").lower()==receipt["originalSha256"],
                "Replay pair decoded digest differs from publication")
        if "nativeSession" in receipt:
            require(receipt["nativeSession"]==first.get("nativeSession")==second.get("nativeSession")
                    and receipt.get("sourceCode")==media.get("sourceCode"),"Replay pair OBS native session/marker differs")
    return overlap_oracle(first_media,second_media,offset)
def verify_save_events(route, ready, receipt, observation, events, expected_scope, decoded):
    """Actual adapter callbacks only; a preview, log keyword, or imported file is
    not a Save Clip event. Caller must authenticate the live observer and
    independently admitted expected_scope; dictionaries grant no permission.

    AppHost observes ReplaySaved asynchronously on its dispatcher. Selection of
    a channel does not establish that a banner was actually displayed.
    """
    import math
    import datetime
    require(isinstance(events,list) and [e.get("kind") for e in events]==
            ["SaveRequested","ClipSaved","ReplaySaved","SavedFeedbackEvaluated"],
            "Missing, duplicate or out-of-order save callbacks")
    request,clip,replay,feedback=events
    require((receipt.mode,receipt.source,receipt.epoch)==(ready.mode,ready.source,ready.epoch) and
            ready.mode==MODES[route.name] and ready.source==route.source and
            observation.get("firstSourceId")==observation.get("lastSourceId")==observation.get("readySourceId"),
            "Save event source/epoch differs")
    action=request.get("actionId")
    require(isinstance(action,str) and bool(re.fullmatch(r"[a-f0-9]{32}",action)) and
            all(e.get("actionId")==action for e in events),"Save callback action differs")
    require(all(type(e.get("sequence")) is int and e["sequence"]>0 for e in events) and
            all(b["sequence"]>a["sequence"] for a,b in zip(events,events[1:])),
            "Stale callback sequence")
    require(request.get("via")==receipt.save_via==("global-hotkey" if route.hotkey else "native-ui") and
            request.get("epoch")==ready.epoch and request.get("singleOutstanding") is True,
            "Wrong or concurrent Save Clip request")
    for event in (clip,replay,feedback):
        require(Path(event.get("path",""))==receipt.clip and event.get("sha256")==receipt.original_sha256,
                "Save callback path/digest differs")
    require(clip.get("game")==replay.get("game")==observation.get("game"),"Saved game identity differs")
    fields=("sessionId","requestedSeconds","actualVideoSeconds","availableVideoSeconds",
            "firstFrameSeconds","lastFrameSeconds","firstSourceId","lastSourceId")
    require(all(k in replay and k in observation and replay[k]==observation[k] for k in fields),
            "ReplaySaved payload differs from production receipt")
    require(replay.get("scope")==expected_scope and observation.get("scope")==expected_scope,
            "Replay source differs from independently admitted target")
    # Native backend names, not descriptive SourceDescription (which is not
    # an exact process/window identity or reliable OBS discriminator).
    backend=expected_scope.get("backend")
    expected_flags={
        "desktop":(True,False,False,False),
        "auto-game":(False,True,False,False),
        "explicit-game":(False,True,False,False),
        "utility":(False,False,True,False),
        "discord":(False,False,False,True)}
    flags=expected_flags[route.name]
    require(tuple(expected_scope.get(k) for k in ("desktop","gameWindow","utilityWindow","discordWindow"))==flags
            and all(type(expected_scope.get(k)) is bool for k in ("desktop","gameWindow","utilityWindow","discordWindow")),
            "Mixed or wrong route scope flags")
    require(isinstance(expected_scope.get("displayIdentity"),str) and bool(expected_scope["displayIdentity"]),
            "Exact physical display identity required")
    owners=expected_scope.get("owners")
    require(isinstance(owners,list) and all(isinstance(o,dict) and
            set(o)=={"hwnd","pid","threadId","processCreated","imageSha256","displayIdentity"} and
            all(type(o[k]) is int and o[k]>0 for k in ("hwnd","pid","threadId","processCreated")) and
            isinstance(o["imageSha256"],str) and bool(re.fullmatch(r"[a-f0-9]{64}",o["imageSha256"])) and
            isinstance(o["displayIdentity"],str) and bool(o["displayIdentity"]) for o in owners)
            and len({o["hwnd"] for o in owners})==len(owners),"Exact owned window observations required")
    if owners:
        require(expected_scope["displayIdentity"] in {o["displayIdentity"] for o in owners},
                "Feedback display differs from admitted window group")
    if route.name=="desktop":
        require(backend=="MonitorOnlyDuplication" and not owners,
                "Wrong supported manual desktop backend/window scope")
    elif route.name=="discord":
        require(backend in ("GraphicsCapture","DiscordDwmMirror") and 1<=len(owners)<=8,"Wrong companion backend/owner group")
    else:
        require(len(owners)==1 and backend in (("GameWindowGraphics","ObsGame") if flags[1] else ("GameWindowGraphics",)),
                "Wrong game/utility backend/window scope")
    if flags[1]:require(bool(expected_scope.get("gameId")),"Exact game context identity required")
    try:captured=datetime.datetime.fromisoformat(replay["capturedAt"])
    except (KeyError,ValueError,TypeError):raise ValueError("Invalid capture UTC")
    require(captured.tzinfo is not None and captured.utcoffset()==datetime.timedelta(0),
            "Capture timestamp must be UTC")
    video=replay.get("videoOutput")
    require(isinstance(video,dict) and video.get("width")==decoded.get("width") and
            video.get("height")==decoded.get("height") and type(video.get("fps")) in (int,float) and
            math.isfinite(video["fps"]) and abs(video["fps"]-decoded["fps"])<=.5,
            "Replay output metadata differs")
    require(decoded.get("passed") is True and decoded.get("sha256","").lower()==receipt.original_sha256 and
            abs(decoded["duration"]-observation["actualVideoSeconds"])<=.25,
            "Decoded save does not match ReplaySaved")
    require(feedback.get("event")=="Saved" and feedback.get("origin")=="AppHost.OnReplaySaved" and
            type(feedback.get("bannerSelected")) is bool and type(feedback.get("imageSelected")) is bool and
            type(feedback.get("soundSelected")) is bool and type(feedback.get("windowsSelected")) is bool,
            "Missing actual feedback evaluation")
    return dict(actionId=action,callbacks=4,feedbackEvaluated=True,
                displayed=feedback.get("displayed") is True,
                scope="Normalized authenticated-adapter contract; feedback selection is not physical display proof")


def verify_route_audio(route,decoded,export_decoded,original_plan,export_plan):
    """Join independently specified audio plans to actual full-track decoder proof.
    The decoder (verify_file) establishes PCM, metadata and packet coverage;
    this join prevents reusing a valid decode for the wrong route/mute selection.
    """
    require(isinstance(original_plan,list) and isinstance(export_plan,list),"Explicit recording/export audio plans required")
    def bind(proof,plan):
        tracks=proof.get("tracks")
        require(proof.get("passed") is True and isinstance(tracks,list) and len(tracks)==len(plan),
                "Decoded audio stream count differs from route plan")
        for track,expected in zip(tracks,plan):
            require(all(track.get(k)==expected.get(k) for k in ("title","channels","layout","rate","default")),
                    "Decoded track order/metadata differs from route plan")
            tones=expected.get("tones")
            require(isinstance(tones,list) and len(tones)==expected["channels"] and
                    all(isinstance(ch,list) and set(ch)<=TONES for ch in tones),"Explicit fixture channel tones required")
            windows=track.get("windows")
            require(isinstance(windows,list) and windows,"Missing complete decoded PCM windows")
            for ch,values in enumerate(tones):
                rows=[w for w in windows if w.get("channel")==ch]
                require(rows and all(w.get("expected")==values for w in rows),
                        "Decoded channel isolation/mute plan differs")
            require({w.get("channel") for w in windows}==set(range(expected["channels"])),
                    "Unexpected decoded channels")
    bind(decoded,original_plan);bind(export_decoded,export_plan)
    if not route.tones:
        require(not original_plan and not export_plan,"Silent route must have zero audio streams")
        return dict(originalTracks=0,exportTracks=0,mutedTones=[])
    require(original_plan and original_plan[0]["title"]=="QuickClip Full Mix" and original_plan[0]["default"] is True
            and all(t["default"] is False for t in original_plan[1:]),"Missing unique default Full Mix")
    source=set(t for channel in original_plan[0]["tones"] for t in channel)
    require(source==set(route.tones) and all(set(t for ch in track["tones"] for t in ch)<=source
            for track in original_plan),"Full Mix does not match admitted source tones")
    require(len(export_plan)==1 and export_plan[0]["default"] is True,"Expected one mixed export audio stream")
    remaining=set(t for ch in export_plan[0]["tones"] for t in ch)
    require(remaining<=source,"Export has foreign fixture tones")
    return dict(originalTracks=len(original_plan),exportTracks=1,mutedTones=sorted(source-remaining))


def verify_live_publication(plan,route,ready,receipt,observation,db,events,expected_scope,
                            decoded,export_decoded,trim_oracle):
    """Join existing production receipt, callback and retained-media oracles.

    Clean gameplay/window route only; transition-specific content is verified
    separately by the existing OBS transition oracle. An authenticated driver
    must supply the actual snapshots and process observations; this is not an
    executable capture grant, nor proof of a visible banner or OS hotkey.
    """
    import sqlite3
    import uuid
    from contextlib import closing
    normalized=verify_publication_evidence(plan,route,ready,receipt,observation,db)
    feedback=verify_save_events(route,ready,receipt,observation,events,expected_scope,decoded)
    require(export_decoded.get("passed") is True and
            export_decoded.get("sha256","").lower()==receipt.export_sha256,
            "Decoded export digest differs")
    audio=verify_route_audio(route,decoded,export_decoded,observation.get("recordingAudioPlan"),
                             observation.get("exportAudioPlan"))
    edit=observation.get("editorTrim")
    require(isinstance(edit,dict) and set(edit)=={"startSeconds","durationSeconds"},
            "Actual Editor trim selection missing")
    trim=trim_oracle(decoded,export_decoded,edit["startSeconds"],edit["durationSeconds"])
    with closing(sqlite3.connect(contained(db,plan.profile).as_uri()+"?mode=ro",uri=True,timeout=3)) as conn:
        conn.execute("PRAGMA query_only=ON")
        rows=conn.execute("SELECT id,session_id,game_id,duration_ticks FROM clips WHERE path=? AND availability=0",
                          (str(receipt.clip),)).fetchall()
    require(len(rows)==1 and rows[0][1] is not None,"Recorded index session identity missing")
    row=rows[0]
    try:session=str(uuid.UUID(row[1]));gid=str(uuid.UUID(row[0]))
    except (ValueError,TypeError,AttributeError):raise ValueError("Invalid recorded index identity")
    require(gid==normalized["galleryId"] and session==normalized["sessionId"] and
            type(row[3]) is int and abs(row[3]/10_000_000-decoded["duration"])<=.25,
            "Recorded index session/ID/duration differs")
    if route.name in ("auto-game","explicit-game"):
        require(row[2]==expected_scope.get("gameId"),"Recorded index game ID differs")
    verify_receipt(plan,route,ready,receipt)
    return {**normalized,"feedback":feedback,"trimProof":trim,"recordedIndexSession":session,"audio":audio,"restartProcessVerified":False}


def recorded_index_snapshot(plan,db,expected_paths):
    """Read one consistent transaction over the exact disposable live index.
    expected_paths is the independently admitted inventory of available clips
    and digests; no enumeration of any other profile or private media.
    """
    import sqlite3
    from contextlib import closing
    db=contained(db,plan.profile)
    require(db==plan.profile/"local/library/clips.sqlite3" and db.is_file() and db.stat().st_nlink==1,
            "Wrong recorded index location")
    require(isinstance(expected_paths,dict) and 0<len(expected_paths)<=200,
            "Bounded exact clip inventory required")
    def identity(path):
        st=path.stat()
        require(st.st_ino>0,"Filesystem identity unavailable")
        return [st.st_dev,st.st_ino,getattr(st,"st_birthtime_ns",st.st_ctime_ns)]
    db_identity=identity(db)
    with closing(sqlite3.connect(db.as_uri()+"?mode=ro",uri=True,timeout=3)) as conn:
        conn.execute("PRAGMA query_only=ON")
        conn.execute("BEGIN")
        require(conn.execute("PRAGMA quick_check").fetchall()==[("ok",)] and
                not conn.execute("PRAGMA foreign_key_check").fetchall(),"Recorded index integrity differs")
        roots=conn.execute("SELECT id,path FROM roots").fetchall()
        require(len(roots)==1 and Path(roots[0][1])==plan.media,"Recorded index root differs")
        conn.row_factory=sqlite3.Row
        clips=[dict(r) for r in conn.execute("""SELECT id,root_id,path,file_id,created_ticks,modified_ticks,bytes,
                captured_ticks,captured_offset,date_source,duration_ticks,title,game,game_id,session_id,
                revision,favorite,hidden,new_seen,availability,legacy_metadata,title_edited,game_edited
                FROM clips ORDER BY id""")]
        require(len(clips)==len(expected_paths) and len({r["path"] for r in clips})==len(clips)
                and set(r["path"] for r in clips)==set(expected_paths),"Recorded index inventory differs")
        for r in clips:
            path=contained(Path(r["path"]),plan.media)
            st=path.stat();file_identity=identity(path)
            require(r["root_id"]==roots[0][0] and r["availability"]==0 and path.is_file() and
                    st.st_nlink==1 and st.st_size==r["bytes"] and
                    digest(path)==expected_paths[r["path"]],"Recorded index/media identity differs")
            after_stat=path.stat()
            require(file_identity==identity(path) and
                    (st.st_size,st.st_mtime_ns)==(after_stat.st_size,after_stat.st_mtime_ns),
                    "Recorded media changed during snapshot")
            r["sha256"]=expected_paths[r["path"]]
            r["fileStatIdentity"]=file_identity
            r["fileModifiedNs"]=st.st_mtime_ns
        relations={}
        queries={
            "folders":"SELECT m.clip_id,m.collection_id,c.name,c.game_id,c.color,c.folder_leaf FROM clip_collections m JOIN collections c ON c.id=m.collection_id ORDER BY m.clip_id,m.collection_id",
            "references":"SELECT m.clip_id,m.collection_id,c.name FROM clip_reference_collections m JOIN reference_collections c ON c.id=m.collection_id ORDER BY m.clip_id,m.collection_id",
            "tags":"SELECT m.clip_id,m.tag_id,t.name,t.game_id,t.color FROM clip_tags m JOIN tags t ON t.id=m.tag_id ORDER BY m.clip_id,m.tag_id",
            "bookmarks":"SELECT id,clip_id,offset_ticks,label,origin,session_id,captured_ticks,captured_offset FROM bookmarks ORDER BY clip_id,offset_ticks,id",
            "drafts":"SELECT file_id,created_ticks,modified_ticks,bytes,version,start,end,payload FROM edit_drafts ORDER BY file_id,created_ticks,modified_ticks,bytes"}
        for key,sql in queries.items():relations[key]=[list(r) for r in conn.execute(sql)]
    require(identity(db)==db_identity,"Index replaced during snapshot")
    return dict(database=str(db),databaseIdentity=db_identity,rootId=roots[0][0],profile=str(plan.profile),
                media=str(plan.media),clips=clips,**relations)


def verify_recorded_restart(plan,receipt,observation,expected_paths,before,after,processes,db,pin):
    """Join actual authenticated process observations and independent SQLite
    snapshots. No process launch or permission grant; caller must take before
    only after repair commits, and after after a real reopen/second clean exit.
    """
    import uuid
    require(isinstance(processes,list) and [x.get("kind") for x in processes]==
            ["first-open","first-exit","second-open","second-exit"],
            "Missing ordered actual process restart observations")
    first,exit1,second,exit2=processes
    require(all(isinstance(pin.get(k),str) and bool(re.fullmatch(r"[A-F0-9]{64}",pin[k]))
                for k in ("manifestSha256","launcherSha256")),"Exact reviewed restart package pin required")
    for launch,exit in ((first,exit1),(second,exit2)):
        require(launch.get("head")==plan.candidate_head==pin.get("head") and
                launch.get("manifestSha256")==pin.get("manifestSha256") and
                launch.get("launcherSha256")==pin.get("launcherSha256") and
                launch.get("profile")==str(plan.profile) and launch.get("media")==str(plan.media) and
                launch.get("database")==str(db) and launch.get("runtimeExclusive") is True and
                type(launch.get("pid")) is int and launch["pid"]>0 and
                type(launch.get("startTicks")) is int and launch["startTicks"]>0 and
                exit.get("pid")==launch["pid"] and exit.get("startTicks")==launch["startTicks"] and
                exit.get("exitCode")==0 and exit.get("graceful") is True and
                type(exit.get("exitTicks")) is int and exit["exitTicks"]>=launch["startTicks"],
                "Restart process/pin/profile/exit identity differs")
    require(first["pid"]!=second["pid"] and first["startTicks"]<=exit1["exitTicks"]<second["startTicks"],
            "Restart did not exit before new process incarnation")
    for launch in (first,second):
        require(launch.get("galleryId")==receipt.gallery_id and launch.get("sourceSha256")==receipt.original_sha256,
                "Reopened actual Gallery/source identity differs")
    require(expected_paths.get(str(receipt.clip))==receipt.original_sha256 and
            expected_paths.get(str(receipt.exported))==receipt.export_sha256,
            "Restart inventory differs from published original/export")
    require(before==after==recorded_index_snapshot(plan,db,expected_paths),
            "Restart changed committed recorded index, metadata, seen state, membership, draft or media")
    match=[r for r in after["clips"] if Path(r["path"])==receipt.clip]
    require(len(match)==1,"Recorded clip missing after restart")
    row=match[0]
    def guid(value):
        try:return str(uuid.UUID(value))
        except (ValueError,TypeError,AttributeError):raise ValueError("Invalid recorded restart identity")
    require(guid(row["id"])==guid(receipt.gallery_id) and
            guid(row["session_id"])==guid(observation.get("sessionId"))!=str(uuid.UUID(int=0)) and
            "gameId" in observation and row["game_id"]==observation["gameId"] and
            row["game"]==observation.get("game") and row["title"]==observation.get("recordedTitle") and
            type(observation.get("dateSource")) is int and row["date_source"]==observation["dateSource"] and
            type(observation.get("capturedTicks")) is int and row["captured_ticks"]==observation["capturedTicks"] and
            type(observation.get("capturedOffset")) is int and row["captured_offset"]==observation["capturedOffset"] and
            type(row["duration_ticks"]) is int and abs(row["duration_ticks"]/10_000_000-observation["actualVideoSeconds"])<=.25,
            "Recorded session/game/capture-time/duration metadata differs")
    require("recordedCollectionId" in observation,"Expected recorded destination identity missing")
    folders=[guid(r[1]) for r in after["folders"] if r[0]==row["id"]]
    wanted=observation["recordedCollectionId"]
    require(folders==([] if wanted is None else [guid(wanted)]),"Recorded game-local destination differs")
    return dict(firstPid=first["pid"],secondPid=second["pid"],galleryId=row["id"],
                sessionId=row["session_id"],oldMediaPreserved=len(after["clips"])-1,
                scope="Independent committed SQLite/media comparison and normalized authenticated process observations")


def verify_source_loss_save(plan, before_paths, before_index, after_index, events, *, lost_epoch, lost_source):
    """After an acknowledged loss, no replacement authorized and no outstanding save.
    Snapshot only exact owned media and index IDs/paths; caller obtains real states.
    """
    require(isinstance(events,list) and [e.get("kind") for e in events]==
            ["SourceLost","SaveRequested","SaveRefused"],"Source loss/refusal sequence differs")
    loss,request,refusal=events
    require(loss.get("epoch")==lost_epoch and loss.get("sourceId")==lost_source and
            loss.get("replacementAuthorized") is False and loss.get("outstandingSave") is False and
            request.get("epoch")==lost_epoch and request.get("actionId")==refusal.get("actionId") and
            request.get("actionId") and refusal.get("published") is False and refusal.get("reason") in
            ("inactive","source-lost","not-ready"),"Source loss save was not refused")
    require(all(type(e.get("sequence")) is int and e["sequence"]>0 for e in events) and
            all(b["sequence"]>a["sequence"] for a,b in zip(events,events[1:])),
            "Stale loss/refusal observations")
    require(before_index==after_index,"Source loss changed index")
    actual={}
    for file in plan.media.rglob("*"):
        contained(file,plan.media)
        if file.is_file():actual[str(file)]=digest(file)
    require(actual==before_paths,"Source loss changed published media")
    return dict(refused=True,mediaUnchanged=True,indexUnchanged=True,
                scope="Normalized source-loss evidence, not authenticated by this function")


@dataclass(frozen=True)
class ObsTargetIdentity:
    """Normalized independent broker observation, NOT an isolation capability."""
    source: SourceIdentity
    process_created: int  # Windows FILETIME, not DateTime.Ticks
    thread_id: int
    thread_created: int
    class_atom: int
    display_device: str
    display_identity: str


def verify_obs_target(expected, observed, root):
    require(isinstance(expected,ObsTargetIdentity) and isinstance(observed,ObsTargetIdentity),
            "Missing exact OBS window incarnation")
    verify_source_identity(expected.source,observed.source,root)
    require(expected==observed,"OBS target incarnation or authorized display drift")
    require(all(type(x) is int and x>0 for x in
        (observed.process_created,observed.thread_id,observed.thread_created,observed.class_atom))
        and observed.process_created==observed.source.start_ticks-504911232000000000
        and observed.process_created<=observed.thread_created and observed.class_atom<=65535
        and isinstance(observed.display_device,str) and bool(observed.display_device.strip())
        and isinstance(observed.display_identity,str) and bool(observed.display_identity.strip()),
        "Invalid OBS process/thread FILETIME or display identity")


def verify_obs_transition_evidence(expected, observations, root, denied_output, media_root):
    """Join real adapter observations; this validates shape/continuity, never grants capture.

    Native ReplayPosition session/source/frameUs and sourceStartUs are distinct
    from managed Recorder ready epoch/session GUID. Do not synthesize either.
    State observations are on the same recorder clock as the saved interval.
    """
    require(isinstance(observations,list) and len(observations)==4,
            "Exact ready/minimized/restored/revoked observation sequence required")
    require([r.get("state") for r in observations]==["ready","minimized","restored","revoked"],
            "OBS state order differs")
    require(all(r.get("backend")=="ObsGame" for r in observations),"Wrong backend or fallback")
    for row in observations[:3]:
        verify_obs_target(expected,row.get("target"),root)
        require(row.get("sourceLost") is False and row.get("hostTargetHeld") is True,
                "Unexpected OBS source loss or unacknowledged exact target")
        require(all(type(row.get(k)) is int and row[k]>0 for k in ("hostPid","targetSequence","textureHandle"))
                and row["textureHandle"]<4294967295 and row["hostPid"]!=expected.source.pid,
                "Missing exact host target/texture receipt")
        require(all(type(row.get(k)) is int and row[k]>=0 for k in
                    ("nativeSession","sourceId","sourceStartUs","frameUs","observedUs")),
                "Missing native replay clock")
        require(row["nativeSession"]>0 and row["sourceId"]>0 and
                row["sourceStartUs"]<=row["frameUs"]<=row["observedUs"],
                "Invalid native replay interval")
    first,mini,restored,revoked=observations
    for row in (mini,restored):
        require(all(row[k]==first[k] for k in ("nativeSession","sourceId","sourceStartUs","hostPid","targetSequence","textureHandle")),
                "OBS replay epoch or host target changed across minimize/restore")
    require(all(b["frameUs"]-a["frameUs"]>=500000 and b["observedUs"]>a["observedUs"]
                for a,b in ((first,mini),(mini,restored))),
            "OBS frame clock did not advance")
    require(revoked.get("sourceLost") is True and revoked.get("saveRejected") is True and
            revoked.get("hostTargetHeld") is False and revoked.get("hostPid")==first["hostPid"] and
            revoked.get("targetSequence")==first["targetSequence"] and
            type(revoked.get("observedUs")) is int and revoked["observedUs"]>restored["observedUs"] and
            revoked["observedUs"]-restored["observedUs"]<=30_000_000,
            "Revoked source/save terminal refusal missing")
    # This is a fresh named output in the owned directory; do not resolve/open
    # an existing denied output (including a dangling link).
    denied_output=Path(denied_output);media_root=Path(media_root)
    require(denied_output.parent==media_root and denied_output.name=="must-not-save.mkv",
            "Unexpected revoked-save destination")
    contained(media_root,media_root.parent)
    require(not denied_output.exists() and not denied_output.is_symlink(),
            "Revoked save created an output")
    return dict(nativeSession=first["nativeSession"],sourceId=first["sourceId"],
                sourceStartUs=first["sourceStartUs"],readyFrameUs=first["frameUs"],
                minimizedFrameUs=mini["frameUs"],restoredFrameUs=restored["frameUs"],
                revokedObservedUs=revoked["observedUs"],marker=expected.source.marker,
                scope="Normalized OBS transition evidence only; authenticated acquisition required")


def verify_obs_published_media(plan,route,ready,receipt,observation,db,transition,decoded,export_decoded,
                               *,require_transition,trim_oracle):
    """Join production publication/index identity to independently decoded bytes.
    Raw CaptureEngine.Save smoke cannot satisfy the publication contract.
    """
    require(route.name in ("auto-game","explicit-game") and observation.get("backend")=="ObsGame",
            "Expected ordinary OBS game publication, no fallback")
    require(observation.get("nativeSession")==transition["nativeSession"] and
            observation.get("readySourceId")==transition["sourceId"],
            "Publication does not belong to OBS replay source")
    normalized=verify_publication_evidence(plan,route,ready,receipt,observation,db)
    require(decoded.get("passed") is True and export_decoded.get("passed") is True and
            decoded.get("sha256","").lower()==receipt.original_sha256 and
            export_decoded.get("sha256","").lower()==receipt.export_sha256,
            "Decoded original/export digest differs from actual publication")
    require(decoded.get("sourceCode")==export_decoded.get("sourceCode")==transition["marker"],
            "Decoded target marker differs from admitted source")
    require(abs(decoded["duration"]-observation["actualVideoSeconds"])<=.25,
            "Decoded duration differs from actual recorder receipt")
    # Native frame clock positions acknowledge states. A production adapter
    # must emit actual state-edge clock observations separately; never infer
    # exact onset from the later polling sample.
    require(type(require_transition) is bool and (decoded.get("obsTransition") is not None)==require_transition,
            "Expected clean or transition replay differs")
    if require_transition:
        edges=observation.get("obsEdges")
        require(isinstance(edges,dict) and set(edges)=={"minimizedAtUs","restoredAtUs","firstFrameUs"},
                "Actual transition edge clock missing")
        require(all(type(v) is int and v>=0 for v in edges.values()) and
            abs(edges["firstFrameUs"]/1e6-normalized["firstFrameSeconds"])<=.001 and
            edges["firstFrameUs"]<edges["minimizedAtUs"]<=transition["minimizedFrameUs"] and
            edges["minimizedAtUs"]<edges["restoredAtUs"]<=transition["restoredFrameUs"],
            "OBS edge/source clock mismatch")
        for key,field in (("minimizedAtUs","minimizedAt"),("restoredAtUs","restoredAt")):
            require(abs((edges[key]-edges["firstFrameUs"])/1e6-decoded["obsTransition"][field])<=.001,
                    "Decoded transition interval differs from recorder clock")
    # For the first full production UI journey use a clean gameplay save,
    # not a placeholder-spanning trim. A separate transition save verifies
    # the minimize/restore interval. Never silently skip the actual Editor trim.
    trim=None
    if not require_transition:
        edit=observation.get("editorTrim")
        require(isinstance(edit,dict) and set(edit)=={"startSeconds","durationSeconds"},
                "Actual Editor trim selection missing")
        trim=trim_oracle(decoded,export_decoded,edit["startSeconds"],edit["durationSeconds"])
    return {**normalized,"nativeSession":transition["nativeSession"],"sourceCode":transition["marker"],
            "originalSha256":receipt.original_sha256,"exportSha256":receipt.export_sha256,
            "trimProof":trim}


def verify_staged_obs_package(package, head, manifest_sha, strict_receipt, strict_log):
    """Read-only Main owner-preview layout; no ordinary QA package fabrication.
    Inventory, exact shared pin and strict receipt are prerequisites, not permission.
    """
    import json
    import subprocess
    import candidate_pin as pin
    package=pin.contained(package,pin.EVIDENCE)
    mf=pin.contained(package/"manifest.json",package)
    require(re.fullmatch(r"[A-F0-9]{64}",manifest_sha) and pin.sha(mf)==manifest_sha,
            "Staged OBS manifest pin drift")
    m=json.loads(mf.read_text(encoding="utf-8-sig"))
    receipt=json.loads(pin.contained(strict_receipt,pin.EVIDENCE).read_text(encoding="utf-8-sig"))
    require(m.get("head")==receipt.get("head")==head and m.get("qualification")==receipt and
            receipt.get("sharedAdvanced") is True and all(type(receipt.get(k)) is int and receipt[k]==0
                for k in ("strictExit","qaExit","captureExit")),"Exact OBS candidate strict receipt differs")
    shared=pin.contained(pin.ROOT/"3. Branches/muninn-next",pin.ROOT/"3. Branches")
    def git(*args):return subprocess.check_output(["git","-C",str(shared),*args],text=True).strip()
    require(git("branch","--show-current")=="integration/muninn-next" and git("rev-parse","HEAD")==head
            and not git("status","--porcelain"),"Shared integrated checkout not exact and clean")
    log=pin.contained(strict_log,pin.EVIDENCE)
    require(pin.sha(log)==receipt["testLogSha256"],"Strict log hash drift")
    raw=log.read_bytes()
    text=raw.decode("utf-16" if raw[:2] in (b"\xff\xfe",b"\xfe\xff") else "utf-8-sig")
    summaries=re.findall(r"Failed:\s*(\d+),\s*Passed:\s*(\d+),\s*Skipped:\s*(\d+),\s*Total:\s*(\d+)",text)
    require(len(summaries)==1,"Exact strict summary required")
    failed,passed,skipped,total=map(int,summaries[0])
    require(failed==0 and passed>=2408 and skipped==56 and total==passed+skipped,"Strict OBS baseline regression gate differs")
    require(m.get("obsHookEnabled") is False and m.get("obsRuntimeFiles")==120 and m.get("obsHostFiles")==4,
            "Unexpected OBS runtime or enabled hook")
    launcher=pin.contained(package/"Launch-Owner-Capture-Smoke.ps1",package)
    require(pin.sha(launcher)==m["launcherSha256"] and "QUICKCLIP_OBS_TRIAL='0'" in
            launcher.read_text(encoding="utf-8-sig"),"Hook-off launcher pin differs")
    rows=m["files"]
    paths={}
    for row in rows:
        rel=row["path"].replace(chr(92),"/")
        require(rel not in paths and not Path(rel).is_absolute() and ".." not in Path(rel).parts,"Unsafe or duplicate staged path")
        file=pin.contained(package/"bin"/rel,package/"bin")
        require(file.is_file() and file.stat().st_nlink==1 and file.stat().st_size==row["bytes"] and
                pin.sha(file)==row["sha256"],"Staged binary pin drift: "+rel)
        paths[rel]=row["sha256"]
    actual=set()
    for f in (package/"bin").rglob("*"):
        pin.contained(f,package/"bin")
        if f.is_file():actual.add(f.relative_to(package/"bin").as_posix())
    require(set(paths)==actual and len([p for p in paths if p.startswith("obs-trial/runtime/")])==120 and
            len([p for p in paths if p.startswith("obs-trial/host/")])==4,"Staged OBS inventory differs")
    return dict(head=head,manifestSha256=manifest_sha,passed=passed,skipped=skipped,
                files=len(paths),runtimeFiles=120,hostFiles=4,hookEnabled=False,
                ffmpegSha256=paths["ffmpeg/ffmpeg.exe"],ffprobeSha256=paths["ffmpeg/ffprobe.exe"],
                scope="Read-only staged package inventory; no OBS launch or capture")


def preflight(plan_path, candidate_path, strict_log, obs_manifest_sha=None, obs_receipt=None):
    """Executable preflight. No live broker is configured in this source revision.

    Validate exact candidate and fresh session scope, then refuse. Never acquire
    a process, launch a window, enable capture, or accept a supplied isolation
    assertion. Real broker implementation is an explicit future dependency.
    """
    import json
    import sys
    native=Path(__file__).resolve().parents[1]/"native-e2e"
    sys.path.insert(0,str(native))
    import candidate_pin as pin
    import reviewed_candidate
    doc=json.loads(pin.contained(plan_path,pin.EVIDENCE).read_text(encoding="utf-8-sig"))
    require(set(doc)=={"sessionId","candidateHead","profile","media","evidence","routes"},
            "Unknown plan fields; plan is not authorization")
    routes=[]
    for item in doc["routes"]:
        require(set(item)=={"name","source","tones","seconds","hotkey"},"Invalid route fields")
        routes.append(Route(item["name"],item["source"],tuple(item["tones"]),item["seconds"],item["hotkey"]))
    plan=Plan(pin.ROOT,doc["sessionId"],doc["candidateHead"],Path(doc["profile"]),
              Path(doc["media"]),Path(doc["evidence"]),tuple(routes))
    plan.validate()
    require(all(r.name!="desktop" for r in plan.routes),"Desktop duplication is outside this isolated window test scope")
    if obs_manifest_sha is not None or obs_receipt is not None:
        require(obs_manifest_sha is not None and obs_receipt is not None,"Both OBS manifest and strict receipt required")
        require(all(r.name in ("auto-game","explicit-game") for r in plan.routes),"Only OBS game routes belong to this staged preflight")
        verify_staged_obs_package(candidate_path,plan.candidate_head,obs_manifest_sha,obs_receipt,strict_log)
        raise PermissionError("OBS hook refused: verified staged payload is hook-off; authenticated isolated broker and private hook-effect containment unavailable")
    _,package,info=pin.load(candidate_path)
    reviewed_candidate.verify_review(plan.candidate_head,info,package,strict_log)
    # Never treat this positive pin check as authority to start. The existing
    # exclusive RuntimeAdmission handle must be obtained by the real C# broker
    # and retained across all operations and cleanup. No Python fake lease.
    raise PermissionError("Live capture refused: authenticated isolated desktop/audio broker, actual exclusive RuntimeAdmission handle and production capture seam unavailable")


if __name__=="__main__":
    import argparse
    import json
    parser=argparse.ArgumentParser(description="Fail-closed capture-session preflight; no live launch")
    parser.add_argument("--preflight",type=Path,required=True)
    parser.add_argument("--candidate",type=Path,required=True)
    parser.add_argument("--strict-log",type=Path,required=True)
    parser.add_argument("--obs-manifest-sha")
    parser.add_argument("--obs-strict-receipt",type=Path)
    args=parser.parse_args()
    try:preflight(args.preflight,args.candidate,args.strict_log,args.obs_manifest_sha,args.obs_strict_receipt)
    except Exception as ex:
        print(json.dumps(dict(admitted=False,spawned=0,capture=False,error=str(ex))))
        raise SystemExit(1)
    raise SystemExit(1)
