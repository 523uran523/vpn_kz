$ErrorActionPreference='Stop'
$androidRoot=$PSScriptRoot
$adb=Join-Path $androidRoot '.tools\scrcpy-win64-v5.0.1\adb.exe'
$request=Get-Content -Raw -Encoding UTF8 (Join-Path $androidRoot 'phone-peer-request.json')|ConvertFrom-Json
$phoneKey=(& $adb shell run-as local.kzvk.android cat files/public-key.txt).Trim()
if($LASTEXITCODE -ne 0 -or $phoneKey -ne $request.public_key){throw 'Phone identity does not match the prepared peer request'}
$locatorFile=Join-Path (Split-Path $androidRoot -Parent) 'transport\Diagnostic\private-location.json'
$locator=Get-Content -Raw -Encoding UTF8 $locatorFile|ConvertFrom-Json
$sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
if($sid -ne $locator.owner_sid){throw 'Private profile belongs to a different Windows identity'}
$profileRoot=[IO.Path]::GetFullPath($locator.private_root)
$allowedRoot='C:\Users\523ur\AppData\Local\Packages\OpenAI.Codex_2p2nqsd0c76g0\LocalCache\Local\KzVpnControl\'
if(-not $profileRoot.StartsWith($allowedRoot,[StringComparison]::OrdinalIgnoreCase)){throw 'Unexpected private profile location'}
$transport=Get-Content -Raw -Encoding UTF8 (Join-Path $profileRoot 'transport.json')|ConvertFrom-Json
$full=Get-Content -Raw -Encoding UTF8 (Join-Path $profileRoot 'sing-box-vk-full-v1.json')|ConvertFrom-Json
$endpoints=@($full.endpoints|Where-Object {$_.type -eq 'wireguard'})
if($endpoints.Count -ne 1 -or @($endpoints[0].peers).Count -ne 1){throw 'Unexpected public peer structure'}
if($transport.server -ne '212.19.134.251:56001' -or $transport.credential_mode -ne 'anonymous-link' -or -not $transport.allow_anonymous_link){throw 'Unexpected VK transport profile'}
$settings=[ordered]@{version=1;server=$transport.server;vk_call_url=$transport.vk_call_url;peer_public_key=$endpoints[0].peers[0].public_key;address='10.77.77.3/32';dns=@('1.1.1.1','1.0.0.1');mtu=1280}
$payload=$settings|ConvertTo-Json -Depth 4 -Compress
$processInfo=[Diagnostics.ProcessStartInfo]::new()
$processInfo.FileName=$adb
$processInfo.UseShellExecute=$false
$processInfo.CreateNoWindow=$true
$processInfo.RedirectStandardInput=$true
$processInfo.RedirectStandardOutput=$true
$processInfo.RedirectStandardError=$true
$processInfo.StandardInputEncoding=[Text.UTF8Encoding]::new($false)
$processInfo.StandardOutputEncoding=[Text.UTF8Encoding]::new($false)
foreach($arg in @('shell','-T','run-as','local.kzvk.android','tee','files/pending-settings.json')){$processInfo.ArgumentList.Add($arg)}
$proc=[Diagnostics.Process]::Start($processInfo)
$proc.StandardInput.Write($payload)
$proc.StandardInput.Close()
$discardOutput=$proc.StandardOutput.ReadToEnd()
$discardError=$proc.StandardError.ReadToEnd()
$proc.WaitForExit()
if($proc.ExitCode -ne 0 -or $discardOutput -ne $payload){throw 'Private USB settings transfer failed; no private output is reproduced'}
& $adb shell run-as local.kzvk.android chmod 600 files/pending-settings.json
if($LASTEXITCODE -ne 0){throw 'Cannot secure pending app settings'}
& $adb shell am start -f 0x10008000 -n 'local.kzvk.android/.MainActivity'|Out-Null
if($LASTEXITCODE -ne 0){throw 'Cannot open settings screen'}
Write-Output 'Settings transferred into private app storage. App opened for local validation and encryption only. VPN was not activated.'
