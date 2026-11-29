$ErrorActionPreference = 'Stop'
$vkRoot = $PSScriptRoot
$vkGo = Join-Path $vkRoot 'toolchain\go\bin\go.exe'
if (-not (Test-Path -LiteralPath $vkGo -PathType Leaf)) {
    $sysGo = Get-Command go -ErrorAction SilentlyContinue
    if (-not $sysGo) { throw 'Go compiler not found (neither transport\toolchain\go\bin\go.exe nor go in PATH).' }
    $vkGo = $sysGo.Source
} else {
    $env:GOTOOLCHAIN='local'
    $env:GOCACHE=Join-Path $vkRoot 'cache\build'
    $env:GOPATH=Join-Path $vkRoot 'cache\gopath'
    $env:GOMODCACHE=Join-Path $vkRoot 'cache\modules'
    $env:GOPROXY='off'
}
$env:CGO_ENABLED='0'
$output = Join-Path $vkRoot 'bin\kz-vk-full-transport-v4.exe'
if (Test-Path -LiteralPath $output) { throw 'Preserve existing v4 binary. Use a new name.' }
Push-Location (Join-Path $vkRoot 'upstream')
try {
    & $vkGo mod verify
    if ($LASTEXITCODE -ne 0) { throw 'Dependency integrity check failed' }
    & $vkGo test ./cmd/kz-vk-transport -count=1 -timeout=60s
    if ($LASTEXITCODE -ne 0) { throw 'Helper tests failed' }
    & $vkGo test ./pkg/proxy -run 'Test(LocalSRTP|SRTPSessionClose|LocalManualAuth)' -count=1 -timeout=60s -v
    if ($LASTEXITCODE -ne 0) { throw 'Write-bound, teardown or manual-auth tests failed' }
    & $vkGo build -buildvcs=false -trimpath -o $output ./cmd/kz-vk-transport
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    $manifest = [ordered]@{upstream='https://github.com/anton48/vk-turn-proxy-ios'; base_commit='a13e19e10488f13c4d0bde63a14957e31a5c1acd'; local_changes='V3 plus two-second active SRTP write bound on the owned control socket, serialized data writes, close deadline preservation and numeric stall/reconnect counters. Authentication and private config unchanged.'; executable_sha256=(Get-FileHash -LiteralPath $output).Hash; verification='Offline helper, manual-auth, blocked-write and concurrent teardown tests'; license='GPL-3.0; source in ../upstream'}
    [IO.File]::WriteAllText((Join-Path $vkRoot 'bin\full-build-manifest-v4.json'), ($manifest | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
    $manifest
} finally { Pop-Location }
