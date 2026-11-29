$ErrorActionPreference = 'Stop'
$mirrorExe = Join-Path $PSScriptRoot '.tools\scrcpy-win64-v5.0.1\scrcpy.exe'
if (-not (Test-Path -LiteralPath $mirrorExe -PathType Leaf)) { throw 'scrcpy is not installed' }
$desktopPath = [Environment]::GetFolderPath('DesktopDirectory')
if (-not (Test-Path -LiteralPath $desktopPath -PathType Container)) { throw 'Desktop directory not found' }
$shortcutPath = Join-Path $desktopPath 'Android — экран телефона.lnk'
$shell = New-Object -ComObject WScript.Shell
if (Test-Path -LiteralPath $shortcutPath) {
    $old = $shell.CreateShortcut($shortcutPath)
    if ($old.TargetPath -ne $mirrorExe) { throw 'An unrelated shortcut already exists; preserving it' }
}
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $mirrorExe
$shortcut.WorkingDirectory = Split-Path $mirrorExe -Parent
$shortcut.Arguments = '--no-audio --no-clipboard-autosync --max-size=1400 --window-height=850 --window-title=Android-USB'
$shortcut.Description = 'Экран и управление Android по USB (scrcpy). Требуется разрешённая отладка по USB.'
$shortcut.IconLocation = $mirrorExe + ',0'
$shortcut.Save()
$verify = $shell.CreateShortcut($shortcutPath)
if ($verify.TargetPath -ne $mirrorExe -or -not (Test-Path -LiteralPath $shortcutPath)) { throw 'Shortcut verification failed' }
Write-Output ('Created: ' + $shortcutPath)
