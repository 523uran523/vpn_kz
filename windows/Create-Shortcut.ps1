param(
    [string]$Version = '2026.11.27.2',
    [switch]$UpdateExisting
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d{4}\.\d{1,2}\.\d{1,2}\.\d{1,9}$') { throw 'Invalid release version.' }
$vpnFolder = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$releaseFolder = Join-Path $vpnFolder ('windows\releases\' + $Version)
$vpnExe = Join-Path $releaseFolder 'KZ-VPN.exe'
if (-not (Test-Path -LiteralPath $vpnExe -PathType Leaf)) { throw ('KZ-VPN.exe was not found in release ' + $Version + '.') }
$desktop = [Environment]::GetFolderPath('Desktop')
if ([string]::IsNullOrWhiteSpace($desktop)) { throw 'Desktop folder is unavailable.' }
$vpnShortcut = Join-Path $desktop 'KZ VPN.lnk'
$vpnShell = New-Object -ComObject WScript.Shell
if (Test-Path -LiteralPath $vpnShortcut) {
    if (-not $UpdateExisting) { throw 'KZ VPN.lnk already exists; use -UpdateExisting after inspecting it.' }
    $existing = $vpnShell.CreateShortcut($vpnShortcut)
    # Only a shortcut that already points inside this project's releases may be
    # repointed. Anything else belongs to the owner and is left untouched.
    $releasesRoot = [IO.Path]::GetFullPath((Join-Path $vpnFolder 'windows\releases'))
    $existingTarget = [IO.Path]::GetFullPath($existing.TargetPath)
    if (-not $existingTarget.StartsWith($releasesRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw ('Existing KZ VPN.lnk points outside this project; refusing to change it: ' + $existing.TargetPath)
    }
    if ($existing.Arguments -ne '') { throw 'Existing KZ VPN.lnk has arguments; refusing to change it.' }
}
$vpnLink = $vpnShell.CreateShortcut($vpnShortcut)
$vpnLink.TargetPath = $vpnExe
$vpnLink.Arguments = ''
$vpnLink.WorkingDirectory = $releaseFolder
$vpnLink.IconLocation = $vpnExe + ',0'
$vpnLink.Description = 'KZ VPN ' + $Version
$vpnLink.WindowStyle = 1
$vpnLink.Save()
# Shell Link header: LinkFlags at offset 0x14; SLDF_RUNAS_USER is 0x2000.
# WScript.Shell may drop the flag on save, so it is restored and then verified.
$vpnBytes = [IO.File]::ReadAllBytes($vpnShortcut)
if ($vpnBytes.Length -lt 76 -or [BitConverter]::ToUInt32($vpnBytes,0) -ne 76) { throw 'Unexpected Shell Link header.' }
$vpnFlags = [BitConverter]::ToUInt32($vpnBytes,20) -bor 0x2000
[BitConverter]::GetBytes([uint32]$vpnFlags).CopyTo($vpnBytes,20)
[IO.File]::WriteAllBytes($vpnShortcut,$vpnBytes)
$vpnVerifiedBytes = [IO.File]::ReadAllBytes($vpnShortcut)
$vpnVerified = $vpnShell.CreateShortcut($vpnShortcut)
if ($vpnVerified.TargetPath -ne $vpnExe -or $vpnVerified.Arguments -ne '' -or
    $vpnVerified.WorkingDirectory -ne $releaseFolder -or $vpnVerified.IconLocation -ne ($vpnExe + ',0') -or
    ([BitConverter]::ToUInt32($vpnVerifiedBytes,20) -band 0x2000) -eq 0) { throw 'Shortcut verification failed.' }
[pscustomobject]@{ Shortcut=$vpnShortcut; Target=$vpnVerified.TargetPath; Administrator=$true; Icon=$vpnVerified.IconLocation; Launched=$false }
