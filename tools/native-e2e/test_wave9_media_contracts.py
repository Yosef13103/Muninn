"""Negative controls: synthetic schema plus actual decoder tools on pinned test media only."""
import copy,hashlib,json,tempfile,unittest,subprocess,sqlite3
from contextlib import closing
from pathlib import Path
import candidate_pin as pin
import motion_media_oracle as m
import verify_offscreen_h5 as v
import reviewed_candidate as review
from test_hands_on_contracts import motion_fixture

SHA="A"*64
def frame_case():
    c=motion_fixture()[0]
    for i,f in enumerate(c["frames"]):
        s=c["samples"][f["step"]]
        f.update(ms=s["ms"],decoderPts=s["decoderTime"],file=f"frame-{i}.png",
                 sha256=f"{i+1:064X}",sourceSha256=SHA,width=1280,height=720)
    return c
PTS=[.1+.05*i for i in range(16)]

class FrameRecords(unittest.TestCase):
    def test_valid(self):
        self.assertEqual(m.validate_frame_records(frame_case(),SHA,PTS,2),[0,7,15])
    def test_missing_and_forged_fields(self):
        for key,value in (("file",None),("sha256","bad"),("sourceSha256","B"*64),
                          ("decoderPts",.467),("decoderTime",float("nan")),("ms",99999),
                          ("decoderPts",-1),("decoderTime",2),("width",720),("height",1280),
                          ("decoderInstance",101),("hwnd",43)):
            with self.subTest(key=key,value=value):
                c=frame_case();c["frames"][1][key]=value
                with self.assertRaises(ValueError):m.validate_frame_records(c,SHA,PTS,2)
    def test_stale_decoder_time_and_negative_elapsed(self):
        for changes in (dict(ms=-1),dict(decoderTime=.25,decoderPts=.25)):
            c=frame_case();c["frames"][1].update(changes)
            with self.assertRaises(ValueError):m.validate_frame_records(c,SHA,PTS,2)
    def test_missing_frame_list_and_fields(self):
        c=frame_case();del c["frames"]
        with self.assertRaises(ValueError):m.validate_frame_records(c,SHA,PTS,2)
        for key in ("decoderPts","ms","sourceSha256","width","sha256"):
            c=frame_case();del c["frames"][1][key]
            with self.assertRaises(ValueError):m.validate_frame_records(c,SHA,PTS,2)
    def test_duplicate_paths_hashes_and_pts(self):
        for key in ("file","sha256","decoderPts","ms","step"):
            c=frame_case();c["frames"][1][key]=c["frames"][0][key]
            if key=="file":c["frames"][1][key]=c["frames"][1][key].upper().replace(".PNG",".png")
            with self.subTest(key=key),self.assertRaises(ValueError):m.validate_frame_records(c,SHA,PTS,2)
    def test_legacy_motion_is_not_diagnosed_as_paused(self):
        with self.assertRaisesRegex(ValueError,"legacy moving-resize.*not a playback failure"):
            v.validate_motion([dict(stage="moving-resize",mode="Watch")])
    def test_failed_clock_bracket_is_diagnostic_only(self):
        case=motion_fixture()[2]
        case["frames"]=case["frames"][:2]
        before=copy.deepcopy(case["samples"][14])
        after=copy.deepcopy(before)
        after["ms"]+=145.8252
        after["decoderTime"]+=.166666
        case["samples"]=case["samples"][:14]+[before,after]
        doc=dict(passed=False,error="Advanced moving screenshot clock bracket",records=[case])
        d=v.diagnose_clock_bracket_failure(doc)
        self.assertEqual(d["classification"],"unresolved-clock-bracket")
        self.assertEqual(d["step"],14)
        self.assertAlmostEqual(d["outerElapsedMs"],145.8252)
        self.assertAlmostEqual(d["outerDecoderAdvanceSeconds"],.166666)
        self.assertFalse(d["innerBracketAvailable"])
        self.assertFalse(d["accepted"])
        doc["passed"]=True
        self.assertIsNone(v.diagnose_clock_bracket_failure(doc))
        doc["passed"]=False
        case["samples"][-1]["step"]=15
        self.assertEqual(v.diagnose_clock_bracket_failure(doc)["classification"],"unresolved")
    def test_wall_clock_and_step_order(self):
        c=motion_fixture()
        for s in c[0]["samples"]:s["decoderTime"]*=2
        with self.assertRaisesRegex(ValueError,"wall time"):v.validate_motion(c)
        c=motion_fixture();c[0]["samples"][5]["step"]=4
        with self.assertRaises(ValueError):v.validate_motion(c)
    def test_dirty_pin_rejected_before_checkout(self):
        with self.assertRaisesRegex(ValueError,"Dirty or overlay"):
            review.verify_review("a"*40,dict(head="a"*40,sourceKind="dirty-editor-overlay"),pin.EVIDENCE,None)
    def test_crop_diagnostics_actual_lowercase_and_coded_geometry(self):
        region=dict(X=160,Y=90,W=480,H=270)
        d=dict(requested=region,output="(480, 270)",status="ready",pause="yes",seeking="no",position="0",
               vf="lavfi=graph=%19%crop=480:270:160:90",source=json.dumps(dict(w=1280,h=720)),
               outputParams=json.dumps({"w":1280,"h":720,"dw":480,"dh":270,"crop-x":160,"crop-y":90,"crop-w":480,"crop-h":270}))
        r=dict(region=region,decoder=d)
        self.assertEqual(m.decoder_crop(r,(1280,720)),(160,90,480,270))
        for key,value in (("vf","crop=480:270:0:0"),("outputParams","{}"),("source","{}"),("position","nan"),("pause","no")):
            x=copy.deepcopy(r);x["decoder"][key]=value
            with self.subTest(key=key),self.assertRaises(ValueError):m.decoder_crop(x,(1280,720))

