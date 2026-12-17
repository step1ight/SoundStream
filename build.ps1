param([string]$OutDir = "$PSScriptRoot\build", [switch]$Tests)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$wpf = Join-Path $framework 'WPF'
New-Item -ItemType Directory -Force $OutDir | Out-Null
$compiler = @('/nologo','/langversion:5','/optimize+','/platform:x64','/codepage:65001','/win32icon:src\app.ico','/win32manifest:src\app.manifest',
"/r:$wpf\WindowsBase.dll","/r:$wpf\PresentationFramework.dll","/r:$wpf\PresentationCore.dll",'/r:System.Xaml.dll','/r:System.Net.Http.dll','/r:System.Runtime.Serialization.dll','/r:System.ServiceProcess.dll',
'/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:Microsoft.CSharp.dll','/res:native\SoundStream.dll,SoundStream.dll',
'/res:src\Theme.xaml,Theme.xaml','/res:LICENSE,LICENSE')
$sourceFiles = @('Apps','AudioRefresh','Compatibility','Devices','DeviceWatcher','DirectBus','DirectSetup','InputProbe','Engine','Guide','Library','MediaReader','MusicLevel','ChatAudio',
                 'PadPlayer','ProcessLoopback','Program','Screen','Language','Ui','Theme','ThemeDialog','LicenseView','Shortcuts','Settings','UpdateFeed','UpdatePackage','Updates','WindowsAudio') | ForEach-Object { "src\$_.cs" }
$ui = '/res:src\Window.xaml,Window.xaml'
& "$framework\csc.exe" @compiler $ui /target:winexe "/out:$OutDir\SoundStream.exe" @sourceFiles
if ($LASTEXITCODE) {throw 'Application build failed'}
if ($Tests) {
    $testSources = @(Get-ChildItem tests -Filter *.cs | ForEach-Object { $_.FullName })
    & "$framework\csc.exe" @compiler $ui /define:QA /target:exe "/out:$OutDir\Tests.exe" /main:SoundStream.Tests @sourceFiles @testSources
    if ($LASTEXITCODE) {throw 'Tests build failed'}
}
& "$framework\csc.exe" @compiler /target:winexe "/out:$OutDir\SoundStream-Setup.exe" "/res:$OutDir\SoundStream.exe,SoundStream.exe" /res:installer\Wizard.xaml,Wizard.xaml installer\Install.cs installer\Wizard.cs src\Ui.cs src\Theme.cs src\ThemeDialog.cs src\LicenseView.cs src\AudioRefresh.cs src\Devices.cs src\Apps.cs src\WindowsAudio.cs src\DirectBus.cs src\DirectSetup.cs
if ($LASTEXITCODE) {throw 'Installer build failed'}
