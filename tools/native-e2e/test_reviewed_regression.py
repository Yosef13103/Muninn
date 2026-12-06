"""Regression admission contracts. Historic results are read-only evidence, not a new run."""
import copy
import unittest
from unittest.mock import patch
import candidate_pin as pin
import reviewed_candidate as review
import json

BASELINE_HEAD = "d89f1c917c29f2959185ef9a7fafc10370059480"
BASELINE_LOG_SHA = "F556BAA5902513E787F5A57038D6AC57EBAE0BEE2C085A18F0682211A2856C84"
BASELINE_DIR = pin.EVIDENCE / "x-fleet-integration-20261206"

class ReviewedRegression(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.log = BASELINE_DIR / "integrated-full.stdout.log"
        cls.audit = json.loads((BASELINE_DIR / "integrated-full-skip-audit.json").read_text(encoding="utf-8-sig"))
        if cls.audit["sourceHead"] != BASELINE_HEAD or cls.audit["logSha256"] != BASELINE_LOG_SHA:
            raise ValueError("Historical baseline receipt differs")

    def test_real_baseline_log_and_immutable_source_are_reconciled(self):
        result = review.verify_regression_log(BASELINE_HEAD, self.log, BASELINE_LOG_SHA)
        self.assertEqual(result["passed"], 3340)
        self.assertEqual(result["skipped"], 65)
        self.assertEqual(result["conditionalObservations"], 36)
        self.assertEqual(result["skipInventorySha256"], review.REVIEWED_SKIP_INVENTORY_SHA)

    def test_same_count_different_test_or_gate_is_refused(self):
        for field,value in (("test","ReplacementTest.NotReviewed"),("gate","QUICKCLIP_TEST_CAPTURE")):
            with self.subTest(field=field):
                altered=copy.deepcopy(self.audit)
                altered["tests"][0][field]=value
                with self.assertRaises(ValueError):
                    review.require_regression(altered)

    def test_failures_missing_passes_unreviewed_conditions_and_unexecuted_gates_rejected(self):
        for key,value in (("failed",1),("passed",3339),("total",3404),("gatedDeclared",66),
                          ("gatedNotSkipped",[{"test":"Missing.Test"}]),
                          ("unreviewedConditionalPasses",["ConditionalTest.EarlyReturn"])):
            with self.subTest(key=key):
                altered=copy.deepcopy(self.audit)
                altered[key]=value
                if key=="passed": altered["total"]=altered["passed"]+altered["skipped"]
                with self.assertRaises(ValueError):
                    review.require_regression(altered)

    def test_unreviewed_log_hash_is_refused_without_audit(self):
        with patch.object(review.audit_skips,"audit") as audit:
            with self.assertRaises(ValueError):
                review.verify_regression_log(BASELINE_HEAD,self.log,"0"*64)
            audit.assert_not_called()

    def test_post_exit_receipt_cannot_replace_counts_inventory_or_condition_count(self):
        result=review.require_regression(self.audit)
        receipt=dict(head=BASELINE_HEAD,buildLog=str(self.log),buildLogSha256=BASELINE_LOG_SHA,**result)
        with patch.object(review,"verify_regression_log",return_value=result):
            review.verify_receipt(receipt)
            for key,value in (("passed",3341),("skipped",56),("conditionalObservations",0),("skipInventorySha256","0"*64)):
                with self.subTest(key=key):
                    with self.assertRaises(ValueError):
                        review.verify_receipt(dict(receipt,**{key:value}))

if __name__=="__main__":
    unittest.main()
