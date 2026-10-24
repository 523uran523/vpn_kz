param([switch]$SkipNative, [ValidateSet('app','phone-app')][string]$AppDirectory = 'phone-app', [string]$AppId = '', [string]$Label = '')
$ErrorActionPreference = 'Stop'
$androidRoot = $PSScriptRoot
Set-Location -LiteralPath $androidRoot
function Native-Path($path) { $prefix=$androidRoot.TrimEnd('\')+'\'; if($path.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)){return $path.Substring($prefix.Length)};return $path }
$appRoot = Join-Path $androidRoot $AppDirectory
$manifestFile = Join-Path $appRoot 'src\main\AndroidManifest.xml'
[xml]$appManifest = Get-Content -Raw -Encoding UTF8 $manifestFile
$appVersion = $appManifest.manifest.GetAttribute('versionName','http://schemas.android.com/apk/res/android')
if($appVersion -notmatch '^\d+\.\d+\.\d+$'){throw 'Invalid application version'}
$manifestPackage = $appManifest.manifest.package
if($AppId -and $AppId -notmatch '^[a-zA-Z][a-zA-Z0-9_]*(\.[a-zA-Z][a-zA-Z0-9_]*)+$'){throw 'Invalid application id'}
$variant = if($AppId){($AppId -split '\.')[-1]}else{''}
$toolRoot = Join-Path $androidRoot '.tools'
$jdk = Join-Path $toolRoot 'jdk'
$sdk = Join-Path $toolRoot 'sdk'
$buildTools = Join-Path $sdk 'build-tools\35.0.0'
$androidJar = Join-Path $sdk 'platforms\android-35\android.jar'
$transportRoot = Join-Path (Split-Path $androidRoot -Parent) 'Transport'
$go = Join-Path $transportRoot 'toolchain\go\bin\go.exe'
$env:JAVA_HOME = $jdk
$env:GOTOOLCHAIN = 'local'
$env:GOPROXY = 'off'
$env:GOSUMDB = 'off'
$env:GOMODCACHE = Join-Path $transportRoot 'cache\modules'
$env:GOPATH = Join-Path $androidRoot '.build\gopath'
$env:GOCACHE = Join-Path $androidRoot '.build\gocache'
$run = Join-Path $androidRoot ('.build\run-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
$nativeDir = Join-Path $androidRoot '.build\native'
New-Item -ItemType Directory -Force -Path $run,$nativeDir | Out-Null
function Assert-Exit($step) { if ($LASTEXITCODE -ne 0) { throw "$step failed ($LASTEXITCODE)" } }

if (-not $SkipNative) {
    $env:GOOS = 'windows'
    $env:GOARCH = 'amd64'
    $env:CGO_ENABLED = '0'
    Push-Location (Join-Path $androidRoot 'native')
    try {
        & $go test profile.go profile_test.go -count=1
        Assert-Exit 'Offline profile/key checks'
        $env:GOOS = 'android'
        $env:GOARCH = 'arm64'
        $env:CGO_ENABLED = '1'
        $clang = Join-Path $sdk 'ndk\27.2.12479018\toolchains\llvm\prebuilt\windows-x86_64\bin\clang.exe'
        $env:CC = '"' + $clang + '" --target=aarch64-linux-android26'
        & $go build -mod=mod -buildvcs=false -trimpath -tags 'with_gvisor,with_clash_api,with_utls' -buildmode=c-shared -ldflags '-s -w -checklinkname=0 -extldflags=-Wl,-z,max-page-size=16384' -o (Join-Path $nativeDir 'libkzvk.so') .
        Assert-Exit 'Android native library'
    } finally { Pop-Location }
}
if (-not (Test-Path (Join-Path $nativeDir 'libkzvk.so'))) { throw 'Native library missing' }
$res = Join-Path $appRoot 'src\main\res'
$compiled = Join-Path $run 'resources.zip'
& (Join-Path $buildTools 'aapt2.exe') compile --dir (Native-Path $res) -o (Native-Path $compiled)
Assert-Exit 'Resources'
$gen = Join-Path $run 'generated'
$classes = Join-Path $run 'classes'
$dex = Join-Path $run 'dex'
New-Item -ItemType Directory -Force -Path $gen,$classes,$dex | Out-Null
$base = Join-Path $run 'base.apk'
$manifestForLink = $manifestFile
if ($Label) {
    $manifestText = Get-Content -Raw -Encoding UTF8 $manifestFile
    $manifestText = [regex]::Replace($manifestText, 'android:label="[^"]*"', { param($match) 'android:label="' + $Label + '"' })
    $manifestForLink = Join-Path $run 'AndroidManifest.link.xml'
    [System.IO.File]::WriteAllText($manifestForLink, $manifestText, (New-Object System.Text.UTF8Encoding($false)))
}
$linkArgs = @('link','-o',(Native-Path $base),'-I',(Native-Path $androidJar),'--manifest',(Native-Path $manifestForLink),'--java',(Native-Path $gen),'--min-sdk-version','26','--target-sdk-version','35','-R',(Native-Path $compiled),'--auto-add-overlay')
if ($AppId -and $AppId -ne $manifestPackage) { $linkArgs += @('--rename-manifest-package',$AppId,'--custom-package',$manifestPackage) }
& (Join-Path $buildTools 'aapt2.exe') @linkArgs
Assert-Exit 'Manifest/resources link'
$sources = @(Get-ChildItem -LiteralPath (Join-Path $appRoot 'src\main\java'),$gen -Filter '*.java' -Recurse | ForEach-Object FullName)
& (Join-Path $jdk 'bin\javac.exe') -encoding UTF-8 --release 8 -classpath $androidJar -d $classes @sources
Assert-Exit 'Java compilation'
$classesJar = Join-Path $run 'classes.jar'
& (Join-Path $jdk 'bin\jar.exe') cf $classesJar -C $classes .
Assert-Exit 'Java archive'
& (Join-Path $jdk 'bin\java.exe') -cp (Join-Path $buildTools 'lib\d8.jar') com.android.tools.r8.D8 --lib $androidJar --min-api 26 --output $dex $classesJar
Assert-Exit 'DEX compilation'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$staging = Join-Path $run 'apk-content'
New-Item -ItemType Directory -Force -Path (Join-Path $staging 'lib\arm64-v8a'),(Join-Path $staging 'assets') | Out-Null
Copy-Item -LiteralPath (Join-Path $dex 'classes.dex') -Destination (Join-Path $staging 'classes.dex') -Force
Copy-Item -LiteralPath (Join-Path $nativeDir 'libkzvk.so') -Destination (Join-Path $staging 'lib\arm64-v8a\libkzvk.so') -Force
Copy-Item -LiteralPath (Join-Path $transportRoot 'upstream\LICENSE') -Destination (Join-Path $staging 'assets\LICENSE-GPL-3.0.txt') -Force
& (Join-Path $jdk 'bin\jar.exe') uf (Native-Path $base) -C (Native-Path $staging) classes.dex -C (Native-Path $staging) lib/arm64-v8a/libkzvk.so -C (Native-Path $staging) assets/LICENSE-GPL-3.0.txt
Assert-Exit 'APK content packaging'
$aligned = Join-Path $run 'aligned.apk'
& (Join-Path $buildTools 'zipalign.exe') -P 16 -f 4 (Native-Path $base) (Native-Path $aligned)
Assert-Exit 'APK alignment'
$privateDir = Join-Path $androidRoot '.private'
New-Item -ItemType Directory -Force -Path $privateDir | Out-Null
$keystore = Join-Path $privateDir 'development.jks'
if (-not (Test-Path -LiteralPath $keystore)) {
    & (Join-Path $jdk 'bin\keytool.exe') -genkeypair -keystore $keystore -storepass android -keypass android -alias androiddebugkey -keyalg RSA -keysize 3072 -validity 3650 -dname 'CN=VK Tunnel Local Development'
    Assert-Exit 'Development signing key'
}
$apk = Join-Path $run ('VK-Tunnel-'+$appVersion+($(if($variant){'-'+$variant}else{''}))+'-arm64.apk')
& (Join-Path $jdk 'bin\java.exe') -jar (Join-Path $buildTools 'lib\apksigner.jar') sign --ks $keystore --ks-key-alias androiddebugkey --ks-pass pass:android --key-pass pass:android --out $apk $aligned
Assert-Exit 'APK signing'
& (Join-Path $jdk 'bin\java.exe') -jar (Join-Path $buildTools 'lib\apksigner.jar') verify --verbose $apk
Assert-Exit 'APK signature verification'
& (Join-Path $buildTools 'zipalign.exe') -c -P 16 -v 4 (Native-Path $apk) | Select-Object -Last 1
Assert-Exit 'APK final alignment verification'
[pscustomobject]@{APK=$apk;AppId=$(if($AppId){$AppId}else{$manifestPackage});Label=$(if($Label){$Label}else{'VK Tunnel'});SHA256=(Get-FileHash -LiteralPath $apk -Algorithm SHA256).Hash;Bytes=(Get-Item -LiteralPath $apk).Length} | ConvertTo-Json
