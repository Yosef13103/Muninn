"""Offline registry and skip-accounting audit of this checkout only.

Reads no owner checklist, evidence, package or runtime. A pass here means the
accounting is explicit; it never qualifies a requirement."""
import ast,json,re,unittest
from pathlib import Path
import audit_skips as skips
import owner_coverage as coverage
import reconcile_acceptance as reconcile

HERE=Path(__file__).resolve().parent
TESTS=HERE.parents[1]/"tests/Muninn.Tests"
PARTS=HERE.parents[1]/"src/Muninn/Media/EditorParts.cs"

def read(path):return path.read_text(encoding="utf-8-sig")
def test_sources():
    return [(p.relative_to(HERE.parents[1]),read(p)) for p in sorted(TESTS.rglob("*.cs"))
            if not set(p.relative_to(TESTS).parts)&{"obj","bin"}]
def scenarios():
    found=set(re.findall(r'\bnew\("([a-z0-9.-]+)","',read(HERE/"AcceptanceScenarios.cs")))
    found|=set(re.findall(r'\bId="([a-z0-9.-]+)"',read(HERE/"Program.cs")))
    for p in HERE.glob("*.cs"):
        found|=set(re.findall(r'internal const string (?:\w*Case|A|B)\s*=\s*"([a-z0-9.-]+)"',read(p)))
    return found
def probe_cases():
    tree=ast.parse(read(HERE/"verify_probes.py"))
    return next(ast.literal_eval(n.value) for n in tree.body if isinstance(n,ast.Assign) and n.targets[0].id=="CASES")

