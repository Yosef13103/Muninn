$labdir=$pwd.Path;
function Invoke-TitleProbe([string]$label,[string]$test,[string]$monitor){
$log="$labdir\$label.log"
$h=Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList 'app/Muninn.Tests.dll' -WindowStyle Hidden -WorkingDirectory $labdir -RedirectStandardOutput $log -RedirectStandardError "$log.err" -PassThru
$timer=[Diagnostics.Stopwatch]::StartNew()
while(!$h.HasExited -and $timer.Elapsed.TotalSeconds -lt 50){
 Start-Sleep -Milliseconds 70
 if((Get-Content $log -Tail 3 -ErrorAction SilentlyContinue) -match 'resumed.mkv'){break}
}
if(!$h.HasExited -and $timer.Elapsed.TotalSeconds -lt 50){& .\Churn.exe $monitor $test |Tee-Object -FilePath "$log.control"}
if(!$h.WaitForExit(20000)){throw 'Test still running'}
Get-Content $log |ForEach-Object { $r=$_|ConvertFrom-Json;$v=$r.value;if($v.diag -and !$v.held){[string]$r.seconds+' '+$v.diag+' loss='+$v.loss+' alive='+$v.alive+' exact='+$v.exact+' packets='+$v.ring.VideoPackets};if($v.file){$v.file+' '+$v.error}}
}
