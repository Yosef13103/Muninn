from pathlib import Path as P
import shutil
r=P('qa/pacing-test/src')
p=r/'Muninn.ObsHost'
shutil.copytree('src/Muninn.ObsHost',p,ignore=shutil.ignore_patterns('bin','obj'))
for f in ['Muninn/ProjectCredits.cs','Muninn/Recording/Obs/ObsGameTarget.cs','Muninn/Recording/Obs/ObsStockModuleGate.cs','Muninn/Recording/Obs/ObsHookEpoch.cs']:
 (r/f).parent.mkdir(exist_ok=True,parents=True)
 shutil.copy2('src/'+f,r/f)
f=p/'ObsSharedFrame.cs'
s=f.read_text(encoding='utf-8-sig')
assert s.count('    private void Publish()\n    {')==1
s=s.replace('    private void Publish()\n    {','''    // Test-only dropped callbacks. Never built into the product tree.
    private int _testTick;
    private void Publish()
    {
        if (_hadGameFrame && ++_testTick % 180 is 55 or 135 or 136) return;''')
f.write_text(s)
