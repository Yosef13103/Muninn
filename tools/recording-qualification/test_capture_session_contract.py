"""Inert contract tests, not recording qualification."""
import contextlib
import tempfile
import unittest
from pathlib import Path
from dataclasses import replace
from capture_session_contract import Plan, Route, Ready, Receipt, digest, supervise


class TestContract(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="capture-contract-")
        self.addCleanup(self.temp.cleanup)
        root = Path(self.temp.name).resolve()
        sid = "a" * 32
        base = root / "5. Data" / "Fixtures" / ("capture-" + sid)
        evidence = root / "7. Evidence" / ("capture-" + sid)
        for path in (base / "profile", base / "media", evidence):
            path.mkdir(parents=True)
        self.plan = Plan(root, sid, "b" * 40, base / "profile", base / "media", evidence,
                         (Route("utility", "fixture-window", (440,), 5),
                          Route("desktop", "fixture-display", (880,), 5, True)))
        self.events = []
        self.epoch = 0
        self.fail_phase = None
        self.bad_epoch = False
        self.corrupt = False
        self.reuse = False

    @contextlib.contextmanager
    def acquire(self, plan):
        self.events.append("acquire")
        try:
            yield self
        finally:
            self.events.append("release")

    def require_current(self, route, phase):
        self.events.append(phase)
        if phase == self.fail_phase:
            raise PermissionError("synthetic lease revoked")

    def prepare(self, plan, route, lease):
        self.events.append("prepared")

    def wait_ready(self, plan, route, lease):
        self.epoch += 1
        mode = {"utility": "Utility", "desktop": "ManualDesktop"}[route.name]
        return Ready(mode, route.source, 1 if self.bad_epoch else self.epoch)

    def save_index_edit_export(self, plan, route, ready, lease):
        self.events.append("saved")
        name = "reuse" if self.reuse else route.name
        clip = plan.media / (name + "-inert.bin")
        exported = plan.media / (name + "-derivative.bin")
        clip.write_bytes(b"INERT CONTRACT ORIGINAL")
        exported.write_bytes(b"INERT CONTRACT DERIVATIVE")
        return Receipt(ready.mode, ready.source, ready.epoch, clip, digest(clip), route.name,
                       digest(clip), exported, digest(exported), "global-hotkey" if route.hotkey else "native-ui")

    def verify_decoded_media(self, plan, route, receipt, lease):
        self.events.append("fake-oracle")
        if self.corrupt:
            receipt.clip.write_bytes(b"changed")

    def stop_and_verify(self, plan, route, lease):
        self.events.append("stopped")

    def cleanup_owned(self, plan):
        self.events.append("cleanup")

    def test_order_and_single_lease(self):
        receipts = supervise(self.plan, self.acquire, self)
        self.assertEqual([r.epoch for r in receipts], [1, 2])
        self.assertEqual(self.events.count("acquire"), 1)
        self.assertEqual(self.events.count("stopped"), 2)
        self.assertEqual(self.events[-2:], ["cleanup", "release"])

    def test_no_authorization_no_actions(self):
        @contextlib.contextmanager
        def denied(plan):
            raise PermissionError("no verified isolated lease")
            yield
        with self.assertRaises(PermissionError):
            supervise(self.plan, denied, self)
        self.assertEqual(self.events, [])

    def test_lost_lease_before_save_stops_owned_only(self):
        self.fail_phase = "save"
        with self.assertRaises(PermissionError):
            supervise(self.plan, self.acquire, self)
        self.assertNotIn("saved", self.events)
        self.assertEqual(self.events[-2:], ["cleanup", "release"])

    def test_reused_epoch_refused(self):
        self.bad_epoch = True
        with self.assertRaisesRegex(ValueError, "stale"):
            supervise(self.plan, self.acquire, self)
        self.assertEqual(self.events.count("saved"), 1)
        self.assertEqual(self.events[-2:], ["cleanup", "release"])

    def test_media_mutation_refused(self):
        self.corrupt = True
        with self.assertRaisesRegex(ValueError, "Original"):
            supervise(self.plan, self.acquire, self)
        self.assertEqual(self.events[-2:], ["cleanup", "release"])

    def test_reused_media_path_refused(self):
        self.reuse = True
        with self.assertRaisesRegex(ValueError, "Reused route"):
            supervise(self.plan, self.acquire, self)
        self.assertEqual(self.events[-2:], ["cleanup", "release"])

    def test_invalid_paths_and_source_prevent_admission(self):
        for plan in (replace(self.plan, media=self.plan.profile),
                     replace(self.plan, routes=(Route("utility", "owner-app", (440,), 5),)),
                     replace(self.plan, routes=(Route("utility", "fixture-a", (440, 440), 5),))):
            with self.assertRaises(ValueError):
                supervise(plan, self.acquire, self)
        self.assertEqual(self.events, [])

    def test_source_identity_and_pin_drift(self):
        from capture_session_contract import SourceIdentity, verify_source_identity
        image=self.plan.media/"fixture.exe";image.write_bytes(b"INERT fixture image")
        source=SourceIdentity(7,200,image,digest(image),3,100,2,900,1707)
        verify_source_identity(source,source,self.plan.media)
        for field,value in (("pid",8),("start_ticks",201),("parent_pid",4),
                            ("parent_start_ticks",101),("os_session",3),("hwnd",901),("marker",1708)):
            with self.subTest(field=field),self.assertRaises(ValueError):
                verify_source_identity(source,replace(source,**{field:value}),self.plan.media)
        image.write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError,"pin drift"):
            verify_source_identity(source,source,self.plan.media)

    def test_normalized_publication_evidence_and_retained_index(self):
        import sqlite3
        from contextlib import closing
        from capture_session_contract import verify_publication_evidence
        route=self.plan.routes[0]
        ready=Ready("Utility",route.source,1)
        clip=self.plan.media/"saved.mkv";clip.write_bytes(b"INERT ORIGINAL")
        export=self.plan.media/"export.mp4";export.write_bytes(b"INERT EXPORT")
        gid="12345678-1234-1234-1234-123456789abc"
        receipt=Receipt(ready.mode,ready.source,1,clip,digest(clip),gid,digest(clip),export,digest(export),"native-ui")
        row=dict(galleryId=gid,sha256=digest(clip))
        data=dict(sessionId="87654321-4321-4321-4321-cba987654321",mode=ready.mode,source=ready.source,
                  epoch=1,firstSourceId=7,lastSourceId=7,readySourceId=7,requestedSeconds=5,
                  firstFrameSeconds=2,lastFrameSeconds=7,actualVideoSeconds=5,availableVideoSeconds=8,
                  publication=row,watch=row,editor=row,restart=row,exportSha256=digest(export),
                  captureStopped=True,cleanupVerified=True)
        db=self.plan.profile/"index.sqlite3"
        with closing(sqlite3.connect(db)) as conn:
            conn.executescript("CREATE TABLE roots(path TEXT); CREATE TABLE clips(id TEXT,path TEXT,bytes INTEGER,availability INTEGER);")
            conn.execute("INSERT INTO roots VALUES(?)",(str(self.plan.media),))
            conn.executemany("INSERT INTO clips VALUES(?,?,?,0)",[(gid,str(clip),clip.stat().st_size),
                ("11111111-1111-1111-1111-111111111111",str(export),export.stat().st_size)])
            conn.commit()
        self.assertEqual(verify_publication_evidence(self.plan,route,ready,receipt,data,db)["galleryId"],gid)
        for field,value in (("lastSourceId",8),("epoch",2),("lastFrameSeconds",1),("requestedSeconds",10),
                           ("actualVideoSeconds",float("nan")),("restart",dict(galleryId=gid,sha256="bad")),
                           ("captureStopped",False),("cleanupVerified",False)):
            with self.subTest(field=field),self.assertRaises(ValueError):
                verify_publication_evidence(self.plan,route,ready,receipt,{**data,field:value},db)
        with closing(sqlite3.connect(db)) as conn:
            conn.execute("UPDATE clips SET availability=1 WHERE id=?",(gid,));conn.commit()
        with self.assertRaisesRegex(ValueError,"not indexed"):
            verify_publication_evidence(self.plan,route,ready,receipt,data,db)

    def test_two_save_interval_and_identity_contract(self):
        from capture_session_contract import verify_replay_pair
        first=dict(sessionId="session",sourceId=7,galleryId="a",firstFrameSeconds=2,lastFrameSeconds=7,
                   epoch=1,clipPath="first.mkv",originalSha256="a")
        second=dict(sessionId="session",sourceId=7,galleryId="b",firstFrameSeconds=4,lastFrameSeconds=9,
                    epoch=1,clipPath="second.mkv",originalSha256="b")
        media=dict(duration=5,passed=True,sha256="A")
        second_media=dict(duration=5,passed=True,sha256="B")
        def oracle(a,b,offset):
            self.assertEqual(offset,2)
            return "inert oracle"
        self.assertEqual(verify_replay_pair(first,second,media,second_media,oracle),"inert oracle")
        for mutation in (dict(sessionId="foreign"),dict(sourceId=8),dict(galleryId="a"),
                         dict(firstFrameSeconds=7,lastFrameSeconds=12),dict(lastFrameSeconds=6),
                         dict(lastFrameSeconds=10),dict(epoch=2),dict(clipPath="first.mkv"),
                         dict(originalSha256="a"),dict(originalSha256="wrong")):
            with self.subTest(mutation=mutation),self.assertRaises(ValueError):
                verify_replay_pair(first,{**second,**mutation},media,second_media,oracle)

    def test_obs_target_transition_and_revocation_receipts(self):
        from capture_session_contract import SourceIdentity, ObsTargetIdentity, verify_obs_transition_evidence
        image=self.plan.media/"fixture.exe";image.write_bytes(b"INERT source")
        start=639316458797884687
        source=SourceIdentity(7,start,image,digest(image),3,start-1000,2,900,1708)
        expected=ObsTargetIdentity(source,start-504911232000000000,11,start-504911232000000000+100,42,"DISPLAY-FIXTURE","fixture-id")
        ready=dict(state="ready",backend="ObsGame",target=expected,sourceLost=False,hostTargetHeld=True,
                   hostPid=20,targetSequence=1,textureHandle=50,nativeSession=1,sourceId=7,
                   sourceStartUs=1000,frameUs=1000000,observedUs=1001000)
        mini={**ready,"state":"minimized","frameUs":2000000,"observedUs":2001000}
        restore={**ready,"state":"restored","frameUs":4000000,"observedUs":4001000}
        revoke=dict(state="revoked",backend="ObsGame",sourceLost=True,saveRejected=True,
                    hostTargetHeld=False,hostPid=20,targetSequence=1,observedUs=5000000)
        denied=self.plan.media/"must-not-save.mkv"
        rows=[ready,mini,restore,revoke]
        def check(values):return verify_obs_transition_evidence(expected,values,self.plan.media,denied,self.plan.media)
        self.assertEqual(check(rows)["restoredFrameUs"],4000000)
        for mutation in (
            {**mini,"target":replace(expected,thread_id=12)},
            {**mini,"target":replace(expected,thread_created=expected.thread_created+1)},
            {**mini,"target":replace(expected,class_atom=43)},
            {**mini,"target":replace(expected,process_created=expected.process_created+1)},
            {**mini,"target":replace(expected,display_identity="other")},
            {**mini,"target":replace(expected,source=replace(source,hwnd=901))},
            {**mini,"nativeSession":2},{**mini,"sourceId":8},{**mini,"sourceStartUs":2000},
            {**mini,"hostPid":21},{**mini,"targetSequence":2},{**mini,"textureHandle":51},
            {**mini,"backend":"DesktopDuplication"},{**mini,"hostTargetHeld":False},
            {**mini,"frameUs":1000001},{**mini,"sourceLost":True}):
            with self.subTest(mutation=mutation),self.assertRaises(ValueError):
                check([ready,mutation,restore,revoke])
        for bad in ({**revoke,"saveRejected":False},{**revoke,"sourceLost":False},
                    {**revoke,"hostTargetHeld":True},{**revoke,"observedUs":3000000}):
            with self.subTest(bad=bad),self.assertRaises(ValueError):
                check([ready,mini,restore,bad])
        denied.write_bytes(b"unexpected revoked output")
        with self.assertRaisesRegex(ValueError,"created an output"):check(rows)

    def test_obs_publication_and_decoded_receipts_join(self):
        from capture_session_contract import verify_obs_published_media, verify_replay_pair
        import sqlite3
        from contextlib import closing
        route=Route("explicit-game","fixture-game",(),5)
        ready=Ready("GameTriggered",route.source,3)
        clip=self.plan.media/"obs.mkv";clip.write_bytes(b"INERT original")
        export=self.plan.media/"trim.mp4";export.write_bytes(b"INERT derivative")
        gid="12345678-1234-1234-1234-123456789abc"
        receipt=Receipt(ready.mode,ready.source,ready.epoch,clip,digest(clip),gid,digest(clip),export,digest(export),"native-ui")
        row=dict(galleryId=gid,sha256=digest(clip))
        obs=dict(sessionId="87654321-4321-4321-4321-cba987654321",mode=ready.mode,source=ready.source,
                 epoch=3,backend="ObsGame",nativeSession=4,firstSourceId=7,lastSourceId=7,readySourceId=7,
                 requestedSeconds=5,firstFrameSeconds=2,lastFrameSeconds=7,actualVideoSeconds=5,availableVideoSeconds=8,
                 publication=row,watch=row,editor=row,restart=row,exportSha256=digest(export),captureStopped=True,
                 cleanupVerified=True,editorTrim=dict(startSeconds=1,durationSeconds=3))
        trans=dict(nativeSession=4,sourceId=7,marker=1708,minimizedFrameUs=4000000,restoredFrameUs=6000000)
        media=dict(passed=True,sha256=digest(clip).upper(),duration=5,sourceCode=1708)
        derivative=dict(passed=True,sha256=digest(export).upper(),duration=3,sourceCode=1708)
        db=self.plan.profile/"index.sqlite3"
        with closing(sqlite3.connect(db)) as conn:
            conn.executescript("CREATE TABLE roots(path TEXT); CREATE TABLE clips(id TEXT,path TEXT,bytes INTEGER,availability INTEGER);")
            conn.execute("INSERT INTO roots VALUES(?)",(str(self.plan.media),))
            conn.executemany("INSERT INTO clips VALUES(?,?,?,0)",[(gid,str(clip),clip.stat().st_size),
                ("11111111-1111-1111-1111-111111111111",str(export),export.stat().st_size)])
            conn.commit()
        def trim(a,b,start,duration):
            self.assertEqual((a,b,start,duration),(media,derivative,1,3))
            return "INERT trim oracle"
        def check(data=obs,content=media,output=derivative,require_transition=False):
            return verify_obs_published_media(self.plan,route,ready,receipt,data,db,trans,content,output,
                require_transition=require_transition,trim_oracle=trim)
        good=check()
        self.assertEqual(good["trimProof"],"INERT trim oracle")
        for data in ({**obs,"nativeSession":9},{**obs,"backend":"DesktopDuplication"},
                     {**obs,"editorTrim":None},{**obs,"restart":{**row,"sha256":"wrong"}}):
            with self.subTest(data=data),self.assertRaises(ValueError):check(data)
        for content in ({**media,"sha256":"wrong"},{**media,"sourceCode":1709},{**media,"duration":2},
                        {**media,"obsTransition":{}}):
            with self.subTest(content=content),self.assertRaises(ValueError):check(content=content)
        with self.assertRaisesRegex(ValueError,"digest"):check(output={**derivative,"sha256":"wrong"})
        marked={**media,"obsTransition":{"minimizedAt":1.5,"restoredAt":3.5}}
        with self.assertRaisesRegex(ValueError,"edge clock"):check(content=marked,require_transition=True)
        edges=dict(firstFrameUs=2000000,minimizedAtUs=3500000,restoredAtUs=5500000)
        self.assertIsNone(check({**obs,"obsEdges":edges},marked,require_transition=True)["trimProof"])
        with self.assertRaisesRegex(ValueError,"interval"):
            check({**obs,"obsEdges":{**edges,"restoredAtUs":5400000}},marked,require_transition=True)
        second={**good,"galleryId":"second","firstFrameSeconds":4,"lastFrameSeconds":9,
                "clipPath":str(self.plan.media/"second.mkv"),"originalSha256":"second"}
        second_media={**media,"sha256":"second"}
        self.assertEqual(verify_replay_pair(good,second,media,second_media,lambda a,b,offset:offset),2)
        for bad in ({**second,"nativeSession":9},{**second,"originalSha256":"wrong"},{**second,"sourceCode":1709}):
            with self.subTest(bad=bad),self.assertRaises(ValueError):
                verify_replay_pair(good,bad,media,second_media,lambda a,b,offset:offset)

    def test_save_callback_route_and_feedback_provenance(self):
        from capture_session_contract import verify_save_events
        route=Route("utility","fixture-window",(),5)
        ready=Ready("Utility",route.source,3)
        clip=self.plan.media/"saved.mp4";clip.write_bytes(b"INERT saved")
        export=self.plan.media/"export.mp4";export.write_bytes(b"INERT edit")
        receipt=Receipt(ready.mode,ready.source,ready.epoch,clip,digest(clip),"gallery",
                        digest(clip),export,digest(export),"native-ui")
        scope=dict(backend="GameWindowGraphics",desktop=False,gameWindow=False,utilityWindow=True,
                   discordWindow=False,displayIdentity="fixture-display",owners=[
                       dict(hwnd=13,pid=7,threadId=11,processCreated=1234,imageSha256="a"*64,displayIdentity="fixture-display")])
        obs=dict(sessionId="87654321-4321-4321-4321-cba987654321",requestedSeconds=5,
                 actualVideoSeconds=5,availableVideoSeconds=6,firstFrameSeconds=1,lastFrameSeconds=6,
                 firstSourceId=7,lastSourceId=7,readySourceId=7,scope=scope,game="Fixture")
        action="f"*32
        common=dict(actionId=action,path=str(clip),sha256=digest(clip))
        request=dict(kind="SaveRequested",actionId=action,sequence=1,epoch=3,via="native-ui",singleOutstanding=True)
        saved=dict(kind="ClipSaved",sequence=2,game="Fixture",**common)
        replay=dict(kind="ReplaySaved",sequence=3,capturedAt="2026-11-30T16:13:00+00:00",
                    videoOutput=dict(width=320,height=240,fps=30),**obs,**common)
        feedback=dict(kind="SavedFeedbackEvaluated",sequence=4,event="Saved",origin="AppHost.OnReplaySaved",
                      bannerSelected=True,imageSelected=False,soundSelected=False,windowsSelected=False,**common)
        decoded=dict(passed=True,sha256=digest(clip).upper(),duration=5,width=320,height=240,fps=30)
        rows=[request,saved,replay,feedback]
        def check(events=rows,expected=scope,data=obs,media=decoded,chosen=route):
            return verify_save_events(chosen,ready,receipt,data,events,expected,media)
        self.assertFalse(check()["displayed"])
        for bad in (rows[:-1],[request,replay,saved,feedback],rows+[feedback],
                    [request,{**saved,"actionId":"e"*32},replay,feedback],
                    [request,saved,{**replay,"firstSourceId":8},feedback],
                    [request,saved,{**replay,"capturedAt":"2026-11-30T19:13:00"},feedback],
                    [request,saved,{**replay,"videoOutput":dict(width=640,height=240,fps=30)},feedback],
                    [request,saved,replay,{**feedback,"origin":"SettingsPreview"}],
                    [{**request,"singleOutstanding":False},saved,replay,feedback],
                    [request,{**saved,"sha256":"foreign"},replay,feedback]):
            with self.subTest(bad=bad),self.assertRaises(ValueError):check(bad)
        for mutation in (dict(backend="GameDisplayFallback"),dict(desktop=True),dict(owners=[]),
                         dict(displayIdentity=""),dict(discordWindow=True)):
            bad={**scope,**mutation}
            with self.subTest(mutation=mutation),self.assertRaises(ValueError):
                check([request,saved,{**replay,"scope":bad},feedback],bad,{**obs,"scope":bad})
        with self.assertRaisesRegex(ValueError,"does not match"):check(media={**decoded,"sha256":"bad"})
        # Exercise exact current native route names, not descriptive UI labels.
        for name,mode,backend,flags,owners in (
                ("desktop","ManualDesktop","MonitorOnlyDuplication",(True,False,False,False),[]),
                ("auto-game","GameTriggered","GameWindowGraphics",(False,True,False,False),scope["owners"]),
                ("explicit-game","GameTriggered","ObsGame",(False,True,False,False),scope["owners"]),
                ("discord","Companion","GraphicsCapture",(False,False,False,True),
                 [*scope["owners"],{**scope["owners"][0],"hwnd":14,"displayIdentity":"fixture-other"}]),
                ("discord","Companion","DiscordDwmMirror",(False,False,False,True),scope["owners"])):
            selected=Route(name,"fixture-route",(),5)
            active=Ready(mode,selected.source,3)
            result=replace(receipt,mode=mode,source=selected.source)
            exact={**scope,"backend":backend,"owners":owners,
                   **dict(zip(("desktop","gameWindow","utilityWindow","discordWindow"),flags))}
            if flags[1]:exact["gameId"]="fixture-game"
            data={**obs,"scope":exact}
            observed=[request,saved,{**replay,"scope":exact},feedback]
            with self.subTest(route=name,backend=backend):
                self.assertTrue(verify_save_events(selected,active,result,data,observed,exact,decoded)["feedbackEvaluated"])
        # Full clean-gameplay join still requires a recorded index session,
        # not just an imported file with matching bytes.
        import sqlite3
        from contextlib import closing
        from capture_session_contract import verify_live_publication
        gid="12345678-1234-1234-1234-123456789abc"
        receipt=replace(receipt,gallery_id=gid)
        identity=dict(galleryId=gid,sha256=digest(clip))
        joined={**obs,"mode":ready.mode,"source":ready.source,"epoch":3,"publication":identity,
                "watch":identity,"editor":identity,"restart":identity,"exportSha256":digest(export),
                "captureStopped":True,"cleanupVerified":True,"editorTrim":dict(startSeconds=1,durationSeconds=3),
                "recordingAudioPlan":[],"exportAudioPlan":[]}
        db=self.plan.profile/"index.sqlite3"
        with closing(sqlite3.connect(db)) as conn:
            conn.executescript("CREATE TABLE roots(path TEXT); CREATE TABLE clips(id TEXT,path TEXT,bytes INTEGER,availability INTEGER,session_id TEXT,game_id TEXT,duration_ticks INTEGER);")
            conn.execute("INSERT INTO roots VALUES(?)",(str(self.plan.media),))
            conn.executemany("INSERT INTO clips VALUES(?,?,?,0,?,?,?)",[
                (gid,str(clip),clip.stat().st_size,obs["sessionId"],None,50_000_000),
                ("11111111-1111-1111-1111-111111111111",str(export),export.stat().st_size,None,None,30_000_000)])
            conn.commit()
        derivative=dict(passed=True,sha256=digest(export).upper(),duration=3,tracks=[])
        decoded["tracks"]=[]
        def run_join():
            return verify_live_publication(self.plan,route,ready,receipt,joined,db,rows,scope,decoded,derivative,
                                           lambda a,b,start,duration:(start,duration))
        self.assertEqual(run_join()["recordedIndexSession"],obs["sessionId"])
        with closing(sqlite3.connect(db)) as conn:
            conn.execute("UPDATE clips SET session_id=NULL WHERE id=?",(gid,));conn.commit()
        with self.assertRaisesRegex(ValueError,"session identity missing"):run_join()

    def test_loss_refusal_does_not_publish_or_reindex(self):
        from capture_session_contract import verify_source_loss_save
        original=self.plan.media/"old.mkv";original.write_bytes(b"INERT already published")
        before={str(original):digest(original)};index=[("old",str(original))]
        rows=[dict(kind="SourceLost",epoch=3,sourceId=7,sequence=1,replacementAuthorized=False,outstandingSave=False),
              dict(kind="SaveRequested",epoch=3,actionId="a"*32,sequence=2),
              dict(kind="SaveRefused",actionId="a"*32,sequence=3,published=False,reason="source-lost")]
        def check(events=rows,after=index):
            return verify_source_loss_save(self.plan,before,index,after,events,lost_epoch=3,lost_source=7)
        self.assertTrue(check()["refused"])
        for bad in (rows+[dict(kind="ClipSaved")], [{**rows[0],"replacementAuthorized":True},*rows[1:]],
                    [*rows[:2],{**rows[2],"published":True}],[rows[1],rows[0],rows[2]],
                    [{**rows[0],"outstandingSave":True},*rows[1:]]):
            with self.subTest(bad=bad),self.assertRaises(ValueError):check(bad)
        with self.assertRaisesRegex(ValueError,"changed index"):check(after=index+[("foreign","foreign")])
        (self.plan.media/"unexpected.mkv").write_bytes(b"unexpected")
        with self.assertRaisesRegex(ValueError,"changed published"):check()

    def test_audio_route_plan_matches_full_mix_and_export(self):
        from capture_session_contract import verify_route_audio
        def plan(title,tones,default):
            return dict(title=title,channels=2,layout="stereo",rate=48000,default=default,tones=tones)
        original=[plan("Muninn Full Mix",[[440,880],[440,880]],True),
                  plan("Game",[[440],[]],False),plan("Chat",[[880],[880]],False)]
        exported=[plan("Muninn Full Mix",[[440],[]],True)]
        def proof(rows):
            return dict(passed=True,tracks=[{**t,"windows":[dict(channel=i,expected=ch) for i,ch in enumerate(t["tones"])]}
                                           for t in rows])
        source,derivative=proof(original),proof(exported)
        route=Route("explicit-game","fixture-game",(440,880),5)
        self.assertEqual(verify_route_audio(route,source,derivative,original,exported)["mutedTones"],[880])
        legacy=[{**original[0],"title":"QuickClip Full Mix"},*original[1:]]
        with self.assertRaisesRegex(ValueError,"Full Mix"):
            verify_route_audio(route,proof(legacy),derivative,legacy,exported)
        for bad in ([original[0],original[2],original[1]],
                    [{**original[0],"default":False},*original[1:]],
                    [original[0],{**original[1],"tones":[[],[440]]},original[2]]):
            with self.subTest(bad=bad),self.assertRaises(ValueError):
                verify_route_audio(route,source,derivative,bad,exported)
        with self.assertRaisesRegex(ValueError,"Full Mix"):
            verify_route_audio(replace(route,tones=(440,)),source,derivative,original,exported)
        with self.assertRaisesRegex(ValueError,"Silent route"):
            verify_route_audio(replace(route,tones=()),source,derivative,original,exported)

    def test_recorded_restart_preserves_exact_index_and_old_media(self):
        import sqlite3,copy
        from contextlib import closing
        from capture_session_contract import recorded_index_snapshot,verify_recorded_restart
        clip=self.plan.media/"recorded.mp4";clip.write_bytes(b"INERT recorded")
        old=self.plan.media/"old.mp4";old.write_bytes(b"INERT prior")
        export=self.plan.media/"export.mp4";export.write_bytes(b"INERT derivative")
        gid="12345678123412341234123456789abc";oldid="11111111111111111111111111111111"
        eid="22222222222222222222222222222222";session="87654321432143214321cba987654321"
        cid="33333333333333333333333333333333"
        route=Route("explicit-game","fixture-game",(),5)
        receipt=Receipt("GameTriggered",route.source,3,clip,digest(clip),gid,digest(clip),export,digest(export),"native-ui")
        db=self.plan.profile/"local/library/clips.sqlite3";db.parent.mkdir(parents=True)
        with closing(sqlite3.connect(db)) as c:
            c.executescript("""
            CREATE TABLE roots(id TEXT PRIMARY KEY,path TEXT);
            CREATE TABLE clips(id TEXT PRIMARY KEY,root_id TEXT REFERENCES roots(id),path TEXT,file_id TEXT,
                created_ticks INTEGER,modified_ticks INTEGER,bytes INTEGER,captured_ticks INTEGER,captured_offset INTEGER,
                date_source INTEGER,duration_ticks INTEGER,title TEXT,game TEXT,game_id TEXT,session_id TEXT,revision INTEGER,
                favorite INTEGER,hidden INTEGER,new_seen INTEGER,availability INTEGER,legacy_metadata INTEGER,title_edited INTEGER,game_edited INTEGER);
            CREATE TABLE collections(id TEXT PRIMARY KEY,name TEXT,game_id TEXT,color TEXT,folder_leaf TEXT);
            CREATE TABLE clip_collections(clip_id TEXT REFERENCES clips(id),collection_id TEXT REFERENCES collections(id));
            CREATE TABLE reference_collections(id TEXT PRIMARY KEY,name TEXT);
            CREATE TABLE clip_reference_collections(clip_id TEXT REFERENCES clips(id),collection_id TEXT REFERENCES reference_collections(id));
            CREATE TABLE tags(id INTEGER PRIMARY KEY,name TEXT,game_id TEXT,color TEXT);
            CREATE TABLE clip_tags(clip_id TEXT REFERENCES clips(id),tag_id INTEGER REFERENCES tags(id));
            CREATE TABLE bookmarks(id TEXT PRIMARY KEY,clip_id TEXT REFERENCES clips(id),offset_ticks INTEGER,label TEXT,origin INTEGER,
                                   session_id TEXT,captured_ticks INTEGER,captured_offset INTEGER);
            CREATE TABLE edit_drafts(file_id TEXT,created_ticks INTEGER,modified_ticks INTEGER,bytes INTEGER,
                                    version INTEGER,start REAL,end REAL,payload TEXT);
            """)
            c.execute("INSERT INTO roots VALUES(?,?)",("root",str(self.plan.media)))
            for identity,file,sess in ((gid,clip,session),(oldid,old,None),(eid,export,None)):
                c.execute("INSERT INTO clips VALUES("+",".join("?" for _ in range(23))+")",
                    (identity,"root",str(file),identity,10,20,file.stat().st_size,1000,180,1,
                     50_000_000,"Recorded title","Fixture","steam:42",sess,1,0,0,1,0,1,1,1))
            c.execute("INSERT INTO collections VALUES(?,?,?,?,?)",(cid,"Variant","steam:42",None,None))
            c.execute("INSERT INTO clip_collections VALUES(?,?)",(gid,cid))
            c.execute("INSERT INTO reference_collections VALUES(?,?)",("ref","References"))
            c.execute("INSERT INTO clip_reference_collections VALUES(?,?)",(oldid,"ref"))
            c.execute("INSERT INTO tags VALUES(?,?,?,?)",(1,"Old tag","steam:42",None))
            c.execute("INSERT INTO clip_tags VALUES(?,?)",(oldid,1))
            c.execute("INSERT INTO bookmarks VALUES(?,?,?,?,?,?,?,?)",("bookmark",gid,5_000_000,"Live",1,session,1000,180))
            c.execute("INSERT INTO edit_drafts VALUES(?,?,?,?,?,?,?,?)",(oldid,10,20,old.stat().st_size,5,.1,.7,"draft"))
            c.commit()
        paths={str(f):digest(f) for f in (clip,old,export)}
        before=recorded_index_snapshot(self.plan,db,paths)
        pinned=dict(head=self.plan.candidate_head,manifestSha256="A"*64,launcherSha256="B"*64)
        def opened(kind,pid,at):return dict(kind=kind,pid=pid,startTicks=at,**pinned,
            profile=str(self.plan.profile),media=str(self.plan.media),database=str(db),runtimeExclusive=True,
            galleryId=gid,sourceSha256=digest(clip))
        def exited(kind,pid,at,end):return dict(kind=kind,pid=pid,startTicks=at,exitTicks=end,exitCode=0,graceful=True)
        processes=[opened("first-open",20,100),exited("first-exit",20,100,200),
                   opened("second-open",21,300),exited("second-exit",21,300,400)]
        obs=dict(sessionId=session,gameId="steam:42",game="Fixture",recordedTitle="Recorded title",
                 dateSource=1,capturedTicks=1000,capturedOffset=180,actualVideoSeconds=5,recordedCollectionId=cid)
        def check(rows=processes,observed=obs,after=before):
            return verify_recorded_restart(self.plan,receipt,observed,paths,before,after,rows,db,pinned)
        self.assertEqual(check()["oldMediaPreserved"],2)
        for field,value in (("pid",20),("startTicks",150),("profile","foreign"),("head","f"*40),("galleryId",oldid)):
            bad=copy.deepcopy(processes);bad[2][field]=value
            with self.subTest(field=field),self.assertRaises(ValueError):check(bad)
        for field,value in (("sessionId",oldid),("capturedTicks",1001),("gameId","steam:43"),("recordedCollectionId",None)):
            with self.subTest(field=field),self.assertRaises(ValueError):check(observed={**obs,field:value})
        for key in ("folders","references","tags","bookmarks","drafts"):
            bad=copy.deepcopy(before);bad[key]=[]
            with self.subTest(key=key),self.assertRaises(ValueError):check(after=bad)
        with closing(sqlite3.connect(db)) as c:
            c.execute("UPDATE clips SET new_seen=0 WHERE id=?",(oldid,));c.commit()
        with self.assertRaisesRegex(ValueError,"Restart changed"):check()
        with closing(sqlite3.connect(db)) as c:
            c.execute("UPDATE clips SET new_seen=1 WHERE id=?",(oldid,));c.commit()
        # Replacing a byte-identical prior file is still identity loss.
        replacement=self.plan.media/"replacement.tmp";replacement.write_bytes(old.read_bytes())
        replacement.replace(old)
        with self.assertRaisesRegex(ValueError,"Restart changed"):check()
        old.write_bytes(b"CHANGED prior")
        with self.assertRaisesRegex(ValueError,"media identity differs"):check()
