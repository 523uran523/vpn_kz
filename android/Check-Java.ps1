$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$jdk='.tools\jdk'
$buildTools='.tools\sdk\build-tools\35.0.0'
$androidJar='.tools\sdk\platforms\android-35\android.jar'
$appRoot='phone-app\src\main'
$out='.build\java-check-'+(Get-Date -Format 'yyyyMMdd-HHmmss')
New-Item -ItemType Directory -Force -Path $out,(Join-Path $out 'gen'),(Join-Path $out 'classes')|Out-Null
& (Join-Path $buildTools 'aapt2.exe') compile --dir (Join-Path $appRoot 'res') -o (Join-Path $out 'resources.zip')
if($LASTEXITCODE -ne 0){throw 'Resource compile failed'}
& (Join-Path $buildTools 'aapt2.exe') link -o (Join-Path $out 'resources.apk') -I $androidJar --manifest (Join-Path $appRoot 'AndroidManifest.xml') --java (Join-Path $out 'gen') -R (Join-Path $out 'resources.zip') --auto-add-overlay
if($LASTEXITCODE -ne 0){throw 'Resource link failed'}
$sources=@(Get-ChildItem -LiteralPath (Join-Path $appRoot 'java'),(Join-Path $out 'gen') -Filter '*.java' -Recurse|ForEach-Object FullName)
& (Join-Path $jdk 'bin\javac.exe') -encoding UTF-8 --release 8 -classpath $androidJar -d (Join-Path $out 'classes') @sources
if($LASTEXITCODE -ne 0){throw 'Java compile failed'}
Write-Output 'Android manifest, resources and Java compile PASS'
