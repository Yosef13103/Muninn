"""Historical read-only restart proof and fail-closed service-route controls."""
import os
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
        case=Path("restart-control")
        records={case/name:dict(Restore=False,Boundary=0) for name in ("expected.json","result.json")}
        with patch.object(oracle,"load",side_effect=records.__getitem__):
            for restore,boundary in ((True,0),(False,1)):
                with self.subTest(restore=restore,boundary=boundary), self.assertRaisesRegex(ValueError,"Wrong restart case"):
                    oracle.restart(case,restore,boundary)
    def fresh_receipt(self):
        receipt=pin.contained(Path(os.environ["MUNINN_C18_RESTART_RECEIPT"]),pin.EVIDENCE)
        self.assertEqual(receipt.name,"service-result.json")
        self.assertEqual(pin.sha(receipt),os.environ["MUNINN_C18_RESTART_SHA256"])
        return receipt

    def test_donor_drift(self):
        # The negative control only needs a real source pin and a mismatched
        # digest. Never substitute a new donor for the historical matrix.
        donor=oracle.DONOR
        if not donor.exists() and os.environ.get("MUNINN_C18_RESTART_RECEIPT"):
            receipt=self.fresh_receipt()
            donor=pin.contained(receipt.parent/"current-source-pin.json",receipt.parent)
            self.assertEqual(pin.sha(donor),oracle.load(receipt)["sourcePinSha256"])
            current=oracle.load(donor)
            self.assertFalse(current["accepted"])
            self.assertEqual(len(current["processCases"]),8)
            for item in current["files"]+current["logs"]:
                self.assertEqual(pin.sha(pin.contained(donor.parent/item["path"],donor.parent)),item["sha256"])
        with patch.object(oracle,"DONOR",donor),patch.object(oracle,"DONOR_SHA","0"*64):
            with self.assertRaisesRegex(ValueError,"Historical donor pin changed"):
                oracle.historical()
    def test_overlay_source_pin_rejected(self):
        with self.assertRaisesRegex(ValueError,"Dirty or overlay"):
            review.verify_review("a"*40,dict(head="a"*40,sourcePinSha256="b"*64),pin.EVIDENCE,None)

    def test_child_stdout_bound_to_exact_failpoint_and_reopen(self):
        import tempfile,json,copy,shutil
        base=pin.EVIDENCE/"acceptance-wave-20261130/scheduler/final-phase-20261130-0424/stage3-r2/W04-QA-1250/service-03/owned"
        # This contract binds actual child stdout, with no dependency on a specific
        # historical PID. A fresh supervisor run must prove the full restart matrix.
        fresh=os.environ.get("MUNINN_C18_RESTART_RECEIPT")
        regenerated=fresh and not (base/"service-result.json").exists()
        if regenerated:
            receipt=self.fresh_receipt()
            base=receipt.parent
        result=oracle.load(base/"service-result.json")
        if regenerated:
            root=pin.contained(Path(result["fixtureRoot"]),pin.ROOT/"5. Data/Fixtures")
            expected=[f"w9-restart-{restore}-{i}" for restore in ("false","true") for i in range(4)]
            self.assertEqual([item["case"] for item in result["cases"]],expected)
            for item in result["cases"]:
                directory=pin.contained(root/item["case"],root)
                self.assertEqual(pin.sha(pin.contained(directory/"expected.json",directory)),item["expectedSha256"])
                self.assertEqual(pin.sha(pin.contained(directory/"result.json",directory)),item["resultSha256"])
                self.assertTrue(oracle.restart_child_receipts(directory,base,item)["stdoutBound"])
                _,_,restore,boundary=item["case"].split("-")
                oracle.restart(directory,restore=="true",int(boundary))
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
