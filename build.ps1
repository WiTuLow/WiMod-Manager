# Builds WiModManager.dll with the C# compiler that ships with Windows (C# 5 syntax only).
param([string]$Game = 'D:\SteamLibrary\steamapps\common\Sea Power', [switch]$Test)
$here = $PSScriptRoot
$m = "$Game\Sea Power_Data\Managed"
$core = "$Game\BepInEx\core"
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
New-Item -ItemType Directory -Force "$here\bin" | Out-Null
$refs = Get-ChildItem $m -Filter *.dll | ForEach-Object { "/r:$($_.FullName)" }
$refs += "/r:$core\BepInEx.dll", "/r:$core\0Harmony.dll"
$refs += if ($Test) { "/define:TEST" } else { "/define:RELEASE" }
$src = Get-ChildItem "$here\src" -Filter *.cs | ForEach-Object { $_.FullName }
& $csc /nologo /noconfig /nostdlib+ /target:library /optimize+ /warn:3 /utf8output "/out:$here\bin\WiModManager.dll" "/resource:$here\src\WiModManager.xaml,WiModManager.xaml" $refs $src
exit $LASTEXITCODE