class GalleryHoverRecords(unittest.TestCase):
    def fixture(self):
        checks=["Hover composited below actions, input-transparent"]*2+["Hover stopped and decoder drained"]*2+[
            "Rapid hover cancellations drain before decoder acquisition",
            "Ordinary hover loops within initial five seconds",
            "Actual decoder hover position stays within five-second interval"]
        rows=[dict(check=c,passed=True) for c in checks]
        for title in ("fixture-a","Shared replay"):
            rows.extend(dict(check=prefix+title,passed=True) for prefix in
                        ("Actual decoded hover frame: ","Actual changing hover video: "))
            rows.append(dict(hover=title,firstMs=150,frames=5,firstFrame="A"*64,lastFrame="B"*64))
        rows.append(dict(hoverLoopPositions=[0,.2,2,4.5,4.9666667,0],maximum=4.9666667))
        return rows

    def test_hover_summary(self):
        report=v.validate_gallery_hover(self.fixture())
        self.assertEqual(report["ordinaryMaximum"],4.9666667)
        self.assertEqual(len(report["hover"]),2)
        self.assertTrue(report["rapidCancellation"])

    def test_hover_refuses_missing_duplicate_and_failed_checks(self):
        baseline=self.fixture()
        for check in ("Hover stopped and decoder drained","Rapid hover cancellations drain before decoder acquisition",
                      "Actual changing hover video: Shared replay"):
            for change in ("missing","duplicate","failed"):
                rows=copy.deepcopy(baseline)
                row=next(r for r in rows if r.get("check")==check)
                if change=="missing":rows.remove(row)
                elif change=="duplicate":rows.append(row.copy())
                else:row["passed"]=False
                with self.subTest(check=check,change=change),self.assertRaises(ValueError):
                    v.validate_gallery_hover(rows)

    def test_hover_refuses_bad_clocks_and_frame_records(self):
        for positions,maximum in (([0,4.8,5.2,0],5.2),([0,4.8,4.9],4.9),
                                  ([0,4.8,0],5),([0,float("nan"),4.8,0],4.8)):
            rows=self.fixture()
            rows[-1].update(hoverLoopPositions=positions,maximum=maximum)
            with self.assertRaises(ValueError):v.validate_gallery_hover(rows)
        for key,value in (("frames",2),("frames",True),("firstMs",float("nan")),
                          ("firstFrame","bad"),("hover","fixture-a")):
            rows=self.fixture()
            next(r for r in rows if r.get("hover")=="Shared replay")[key]=value
            with self.subTest(key=key),self.assertRaises(ValueError):v.validate_gallery_hover(rows)

