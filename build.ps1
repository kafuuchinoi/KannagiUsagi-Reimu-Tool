param([switch]$Test)
$ErrorActionPreference = 'Stop'
$projectRoot = $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw '需要 Windows 的 .NET Framework 4.8。' }
$buildDir = Join-Path $projectRoot 'build'
$distDir = Join-Path $projectRoot 'dist'
New-Item -ItemType Directory -Path $buildDir,$distDir -Force | Out-Null
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$payloadPath = Join-Path $buildDir 'payload.zip'
$manifestPath = Join-Path $buildDir 'payload-manifest.json'
$entries = [ordered]@{
    'runtime/UE4SS.dll' = 'third_party/UE4SS.dll'
    'runtime/dwmapi.dll' = 'third_party/dwmapi.dll'
    'licenses/UE4SS-LICENSE.txt' = 'third_party/UE4SS-LICENSE.txt'
    'licenses/ASSET-NOTICE.txt' = 'assets/ASSET-NOTICE.txt'
    'mod/main.lua' = 'mod/main.lua'
    'mod/attachments.lua' = 'mod/attachments.lua'
    'model/reimu_full.vrm' = 'assets/reimu_full.vrm'
}
$manifest = [ordered]@{}
$stream = [System.IO.File]::Open($payloadPath,[System.IO.FileMode]::Create)
$archive = [System.IO.Compression.ZipArchive]::new($stream,[System.IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($key in $entries.Keys) {
        $source = Join-Path $projectRoot $entries[$key]
        if (-not (Test-Path -LiteralPath $source)) { throw "缺少构建输入：$($entries[$key])" }
        $manifest[$key] = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant()
        $entry = $archive.CreateEntry($key,[System.IO.Compression.CompressionLevel]::Optimal)
        $inputStream = [System.IO.File]::OpenRead($source)
        $outputStream = $entry.Open()
        try { $inputStream.CopyTo($outputStream) } finally { $inputStream.Dispose(); $outputStream.Dispose() }
    }
} finally { $archive.Dispose(); $stream.Dispose() }
[System.IO.File]::WriteAllText($manifestPath,($manifest | ConvertTo-Json),[System.Text.UTF8Encoding]::new($false))
$references = @('/reference:System.dll','/reference:System.Core.dll','/reference:System.Drawing.dll','/reference:System.Windows.Forms.dll','/reference:System.IO.Compression.dll','/reference:System.IO.Compression.FileSystem.dll','/reference:System.Web.Extensions.dll')
$common = @('/nologo','/optimize+','/platform:x64','/codepage:65001',"/resource:$payloadPath,payload.zip", "/resource:$manifestPath,payload-manifest.json") + $references
$exe = Join-Path $distDir 'ReimuTool.exe'
& $compiler @common '/target:winexe' "/win32manifest:$(Join-Path $projectRoot 'app.manifest')" "/out:$exe" (Join-Path $projectRoot 'src/Installer.cs') (Join-Path $projectRoot 'src/Program.cs')
if ($LASTEXITCODE -ne 0) { throw '程序编译失败。' }
if ($Test) {
    $tests = Join-Path $buildDir 'InstallerTests.exe'
    & $compiler @common '/target:exe' "/win32manifest:$(Join-Path $projectRoot 'app.manifest')" "/out:$tests" (Join-Path $projectRoot 'src/Installer.cs') (Join-Path $projectRoot 'tests/InstallerTests.cs')
    if ($LASTEXITCODE -ne 0) { throw '测试编译失败。' }
    & $tests (Join-Path $buildDir 'test-fixtures')
    if ($LASTEXITCODE -ne 0) { throw '安装与恢复测试失败。' }
}
Write-Output "已生成：$exe"
