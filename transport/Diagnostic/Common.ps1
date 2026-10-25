Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script:DiagEngineHash = 'B838DE45BD0B2E6DDBED1977E4745622F7DFFAB3B293807FF4C6B1B640FED909'
$script:DiagHelperHash = '58B420D4206E10246C1075145B0FFE024351BA06E4089ADA11CE760F8D839457'

function Get-DiagPrivateRoot {
    $root = $null
    $locatorPath = Join-Path $PSScriptRoot 'private-location.json'
    if (Test-Path -LiteralPath $locatorPath -PathType Leaf) {
        $location = Read-DiagJson $locatorPath
        if ($location.version -ne 1 -or @($location.PSObject.Properties).Count -ne 3) { throw 'Invalid private-directory locator.' }
        $currentSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        if ($location.owner_sid -cne $currentSid) { throw 'This VK profile belongs to another Windows account. Use the account that prepared it; do not regenerate keys.' }
        $locatedRoot = [string]$location.private_root
        if ($locatedRoot -notmatch '^[A-Za-z]:\\' -or $locatedRoot.IndexOfAny([char[]]@('"',"`r","`n")) -ge 0 -or $locatedRoot.IndexOf(':',2) -ge 0) { throw 'Invalid private-directory path.' }
        $root = [IO.Path]::GetFullPath($locatedRoot)
    } else {
        $local = [Environment]::GetFolderPath('LocalApplicationData')
        if ([string]::IsNullOrWhiteSpace($local)) { throw 'Local application data path unavailable.' }
        $root = Join-Path $local 'KzVpnControl\VK-Test'
    }
    if (-not (Test-Path -LiteralPath $root -PathType Container)) { throw ('Private VK profile directory is not accessible: '+$root+'. No connection attempted; do not regenerate keys.') }
    for ($part = $root; $part; $part = Split-Path -Parent $part) {
        if ((Get-Item -LiteralPath $part -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Private-directory path contains a reparse point.' }
    }
    Assert-DiagPrivateAcl $root
    return $root
}

function Assert-DiagPrivateAcl([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse points are not accepted.' }
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $allowed = @($identity,'S-1-5-18','S-1-5-32-544')
    $acl = Get-Acl -LiteralPath $Path
    $owner = $acl.GetOwner([Security.Principal.SecurityIdentifier]).Value
    $label = Split-Path -Leaf $Path
    if ($label -in @('VK-Test','transport.json','sing-box-diagnostic.json','client-key.json')) {
        [Console]::WriteLine('KZVK_ACL:'+ $label + ':owner=' + $owner)
    }
    if ($allowed -notcontains $owner) { throw 'Private directory/file has an unexpected owner.' }
    foreach ($rule in $acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])) {
        if ($rule.AccessControlType -eq 'Allow' -and $allowed -notcontains $rule.IdentityReference.Value) {
            if ($label -in @('VK-Test','transport.json','sing-box-diagnostic.json','client-key.json')) {
                [Console]::WriteLine('KZVK_ACL:'+ $label + ':unexpected_allow=' + $rule.IdentityReference.Value)
            }
            throw 'Private directory/file permits another account; fix its ACL before continuing.'
        }
    }
}

function Assert-DiagRegularFile([string]$Path) {
    if (-not [IO.Path]::IsPathRooted($Path) -or $Path.StartsWith('\\') -or $Path.StartsWith('//') -or $Path.IndexOfAny([char[]]@('"',"`r","`n")) -ge 0) { throw 'Expected an absolute local file path.' }
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Expected a regular file, not a link.' }
}

function Read-DiagJson([string]$Path) {
    Assert-DiagRegularFile $Path
    if ((Get-Item -LiteralPath $Path).Length -gt 65536) { throw 'JSON file exceeds the size limit.' }
    try { return Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json }
    catch { throw 'Invalid JSON file; contents suppressed.' }
}

function Assert-DiagKey([string]$Value) {
    try { $raw = [Convert]::FromBase64String($Value) } catch { throw 'Invalid WireGuard key encoding; value suppressed.' }
    if ($raw.Length -ne 32 -or [Convert]::ToBase64String($raw) -cne $Value -or @($raw | Where-Object { $_ -ne 0 }).Count -eq 0) { throw 'Invalid WireGuard key length/value; value suppressed.' }
}

function New-DiagProfile([string]$ClientPrivateKey,[string]$ServerPublicKey,[string]$ClientAddress='10.77.77.2/32') {
    if ($ClientAddress -cnotin @('10.77.77.2/32','10.77.77.3/32','10.77.77.4/32','10.77.77.5/32')) { throw 'Unknown individual client address.' }
    Assert-DiagKey $ClientPrivateKey
    Assert-DiagKey $ServerPublicKey
    return [ordered]@{
        log = [ordered]@{ disabled=$true }
        inbounds = @([ordered]@{ type='mixed'; tag='diagnostic-mixed'; listen='127.0.0.1'; listen_port=10980; set_system_proxy=$false })
        endpoints = @([ordered]@{
            type='wireguard'; tag='diagnostic-wg'; system=$false; mtu=1280
            address=@($ClientAddress); private_key=$ClientPrivateKey; listen_port=19091
            peers=@([ordered]@{ address='127.0.0.1'; port=19090; public_key=$ServerPublicKey; allowed_ips=@('0.0.0.0/0'); persistent_keepalive_interval=25 })
        })
        route = [ordered]@{
            rules=@(
                [ordered]@{ ip_version=6; action='reject' },
                [ordered]@{ domain_regex=@('.+'); action='reject' },
                [ordered]@{ ip_cidr=@('0.0.0.0/8','10.0.0.0/8','100.64.0.0/10','127.0.0.0/8','169.254.0.0/16','172.16.0.0/12','192.168.0.0/16','198.18.0.0/15','224.0.0.0/4','240.0.0.0/4'); action='reject' }
            )
            final='diagnostic-wg'
        }
    }
}

function ConvertTo-DiagCanonical($Value) {
    if ($null -eq $Value) { return 'null' }
    if ($Value -is [string] -or $Value -is [ValueType]) { return ConvertTo-Json -InputObject $Value -Compress }
    if ($Value -is [Collections.IDictionary]) {
        $pairs = @(); foreach ($name in @($Value.Keys | Sort-Object)) { $pairs += ((ConvertTo-Json -InputObject ([string]$name) -Compress)+':'+(ConvertTo-DiagCanonical $Value[$name])) }
        return '{'+($pairs -join ',')+'}'
    }
    if ($Value -is [Collections.IEnumerable]) { $items=@(); foreach($entry in $Value){$items += ConvertTo-DiagCanonical $entry}; return '['+($items -join ',')+']' }
    $pairs=@(); foreach($property in @($Value.PSObject.Properties | Sort-Object Name)){ $pairs += ((ConvertTo-Json -InputObject $property.Name -Compress)+':'+(ConvertTo-DiagCanonical $property.Value)) }; return '{'+($pairs -join ',')+'}'
}

function Assert-DiagProfile($Profile) {
    try {
        $expected = New-DiagProfile $Profile.endpoints[0].private_key $Profile.endpoints[0].peers[0].public_key $Profile.endpoints[0].address[0]
        if ((ConvertTo-DiagCanonical $Profile) -cne (ConvertTo-DiagCanonical $expected)) { throw 'Profile differs.' }
    } catch { throw 'Profile is not the exact reviewed mixed-only diagnostic template. No start allowed.' }
}

function Get-DiagArtifacts([string]$EnginePath) {
    Assert-DiagRegularFile $EnginePath
    if ((Get-FileHash -LiteralPath $EnginePath -Algorithm SHA256).Hash -ne $script:DiagEngineHash) { throw 'Pinned sing-box checksum mismatch.' }
    $transportRoot = Split-Path $PSScriptRoot -Parent
    $helper = Join-Path $transportRoot 'bin\kz-vk-transport.exe'
    $manifest = Read-DiagJson (Join-Path $transportRoot 'bin\build-manifest.json')
    Assert-DiagRegularFile $helper
    if ($manifest.executable_sha256 -ne $script:DiagHelperHash -or (Get-FileHash -LiteralPath $helper -Algorithm SHA256).Hash -ne $script:DiagHelperHash) { throw 'Pinned helper checksum mismatch.' }
    return [pscustomobject]@{Engine=$EnginePath;Helper=$helper;EngineHash=$script:DiagEngineHash;HelperHash=$script:DiagHelperHash}
}

function Write-DiagNewJson([string]$Path,$Value) {
    $data = [Text.Encoding]::UTF8.GetBytes(($Value | ConvertTo-Json -Depth 20))
    $stream = New-Object IO.FileStream($Path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $stream.Write($data,0,$data.Length); $stream.Flush($true) } finally { $stream.Dispose() }
}

function Assert-DiagPortsFree {
    $ip = [Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties()
    foreach ($endpoint in $ip.GetActiveTcpListeners()) { if ($endpoint.Port -eq 10980) { throw 'TCP 10980 is already occupied; existing process left alone.' } }
    foreach ($endpoint in $ip.GetActiveUdpListeners()) { if (@(10980,19090,19091) -contains $endpoint.Port) { throw 'A diagnostic UDP port is already occupied; existing process left alone.' } }
}

function Initialize-DiagProcessHost {
    if ('KzVkDiagnostic.ProcessHost' -as [type]) { return }
    Add-Type -Path (Join-Path $PSScriptRoot 'ProcessHost.cs')
}

function Invoke-DiagOfflineCheck($Artifacts,[string]$ProfilePath,[string]$TransportPath) {
    Initialize-DiagProcessHost
    $exit = [KzVkDiagnostic.ProcessHost]::Check($Artifacts.Engine,('check -c "'+$ProfilePath+'"'),15000)
    if ($exit -ne 0) { throw 'sing-box offline check failed; raw output suppressed to protect keys.' }
    $exit = [KzVkDiagnostic.ProcessHost]::Check($Artifacts.Helper,('check -config "'+$TransportPath+'"'),15000)
    if ($exit -ne 0) { throw 'Transport offline check failed; raw output suppressed.' }
}