class IdentityRouteRecords(unittest.TestCase):
    def records(self):
        return [dict(check=label+("Showing clips." if i==2 else ""),passed=True)
                for i,label in enumerate(v.IDENTITY_ROUTE_CHECKS)]
    def test_ordered_exact_route(self):
        rows=self.records()
        self.assertEqual(v.validate_identity_route(rows)["checkCount"],6)
        self.assertEqual(v.validate_identity_route(rows)["recordIndices"],list(range(6)))
    def test_missing_duplicate_failed_wrong_order_and_empty_outcome(self):
        for mutation in ("missing","duplicate","duplicate_navigation","failed","reordered","empty_outcome","legacy"):
            with self.subTest(mutation=mutation):
                rows=self.records()
                if mutation=="missing":rows.pop(0)
                elif mutation=="duplicate":rows.append(rows[1].copy())
                elif mutation=="duplicate_navigation":rows.append(dict(check="Actual Games-to-library navigation: Other",passed=True))
                elif mutation=="failed":rows[3]["passed"]=False
                elif mutation=="reordered":rows[1],rows[3]=rows[3],rows[1]
                elif mutation=="empty_outcome":rows[2]["check"]=v.IDENTITY_ROUTE_CHECKS[2]
                elif mutation=="legacy":rows[0]["check"]="Rename fixture to actual library game facet"
                with self.assertRaises(ValueError):v.validate_identity_route(rows)

class SplitterRecords(unittest.TestCase):
    def records(self):
        return [dict(stage="moving-resize",mode="Advanced",timelineRects=[200,250,190,270,210,200],
                     inspectorRects=[300,310,260,330,284,300],hides=0,shows=0,restarts=0)]+[
            dict(check="Advanced timeline drag retains lane height and ruler",passed=True) for _ in range(6)]
    def test_valid_splitter_sample(self):
        result=v.validate_splitters(self.records())
        self.assertEqual(result["laneRulerChecks"],6)
        self.assertEqual(result["timelineHeights"][0],200)
    def test_missing_ambiguous_and_invalid_samples(self):
        for mutation in ("missing","duplicate","mode","missing_array","short","bool","nan","zero","constant","retention","failed","restart"):
            with self.subTest(mutation=mutation):
                rows=self.records()
                if mutation=="missing":rows.pop(0)
                elif mutation=="duplicate":rows.append(rows[0].copy())
                elif mutation=="mode":rows[0]["mode"]="Watch"
                elif mutation=="missing_array":rows[0].pop("inspectorRects")
                elif mutation=="short":rows[0]["timelineRects"].pop()
                elif mutation=="bool":rows[0]["timelineRects"][0]=True
                elif mutation=="nan":rows[0]["timelineRects"][0]=float("nan")
                elif mutation=="zero":rows[0]["timelineRects"][0]=0
                elif mutation=="constant":rows[0]["inspectorRects"]=[300]*6
                elif mutation=="retention":rows.pop()
                elif mutation=="failed":rows[1]["passed"]=False
                elif mutation=="restart":rows[0]["restarts"]=1
                with self.assertRaises(ValueError):v.validate_splitters(rows)

