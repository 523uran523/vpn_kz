param(
    [Parameter(Mandatory=$true)][string]$VkCallUrl
)
$ErrorActionPreference = 'Stop'
$vkRoot = $PSScriptRoot
$vkHelper = Join-Path $vkRoot 'bin\kz-vk-transport.exe'
$vkManifest = Get-Content -LiteralPath (Join-Path $vkRoot 'bin\build-manifest.json') -Raw | ConvertFrom-Json
if ((Get-FileHash -LiteralPath $vkHelper -Algorithm SHA256).Hash -ne $vkManifest.executable_sha256) { throw 'Helper checksum mismatch.' }
if ($VkCallUrl -notmatch '^https://vk\.ru/call/join/[A-Za-z0-9_-]+$') { throw 'Expected a VK call invitation URL.' }
$vkPrivateRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'KzVpnControl\VK-Test'
if ([string]::IsNullOrEmpty([Environment]::GetFolderPath('LocalApplicationData'))) { throw 'Local application data directory unavailable.' }
$vkPublicPath = Join-Path $vkRoot 'client-public.key'
if (Test-Path -LiteralPath $vkPublicPath) { throw 'Public staging key already exists; inspect before replacing.' }
for ($vkParent = Split-Path -Parent $vkPrivateRoot; $vkParent; $vkParent = Split-Path -Parent $vkParent) {
    if ((Test-Path -LiteralPath $vkParent) -and ((Get-Item -LiteralPath $vkParent).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Reparse point in private directory path refused.' }
}
if (Test-Path -LiteralPath $vkPrivateRoot) { throw 'Private test material already exists; preserve it, do not overwrite keys.' }
# Secrets never go into this OneDrive source/build folder.
New-Item -ItemType Directory -Path $vkPrivateRoot | Out-Null
$vkIdentity = [Security.Principal.WindowsIdentity]::GetCurrent().User
$vkAcl = New-Object Security.AccessControl.DirectorySecurity
$vkAcl.SetOwner($vkIdentity)
$vkAcl.SetAccessRuleProtection($true,$false)
foreach ($vkSid in @($vkIdentity.Value,'S-1-5-18','S-1-5-32-544')) {
    $vkRule = New-Object Security.AccessControl.FileSystemAccessRule((New-Object Security.Principal.SecurityIdentifier($vkSid)),'FullControl','ContainerInherit,ObjectInherit','None','Allow')
    $vkAcl.AddAccessRule($vkRule)
}
Set-Acl -LiteralPath $vkPrivateRoot -AclObject $vkAcl
$vkAppliedAcl = Get-Acl -LiteralPath $vkPrivateRoot
if (-not $vkAppliedAcl.AreAccessRulesProtected) { throw 'Private directory ACL inheritance remains enabled.' }
$vkAllowedSids = @($vkIdentity.Value,'S-1-5-18','S-1-5-32-544')
foreach ($vkAppliedRule in $vkAppliedAcl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])) {
    if ($vkAppliedRule.IdentityReference.Value -notin $vkAllowedSids -or $vkAppliedRule.AccessControlType -ne 'Allow') { throw 'Unexpected private directory ACL entry.' }
}
if ((Get-Item -LiteralPath $vkPrivateRoot).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse point refused.' }
$vkKeyPath = Join-Path $vkPrivateRoot 'client-key.json'
$vkKeyResult = & $vkHelper keygen -out $vkKeyPath | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or $vkKeyResult.state -ne 'key_created') { throw 'Client key generation failed.' }
$vkHelperConfig = [ordered]@{
    version=1; listen='127.0.0.1:19090'; client='127.0.0.1:19091'
    server='212.19.134.251:56001'; vk_call_url=$VkCallUrl
    num_conns=1; credential_mode='anonymous-link'; allow_anonymous_link=$true
}
$vkConfigPath = Join-Path $vkPrivateRoot 'transport.json'
[IO.File]::WriteAllText($vkConfigPath, ($vkHelperConfig | ConvertTo-Json), (New-Object Text.UTF8Encoding($false)))
& $vkHelper check -config $vkConfigPath
if ($LASTEXITCODE -ne 0) { throw 'Offline transport validation failed.' }
# Only this public key leaves the private directory for server staging.
[IO.File]::WriteAllText($vkPublicPath, ($vkKeyResult.public_key + "`n"), (New-Object Text.UTF8Encoding($false)))
[pscustomobject]@{Status='PREPARED_OFFLINE_ONLY';PrivateDirectory=$vkPrivateRoot;ClientPublicKey=$vkKeyResult.public_key;PublicKeyFile=$vkPublicPath;VPNChanged=$false}
