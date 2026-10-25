$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$toolRoot = Join-Path $PSScriptRoot '.tools'
New-Item -ItemType Directory -Force -Path $toolRoot | Out-Null

function Get-VerifiedArchive($url, $path, $algorithm, $expected) {
    for ($attempt=1; $attempt -le 16; $attempt++) {
        if ((Test-Path -LiteralPath $path) -and (Get-FileHash -LiteralPath $path -Algorithm $algorithm).Hash -eq $expected.ToUpperInvariant()) { return }
        & curl.exe --fail --http1.1 --location --continue-at - --connect-timeout 20 --max-time 90 --silent --show-error --output $path $url
        if ($LASTEXITCODE -ne 0) { Write-Output ("Resuming download, attempt " + $attempt) }
    }
    if ((Get-FileHash -LiteralPath $path -Algorithm $algorithm).Hash -eq $expected.ToUpperInvariant()) { return }
    throw "Archive integrity verification failed: $([IO.Path]::GetFileName($path))"
}

$jdkRoot = Join-Path $toolRoot 'jdk'
if (-not (Test-Path -LiteralPath $jdkRoot)) {
    $jdkAssets = Invoke-RestMethod 'https://api.adoptium.net/v3/assets/latest/17/hotspot?architecture=x64&image_type=jdk&os=windows&vendor=eclipse'
    $jdkPackage = $jdkAssets[0].binary.package
    $jdkArchive = Join-Path $toolRoot $jdkPackage.name
    Write-Output 'Downloading verified JDK 17'
    Get-VerifiedArchive $jdkPackage.link $jdkArchive 'SHA256' $jdkPackage.checksum
    $jdkStage = Join-Path $toolRoot 'jdk-extract'
    New-Item -ItemType Directory -Force -Path $jdkStage | Out-Null
    Expand-Archive -LiteralPath $jdkArchive -DestinationPath $jdkStage -Force
    $jdkFolders = @(Get-ChildItem -LiteralPath $jdkStage -Directory)
    if ($jdkFolders.Count -ne 1) { throw 'Unexpected JDK archive layout' }
    Move-Item -LiteralPath $jdkFolders[0].FullName -Destination $jdkRoot
}
Write-Output 'JDK 17 ready'

$sdkRoot = Join-Path $toolRoot 'sdk'
New-Item -ItemType Directory -Force -Path $sdkRoot | Out-Null
[xml]$repository = (& curl.exe --fail --http1.1 --location --connect-timeout 20 --max-time 60 --silent --show-error 'https://dl.google.com/android/repository/repository2-1.xml' | Out-String)
function Install-SdkArchive($packageId, $destination) {
    if (Test-Path -LiteralPath $destination) { Write-Output "$packageId already ready"; return }
    $package = $repository.SelectSingleNode("//*[local-name()='remotePackage' and @path='$packageId']")
    if (-not $package) { throw "SDK package not found: $packageId" }
    $archives = @($package.archives.archive)
    $archive = $archives | Where-Object { $_.'host-os' -eq 'windows' -or -not $_.'host-os' } | Select-Object -First 1
    $complete = $archive.complete
    if (-not $complete.url) { throw "No Windows archive: $packageId" }
    $download = Join-Path $toolRoot ([IO.Path]::GetFileName($complete.url))
    $checksumNode = $complete.SelectSingleNode('checksum')
    $hashType = $checksumNode.GetAttribute('type')
    $algorithm = if ($hashType) { $hashType.ToUpperInvariant().Replace('-', '') } else { 'SHA1' }
    Write-Output "Downloading verified $packageId"
    Get-VerifiedArchive ('https://dl.google.com/android/repository/' + $complete.url) $download $algorithm $checksumNode.InnerText
    $staging = Join-Path $toolRoot ($packageId.Replace(';','-') + '-extract')
    New-Item -ItemType Directory -Force -Path $staging | Out-Null
    Expand-Archive -LiteralPath $download -DestinationPath $staging -Force
    $folders = @(Get-ChildItem -LiteralPath $staging -Directory)
    if ($folders.Count -ne 1) { throw "Unexpected archive layout: $packageId" }
    New-Item -ItemType Directory -Force -Path (Split-Path $destination -Parent) | Out-Null
    Move-Item -LiteralPath $folders[0].FullName -Destination $destination
    Write-Output "$packageId ready"
}
Install-SdkArchive 'platforms;android-35' (Join-Path $sdkRoot 'platforms\android-35')
Install-SdkArchive 'build-tools;35.0.0' (Join-Path $sdkRoot 'build-tools\35.0.0')
Install-SdkArchive 'ndk;27.2.12479018' (Join-Path $sdkRoot 'ndk\27.2.12479018')
Write-Output 'Android toolchain ready'
