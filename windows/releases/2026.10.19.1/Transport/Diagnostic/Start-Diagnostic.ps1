param(
    [Parameter(Mandatory=$true)][ValidateSet('START-ISOLATED-MIXED-TEST')][string]$Confirm,
    [string]$SingBoxPath = (Join-Path $env:USERPROFILE 'VPS\Windows\sing-box\sing-box.exe'),
    [switch]$ProbeOnce,
    [switch]$PreflightOnly,
    [ValidatePattern('^Local\\KzVkGui-[a-f0-9]{32}$')][string]$GuiStopEvent
)
. (Join-Path $PSScriptRoot 'Common.ps1')
Write-Output 'KZVK_STAGE:local-preflight'
if ($GuiStopEvent) { Write-Output ('KZVK_CONTEXT:child_sid='+[Security.Principal.WindowsIdentity]::GetCurrent().User.Value) }
try {
$root=Get-DiagPrivateRoot
$profilePath=Join-Path $root 'sing-box-diagnostic.json'
$transportPath=Join-Path $root 'transport.json'
$statePath=Join-Path $root 'diagnostic-running.json'
if (Test-Path -LiteralPath $statePath) { throw 'A diagnostic controller state exists. Use Stop-Diagnostic first; do not remove it blindly.' }
Assert-DiagPrivateAcl $profilePath
Assert-DiagPrivateAcl $transportPath
Assert-DiagProfile (Read-DiagJson $profilePath)
$artifacts=Get-DiagArtifacts $SingBoxPath
Assert-DiagPortsFree
} catch {
    $reason = 'local-check'
    $message = $_.Exception.Message
    if ($_.Exception -is [Management.Automation.CommandNotFoundException]) { $reason='missing-command' }
    elseif ($message -like 'Private VK profile directory is not accessible:*') { $reason='private-directory' }
    elseif ($message -like '*another Windows account*') { $reason='wrong-account' }
    elseif ($message -like '*ACL*' -or $message -like '*another account*' -or $message -like '*unexpected owner*') { $reason='private-acl' }
    elseif ($message -like '*already occupied*') { $reason='port-busy' }
    elseif ($message -like '*checksum mismatch*') { $reason='checksum' }
    elseif ($message -like '*controller state exists*') { $reason='existing-test' }
    Write-Output ('KZVK_REASON:'+$reason)
    Write-Output ('KZVK_ERROR:'+$_.Exception.GetType().Name)
    if ($_.Exception -is [Management.Automation.CommandNotFoundException] -and $_.CategoryInfo.TargetName -match '^[A-Za-z]+(-[A-Za-z]+)+$') { Write-Output ('KZVK_COMMAND:'+$_.CategoryInfo.TargetName) }
    Write-Host 'FAIL [local-preflight]: private profile is unavailable or a local check failed. No VPN was started or stopped.' -ForegroundColor Red
    Write-Host $_.Exception.Message
    exit 1
}

if ($PreflightOnly) {
    try {
        Invoke-DiagOfflineCheck $artifacts $profilePath $transportPath
        Write-Output 'KZVK_RESULT:PASS'
        Write-Host ('PASS [local-preflight]: '+$root) -ForegroundColor Green
        Write-Host 'Both configurations checked offline. No network connection, VPN or Claude changes.'
        exit 0
    } catch {
        Write-Output 'KZVK_REASON:offline-check'
        Write-Host 'FAIL [local-preflight]: offline executable validation failed. No connection attempted.' -ForegroundColor Red
        Write-Host $_.Exception.Message
        exit 1
    }
}

