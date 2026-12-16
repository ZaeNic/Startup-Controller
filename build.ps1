$ErrorActionPreference = "Stop"

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe"
}
if (-not (Test-Path $csc)) {
    throw "C# compiler not found. This project needs the .NET Framework 4.x that ships with Windows."
}

& $csc /nologo /target:winexe /optimize+ /platform:anycpu /codepage:65001 `
    /out:"$PSScriptRoot\StartupController.exe" `
    /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    /r:System.ServiceProcess.dll `
    "$PSScriptRoot\StartupController.cs"

if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE."
}

Write-Host "Built $PSScriptRoot\StartupController.exe"
