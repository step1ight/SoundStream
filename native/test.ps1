param(
    [string]$Zig = 'zig',
    [Alias('Sdk','Include')][string]$SdkInclude = (Join-Path $PSScriptRoot '..\build\native\headers'),
    [string]$Dll = (Join-Path $PSScriptRoot 'SoundStream.dll'),
    [string]$WorkDir = (Join-Path $PSScriptRoot '..\build\apo-test')
)
# Compile the host only. Load the DLL directly without registering an APO or opening a device.
$ErrorActionPreference = 'Stop'
$Zig = (Get-Command -Name $Zig -CommandType Application -ErrorAction Stop).Source
$Dll = (Resolve-Path -LiteralPath $Dll).Path
$SdkInclude = (Resolve-Path -LiteralPath $SdkInclude).Path
if (!(Test-Path -LiteralPath (Join-Path $SdkInclude 'audioenginebaseapo.h'))) {
    throw 'Set -SdkInclude to the directory containing the Windows APO headers.'
}
$root = (New-Item -ItemType Directory -Force -Path $WorkDir).FullName
$run = (New-Item -ItemType Directory -Path (Join-Path $root ([Guid]::NewGuid().ToString('N')))).FullName
# Keep the rest of the Windows SDK out of Zig's MinGW include tree.
$headers = (New-Item -ItemType Directory -Path (Join-Path $run 'headers')).FullName
foreach ($file in @('AudioAPOTypes.h','audioenginebaseapo.h','audioengineextensionapo.h','audiomediatype.h','mmdeviceapi.h')) {
    Copy-Item -LiteralPath (Join-Path $SdkInclude $file) -Destination $headers
}
$globalCache = $env:ZIG_GLOBAL_CACHE_DIR
$localCache = $env:ZIG_LOCAL_CACHE_DIR
Push-Location -LiteralPath $run
try {
    if (!$globalCache) { $env:ZIG_GLOBAL_CACHE_DIR = Join-Path $root 'cache' }
    if (!$localCache) { $env:ZIG_LOCAL_CACHE_DIR = Join-Path $root 'local' }
    & $Zig cc -target x86_64-windows-gnu -D__REQUIRED_RPCNDR_H_VERSION__=475 -isystem $headers '-std=c11' -O2 -Wall -Wextra -Werror -s -o Host.exe (Join-Path $PSScriptRoot 'Host.c') -lole32 -luuid
    if ($LASTEXITCODE) { throw 'APO host compilation failed.' }
    Copy-Item -LiteralPath $Dll -Destination '.\SoundStream-123456781234123412341234567890AB.dll'
    & '.\Host.exe'
    if ($LASTEXITCODE) { throw 'APO tests failed.' }
}
finally {
    Pop-Location
    $env:ZIG_GLOBAL_CACHE_DIR = $globalCache
    $env:ZIG_LOCAL_CACHE_DIR = $localCache
}
