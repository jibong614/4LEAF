# .NET SDK 없이 4Leaf.Launcher.exe 를 빌드한다. Windows 에 기본으로 있는 .NET Framework 컴파일러(C# 5)를 쓴다.
# 사용: powershell -ExecutionPolicy Bypass -File Launcher\build.ps1 -Out <만들 exe 경로>
param([Parameter(Mandatory = $true)][string]$Out)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw ".NET Framework 4.8 compiler not found: $csc" }
$root = Split-Path -Parent $here
$options = @(
    '/nologo', '/target:winexe', '/platform:x86', '/optimize+', '/codepage:65001', '/warn:0', "/out:$Out",
    "/win32icon:$(Join-Path $root 'Manager\clover.ico')", "/win32manifest:$(Join-Path $here 'app.manifest')",
    "/resource:$(Join-Path $here 'updates.json'),updates.json", "/resource:$(Join-Path $root 'servers.ini'),servers.ini",
    '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Web.Extensions.dll', '/r:System.IO.Compression.dll', '/r:Microsoft.CSharp.dll', '/r:System.Core.dll'
)
$sources = Get-ChildItem -LiteralPath $here -Filter *.cs | ForEach-Object { $_.FullName }
$output = & $csc @options $sources 2>&1
if ($LASTEXITCODE -ne 0) { throw "Launcher build failed:`n$($output -join "`n")" }
