"""Offline contract tests only. Synthetic records never constitute runtime evidence."""
import copy,json,tempfile,unittest
from pathlib import Path
from unittest.mock import patch
import candidate_pin as pin
import owner_coverage as coverage
import reviewed_candidate as review
import verify_offscreen_h5 as motion
import verify_library_h5 as library

def motion_fixture():
    rows=[]
    for mode in motion.MODES:
        samples=[];frames=[]
        for i in range(16):
            box=dict(X=12,Y=20,Width=640+i*4,Height=360+i*2)
            s=dict(step=i,ms=50*i,decoderTime=.1+.05*i,decoderEntry=1,decoderInstance=100,hwnd=42,
                   visible=True,paused=False,seeking=False,reason=0,expectedRect=box.copy(),actualRect=box.copy(),
                   outputW=1280,outputH=720,audio="1",audioFilter="",mute="no",volume="100")
            samples.append(s)
            if i in (0,7,15):frames.append(dict(step=i,decoderTime=s["decoderTime"],decoderEntry=1,decoderInstance=100,hwnd=42))
        rows.append(dict(stage="moving-resize-v1",mode=mode,hideBefore=0,hideAfter=0,showBefore=1,showAfter=1,
                         hideReasons=[0],decoderEntry=1,decoderInstance=100,hwnd=42,
                         audio="1",audioFilter="",mute="no",volume="100",samples=samples,frames=frames))
    return rows

class H5Registry(unittest.TestCase):
    def setUp(self):
        self.reg=coverage.load(coverage.HERE/"acceptance_registry.json")
        self.owner=coverage.requirements(coverage.CHECKLIST.read_text(encoding="utf-8-sig"),coverage.LINKS,self.reg)
        self.h5=coverage.H5_SOURCE.read_text(encoding="utf-8-sig")
    def test_complete_and_historical(self):
        rows=coverage.hands_on(self.reg,self.owner,self.h5)
        self.assertEqual(len(rows),22)
        self.assertEqual(len(self.owner),87)
        self.assertEqual({r["id"] for r in self.owner if r["historicalOwnerAccepted"]},{"G0-05","A-06"})
        self.assertFalse(any(r["accepted"] for r in rows+self.owner))
    def test_missing_h5(self):
        with self.assertRaises(ValueError):coverage.hands_on(self.reg,self.owner,self.h5.replace("H5-01:","H5-99:"))
    def test_unknown_link(self):
        altered=coverage.load(coverage.HERE/"hands_on_registry.json")
        altered["requirements"][0]["contracts"]=["invented"]
        with patch.object(coverage,"load",return_value=altered):
            with self.assertRaises(ValueError):coverage.hands_on(self.reg,self.owner,self.h5)
    def test_unauthorized_gate(self):
        altered=coverage.load(coverage.HERE/"hands_on_registry.json")
        next(g for g in altered["requirements"][0]["gates"] if g["modality"]=="physical")["state"]="pending"
        with patch.object(coverage,"load",return_value=altered):
            with self.assertRaises(ValueError):coverage.hands_on(self.reg,self.owner,self.h5)

