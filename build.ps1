# Builds dist\ChromiumTsfPatch.exe with the C# compiler that ships with .NET Framework 4.x
# (present on every Windows 10/11 machine; no SDK needed).
$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "csc.exe not found at $csc" }
$out = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Force -Path $out | Out-Null
& $csc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Management.dll `
    "/out:$out\ChromiumTsfPatch.exe" (Join-Path $PSScriptRoot 'src\ChromiumTsfPatch.cs') (Join-Path $PSScriptRoot 'src\App.cs')
if ($LASTEXITCODE -ne 0) { throw "build failed ($LASTEXITCODE)" }
Get-Item "$out\ChromiumTsfPatch.exe" | Select-Object FullName, Length, LastWriteTime
