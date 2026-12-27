# Builds bin\WiModManager.dll and the Workshop folder bin\workshop. The same source, compiler and
# game version give the same file, byte for byte, in any folder.
param([string]$Game = 'D:\SteamLibrary\steamapps\common\Sea Power', [string]$Csc, [switch]$Test)
$here = $PSScriptRoot
if (-not $Csc) {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) { $Csc = & $vswhere -latest -products * -find 'MSBuild\Current\Bin\Roslyn\csc.exe' | Select-Object -First 1 }
    if (-not $Csc) { throw 'Install the Visual Studio 2022 Build Tools, or pass the path to csc.exe with -Csc.' }
}
$bin = if ($Test) { "$here\bin\test" } else { "$here\bin" }
New-Item -ItemType Directory -Force $bin | Out-Null
$refs = Get-ChildItem "$Game\Sea Power_Data\Managed" -Filter *.dll | Sort-Object Name | ForEach-Object { "/r:$($_.FullName)" }
$refs += "/r:$Game\BepInEx\core\BepInEx.dll", "/r:$Game\BepInEx\core\0Harmony.dll"
$define = if ($Test) { 'TEST' } else { 'RELEASE' }
$src = 'Flags', 'Mods', 'Needs', 'Plugin', 'Screen', 'Self', 'ShareCode', 'Sync' | ForEach-Object { "$here\src\$_.cs" }
& $Csc /nologo /noconfig /nostdlib+ /target:library /optimize+ /deterministic+ /debug- /langversion:7.3 /warn:3 /utf8output "/pathmap:$here=/" "/define:$define" "/out:$bin\WiModManager.dll" "/resource:$here\src\WiModManager.xaml,WiModManager.xaml" $refs $src
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if (-not $Test) {
    New-Item -ItemType Directory -Force "$bin\workshop" | Out-Null
    Copy-Item "$bin\WiModManager.dll", "$here\workshop\_info.ini", "$here\workshop\preview.jpg" "$bin\workshop" -Force
}
exit 0
