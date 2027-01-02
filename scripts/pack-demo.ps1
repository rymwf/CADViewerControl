#requires -Version 5.1
<#
.SYNOPSIS
    Publishes a self-contained Windows Demo archive for CADViewerControl.

.DESCRIPTION
    Publishes Demo/Demo.csproj (net10.0-windows) as a self-contained archive,
    sanitizes local Fonts/ and Patterns/ directories, bundles MIT sample DXF
    fixtures, writes a bilingual README.txt, validates required licenses and
    absence of stray Mesa/PDB files, and creates a .zip plus .sha256 file.
#>
param(
    [string]$Version,
    [string]$Runtime = 'win-x64',
    [string]$Configuration = 'Release',
    [string]$OutputDir
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.IO.Compression.FileSystem

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$coreCsproj = Join-Path $repoRoot 'CADViewerControl\CADViewerControl.csproj'
$demoCsproj = Join-Path $repoRoot 'Demo\Demo.csproj'
$fixturesDir = Join-Path $repoRoot 'Tests\Fixtures'

function Assert-True {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) {
        throw "ASSERTION FAILED: $Message"
    }
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$xml = Get-Content -Path $coreCsproj -Raw
    $Version = ($xml.Project.PropertyGroup.Version | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -First 1)
    Assert-True (-not [string]::IsNullOrWhiteSpace($Version)) "Could not resolve <Version> from $coreCsproj"
}

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot 'artifacts\demo'
}
if (-not [System.IO.Path]::IsPathRooted($OutputDir)) {
    $OutputDir = Join-Path (Get-Location).Path $OutputDir
}

$packageFolderName = "CADViewerControl-Demo-$Version-$Runtime"
$zipFileName = "$packageFolderName.zip"
$zipPath = Join-Path $OutputDir $zipFileName
$shaPath = "$zipPath.sha256"

$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("cadviewer-demo-pack-" + [guid]::NewGuid().ToString('N'))
$stageRoot = Join-Path $tempRoot 'stage'
$appDir = Join-Path $stageRoot $packageFolderName

try {
    New-Item -ItemType Directory -Path $appDir -Force | Out-Null
    New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null

    Write-Host "Publishing Demo ($Configuration, net10.0-windows, $Runtime, self-contained)..."
    $publishArgs = @(
        'publish', $demoCsproj,
        '-c', $Configuration,
        '-f', 'net10.0-windows',
        '-r', $Runtime,
        '--self-contained', 'true',
        '-p:PublishSingleFile=false',
        '-p:DebugType=none',
        '-p:DebugSymbols=false',
        '-p:ContinuousIntegrationBuild=true',
        '-o', $appDir
    )
    & dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }

    # Remove any .pdb files copied transitively from dependencies.
    $pdbFiles = @(Get-ChildItem -Path $appDir -Recurse -Filter '*.pdb' -File -ErrorAction SilentlyContinue)
    foreach ($pdb in $pdbFiles) {
        Remove-Item -Path $pdb.FullName -Force
    }

    # Sanitize local Fonts/ and Patterns/ directories so private user assets cannot leak.
    foreach ($dirName in @('Fonts', 'Patterns')) {
        $targetDir = Join-Path $appDir $dirName
        if (Test-Path -Path $targetDir -PathType Container) {
            $strayItems = @(Get-ChildItem -Path $targetDir -Force | Where-Object { $_.Name -ine 'README.md' })
            foreach ($item in $strayItems) {
                Remove-Item -Path $item.FullName -Recurse -Force
            }
        }
    }

    # Bundle redistributable MIT sample drawings from Tests/Fixtures.
    $samplesDir = Join-Path $appDir 'Samples'
    New-Item -ItemType Directory -Path $samplesDir -Force | Out-Null
    $sampleFiles = @(
        'sample.dxf',
        'sample binary.dxf',
        'image.jpg',
        'sample.pdf',
        'shape.shx',
        'netDxf-MIT.txt'
    )
    foreach ($fileName in $sampleFiles) {
        $src = Join-Path $fixturesDir $fileName
        Assert-True (Test-Path -Path $src -PathType Leaf) "Missing sample fixture: $src"
        Copy-Item -Path $src -Destination (Join-Path $samplesDir $fileName) -Force
    }

    # Write a concise bilingual README.txt into the archive root.
    $readmeContent = @"
CADViewerControl Demo v$Version ($Runtime, self-contained)
=========================================================

English
-------
- No .NET runtime installation is required; extract this entire folder and run Demo.exe.
- Open Samples\sample.dxf (MIT sample from netDxf) or drag and drop your own DXF file (AC1009-AC1032, ASCII or binary).
- System requirements: Windows 10/11 x64 desktop session with a GPU driver supporting OpenGL 4.5 and WGL_NV_DX_interop.
- Optional fonts/shapes (.shx/.ttf) and hatch libraries (.pat) can be placed in Fonts\ and Patterns\ next to Demo.exe.
- Feedback & Issues: https://github.com/rymwf/CADViewerControl/issues
- Contact (troubleshooting / confidential drawings / commercial licensing): Email yangzs8888@hotmail.com | WeChat dongzhen_123 (note "CADViewerControl")
- Licensing (AGPL-3.0-only + Commercial): see LICENSE, NOTICE, and LICENSES\ in this folder.