class Motion(unittest.TestCase):
    def test_complete_synthetic_schema(self):
        self.assertEqual(len(motion.validate_motion(motion_fixture())),3)
    def test_missing_or_bad_samples(self):
        for key,value in (("actualRect",None),("paused",True),("visible",False),("seeking",True),("hwnd",43),
                          ("decoderEntry",2),("decoderInstance",101),("reason",1),("outputW",640),("audio","2")):
            with self.subTest(key=key):
                data=motion_fixture();data[0]["samples"][7][key]=value
                with self.assertRaises(ValueError):motion.validate_motion(data)
    def test_frozen_and_gap(self):
        data=motion_fixture()
        for s in data[0]["samples"]:s["decoderTime"]=0
        with self.assertRaises(ValueError):motion.validate_motion(data)
        data=motion_fixture()
        for s in data[1]["samples"][8:]:s["ms"]+=300
        with self.assertRaises(ValueError):motion.validate_motion(data)
    def test_geometry_or_frames_missing(self):
        data=motion_fixture();data[0]["frames"]=data[0]["frames"][:2]
        with self.assertRaises(ValueError):motion.validate_motion(data)
        data=motion_fixture();data[1]["samples"][1]["actualRect"]["Width"]+=1
        with self.assertRaises(ValueError):motion.validate_motion(data)
    def test_old_first_failure_is_unchanged_and_rejected(self):
        old=pin.EVIDENCE/"qa-e2e-20261129/wave7-offscreen-01/result.json"
        self.assertEqual(pin.sha(old),"C0AD1EF97ACBD12FCA09968C68AA914B27E9FD0F3395505CBA7843D5B4E000C4")
        result=json.loads(old.read_text(encoding="utf-8-sig"))
        self.assertFalse(result["passed"])
        with self.assertRaises(ValueError):motion.validate_motion(result["records"])

class ReviewedPin(unittest.TestCase):
    def test_no_future_pin_and_mismatched_head(self):
        for head in (None,review.BASELINE,"f"*40):
            with self.subTest(head=head):
                with self.assertRaises(ValueError):review.verify_review(head,{"head":review.BASELINE},pin.EVIDENCE,None)
    def test_old_wave6_rejected(self):
        _,package,info=pin.load(pin.EVIDENCE/"qa-e2e-20261129/wave7-candidate-ff4c8100/candidate.json")
        with self.assertRaises(ValueError):review.verify_review(info["head"],info,package,None)
    def test_bad_frame_name(self):
        for name in ("../owner.png","C:/owner.png","file.jpg"):
            with self.assertRaises(ValueError):motion.frame_path(pin.EVIDENCE,name)
    def test_ambiguous_library_row_rejected(self):
        with self.assertRaises(ValueError):library.named([{"path":"a/x.mp4"},{"path":"b/x.mp4"}],"x.mp4")

class ActualRestartReceipt(unittest.TestCase):
    def test_ordered_incarnation_and_exit(self):
        import datetime
        base=638000000000000000
        def stamp(t):
            return (datetime.datetime(1,1,1,tzinfo=datetime.timezone.utc)+
                    datetime.timedelta(microseconds=t//10)).isoformat()
        identity={k:"pinned" for k in ("RunnerPath","RunnerSha","RunnerDllSha","Package","Head","ManifestSha",
                   "LauncherSha","Profile","Media","Database","Pipe","Evidence")}
        identity.update(Protocol=1,RunnerPid=10,RunnerStartTicks=base-10_000_000)
        def process(pid,at):
            data={**identity,"Pid":pid,"StartTicks":at+10}
            def evt(kind,t,value):return dict(kind=kind,utc=stamp(t),data=value)
            return [evt("runtime_lease",at,dict(mode="exclusive")),
                    evt("owned_pipe",at+20,dict(pid=pid,serverPid=pid,pipe="pinned")),
                    evt("owned_identity",at+30,data),
                    evt("owned_quit",at+40,dict(pid=pid,graceful=True,via="verified profile-scoped pipe"))]
        rows=process(21,base)+process(22,base+100)
        self.assertEqual(library.verify_owned_restart(rows)["secondPid"],22)
        for mutation in (rows[:-1],rows[:3]+rows[4:]+rows[3:4],rows+[rows[-1]]):
            with self.subTest(order=len(mutation)),self.assertRaises(ValueError):library.verify_owned_restart(mutation)
        for index,key,value in ((6,"Pid",21),(6,"StartTicks",base+10),(6,"Profile","foreign"),
                                (6,"RunnerStartTicks",base-100),(5,"serverPid",99),(3,"graceful",False),
                                (4,"mode","parallel"),(6,"StartTicks",base+20),(7,"via","unverified")):
            bad=copy.deepcopy(rows);bad[index]["data"][key]=value
            with self.subTest(key=key,value=value),self.assertRaises(ValueError):library.verify_owned_restart(bad)


if __name__=="__main__":unittest.main()
