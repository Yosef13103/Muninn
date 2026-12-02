"""Historical read-only restart proof and fail-closed service-route controls."""
import unittest
from pathlib import Path
from unittest.mock import patch
import candidate_pin as pin
import verify_c18_services as oracle
import reviewed_candidate as review

class C18Contracts(unittest.TestCase):
    def test_historical_matrix(self):
        proof=oracle.historical()
        self.assertFalse(proof["accepted"])
        self.assertEqual(len(proof["cases"]),8)
        self.assertEqual(len({x["case"] for x in proof["cases"]}),8)
    def test_wrong_restart_boundary_and_operation(self):
        case=pin.ROOT/"5. Data/Fixtures/lg/w8-restart-false-0"
        for restore,boundary in ((True,0),(False,1)):
            with self.assertRaisesRegex(ValueError,"Wrong restart case"):
                oracle.restart(case,restore,boundary)
    def test_donor_drift(self):
        with patch.object(oracle,"DONOR_SHA","0"*64):
            with self.assertRaisesRegex(ValueError,"Historical donor pin changed"):
                oracle.historical()
    def test_overlay_source_pin_rejected(self):
        with self.assertRaisesRegex(ValueError,"Dirty or overlay"):
            review.verify_review("a"*40,dict(head="a"*40,sourcePinSha256="b"*64),pin.EVIDENCE,None)

    def test_child_stdout_bound_to_exact_failpoint_and_reopen(self):
        import tempfile,json,copy,shutil
        base=pin.EVIDENCE/"acceptance-wave-20261130/scheduler/final-phase-20261130-0424/stage3-r2/W04-QA-1250/service-03/owned"
        result=oracle.load(base/"service-result.json")
        row=result["cases"][0];name=row["case"];case=Path(result["fixtureRoot"])/name
        self.assertTrue(oracle.restart_child_receipts(case,base,row)["stdoutBound"])
        with tempfile.TemporaryDirectory(prefix="c18-restart-contract-") as folder:
            out=Path(folder)
            for mode in ("interrupt","reopen"):
                for suffix in (".log",".exit.json"):
                    shutil.copyfile(base/(name+"-"+mode+suffix),out/(name+"-"+mode+suffix))
            log=out/(name+"-interrupt.log");original=log.read_text(encoding="utf-8")
            for content in ("",original+original,"{malformed",original.replace("IntentPublished","Renamed"),
                            original.replace(str(row["before"]["pid"]),"99999")):
                log.write_text(content,encoding="utf-8")
                bad=copy.deepcopy(row);bad["before"]["logSha256"]=pin.sha(log)
                log.with_suffix(".exit.json").write_text(json.dumps(bad["before"]),encoding="utf-8")
                with self.subTest(content=content[:30]),self.assertRaises(ValueError):
                    oracle.restart_child_receipts(case,out,bad)


if __name__=="__main__":unittest.main()
