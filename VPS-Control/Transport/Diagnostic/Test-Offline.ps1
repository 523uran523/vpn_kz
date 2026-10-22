param([string]$SingBoxPath=(Join-Path $env:USERPROFILE 'VPS\Windows\sing-box\sing-box.exe'))
. (Join-Path $PSScriptRoot 'Common.ps1')
$count=0
function Assert-Test([bool]$Condition,[string]$Name){if(-not $Condition){throw ('FAIL: '+$Name)};Write-Host ('PASS: '+$Name);$script:count++}
$errors=$null
foreach($file in Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.ps1'){
    $tokens=$null;$parseErrors=$null
    $null=[Management.Automation.Language.Parser]::ParseFile($file.FullName,[ref]$tokens,[ref]$parseErrors)
    Assert-Test ($parseErrors.Count -eq 0) ('syntax '+$file.Name)
}
# Deliberately public deterministic test vectors, NOT real client/server keys.
$private=[Convert]::ToBase64String([byte[]](1..32))
$public=[Convert]::ToBase64String([byte[]](33..64))
$profile=New-DiagProfile $private $public
Assert-Test ($profile.inbounds.Count -eq 1 -and $profile.inbounds[0].type -eq 'mixed' -and $profile.inbounds[0].listen -eq '127.0.0.1' -and $profile.inbounds[0].listen_port -eq 10980) 'one loopback mixed inbound'
Assert-Test ($profile.inbounds[0].set_system_proxy -eq $false -and -not $profile.Contains('dns')) 'no system proxy and no DNS section'
Assert-Test ($profile.endpoints.Count -eq 1 -and $profile.endpoints[0].system -eq $false -and $profile.endpoints[0].listen_port -eq 19091 -and $profile.endpoints[0].mtu -eq 1280) 'userspace-only WireGuard and fixed client port'
Assert-Test ($profile.endpoints[0].peers[0].address -eq '127.0.0.1' -and $profile.endpoints[0].peers[0].port -eq 19090) 'fixed transport endpoint'
Assert-Test ($profile.route.rules[0].ip_version -eq 6 -and $profile.route.rules[0].action -eq 'reject' -and $profile.route.rules[1].action -eq 'reject') 'IPv6 and domain requests rejected'
Assert-DiagProfile ($profile|ConvertTo-Json -Depth 20|ConvertFrom-Json)
Assert-Test $true 'exact template roundtrip'
$bad=$profile|ConvertTo-Json -Depth 20|ConvertFrom-Json
$bad.inbounds[0].set_system_proxy=$true
$blocked=$false;try{Assert-DiagProfile $bad}catch{$blocked=$true}
Assert-Test $blocked 'tampered proxy-setting rejected'
$bad=$profile|ConvertTo-Json -Depth 20|ConvertFrom-Json
$bad.endpoints[0].system=$true
$blocked=$false;try{Assert-DiagProfile $bad}catch{$blocked=$true}
Assert-Test $blocked 'system interface rejected'
$artifacts=Get-DiagArtifacts $SingBoxPath
Initialize-DiagProcessHost
$eventName='Local\KzVkDiagnostic-'+[Guid]::NewGuid().ToString('N')
$eventSecurity=New-Object Security.AccessControl.EventWaitHandleSecurity
$sid=[Security.Principal.WindowsIdentity]::GetCurrent().User
$eventSecurity.SetAccessRuleProtection($true,$false)
$eventSecurity.AddAccessRule((New-Object Security.AccessControl.EventWaitHandleAccessRule($sid,'FullControl','Allow')))
$created=$false
$localEvent=New-Object Threading.EventWaitHandle($false,[Threading.EventResetMode]::ManualReset,$eventName,[ref]$created,$eventSecurity)
try {
    $signal=[Threading.EventWaitHandle]::OpenExisting($eventName,[Security.AccessControl.EventWaitHandleRights]::Modify)
    try{$null=$signal.Set()}finally{$signal.Dispose()}
    Assert-Test ($created -and $localEvent.WaitOne(0)) 'private named stop event API'
} finally {$localEvent.Dispose()}
$temp=Join-Path ([IO.Path]::GetTempPath()) ('kz-vk-public-vectors-'+[Guid]::NewGuid().ToString('N')+'.json')
try {
    Write-DiagNewJson $temp $profile
    $exit=[KzVkDiagnostic.ProcessHost]::Check($artifacts.Engine,('check -c "'+$temp+'"'),15000)
    Assert-Test ($exit -eq 0) 'sing-box 1.14.1 offline syntax check (no run)'
} finally { if(Test-Path -LiteralPath $temp){Remove-Item -LiteralPath $temp} }
Write-Host ('PASS: '+$count+' checks. No helper run, external network, active VPN or route changes.')
