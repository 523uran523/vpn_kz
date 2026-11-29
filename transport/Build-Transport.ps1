$ErrorActionPreference = 'Stop'
$vkRoot = $PSScriptRoot
$vkSource = Join-Path $vkRoot 'upstream'
$vkGo = Join-Path $vkRoot 'toolchain\go\bin\go.exe'
$vkOutput = Join-Path $vkRoot 'bin'
$vkExpectedCommit = 'a13e19e10488f13c4d0bde63a14957e31a5c1acd'
if (Test-Path -LiteralPath (Join-Path $vkSource '.git')) {
    if ((& git -C $vkSource rev-parse HEAD).Trim() -ne $vkExpectedCommit) { throw 'Unexpected upstream commit.' }
}
if (-not (Test-Path -LiteralPath $vkGo -PathType Leaf)) {
    $sysGo = Get-Command go -ErrorAction SilentlyContinue
    if (-not $sysGo) { throw 'Go compiler not found (neither transport\toolchain\go\bin\go.exe nor go in PATH).' }
    $vkGo = $sysGo.Source
} else {
    $env:GOTOOLCHAIN = 'local'
    $env:GOCACHE = Join-Path $vkRoot 'cache\build'
    $env:GOPATH = Join-Path $vkRoot 'cache\gopath'
    $env:GOMODCACHE = Join-Path $vkRoot 'cache\modules'
    # Build/test only with dependencies previously fetched and verified by Go.
    $env:GOPROXY = 'off'
}
$env:CGO_ENABLED = '0'
New-Item -ItemType Directory -Path $vkOutput -Force | Out-Null
Push-Location $vkSource
try {
    & $vkGo mod verify
    if ($LASTEXITCODE -ne 0) { throw 'Module integrity verification failed.' }
    & $vkGo test ./pkg/proxy -run '^TestLocalManualAuth' -count=1 -timeout=45s
    if ($LASTEXITCODE -ne 0) { throw 'Authentication safety tests failed.' }
    & $vkGo test ./cmd/kz-vk-transport -count=1 -timeout=45s
    if ($LASTEXITCODE -ne 0) { throw 'Local helper tests failed.' }
    & $vkGo build -trimpath -o (Join-Path $vkOutput 'kz-vk-transport.exe') ./cmd/kz-vk-transport
    if ($LASTEXITCODE -ne 0) { throw 'Windows helper build failed.' }
    $vkManifest = [ordered]@{
        upstream = 'https://github.com/anton48/vk-turn-proxy-ios'
        commit = $vkExpectedCommit
        local_changes = 'pkg/proxy manual authentication safety adapter; cmd/kz-vk-transport loopback helper'
        go = (& $vkGo version)
        executable_sha256 = (Get-FileHash -LiteralPath (Join-Path $vkOutput 'kz-vk-transport.exe') -Algorithm SHA256).Hash
        license = 'GPL-3.0; matching modified source retained in ../upstream with LICENSE'
        verification = 'Offline unit tests only. No VK connection, TUN, routes, firewall, or VPN process changed.'
    }
    [IO.File]::WriteAllText((Join-Path $vkOutput 'build-manifest.json'), ($vkManifest | ConvertTo-Json), (New-Object Text.UTF8Encoding($false)))
    Get-Item -LiteralPath (Join-Path $vkOutput 'kz-vk-transport.exe') | Select-Object FullName,Length
} finally { Pop-Location }
