param(
    [Parameter(Mandatory=$true)][string]$ServerPublicParameters,
    [string]$SingBoxPath = (Join-Path $env:USERPROFILE 'VPS\Windows\sing-box\sing-box.exe')
)
. (Join-Path $PSScriptRoot 'Common.ps1')
$root=Get-DiagPrivateRoot
$keysPath=Join-Path $root 'client-key.json'
$transportPath=Join-Path $root 'transport.json'
Assert-DiagPrivateAcl $keysPath
Assert-DiagPrivateAcl $transportPath
$keys=Read-DiagJson $keysPath
$server=Read-DiagJson $ServerPublicParameters
$transport=Read-DiagJson $transportPath
if ($server.client_address -ne '10.77.77.2/32' -or $server.mtu -ne 1280 -or $server.relay_port -ne 56001 -or $server.transport -ne 'dtls-srtp' -or $transport.server -ne ($server.server_ip+':56001')) { throw 'Server public parameters do not match this isolated diagnostic.' }
Assert-DiagKey $keys.public_key
$profile=New-DiagProfile $keys.private_key $server.server_public_key
$path=Join-Path $root 'sing-box-diagnostic.json'
if (Test-Path -LiteralPath $path) { throw 'Diagnostic profile already exists. Preserve it; no overwrite.' }
$artifacts=Get-DiagArtifacts $SingBoxPath
Write-DiagNewJson $path $profile
Assert-DiagPrivateAcl $path
Assert-DiagProfile (Read-DiagJson $path)
$locks=New-Object 'Collections.Generic.List[IDisposable]'
try {
    foreach($lockedPath in @($artifacts.Engine,$artifacts.Helper,$path,$transportPath)) { $locks.Add((New-Object IO.FileStream($lockedPath,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read))) }
    $null=Get-DiagArtifacts $SingBoxPath
    Assert-DiagProfile (Read-DiagJson $path)
    Invoke-DiagOfflineCheck $artifacts $path $transportPath
} finally {foreach($lockedFile in $locks){$lockedFile.Dispose()}}
[pscustomobject]@{Status='PREPARED_OFFLINE_ONLY';ProfilePath=$path;VPNChanged=$false;NetworkAttempted=$false}
