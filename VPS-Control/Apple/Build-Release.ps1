$ErrorActionPreference = 'Stop'
$appRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$releaseRoot = Join-Path $appRoot 'Releases\2026.10.19.1'
if (Test-Path -LiteralPath $releaseRoot) { throw 'Release already exists. Preserve it; use a new release version.' }
New-Item -ItemType Directory -Path $releaseRoot | Out-Null
& (Join-Path $PSScriptRoot 'Build.ps1') -OutputFile (Join-Path $releaseRoot 'KZ-VPN.exe')
foreach ($subdir in @('Transport\Diagnostic','Transport\bin')) { New-Item -ItemType Directory -Path (Join-Path $releaseRoot $subdir) | Out-Null }
$runtime = @(
 'Transport\Diagnostic\Common.ps1',
 'Transport\Diagnostic\Start-Diagnostic.ps1',
 'Transport\Diagnostic\ProcessHost.cs',
 'Transport\Diagnostic\private-location.json',
 'Transport\bin\kz-vk-transport.exe',
 'Transport\bin\build-manifest.json',
 'Transport\bin\kz-vk-full-transport.exe',
 'Transport\bin\full-build-manifest.json'
)
foreach ($relative in $runtime) {
    $source = Join-Path $appRoot $relative
    if ($relative -eq 'Transport\bin\kz-vk-full-transport.exe') { $source = Join-Path $appRoot 'Transport\bin\kz-vk-full-transport-v4.exe' }
    if ($relative -eq 'Transport\bin\full-build-manifest.json') { $source = Join-Path $appRoot 'Transport\bin\full-build-manifest-v4.json' }
    $target = Join-Path $releaseRoot $relative
    $item = Get-Item -LiteralPath $source
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Runtime input must be a regular file.' }
    Copy-Item -LiteralPath $source -Destination $target
    if ((Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $target).Hash) { throw 'Runtime copy differs.' }
}
Copy-Item -LiteralPath (Join-Path $appRoot 'Transport\upstream\LICENSE') -Destination (Join-Path $releaseRoot 'Transport\LICENSE')
Copy-Item -LiteralPath (Join-Path $appRoot 'WINDOWS-README.txt') -Destination (Join-Path $releaseRoot 'README.txt')
$files = @('KZ-VPN.exe','README.txt','Transport\LICENSE') + $runtime
$hashes = [ordered]@{}
foreach ($relative in $files) { $hashes[$relative] = (Get-FileHash -LiteralPath (Join-Path $releaseRoot $relative) -Algorithm SHA256).Hash }
$manifest = [ordered]@{
    version='2026.10.19.1'
    built_utc=[DateTime]::UtcNow.ToString('o')
    scope='Local personal release. Standard VPN plus experimental full-PC VK mode and separate diagnostics.'
    verification_boundary='Reference Windows build: KZ and VK labels now match their modes. Offline checks only; no live VPN switch or network test was performed while Claude was running.'
    private_profiles='Remain in existing private AppData / Codex package LocalCache and VPS folders; not copied into this release. The generated full profile reuses existing client keys.'
    network_policy='No new global VK kill switch. VK failure cleans owned components/proxy; ordinary non-VPN traffic may resume. Persistent Claude.exe-only WFP blocks with dynamic verified ordinary-interface permits. Old global rules are removed only by explicit disconnect after ownership validation.'
    browser_compatibility='VK enables an owned WinINET HTTP/HTTPS loopback proxy after numeric SOCKS and domain HTTP CONNECT egress probes. Previous options are journaled before mutation, restored before owned engine shutdown, and recoverable on explicit disconnect after a crash. Engine set_system_proxy remains false. Other applications proxy settings are not overwritten on conflicting recovery.'
    helper_source='../../Transport/upstream (matching modified GPL-3.0 source retained locally)'
    files_sha256=$hashes
}
[IO.File]::WriteAllText((Join-Path $releaseRoot 'release-manifest.json'),($manifest | ConvertTo-Json -Depth 5),[Text.UTF8Encoding]::new($false))
Get-Item -LiteralPath (Join-Path $releaseRoot 'KZ-VPN.exe') | Select-Object FullName,Length
