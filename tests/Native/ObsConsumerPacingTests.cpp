#include "../../src/QuickClip.Capture/ObsConsumerPacing.h"
#include <cassert>
#include <iostream>

int main()
{
    qc::ObsConsumerPacing pace;
    pace.Reset(100);
    assert(!pace.Ready(5'000'099));
    assert(pace.Ready(5'000'100));
    pace.slotTimeouts=3; pace.timelineWaits=2; pace.copies=4; pace.missingSlots=1;
    pace.submitted=4; pace.packets=3;
    pace.explicitCurrent.Add(5); pace.explicitCurrent.Add(12);
    pace.slotHold.Add(30); pace.slotHold.Add(20);
    pace.submitPath.Add(9); pace.drainPath.Add(11);
    pace.frameGate.Add(2); pace.frameGate.Add(40); pace.displayWaits=6; pace.selfVerifications=1;
    assert(pace.Format(5'000'100) ==
        "OBS consumer pacing: interval-us=5000000 slot-timeouts=3 timeline-waits=2 copies=4 missing-slots=1 submitted=4 replay-packets=3\n"
        "CPU wall us: explicit-current-count=2 explicit-current-total=17 explicit-current-max=12 "
        "hold-count=2 hold-total=50 hold-max=30 submit-path-count=1 submit-path-total=9 submit-path-max=9 "
        "drain-path-count=1 drain-path-total=11 drain-path-max=11 "
        "frame-gate-count=2 frame-gate-total=42 frame-gate-max=40 display-waits=6 self-verifications=1");
    // Large values still fit the fixed buffer without truncation.
    qc::ObsConsumerPacing big;
    big.Reset(0);
    big.slotTimeouts=big.timelineWaits=big.copies=big.missingSlots=big.submitted=big.packets=
        big.displayWaits=big.selfVerifications=9'223'372'036'854'775'807LL;
    for (auto* t : {&big.explicitCurrent,&big.slotHold,&big.submitPath,&big.drainPath,&big.frameGate})
        t->count=t->totalUs=t->maxUs=9'223'372'036'854'775'807LL;
    const auto wide = big.Format(9'223'372'036'854'775'807LL);
    assert(wide.size() < 1152 && wide.ends_with("self-verifications=9223372036854775807"));
    pace.Reset(6'000'000);
    assert(pace.startedUs==6'000'000 && pace.slotTimeouts==0 && pace.timelineWaits==0 &&
           pace.copies==0 && pace.missingSlots==0 && pace.submitted==0 && pace.packets==0);
    assert(pace.explicitCurrent.count==0 && pace.explicitCurrent.totalUs==0 && pace.explicitCurrent.maxUs==0 &&
           pace.slotHold.count==0 && pace.submitPath.count==0 && pace.drainPath.count==0);
    assert(pace.frameGate.count==0 && pace.displayWaits==0 && pace.selfVerifications==0);
    std::cout << "OBS consumer pacing aggregation PASS\n";
}