# Lock reviewed binaries/configurations against write/delete for the test lifetime.
$locks=New-Object 'Collections.Generic.List[IDisposable]'
$hostOwner=$null; $stopEvent=$null; $stateCreated=$false; $probePassed=$false; $failure=$false; $stoppedCleanly=$false; $stage='local-preflight'
try {
    foreach($path in @($artifacts.Engine,$artifacts.Helper,$profilePath,$transportPath)) { $locks.Add((New-Object IO.FileStream($path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read))) }
    $null=Get-DiagArtifacts $SingBoxPath
    Assert-DiagProfile (Read-DiagJson $profilePath)
    Invoke-DiagOfflineCheck $artifacts $profilePath $transportPath
    if ($GuiStopEvent) {
        $eventName=$GuiStopEvent
        $stopEvent=[Threading.EventWaitHandle]::OpenExisting($eventName,[Security.AccessControl.EventWaitHandleRights]::Synchronize)
    } else {
    $eventName='Local\KzVkDiagnostic-'+[Guid]::NewGuid().ToString('N')
    $eventSecurity=New-Object Security.AccessControl.EventWaitHandleSecurity
    $currentSid=[Security.Principal.WindowsIdentity]::GetCurrent().User
    $eventRule=New-Object Security.AccessControl.EventWaitHandleAccessRule($currentSid,'FullControl','Allow')
    $eventSecurity.SetAccessRuleProtection($true,$false)
    $eventSecurity.AddAccessRule($eventRule)
    $created=$false
    $stopEvent=New-Object Threading.EventWaitHandle($false,[Threading.EventResetMode]::ManualReset,$eventName,[ref]$created,$eventSecurity)
    if(-not $created){throw 'Unexpected diagnostic event collision.'}
    }
    if($stopEvent.WaitOne(0)){throw 'Single probe cancelled by user.'}
    Write-DiagNewJson $statePath ([ordered]@{version=1;event_name=$eventName;controller_pid=$PID;controller_start_ticks=(Get-Process -Id $PID).StartTime.ToUniversalTime().Ticks})
    $stateCreated=$true
    $hostOwner=New-Object KzVkDiagnostic.ProcessHost
    $stage='vk-transport'
    Write-Output ('KZVK_STAGE:'+$stage)
    $helper=$hostOwner.Start($artifacts.Helper,('run -config "'+$transportPath+'"'),$true)
    Write-Host 'Starting only the isolated VK transport. Existing VPN is unchanged.'
    $deadline=[DateTime]::UtcNow.AddSeconds(35)
    $ready=$false
    while([DateTime]::UtcNow -lt $deadline -and -not $stopEvent.WaitOne(250)) {
        if($helper.HasExited){throw 'Transport helper exited. Existing VPN is unchanged.'}
        $line=$hostOwner.LatestStatus
        if($line){ try{$status=$line|ConvertFrom-Json}catch{$status=$null}; if($status -and $status.state -eq 'transport_ready' -and $status.active_conns -gt 0){$ready=$true;break}; if($status -and $status.state -eq 'error'){throw 'Transport requires attention; raw details suppressed. No mixed proxy was started.'} }
    }
    if($stopEvent.WaitOne(0)){return}
    if(-not $ready){throw 'Transport did not become ready; isolated child will stop.'}
    # Recheck remaining ports, without stopping any pre-existing process.
    $ip=[Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties()
    if(@($ip.GetActiveTcpListeners()|Where-Object{$_.Port -eq 10980}).Count -gt 0 -or @($ip.GetActiveUdpListeners()|Where-Object{$_.Port -eq 19091}).Count -gt 0){throw 'Mixed/WireGuard port collision; no process will be replaced.'}
    $stage='local-proxy'
    Write-Output ('KZVK_STAGE:'+$stage)
    $engine=$hostOwner.Start($artifacts.Engine,('run -c "'+$profilePath+'"'),$false)
    Write-Host 'Diagnostic child started: mixed 127.0.0.1:10980. Transport readiness is NOT VPN/bypass verification.'
    if($ProbeOnce) {
        $listenDeadline=[DateTime]::UtcNow.AddSeconds(5)
        $listening=$false
        while([DateTime]::UtcNow -lt $listenDeadline -and -not $stopEvent.WaitOne(250)){
            if($engine.HasExited -or $helper.HasExited){throw 'Diagnostic child exited before the single probe.'}
            $listeners=@(Get-NetTCPConnection -State Listen -LocalPort 10980 -ErrorAction SilentlyContinue)
            if(@($listeners|Where-Object{$_.OwningProcess -eq $engine.Id -and $_.LocalAddress -eq '127.0.0.1'}).Count -eq 1){$listening=$true;break}
        }
        if($stopEvent.WaitOne(0)){throw 'Single probe cancelled by user.'}
        if(-not $listening){throw 'Cannot confirm the owned mixed listener; no external probe sent.'}
        $curl=Join-Path $env:SystemRoot 'System32\curl.exe'
        Assert-DiagRegularFile $curl
        $locks.Add((New-Object IO.FileStream($curl,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)))
        # --disable ignores .curlrc; explicit numeric SOCKS and target, no proxy bypass.
        # No redirects/retries: only this exact IPv4 HTTPS endpoint is contacted.
        $stage='encrypted-egress'
        Write-Output ('KZVK_STAGE:'+$stage)
        $result=$hostOwner.Probe($curl,'--disable --silent --show-error --fail --noproxy "" --proxy socks5://127.0.0.1:10980 --connect-timeout 10 --max-time 15 --proto =https https://1.1.1.1/cdn-cgi/trace',17000)
        $ipMatches=[regex]::Matches($result.Output,'(?m)^ip=([^\r\n]+)\r?$')
        $probePassed=($result.ExitCode -eq 0 -and $ipMatches.Count -eq 1 -and $ipMatches[0].Groups[1].Value -ceq '212.19.134.251' -and -not $helper.HasExited -and -not $engine.HasExited)
        if(-not $probePassed){throw 'Single SOCKS probe did not confirm the expected Kazakhstan egress; raw response suppressed.'}
    } else {
    Write-Host 'Keep this controller open. Press Ctrl+C or use Stop-Diagnostic.ps1 to stop only its children.'
    while(-not $stopEvent.WaitOne(500)) { if($helper.HasExited -or $engine.HasExited){throw 'One diagnostic child exited; stopping only this test.'} }
    }
} catch {
    $failure=$true
    Write-Output ('KZVK_REASON:'+$stage)
    Write-Host ('FAIL ['+$stage+']: isolated diagnostic did not complete. No ordinary VPN was stopped or reconfigured.') -ForegroundColor Red
} finally {
    if($hostOwner){try{$hostOwner.Dispose();$stoppedCleanly=$true}catch{$failure=$true;Write-Host 'Could not confirm all diagnostic children stopped. Preserve the marker for review.' -ForegroundColor Red}}else{$stoppedCleanly=$true}
    if($stopEvent){$stopEvent.Dispose()}
    foreach($item in $locks){$item.Dispose()}
    if($stoppedCleanly -and $stateCreated -and (Test-Path -LiteralPath $statePath)) {
        # Remove only our own exact, non-secret marker, after verifying its event identity.
        $state=Read-DiagJson $statePath
        if($state.event_name -eq $eventName){Remove-Item -LiteralPath $statePath}
    }
    if($stoppedCleanly){Write-Host 'This diagnostic controller stopped its own children only. Existing VPN and Claude untouched.'}
}
if($ProbeOnce -and $probePassed -and -not $failure){Write-Output 'KZVK_RESULT:PASS';Write-Host 'PASS: explicit SOCKS probe returned the expected Kazakhstan IP. This is NOT a whitelist or leak-protection test.' -ForegroundColor Green}
if($failure){exit 1}