class FixturePersistenceRecords(unittest.TestCase):
    # Contract-only miniature database; real producer evidence is checked separately.
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory(prefix="fixture-persistence-test-",dir=pin.EVIDENCE)
        self.addCleanup(self.temp.cleanup)
        self.media=Path(self.temp.name)
        self.db=self.media/"library.sqlite3"
        self.original=self.media/("native-import-"+"a"*32+".mp4")
        self.output=self.media/"Desktop (edited).mp4"
        self.original.write_bytes(b"original fixture")
        self.output.write_bytes(b"export fixture")
        self.expected={"fixture-a.mp4":pin.sha(self.original)}
        self.region=dict(X=160,Y=90,W=480,H=270)
        self.records=[dict(check=n,passed=True) for n in (
            "Actual shared SQLite draft roundtrip","Actual shared export completed",
            "Export indexed: nine clips","Actual import completed","Imported clip indexed",
            "Imported native edit ready","Actual indexed annotation roundtrip",
            "Live crop draft saved","Live crop SQLite readback matches output",
            "Undo restored exact original bytes","Restored index and retained edited version")]
        self.records.extend([dict(imported=dict(State=4,Progress=1,Output=str(self.original))),
            dict(job=dict(State="completed",Progress=1,Name=self.output.name)),
            dict(undone=dict(State="completed"),raw=dict(State=4,Output=str(self.original)))])
        with closing(sqlite3.connect(self.db)) as c,c:
            c.executescript("""CREATE TABLE clips(id,path,file_id,created_ticks,modified_ticks,bytes,title,game,favorite,duration_ticks,availability,hidden);
                CREATE TABLE tags(id,name); CREATE TABLE clip_tags(clip_id,tag_id);
                CREATE TABLE bookmarks(clip_id,offset_ticks,label);
                CREATE TABLE edit_drafts(file_id,created_ticks,modified_ticks,bytes,version,start,end,payload);""")
            c.executemany("INSERT INTO clips VALUES(?,?,?,?,?,?,?,?,?,?,?,?)",[
                ("original",str(self.original),"identity-a",1,2,self.original.stat().st_size,"Qualification import","Qualification",1,60000000,0,0),
                ("export",str(self.output),"identity-b",3,4,self.output.stat().st_size,"Export","Desktop",0,20000000,0,0)])
            c.executemany("INSERT INTO tags VALUES(?,?)",[(1,"verified"),(2,"bulk-check")])
            c.executemany("INSERT INTO clip_tags VALUES(?,?)",[("original",1),("original",2)])
            c.executemany("INSERT INTO bookmarks VALUES(?,?,?)",[("original",1000000,"Check"),("original",3750000,"Bookmark")])
            draft=dict(Start=0,End=2,NativeParts=dict(SelectedId="part",Parts=[dict(Id="part",Range=dict(Start=0,End=2),Crop=self.region)]))
            c.execute("INSERT INTO edit_drafts VALUES(?,?,?,?,?,?,?,?)",("identity-a",1,2,self.original.stat().st_size,3,0,2,json.dumps(draft)))
    def check(self):
        return v.verify_fixture_persistence(self.records,self.db,self.media,self.expected,self.region)
    def test_post_exit_state_and_job_binding(self):
        proof=self.check()
        self.assertEqual(proof["draftVersion"],3)
        self.assertEqual(proof["indexedDurationSeconds"],2)
        self.assertEqual(proof["exportSha256"],pin.sha(self.output))
        self.records.append(self.records[-1].copy())
        with self.assertRaisesRegex(ValueError,"Missing/duplicate fixture job"):
            self.check()
    def test_stale_draft_key_rejected(self):
        with closing(sqlite3.connect(self.db)) as c,c:c.execute("UPDATE edit_drafts SET created_ticks=5")
        with self.assertRaisesRegex(ValueError,"Active restored v3 draft"):
            self.check()
    def test_unindexed_export_rejected(self):
        with closing(sqlite3.connect(self.db)) as c,c:c.execute("UPDATE clips SET availability=1 WHERE id='export'")
        with self.assertRaisesRegex(ValueError,"exactly one active indexed row"):
            self.check()
    def test_wrong_crop_rejected(self):
        self.region=dict(X=0,Y=0,W=480,H=270)
        with self.assertRaisesRegex(ValueError,"draft selection/crop differs"):
            self.check()
    def test_changed_original_rejected(self):
        self.original.write_bytes(b"wrong")
        with self.assertRaisesRegex(ValueError,"import identity/bytes differ"):
            self.check()

