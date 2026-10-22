. (Join-Path $PSScriptRoot 'Common.ps1')
$root=Get-DiagPrivateRoot
$statePath=Join-Path $root 'diagnostic-running.json'
if(-not (Test-Path -LiteralPath $statePath)){Write-Host 'No diagnostic controller marker. No process was touched.';return}
Assert-DiagPrivateAcl $statePath
$state=Read-DiagJson $statePath
if($state.version -ne 1 -or $state.event_name -notmatch '^Local\\KzVkDiagnostic-[0-9a-f]{32}$'){throw 'Invalid diagnostic marker; no process was touched.'}
try{$event=[Threading.EventWaitHandle]::OpenExisting($state.event_name,[Security.AccessControl.EventWaitHandleRights]::Modify)}catch{throw 'Controller stop event is unavailable. Do not kill sing-box by name; review this stale marker.'}
try{$null=$event.Set()}finally{$event.Dispose()}
Write-Host 'Stop requested for this diagnostic controller only. The ordinary VPN is not affected.'
