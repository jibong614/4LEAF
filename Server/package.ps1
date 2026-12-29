# .NET 이나 Docker 를 깔지 않고 바로 켤 수 있는 서버 완성본(4LEAF-Server.zip)을 만든다. 게임 파일은 넣지 않는다.
# 사용: powershell -ExecutionPolicy Bypass -File Server\package.ps1 -Out <만들 zip 경로>
param([Parameter(Mandatory = $true)][string]$Out)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
if ([IO.Path]::GetExtension($Out) -ne '.zip') { throw "Out must be a .zip path: $Out" }
$work = Join-Path ([IO.Path]::GetTempPath()) ('4leaf-package-' + [Guid]::NewGuid().ToString('N'))
$name = '4LEAF-Server'
$dir = Join-Path $work $name
try {
    # 빌드 중간 파일을 따로 두어 Visual Studio 의 obj, bin 을 건드리지 않는다
    foreach ($p in @(@('Server\FourLeafServer.csproj', 'Server'), @('Manager\FourLeafManager.csproj', ''))) {
        & dotnet publish (Join-Path $root $p[0]) -c Release -r win-x64 --self-contained true --nologo -v quiet --artifacts-path (Join-Path $work 'build') -o (Join-Path $dir $p[1]) `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed: $($p[0])" }
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'package-readme.txt') -Destination (Join-Path $dir '읽어 주세요.txt')
    # 함께 넣는 .NET 의 사용 조건
    $dotnet = Split-Path -Parent (Get-Command dotnet).Source
    foreach ($f in 'LICENSE.txt', 'ThirdPartyNotices.txt') { Copy-Item -LiteralPath (Join-Path $dotnet $f) -Destination (Join-Path $dir ".NET $f") }

    $expected = '.NET LICENSE.txt', '.NET ThirdPartyNotices.txt', '4LEAF-Manager.exe', 'Server\FourLeafServer.exe', '읽어 주세요.txt'
    $made = Get-ChildItem -LiteralPath $dir -Recurse -File | ForEach-Object { $_.FullName.Substring($dir.Length + 1) }
    $odd = Compare-Object $expected $made
    if ($odd) { throw "Unexpected package contents: $(($odd | ForEach-Object { $_.SideIndicator + $_.InputObject }) -join ', ')" }

    New-Item -ItemType Directory -Force (Split-Path -Parent $Out) | Out-Null
    if (Test-Path -LiteralPath $Out) { Remove-Item -LiteralPath $Out }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($dir, $Out, [IO.Compression.CompressionLevel]::Optimal, $true, [Text.Encoding]::UTF8)
    '{0}  {1:N1} MB  SHA-256 {2}' -f $Out, ((Get-Item -LiteralPath $Out).Length / 1MB), (Get-FileHash -LiteralPath $Out -Algorithm SHA256).Hash
}
finally { if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force } }
