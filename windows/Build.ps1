param([string]$OutputFile)
$ErrorActionPreference = 'Stop'
$appRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputFile)) { $OutputFile = Join-Path $PSScriptRoot 'KZ-VPN.exe' }
$OutputFile = [IO.Path]::GetFullPath($OutputFile)
$outputFolder = Split-Path -Parent $OutputFile
if (-not (Test-Path -LiteralPath $outputFolder)) { New-Item -ItemType Directory -Path $outputFolder | Out-Null }
$frameworkRoot = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$references = @(
 'C:\Windows\Microsoft.NET\assembly\GAC_MSIL\PresentationFramework\v4.0_4.0.0.0__31bf3856ad364e35\PresentationFramework.dll',
 'C:\Windows\Microsoft.NET\assembly\GAC_64\PresentationCore\v4.0_4.0.0.0__31bf3856ad364e35\PresentationCore.dll',
 'C:\Windows\Microsoft.NET\assembly\GAC_MSIL\WindowsBase\v4.0_4.0.0.0__31bf3856ad364e35\WindowsBase.dll',
 'C:\Windows\Microsoft.NET\assembly\GAC_MSIL\System.Xaml\v4.0_4.0.0.0__b77a5c561934e089\System.Xaml.dll',
 'C:\Windows\Microsoft.NET\assembly\GAC_MSIL\System.Numerics\v4.0_4.0.0.0__b77a5c561934e089\System.Numerics.dll',
 'System.Management.dll', 'System.Xml.Linq.dll', 'System.Web.Extensions.dll'
)
$options = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', "/out:$OutputFile", "/win32icon:$PSScriptRoot\design\kz-app-icon.ico", "/resource:$PSScriptRoot\design\kz-app-icon.ico,KzIcon.ico", "/resource:$PSScriptRoot\Theme.xaml,KzTheme.xaml")
$options += $references | ForEach-Object { '/r:' + $_ }
$options += @("$PSScriptRoot\Settings.cs", "$PSScriptRoot\Core.cs", "$PSScriptRoot\Ui.cs", "$PSScriptRoot\Main.cs", "$PSScriptRoot\ModeSwitch.cs", "$PSScriptRoot\VkDiagnosticRunner.cs", "$PSScriptRoot\VkTestWindow.cs", "$PSScriptRoot\ReleaseInfo.cs", "$appRoot\transport\Diagnostic\ProcessHost.cs")
$options += @("$PSScriptRoot\VkRuntime.cs", "$PSScriptRoot\VkFullProfile.cs", "$PSScriptRoot\NetworkGuard.cs", "$PSScriptRoot\VkNetworkChecks.cs")
$options += "$PSScriptRoot\FilePathSafety.cs"
$options += "$PSScriptRoot\VkBrowserProxy.cs"
$options += "$PSScriptRoot\VkPerformance.cs"
$options += @("$PSScriptRoot\ClaudeNetworkGuard.cs", "$PSScriptRoot\ClaudeProtection.cs")
$options += @("$PSScriptRoot\DeviceIdentity.cs", "$PSScriptRoot\EnrollClient.cs", "$PSScriptRoot\EnrollmentSetup.cs", "$PSScriptRoot\LogStore.cs")
$options += @("$PSScriptRoot\NetworkBench.cs", "$PSScriptRoot\BenchWindow.cs", "$PSScriptRoot\ConnectionWindow.cs")
$options += "$PSScriptRoot\SettingsWindow.cs"
& "$frameworkRoot\csc.exe" @options
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
Get-Item -LiteralPath $OutputFile | Select-Object FullName, Length