class Registry(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.reg=json.loads(read(HERE/"acceptance_registry.json"))
        cls.features={f["id"]:f for f in cls.reg["features"]}
    def test_exact_87_ids_link_to_real_features(self):
        ids={f"{k}-{i:02d}" for k,n in self.reg["ownerFamilies"].items() for i in range(1,n+1)}
        self.assertEqual(87,len(ids))
        self.assertEqual(ids,set(coverage.LINKS))
        self.assertEqual(len(self.features),len(self.reg["features"]))
        for id,refs in coverage.LINKS.items():
            with self.subTest(id=id):
                self.assertTrue(refs.split())
                self.assertLessEqual(set(refs.split()),self.features.keys())
    def test_every_scenario_has_a_feature_or_a_reason(self):
        linked=[f["scenario"] for f in self.reg["features"] if f["scenario"]]
        exempt=self.reg["scenariosWithoutFeature"]
        self.assertEqual(len(linked),len(set(linked)))
        self.assertFalse(set(linked)&exempt.keys())
        self.assertTrue(all(v.strip() for v in exempt.values()))
        self.assertEqual(scenarios(),set(linked)|exempt.keys())
    def test_implemented_means_executable_and_no_row_claims_a_pass(self):
        for id,f in self.features.items():
            with self.subTest(id=id):
                self.assertIn(f["implementation"],("implemented","partial","pending"))
                if f["implementation"]=="implemented":self.assertIsNotNone(f["scenario"])
                self.assertTrue(f["required"])
                self.assertEqual(len(f["required"]),len(set(f["required"])))
                self.assertLessEqual(set(f["required"]),{"semantic","physical","visual","backend","media","performance"})
                self.assertFalse({"accepted","passed","status","releaseReady"}&f.keys())
                for p in f["controls"]:re.compile(p)
    def test_requirement_probes_are_linked_or_recorded_gaps(self):
        gaps={}
        for scenario,(id,_) in probe_cases().items():
            self.assertIn(scenario,self.features)
            if scenario not in coverage.LINKS[id].split():gaps[id]=scenario
        # No stale or newly missing probe links.
        self.assertEqual(gaps,self.reg["ownerLinkGaps"])
        self.assertEqual({},gaps)
    def test_clip_details_controls_classified_and_retired_pattern_absent(self):
        controls=self.features["gallery.metadata-restart"]["controls"]
        for id in ("AnnotationTitle","AnnotationGame","AnnotationTags","AnnotationFavorite","RemoveBookmark"):
            self.assertTrue(any(re.fullmatch(p,id) for p in controls),id)
        self.assertFalse(any("OpenAdvanced" in f["controls"] for f in self.features.values()))
    def test_live_routes_not_mislabeled_missing(self):
        for id in ("editor.external-player","onboarding"):
            with self.subTest(id=id):
                self.assertEqual("partial",self.features[id]["implementation"])
                self.assertIsNone(self.features[id]["scenario"])
                self.assertTrue(self.features[id]["blocker"])
        self.assertIn("media",self.features["editor.audio"]["required"])
        self.assertEqual("qa.acceptance-accounting",coverage.LINKS["R-03"])
        self.assertIn("editor.audio",coverage.LINKS["R-02"].split())
    def test_open_mismatches_are_explicit(self):
        mismatches=self.reg["openMismatches"]
        self.assertLessEqual(mismatches.keys(),coverage.LINKS.keys())
        self.assertTrue(all(v.strip() for v in mismatches.values()))
        limit=int(re.search(r"\bAddLimit\s*=\s*(\d+)",read(PARTS)).group(1))
        if limit!=coverage.CURRENT_ADD_LIMIT:self.assertIn("E-01",mismatches)
        self.assertEqual(10,coverage.CURRENT_ADD_LIMIT)

class Skips(unittest.TestCase):
    @classmethod
    def setUpClass(cls):cls.sources=test_sources();cls.declared=skips.gated(cls.sources)
    def test_every_declared_gate_has_owner_ids_and_reason(self):
        self.assertTrue(self.declared)
        self.assertEqual(len(self.declared),len({d["test"] for d in self.declared}))
        self.assertEqual(set(skips.GATES),{d["gate"] for d in self.declared})
        for gate,(category,ids,reason) in skips.GATES.items():
            with self.subTest(gate=gate):
                self.assertTrue(category.strip() and reason.strip() and ids)
                self.assertLessEqual(set(ids),coverage.LINKS.keys())
    def test_gate_declarations_are_not_missed(self):
        raw=sum(len(re.findall(r"^\s*\[(?:OptInFact|OptInTheory|CaptureTheory|DesktopFact|VoiceFixtureFact|VoiceBundledFact)\b",s,re.M)) for _,s in self.sources)
        self.assertEqual(raw,len(self.declared))
        custom={m for _,s in self.sources for m in re.findall(r"class (\w+)Attribute\s*:\s*(?:Fact|Theory)Attribute",s)}
        self.assertEqual({"OptInFact","OptInTheory","CaptureTheory","DesktopFact","VoiceFixtureFact","VoiceBundledFact"},custom)
    def test_conditional_passes_exactly_reviewed(self):
        rows=skips.conditional_passes(self.sources)
        silent={r["test"] for r in rows if not r["gated"] and not r["strictCiEnforced"]}
        self.assertEqual(set(skips.CONDITIONAL_PASSES),silent)
        self.assertTrue(all(v.strip() for v in skips.CONDITIONAL_PASSES.values()))
        self.assertTrue(all(r["disposition"]=="not-evidence" for r in rows))
    def log(self,rows,count=None):
        lines=["  Skipped Muninn.Tests."+r["test"]+" [1 ms]" for r in rows]
        n=len(rows) if count is None else count
        return "\n".join(lines+[f"Passed!  - Failed: 0, Passed: 1, Skipped: {n}, Total: {n+1}"])
    def test_every_skip_pending_and_unskipped_gates_stay_visible(self):
        full=skips.classify(self.log(self.declared),self.sources)
        self.assertEqual(len(self.declared),len(full["tests"]))
        self.assertTrue(all(t["disposition"]=="pending" and t["blocker"] and t["ownerIds"] for t in full["tests"]))
        self.assertEqual([],full["gatedNotSkipped"])
        self.assertEqual([],full["unreviewedConditionalPasses"])
        partial=skips.classify(self.log(self.declared[1:]),self.sources)
        self.assertEqual([self.declared[0]],partial["gatedNotSkipped"])
    def test_bad_logs_fail_closed(self):
        with self.assertRaises(ValueError):skips.classify(self.log(self.declared,1),self.sources)
        with self.assertRaises(ValueError):skips.classify(self.log([dict(test="NoTests.Missing")]),self.sources)
        with self.assertRaises(ValueError):skips.classify("no summary",self.sources)

class Parser(unittest.TestCase):
    def source(self,body):return [(Path("X.cs"),"public sealed class XTests\n{\n"+body+"\n}\n")]
    def test_tray_gate_is_pending_in_current_and_legacy_log_formats(self):
        src=self.source("    [DesktopFact]\n    public void Restore() { }")
        for name in ("Muninn","QuickClip"):
            raw=f"  Skipped {name}.Tests.XTests.Restore [1 ms]\nPassed! - Failed: 0, Passed: 1, Skipped: 1, Total: 2"
            row,=skips.classify(raw,src)["tests"]
            self.assertEqual("MUNINN_TEST_TRAY_DESKTOP",row["gate"])
            self.assertEqual("pending",row["disposition"])
    def test_neighbouring_gate_is_not_inherited(self):
        src=self.source('    [OptInFact("QUICKCLIP_TEST_CAPTURE")]\n    public void A() { }\n\n    [NewGateFact]\n    public void B() { }')
        self.assertEqual(["XTests.A"],[d["test"] for d in skips.gated(src)])
        with self.assertRaisesRegex(ValueError,"Cannot identify skip source"):
            skips.classify("  Skipped Muninn.Tests.XTests.B [1 ms]\nPassed! - Failed: 0, Passed: 0, Skipped: 1, Total: 1",src)
    def test_nested_helper_does_not_own_the_test(self):
        src=self.source("    private sealed class Rig\n    {\n    }\n\n    [CaptureTheory]\n    [InlineData(1)]\n    public async Task T(int n)\n    {\n    }")
        self.assertEqual([("XTests.T","QUICKCLIP_TEST_CAPTURE")],[(d["test"],d["gate"]) for d in skips.gated(src)])
    def test_unknown_and_static_skips_are_refused(self):
        for attr in ('[OptInFact("QUICKCLIP_TEST_INVENTED")]','[Fact(Skip = "later")]'):
            with self.subTest(attr=attr),self.assertRaisesRegex(ValueError,"Unknown declared skip gates"):
                skips.classify("  Skipped Muninn.Tests.XTests.T [1 ms]\nPassed! - Failed: 0, Passed: 0, Skipped: 1, Total: 1",
                               self.source("    "+attr+"\n    public void T() { }"))
    def test_unobserved_unknown_gate_and_inconsistent_summary_fail_closed(self):
        with self.assertRaises(ValueError):
            skips.classify("Passed! - Failed: 0, Passed: 1, Skipped: 0, Total: 1",
                           self.source('    [OptInFact("QUICKCLIP_TEST_INVENTED")]\n    public void T() { }'))
        for raw in ("Passed! - Failed: 0, Passed: 2, Skipped: 0, Total: 1",
                    "Passed! - Failed: 1, Passed: 0, Skipped: 0, Total: 1",
                    "Passed! - Failed: 0, Passed: 0, Skipped: 0, Total: 0"):
            with self.subTest(raw=raw),self.assertRaises(ValueError):skips.classify(raw,[])
    def test_duplicate_skip_display_is_not_coverage(self):
        src=self.source('    [OptInFact("QUICKCLIP_TEST_CAPTURE")]\n    public void T() { }')
        raw="  Skipped Muninn.Tests.XTests.T [1 ms]\n"*2+"Passed! - Failed: 0, Passed: 0, Skipped: 2, Total: 2"
        with self.assertRaises(ValueError):skips.classify(raw,src)
    def test_silent_return_reported_but_helper_is_not(self):
        guard='    {\n        if (Environment.GetEnvironmentVariable("X") != "1") return;\n    }\n'
        rows=skips.conditional_passes(self.source("    [Fact]\n    public void T()\n"+guard+"    private void H()\n"+guard))
        self.assertEqual(["XTests.T"],[r["test"] for r in rows])
        self.assertIsNone(rows[0]["reason"])

class SemanticReceipts(unittest.TestCase):
    def evt(self,kind,**data):return json.dumps(dict(kind=kind,data=data))
    def valid(self):
        e=self.evt
        return [e("scenario_plan",ids=["a"]),e("case_start",id="a"),
                e("control_result",id="Toggle"),e("case_result",id="a",modality="semantic",status="passed"),
                e("suite_pass",physicalInput=False),e("owned_quit",graceful=True)]
    def test_complete_ordered_run_credits_only_semantic(self):
        results,controls,summary=reconcile.semantic_receipts(self.valid(),{"a"})
        self.assertEqual({("a","semantic")},results.keys())
        self.assertEqual("a",controls[0]["case"])
        self.assertTrue(summary["complete"])
    def test_truncated_or_failed_shutdown_does_not_credit_pass(self):
        for log in (self.valid()[:-1],self.valid()[:-1]+[self.evt("owned_quit",graceful=False)],
                    self.valid()+[self.evt("failure",error="late failure")]):
            with self.subTest(log=log):
                results,_,summary=reconcile.semantic_receipts(log,{"a"})
                self.assertEqual({},results)
                self.assertFalse(summary["complete"])
                self.assertEqual(1,len(summary["receipts"]))
    def test_failure_receipt_remains_visible(self):
        log=self.valid()[:3]+[self.evt("case_result",id="a",modality="semantic",status="failed")]
        results,_,summary=reconcile.semantic_receipts(log,{"a"})
        self.assertEqual("failed",results["a","semantic"]["status"])
        self.assertFalse(summary["complete"])
    def test_forged_duplicate_or_corrupt_receipts_refused(self):
        log=self.valid()
        for bad in ([log[3]],log[:2]+[log[1]],log[:4]+[log[3]],log[:3]+[self.evt("case_result",id="b",modality="semantic",status="passed")],
                    log[:3]+[self.evt("case_result",id="a",modality="physical",status="passed")],log+["{corrupt"],[log[2]],log[:1]+[log[4]]+log[1:]):
            with self.subTest(bad=bad),self.assertRaises(ValueError):reconcile.semantic_receipts(bad,{"a"})

class SourceInventory(unittest.TestCase):
    def test_literal_not_dynamic_prefix(self):
        p=Path("NativeEditView.cs")
        self.assertEqual(["QuickAspect"],reconcile.source_ids(p,'Auto(a,"QuickAspect","Aspect");Auto(b,"QuickAspect:"+a.Key,"Item");'))
    def test_real_clip_details_helper_ids(self):
        p=HERE.parents[1]/"src/Muninn/NativeUi/NativeWindow.ClipDetails.cs"
        ids={i for line in read(p).splitlines() for i in reconcile.source_ids(p,line)}
        self.assertLessEqual({"AnnotationTitle","AnnotationGame","AnnotationTags","AnnotationFavorite","RemoveBookmark","AddBookmark","SaveAnnotations","CancelAnnotations"},ids)
        self.assertNotIn("Annotation",ids)

if __name__=="__main__":unittest.main()
