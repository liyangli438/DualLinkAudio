$ErrorActionPreference = "Stop"

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$fx  = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$wm  = "C:\Windows\System32\WinMetadata"

$src = Join-Path $PSScriptRoot "Program.cs"
$out = Join-Path $PSScriptRoot "DualLinkAudio.exe"

& $csc /nologo /target:winexe /platform:x64 /optimize+ /utf8output `
  "/out:$out" `
  "/r:$fx\System.dll" `
  "/r:$fx\System.Drawing.dll" `
  "/r:$fx\System.Windows.Forms.dll" `
  "/r:$fx\System.Runtime.dll" `
  "/r:$fx\System.Threading.Tasks.dll" `
  "/r:$fx\System.Runtime.InteropServices.WindowsRuntime.dll" `
  "/r:$wm\Windows.Foundation.winmd" `
  "/r:$wm\Windows.Devices.winmd" `
  "/r:$wm\Windows.Media.winmd" `
  "$src"

if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

Write-Host "Build succeeded: $out"