简体中文
--------
- 无需安装 .NET 运行时，完整解压整个文件夹后直接双击 Demo.exe 即可运行。
- 可打开自带示例 Samples\sample.dxf（来自 netDxf 的 MIT 样例），或直接拖入你的 DXF 图纸（AC1009-AC1032，ASCII 或二进制）。
- 运行要求：Windows 10/11 x64 桌面环境，显卡驱动需支持 OpenGL 4.5 与 WGL_NV_DX_interop。
- 如需补充自定义字体/形文件（.shx/.ttf）或填充库（.pat），可放入 Demo.exe 同级的 Fonts\ 与 Patterns\ 目录。
- 问题反馈：https://github.com/rymwf/CADViewerControl/issues
- 联系方式（问题排查/涉密图纸/商业授权）：邮箱 yangzs8888@hotmail.com · 微信 dongzhen_123（备注 CADViewerControl）
- 许可说明（AGPL-3.0-only + 商业双授权）：请查阅同目录下的 LICENSE、NOTICE 与 LICENSES\。
"@
    [System.IO.File]::WriteAllText((Join-Path $appDir 'README.txt'), $readmeContent, (New-Object System.Text.UTF8Encoding($false)))

    # Validate published contents before zipping.
    Assert-True (Test-Path -Path (Join-Path $appDir 'Demo.exe') -PathType Leaf) 'Missing Demo.exe in publish output.'
    Assert-True (Test-Path -Path (Join-Path $appDir 'LICENSE') -PathType Leaf) 'Missing LICENSE in publish output.'
    Assert-True (Test-Path -Path (Join-Path $appDir 'NOTICE') -PathType Leaf) 'Missing NOTICE in publish output.'
    Assert-True (Test-Path -Path (Join-Path $appDir 'Samples\sample.dxf') -PathType Leaf) 'Missing Samples\sample.dxf in publish output.'
    Assert-True (Test-Path -Path (Join-Path $appDir 'LICENSES\ACadSharp\LICENSE') -PathType Leaf) 'Missing LICENSES\ACadSharp\LICENSE in publish output.'
    Assert-True (Test-Path -Path (Join-Path $appDir 'LICENSES\PDFtoImage') -PathType Container) 'Missing LICENSES\PDFtoImage in publish output.'
    Assert-True (Test-Path -Path (Join-Path $appDir 'LICENSES\SkiaSharp') -PathType Container) 'Missing LICENSES\SkiaSharp in publish output.'
    Assert-True (Test-Path -Path (Join-Path $appDir 'LICENSES\PDFium') -PathType Container) 'Missing LICENSES\PDFium in publish output.'

    $mesaDlls = @(Get-ChildItem -Path $appDir -Recurse -Filter 'opengl32.dll' -File -ErrorAction SilentlyContinue)
    if ($mesaDlls.Count -gt 0) {
        $mesaPaths = @($mesaDlls | ForEach-Object { $_.FullName }) -join ', '
        throw "ASSERTION FAILED: Unexpected opengl32.dll found in publish output: $mesaPaths"
    }

    foreach ($dirName in @('Fonts', 'Patterns')) {
        $targetDir = Join-Path $appDir $dirName
        if (Test-Path -Path $targetDir -PathType Container) {
            $unexpected = @(Get-ChildItem -Path $targetDir -Force | Where-Object { $_.Name -ine 'README.md' })
            if ($unexpected.Count -gt 0) {
                $unexpectedNames = @($unexpected | ForEach-Object { $_.Name }) -join ', '
                throw "ASSERTION FAILED: Unexpected files found in $dirName\: $unexpectedNames"
            }
        }
    }

    $remainingPdbs = @(Get-ChildItem -Path $appDir -Recurse -Filter '*.pdb' -File -ErrorAction SilentlyContinue)
    if ($remainingPdbs.Count -gt 0) {
        $pdbNames = @($remainingPdbs | ForEach-Object { $_.Name }) -join ', '
        throw "ASSERTION FAILED: Unexpected .pdb files found in publish output: $pdbNames"
    }

    if (Test-Path -Path $zipPath -PathType Leaf) {
        Remove-Item -Path $zipPath -Force
    }
    if (Test-Path -Path $shaPath -PathType Leaf) {
        Remove-Item -Path $shaPath -Force
    }

    Write-Host "Creating archive $zipPath..."
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $stageRoot,
        $zipPath,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false
    )

    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    $zipStream = [System.IO.File]::OpenRead($zipPath)
    try {
        $hashBytes = $sha256.ComputeHash($zipStream)
    }
    finally {
        $zipStream.Dispose()
        $sha256.Dispose()
    }
    $hash = ([System.BitConverter]::ToString($hashBytes) -replace '-', '').ToLowerInvariant()
    [System.IO.File]::WriteAllText($shaPath, "$hash  $zipFileName`n", [System.Text.Encoding]::ASCII)

    # Verify archive structure and key entries.
    $archive = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        $entryNames = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
        foreach ($entry in $archive.Entries) {
            [void]$entryNames.Add($entry.FullName.Replace('\', '/'))
        }
        foreach ($requiredEntry in @(
            "$packageFolderName/Demo.exe",
            "$packageFolderName/LICENSE",
            "$packageFolderName/NOTICE",
            "$packageFolderName/Samples/sample.dxf"
        )) {
            Assert-True ($entryNames.Contains($requiredEntry)) "Archive missing required entry '$requiredEntry'."
        }
        $entryCount = $archive.Entries.Count
    }
    finally {
        $archive.Dispose()
    }

    $sizeMiB = [Math]::Round(((Get-Item -Path $zipPath).Length / 1MB), 2)
    Write-Host "Packed successfully:"
    Write-Host "  Archive : $zipPath ($sizeMiB MiB, $entryCount entries)"
    Write-Host "  SHA-256 : $hash ($shaPath)"
}
finally {
    if (Test-Path -Path $tempRoot) {
        Remove-Item -Path $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
