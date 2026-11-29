param(
    [string]$SingBoxSource,
    [string]$Version = '2026.11.29.1'
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d{4}\.\d{1,2}\.\d{1,2}\.\d{1,9}$') { throw 'Invalid release version.' }
$appRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$trustedEngineHash = 'B838DE45BD0B2E6DDBED1977E4745622F7DFFAB3B293807FF4C6B1B640FED909'
if ([string]::IsNullOrWhiteSpace($SingBoxSource)) {
    $candidates = @(
        (Join-Path $PSScriptRoot 'sing-box\sing-box.exe'),
        (Join-Path $appRoot 'sing-box\sing-box.exe')
    )
    $relDir = Join-Path $PSScriptRoot 'releases'
    if (Test-Path -LiteralPath $relDir) {
        $candidates += (Get-ChildItem -LiteralPath $relDir -Directory | Sort-Object Name -Descending | ForEach-Object { Join-Path $_.FullName 'sing-box\sing-box.exe' })
    }
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            if ((Get-FileHash -LiteralPath $candidate -Algorithm SHA256).Hash -eq $trustedEngineHash) {
                $SingBoxSource = $candidate
                break
            }
        }
    }
}
if ([string]::IsNullOrWhiteSpace($SingBoxSource)) {
    throw 'Pass -SingBoxSource <path\to\sing-box.exe> matching trusted SHA256 B838DE...0909 (or place it in windows\sing-box\sing-box.exe).'
}
$engine = Get-Item -LiteralPath ([IO.Path]::GetFullPath($SingBoxSource)) -Force
if ($engine.PSIsContainer -or ($engine.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'sing-box input must be a regular file.' }
if ((Get-FileHash -LiteralPath $engine.FullName -Algorithm SHA256).Hash -ne $trustedEngineHash) { throw 'sing-box input is not the trusted engine.' }
if (-not (Test-Path -LiteralPath (Join-Path $appRoot 'transport\bin\kz-vk-transport.exe') -PathType Leaf)) {
    & (Join-Path $appRoot 'transport\Build-Transport.ps1')
}
if (-not (Test-Path -LiteralPath (Join-Path $appRoot 'transport\bin\kz-vk-full-transport-v4.exe') -PathType Leaf)) {
    & (Join-Path $appRoot 'transport\Build-FullV4.ps1')
}
$releaseRoot = Join-Path $PSScriptRoot ('releases\' + $Version)
if (Test-Path -LiteralPath $releaseRoot) { throw 'Release already exists. Preserve it; use a new release version.' }
New-Item -ItemType Directory -Path $releaseRoot | Out-Null
& (Join-Path $PSScriptRoot 'Build.ps1') -OutputFile (Join-Path $releaseRoot 'KZ-VPN.exe')
foreach ($subdir in @('transport\Diagnostic','transport\bin','sing-box')) { New-Item -ItemType Directory -Path (Join-Path $releaseRoot $subdir) | Out-Null }
$runtime = @(
 'transport\Diagnostic\Common.ps1',
 'transport\Diagnostic\Start-Diagnostic.ps1',
 'transport\Diagnostic\ProcessHost.cs',
 'transport\Diagnostic\private-location.json',
 'transport\bin\kz-vk-transport.exe',
 'transport\bin\build-manifest.json',
 'transport\bin\kz-vk-full-transport.exe',
 'transport\bin\full-build-manifest.json'
)
foreach ($relative in $runtime) {
    $source = Join-Path $appRoot $relative
    if ($relative -eq 'transport\bin\kz-vk-full-transport.exe') { $source = Join-Path $appRoot 'transport\bin\kz-vk-full-transport-v4.exe' }
    if ($relative -eq 'transport\bin\full-build-manifest.json') { $source = Join-Path $appRoot 'transport\bin\full-build-manifest-v4.json' }
    $target = Join-Path $releaseRoot $relative
    $item = Get-Item -LiteralPath $source
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Runtime input must be a regular file.' }
    Copy-Item -LiteralPath $source -Destination $target
    if ((Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $target).Hash) { throw 'Runtime copy differs.' }
}
Copy-Item -LiteralPath (Join-Path $appRoot 'transport\upstream\LICENSE') -Destination (Join-Path $releaseRoot 'transport\LICENSE')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.txt') -Destination (Join-Path $releaseRoot 'README.txt')
$engineTarget = Join-Path $releaseRoot 'sing-box\sing-box.exe'
Copy-Item -LiteralPath $engine.FullName -Destination $engineTarget
if ((Get-FileHash -LiteralPath $engineTarget -Algorithm SHA256).Hash -ne $trustedEngineHash) { throw 'Packaged sing-box does not match the trusted engine.' }
$files = @('KZ-VPN.exe','README.txt','transport\LICENSE','sing-box\sing-box.exe') + $runtime
$hashes = [ordered]@{}
foreach ($relative in $files) { $hashes[$relative] = (Get-FileHash -LiteralPath (Join-Path $releaseRoot $relative) -Algorithm SHA256).Hash }
$manifest = [ordered]@{
    version=$Version
    built_utc=[DateTime]::UtcNow.ToString('o')
    scope='Local personal release. Standard VPN plus experimental full-PC VK mode and separate diagnostics.'
    verification_boundary='Registration key path: the raw server answer is journaled before validation, profiles are prepared offline and applied only while the VPN and Claude are idle. Offline checks only; no live registration, VPN switch or network test was performed.'
    private_profiles='Prepared profiles are written into the existing protected private folder; the release copies no profile and no device key. The full VK profile is generated on the first VK start from live adapter and DNS data.'
    network_policy='No new global VK kill switch. VK failure cleans owned components/proxy; ordinary non-VPN traffic may resume. Persistent Claude.exe-only WFP blocks with dynamic verified ordinary-interface permits. Old global rules are removed only by explicit disconnect after ownership validation.'
    browser_compatibility='VK enables an owned WinINET HTTP/HTTPS loopback proxy after numeric SOCKS and domain HTTP CONNECT egress probes. Previous options are journaled before mutation, restored before owned engine shutdown, and recoverable on explicit disconnect after a crash. Engine set_system_proxy remains false. Other applications proxy settings are not overwritten on conflicting recovery.'
    helper_source='../../Transport/upstream (matching modified GPL-3.0 source retained locally)'
    files_sha256=$hashes
}
[IO.File]::WriteAllText((Join-Path $releaseRoot 'release-manifest.json'),($manifest | ConvertTo-Json -Depth 5),[Text.UTF8Encoding]::new($false))
Get-Item -LiteralPath (Join-Path $releaseRoot 'KZ-VPN.exe') | Select-Object FullName,Length