class ActualFixtureMedia(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        # Check the recipe and all nine runtime files (including DLLs) before executing either tool.
        shared=pin.ROOT/"4. Shared"
        recipe=pin.contained(pin.HERE.parents[1]/"scripts/get-deps.ps1",pin.ROOT)
        if pin.sha(recipe)!=pin.contained(shared/"dependency-recipe.sha256",pin.ROOT).read_text().strip().upper():
            raise ValueError("Shared dependency recipe differs")
        decoder=pin.contained(shared/"Dependencies/ffmpeg",pin.ROOT)
        inventory="\n".join(f"{p.name}:{pin.sha(pin.contained(p,decoder))}" for p in sorted(decoder.iterdir()))
        # FFmpeg n9.0.2-48-gd4070a14ce, shared GPL payload verified against Replay DEV 1216.
        if hashlib.sha256(inventory.encode()).hexdigest()!="7cbbfd00b9cdee4e1969ff0576eaa69b099bd258f85d4d83202e9c31bce242f4":
            raise ValueError("Shared decoder inventory differs")
        cls.ff=decoder/"ffmpeg.exe";cls.fp=decoder/"ffprobe.exe"
        root=pin.contained(pin.ROOT/"5. Data/Fixtures",pin.ROOT)
        folder=cls.enterClassContext(tempfile.TemporaryDirectory(prefix="qa-wave9-source-",dir=root))
        cls.source=Path(folder)/"motion.mp4"
        subprocess.check_call([str(cls.ff),"-v","error","-nostdin","-n","-f","lavfi","-i",
                               "testsrc2=size=1280x720:rate=20:duration=1,hue=H=PI*t",
                               "-c:v","libx264","-threads","1","-preset","ultrafast",str(cls.source)],timeout=30)
        cls.sha=pin.sha(cls.source)
        cls.size,cls.duration,cls.pts=m.source_pts(cls.fp,cls.source)
        if cls.size!=(1280,720) or cls.pts!=[i/20 for i in range(20)]:
            raise ValueError("Generated motion fixture geometry or PTS differs")
    def setUp(self):
        # Keep all scratch under Muninn evidence; these are independent decoder
        # controls, not product-produced frames or runtime qualification.
        self.folder=Path(self.enterContext(tempfile.TemporaryDirectory(prefix="frames-",dir=self.source.parent)))
    def png(self,path,index,scale=None):
        vf=f"select=eq(n\\,{index})"
        if scale:vf+=","+scale
        subprocess.check_call([str(self.ff),"-v","error","-nostdin","-n","-i",str(self.source),"-vf",vf,
                               "-frames:v","1","-threads","1",str(path)],timeout=30)
    def build(self):
        c=frame_case()
        for f in c["frames"]:
            index=min(range(len(self.pts)),key=lambda i:abs(self.pts[i]-f["decoderTime"]))
            f["decoderPts"]=self.pts[index];f["sourceSha256"]=self.sha
            path=self.folder/f["file"];self.png(path,index);f["sha256"]=pin.sha(path)
        return c
    def check(self,c):
        self.assertEqual(pin.sha(self.source),self.sha)
        return m.verify_frame_files(self.ff,self.fp,self.source,self.folder,c,self.sha,self.pts,self.duration,set(),{})
    def test_actual_positive_and_wrong_geometry(self):
        c=self.build();self.assertEqual(len(self.check(c)),3)
        f=c["frames"][1];p=self.folder/"scaled.png";self.png(p,14,"scale=640:360")
        f.update(file=p.name,sha256=pin.sha(p))
        with self.assertRaisesRegex(ValueError,"Actual decoded PNG geometry"):self.check(c)
    def test_forged_hash_and_missing_file(self):
        c=self.build();f=c["frames"][1];f["sha256"]="F"*64
        with self.assertRaisesRegex(ValueError,"byte hash"):self.check(c)
        f["file"]="absent.png"
        with self.assertRaisesRegex(ValueError,"Missing path"):self.check(c)
    def test_stale_actual_content_with_fresh_hash(self):
        c=self.build();f=c["frames"][-1];p=self.folder/"stale.png";self.png(p,4)
        f.update(file=p.name,sha256=pin.sha(p))
        with self.assertRaisesRegex(ValueError,"Decoder frame differs from independently selected source PTS"):self.check(c)

if __name__=="__main__":unittest.main()
