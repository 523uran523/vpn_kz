param([switch]$UpdateExisting)
$ErrorActionPreference = 'Stop'
$vpnFolder = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$vpnExe = Join-Path $vpnFolder 'windows\releases\2026.10.25.1\KZ-VPN.exe'
if (-not (Test-Path -LiteralPath $vpnExe -PathType Leaf)) { throw 'KZ-VPN.exe was not found.' }
$desktop = [Environment]::GetFolderPath('Desktop')
if ([string]::IsNullOrWhiteSpace($desktop)) { throw 'Desktop folder is unavailable.' }
$vpnShortcut = Join-Path $desktop 'KZ.lnk'
$vpnShell = New-Object -ComObject WScript.Shell
if (Test-Path -LiteralPath $vpnShortcut) {
    if (-not $UpdateExisting) { throw 'KZ.lnk already exists; use -UpdateExisting after inspecting it.' }
    $existing = $vpnShell.CreateShortcut($vpnShortcut)
    if ($existing.TargetPath -ne $vpnExe -or $existing.Arguments -ne '') {
        throw 'Existing KZ.lnk points to a different target; refusing to change it.'
    }
}
$vpnLink = $vpnShell.CreateShortcut($vpnShortcut)
$vpnLink.TargetPath = $vpnExe
$vpnLink.Arguments = ''
$vpnLink.WorkingDirectory = $vpnFolder
$vpnLink.IconLocation = $vpnExe + ',0'
$vpnLink.Description = 'KZ VPN 2026.10.19.1'
$vpnLink.WindowStyle = 1
$vpnLink.Save()
# Shell Link header: LinkFlags at offset 0x14; SLDF_RUNAS_USER is 0x2000.
$vpnBytes = [IO.File]::ReadAllBytes($vpnShortcut)
if ($vpnBytes.Length -lt 76 -or [BitConverter]::ToUInt32($vpnBytes,0) -ne 76) { throw 'Unexpected Shell Link header.' }
$vpnFlags = [BitConverter]::ToUInt32($vpnBytes,20) -bor 0x2000
[BitConverter]::GetBytes([uint32]$vpnFlags).CopyTo($vpnBytes,20)
[IO.File]::WriteAllBytes($vpnShortcut,$vpnBytes)
$vpnVerifiedBytes = [IO.File]::ReadAllBytes($vpnShortcut)
$vpnVerified = $vpnShell.CreateShortcut($vpnShortcut)
if ($vpnVerified.TargetPath -ne $vpnExe -or $vpnVerified.Arguments -ne '' -or
    $vpnVerified.WorkingDirectory -ne $vpnFolder -or $vpnVerified.IconLocation -ne ($vpnExe + ',0') -or
    ([BitConverter]::ToUInt32($vpnVerifiedBytes,20) -band 0x2000) -eq 0) { throw 'Shortcut verification failed.' }
[pscustomobject]@{ Shortcut=$vpnShortcut; Target=$vpnVerified.TargetPath; Administrator=$true; Icon=$vpnVerified.IconLocation; Launched=$false }
