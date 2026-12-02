"""Offline synthetic receipt tests; no app, UIA, updater or fixture profile access."""
import copy
import unittest
from verify_probes import verify_update_preview, UPDATE_CASE, UPDATE_REASON, UPDATE_SCOPE

HASH="A"*64

def event(kind, **data):
    return dict(kind=kind,data=data)

def gate(phase):
    return event("update_preview_gate",phase=phase,automaticDisabled=True,manualDisabled=True,
                 preference=False,observedPreference=False,reason=UPDATE_REASON,settingsHash=HASH,scope=UPDATE_SCOPE)

class UpdatePreviewReceiptTests(unittest.TestCase):
    def setUp(self):
        self.events=[event("case_start",id=UPDATE_CASE),gate("before"),
                     event("toggle",id="Startintray"),gate("after"),
                     event("case_result",id=UPDATE_CASE,status="passed")]

    def verify(self,planned=None,saved=False):
        return verify_update_preview(self.events,[UPDATE_CASE] if planned is None else planned,HASH,saved)

    def test_correct_receipts_preserve_unrelated_mutation(self):
        result=self.verify()
        self.assertIs(result["updateActionRequested"],False)
        self.assertIs(result["preferenceUnchanged"],True)
        self.assertEqual(result["scope"],UPDATE_SCOPE)

    def test_no_settings_case(self):
        self.events=[]
        self.assertIsNone(self.verify(["gallery.search"]))

    def test_unplanned_gate_rejected(self):
        with self.assertRaisesRegex(ValueError,"Unexpected"):
            self.verify(["gallery.search"])

    def test_missing_and_duplicate_gate_rejected(self):
        original=copy.deepcopy(self.events)
        for events in (original[:3]+original[4:],original[:2]+[gate("before")]+original[2:]):
            with self.subTest(events=len(events)):
                self.events=events
                with self.assertRaisesRegex(ValueError,"Missing, duplicate or misordered"):
                    self.verify()

    def test_reordered_and_outside_case_rejected(self):
        original=copy.deepcopy(self.events)
        self.events=[original[0],original[3],original[2],original[1],original[4]]
        with self.assertRaisesRegex(ValueError,"receipt mismatch"):
            self.verify()
        self.events=[original[1],original[0],original[2],original[3],original[4]]
        with self.assertRaisesRegex(ValueError,"misordered"):
            self.verify()

    def test_disabled_reason_and_preference_must_be_exact(self):
        original=copy.deepcopy(self.events)
        for key,value in (("automaticDisabled",False),("manualDisabled",False),
                          ("reason","No newer release"),("preference",True),
                          ("observedPreference",True),("settingsHash","B"*64),
                          ("automaticDisabled",1),("scope","service calls verified")):
            with self.subTest(key=key,value=value):
                self.events=copy.deepcopy(original)
                self.events[1]["data"][key]=value
                with self.assertRaisesRegex(ValueError,"receipt mismatch"):
                    self.verify()

    def test_actual_saved_preference_must_be_off(self):
        with self.assertRaisesRegex(ValueError,"must remain off"):
            self.verify(saved=True)

    def test_update_actions_refused_even_outside_case(self):
        original=copy.deepcopy(self.events)
        for kind,id in (("toggle","Checkforupdatesautomatically"),("invoke","CheckForUpdatesNow")):
            with self.subTest(kind=kind):
                self.events=[event(kind,id=id)]+original
                with self.assertRaisesRegex(ValueError,"action requested"):
                    self.verify()

    def test_failed_scenario_never_passes(self):
        self.events[-1]["data"]["status"]="failed"
        with self.assertRaisesRegex(ValueError,"scenario failed"):
            self.verify()

if __name__=="__main__":
    unittest.main(verbosity=2)
