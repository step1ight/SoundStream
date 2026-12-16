param([string]$Zig='zig',[string]$Sdk='')
$ErrorActionPreference='Stop'
if(Test-Path -LiteralPath $Zig -PathType Leaf){$Zig=(Resolve-Path -LiteralPath $Zig).Path}
if(!$Sdk){
    $inc=Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\Include'
    $Sdk=Get-ChildItem -LiteralPath $inc -Directory | Sort-Object Name -Descending |
        ForEach-Object {Join-Path $_.FullName 'um'} | Where-Object {Test-Path (Join-Path $_ 'audioenginebaseapo.h')} | Select-Object -First 1
}
if(!$Sdk){throw 'Pass -Sdk with a Windows SDK um header directory.'}
$Sdk=(Resolve-Path -LiteralPath $Sdk).Path
$build=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\build\native'))
$headers=Join-Path $build headers
New-Item -ItemType Directory -Force $headers | Out-Null
foreach($file in @('AudioAPOTypes.h','audioenginebaseapo.h','audioengineextensionapo.h','audiomediatype.h','mmdeviceapi.h')){
    Copy-Item -LiteralPath (Join-Path $Sdk $file) -Destination $headers -Force
}
$oldGlobal=$env:ZIG_GLOBAL_CACHE_DIR
$oldLocal=$env:ZIG_LOCAL_CACHE_DIR
Push-Location $PSScriptRoot
try {
    $env:ZIG_GLOBAL_CACHE_DIR=Join-Path $build 'cache'
    $env:ZIG_LOCAL_CACHE_DIR=Join-Path $build 'local'
    $options=@('cc','-target','x86_64-windows-gnu','-std=c11','-O2','-Wall','-Wextra','-Werror','-s',
        '-D__REQUIRED_RPCNDR_H_VERSION__=475','-isystem',$headers)
    $resource=Join-Path $build 'SoundStream.res'
    & $Zig rc /fo $resource SoundStream.rc
    if($LASTEXITCODE){throw 'Failed to build resources.'}
    & $Zig @options -shared -o SoundStream.dll SoundStream.c SoundStream.def $resource -lole32 -luuid
    if ($LASTEXITCODE) {throw 'Failed to build the effect.'}
    # Preserve the DLL hash on identical rebuilds before packaging or signing.
    $dll = Join-Path $PSScriptRoot 'SoundStream.dll'
    $image = [IO.File]::ReadAllBytes($dll)
    $pe = [BitConverter]::ToInt32($image, 0x3c)
    if ([BitConverter]::ToUInt32($image, $pe) -ne 0x4550) { throw 'Invalid PE image.' }
    [Array]::Clear($image, $pe + 8, 4)
    [IO.File]::WriteAllBytes($dll, $image)
}
finally {
    Pop-Location
    $env:ZIG_GLOBAL_CACHE_DIR = $oldGlobal
    $env:ZIG_LOCAL_CACHE_DIR = $oldLocal
}
