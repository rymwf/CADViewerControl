#requires -Version 5.1
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.IO.Compression.FileSystem

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("cadviewer-nupkg-smoke-" + [guid]::NewGuid().ToString('N'))
$packDir = Join-Path $tempRoot 'nupkg'
$packagesDir = Join-Path $tempRoot 'packages'
$coreHostDir = Join-Path $tempRoot 'host-core'
$pdfHostDir = Join-Path $tempRoot 'host-pdf'
$nugetCache = Join-Path $env:USERPROFILE '.nuget\packages'
$samplePdf = Join-Path $repoRoot 'Tests\Fixtures\sample.pdf'
$version = '1.0.0'

function Assert-True {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) {
        throw "ASSERTION FAILED: $Message"
    }
}

function Invoke-Checked {
    param([string]$FilePath, [string[]]$Arguments, [string]$WorkingDirectory)
    Push-Location $WorkingDirectory
    try {
        & $FilePath @Arguments
        if ($LASTEXITCODE -ne 0) {
            throw "Command failed ($LASTEXITCODE): $FilePath $($Arguments -join ' ')"
        }
    }
    finally {
        Pop-Location
    }
}

function Invoke-GuiAndWait {
    param([string]$FilePath, [string[]]$Arguments, [string]$WorkingDirectory)
    $proc = Start-Process -FilePath $FilePath -ArgumentList $Arguments -WorkingDirectory $WorkingDirectory -Wait -PassThru -NoNewWindow
    if ($proc.ExitCode -ne 0) {
        throw "Smoke host failed ($($proc.ExitCode)): $FilePath $($Arguments -join ' ')"
    }
}

function Assert-ZipEntryContainsText {
    param([System.IO.Compression.ZipArchive]$Archive, [string]$EntryPath, [string]$ExpectedText, [string]$Message)
    $entry = $Archive.GetEntry($EntryPath)
    Assert-True ($null -ne $entry) "Archive missing entry '$EntryPath' ($Message)"
    $ms = New-Object System.IO.MemoryStream
    $stream = $entry.Open()
    try {
        $stream.CopyTo($ms)
    }
    finally {
        $stream.Dispose()
    }
    $text = [System.Text.Encoding]::UTF8.GetString($ms.ToArray())
    $ms.Dispose()
    Assert-True ($text.Contains($ExpectedText)) $Message
}

function Assert-LicenseFiles {
    param([string]$OutputDir, [string[]]$RequiredRelativePaths, [string[]]$ForbiddenRelativeDirs)
    foreach ($rel in $RequiredRelativePaths) {
        $full = Join-Path $OutputDir $rel
        Assert-True (Test-Path -Path $full -PathType Leaf) "Expected license file missing in '$OutputDir': $rel"
    }
    foreach ($relDir in $ForbiddenRelativeDirs) {
        $full = Join-Path $OutputDir $relDir
        Assert-True (-not (Test-Path -Path $full)) "Forbidden license directory present in '$OutputDir': $relDir"
    }
}

try {
    New-Item -ItemType Directory -Path $packDir, $packagesDir, $coreHostDir, $pdfHostDir -Force | Out-Null

    Write-Host '==> Packing CADViewerControl and CADViewerControl.PdfUnderlay...'
    Invoke-Checked 'dotnet' @('pack', (Join-Path $repoRoot 'CADViewerControl\CADViewerControl.csproj'), '-c', 'Release', '--no-restore', '-o', $packDir, '-m:1', '-nodeReuse:false') $repoRoot
    Invoke-Checked 'dotnet' @('pack', (Join-Path $repoRoot 'CADViewerControl.PdfUnderlay\CADViewerControl.PdfUnderlay.csproj'), '-c', 'Release', '--no-restore', '-o', $packDir, '-m:1', '-nodeReuse:false') $repoRoot

    $corePkg = Join-Path $packDir "CADViewerControl.$version.nupkg"
    $coreSnupkg = Join-Path $packDir "CADViewerControl.$version.snupkg"
    $pdfPkg = Join-Path $packDir "CADViewerControl.PdfUnderlay.$version.nupkg"
    $pdfSnupkg = Join-Path $packDir "CADViewerControl.PdfUnderlay.$version.snupkg"
    Assert-True (Test-Path $corePkg) "Missing $corePkg"
    Assert-True (Test-Path $coreSnupkg) "Missing $coreSnupkg"
    Assert-True (Test-Path $pdfPkg) "Missing $pdfPkg"
    Assert-True (Test-Path $pdfSnupkg) "Missing $pdfSnupkg"

    Write-Host '==> Inspecting core .nupkg contents and nuspec...'
    $coreZip = [System.IO.Compression.ZipFile]::OpenRead($corePkg)
    try {
        $coreEntries = $coreZip.Entries | ForEach-Object { $_.FullName -replace '\\', '/' }
        foreach ($required in @(
            'LICENSE',
            'NOTICE',
            'README.md',
            'buildTransitive/CADViewerControl.targets',
            'lib/net8.0-windows7.0/CADViewerControl.dll',
            'lib/net8.0-windows7.0/CADViewerControl.xml',
            'lib/net8.0-windows7.0/ACadSharp.dll',
            'lib/net8.0-windows7.0/ACadSharp.xml',
            'lib/net10.0-windows7.0/CADViewerControl.dll',
            'lib/net10.0-windows7.0/CADViewerControl.xml',
            'lib/net10.0-windows7.0/ACadSharp.dll',
            'lib/net10.0-windows7.0/ACadSharp.xml',
            'LICENSES/ACadSharp/LICENSE',
            'LICENSES/CSUtilities/LICENSE'
        )) {
            Assert-True ($coreEntries -contains $required) "Core .nupkg missing entry: $required"
        }
        Assert-True (-not ($coreEntries | Where-Object { $_.EndsWith('.pdb', [System.StringComparison]::OrdinalIgnoreCase) })) 'Core .nupkg must not contain .pdb files (expected in .snupkg)'
        foreach ($forbiddenPrefix in @('LICENSES/PDFtoImage/', 'LICENSES/SkiaSharp/', 'LICENSES/PDFium/')) {
            Assert-True (-not ($coreEntries | Where-Object { $_.StartsWith($forbiddenPrefix, [System.StringComparison]::OrdinalIgnoreCase) })) "Core .nupkg must not include $forbiddenPrefix"
        }

        $nuspecEntry = $coreZip.GetEntry('CADViewerControl.nuspec')
        Assert-True ($null -ne $nuspecEntry) 'Core .nupkg missing CADViewerControl.nuspec'
        $reader = New-Object System.IO.StreamReader($nuspecEntry.Open())
        try { $coreNuspec = $reader.ReadToEnd() } finally { $reader.Dispose() }
        Assert-True ($coreNuspec -match '<version>1\.0\.0</version>') 'Core nuspec version mismatch'
        Assert-True ($coreNuspec -match '<license type="expression">AGPL-3\.0-only</license>') 'Core nuspec license mismatch'
        Assert-True ($coreNuspec -match '<readme>README\.md</readme>') 'Core nuspec readme missing'
        Assert-True ($coreNuspec -match '<repository[^>]*type="git"[^>]*url="https://github\.com/rymwf/CADViewerControl"[^>]*>') 'Core nuspec repository metadata missing'
        Assert-True ($coreNuspec -match '<repository[^>]*commit="[0-9a-fA-F]{40}"') 'Core nuspec repository commit SHA missing'
        Assert-True ($coreNuspec -match 'id="OpenTK"') 'Core nuspec missing OpenTK dependency'
        Assert-True ($coreNuspec -match 'id="OpenTK\.GLWpfControl"') 'Core nuspec missing OpenTK.GLWpfControl dependency'
        Assert-True ($coreNuspec -match 'id="LibTessDotNet"') 'Core nuspec missing LibTessDotNet dependency'
        Assert-True ($coreNuspec -notmatch 'id="PDFtoImage"') 'Core nuspec must not depend on PDFtoImage'
        Assert-True ($coreNuspec -notmatch 'id="SkiaSharp"') 'Core nuspec must not depend on SkiaSharp'
        Assert-True ($coreNuspec -notmatch 'PDFium') 'Core nuspec must not depend on PDFium'
        Assert-True ($coreNuspec -notmatch 'id="ACadSharp"') 'Core nuspec must not expose ACadSharp as NuGet dependency'
    }
    finally {
        $coreZip.Dispose()
    }

    Write-Host '==> Inspecting core .snupkg contents and SourceLink metadata...'
    $coreSnupkgZip = [System.IO.Compression.ZipFile]::OpenRead($coreSnupkg)
    try {
        $coreSnupkgEntries = $coreSnupkgZip.Entries | ForEach-Object { $_.FullName -replace '\\', '/' }
        foreach ($required in @(
            'lib/net8.0-windows7.0/CADViewerControl.pdb',
            'lib/net8.0-windows7.0/ACadSharp.pdb',
            'lib/net10.0-windows7.0/CADViewerControl.pdb',
            'lib/net10.0-windows7.0/ACadSharp.pdb'
        )) {
            Assert-True ($coreSnupkgEntries -contains $required) "Core .snupkg missing entry: $required"
        }
        Assert-ZipEntryContainsText $coreSnupkgZip 'lib/net10.0-windows7.0/CADViewerControl.pdb' 'https://raw.githubusercontent.com/rymwf/CADViewerControl/' 'Core net10 PDB missing SourceLink GitHub raw URL'
    }
    finally {
        $coreSnupkgZip.Dispose()
    }

    Write-Host '==> Inspecting PdfUnderlay .nupkg contents and nuspec...'
    $pdfZip = [System.IO.Compression.ZipFile]::OpenRead($pdfPkg)
    try {
        $pdfEntries = $pdfZip.Entries | ForEach-Object { $_.FullName -replace '\\', '/' }
        foreach ($required in @(
            'LICENSE',
            'NOTICE',
            'README.md',
            'buildTransitive/CADViewerControl.PdfUnderlay.targets',
            'lib/net8.0-windows7.0/CADViewerControl.PdfUnderlay.dll',
            'lib/net8.0-windows7.0/CADViewerControl.PdfUnderlay.xml',
            'lib/net10.0-windows7.0/CADViewerControl.PdfUnderlay.dll',
            'lib/net10.0-windows7.0/CADViewerControl.PdfUnderlay.xml',
            'LICENSES/PDFtoImage/LICENSE.txt',
            'LICENSES/SkiaSharp/LICENSE.txt',
            'LICENSES/PDFium/LICENSE.txt'
        )) {
            Assert-True ($pdfEntries -contains $required) "PdfUnderlay .nupkg missing entry: $required"
        }
        Assert-True (-not ($pdfEntries | Where-Object { $_.EndsWith('.pdb', [System.StringComparison]::OrdinalIgnoreCase) })) 'PdfUnderlay .nupkg must not contain .pdb files (expected in .snupkg)'

        $nuspecEntry = $pdfZip.GetEntry('CADViewerControl.PdfUnderlay.nuspec')
        Assert-True ($null -ne $nuspecEntry) 'PdfUnderlay .nupkg missing CADViewerControl.PdfUnderlay.nuspec'
        $reader = New-Object System.IO.StreamReader($nuspecEntry.Open())
        try { $pdfNuspec = $reader.ReadToEnd() } finally { $reader.Dispose() }
        Assert-True ($pdfNuspec -match '<version>1\.0\.0</version>') 'PdfUnderlay nuspec version mismatch'
        Assert-True ($pdfNuspec -match '<repository[^>]*type="git"[^>]*url="https://github\.com/rymwf/CADViewerControl"[^>]*>') 'PdfUnderlay nuspec repository metadata missing'
        Assert-True ($pdfNuspec -match '<repository[^>]*commit="[0-9a-fA-F]{40}"') 'PdfUnderlay nuspec repository commit SHA missing'
        Assert-True ($pdfNuspec -match 'id="CADViewerControl"') 'PdfUnderlay nuspec missing CADViewerControl dependency'
        Assert-True ($pdfNuspec -match 'id="PDFtoImage"') 'PdfUnderlay nuspec missing PDFtoImage dependency'
    }
    finally {
        $pdfZip.Dispose()
    }

    Write-Host '==> Inspecting PdfUnderlay .snupkg contents and SourceLink metadata...'
    $pdfSnupkgZip = [System.IO.Compression.ZipFile]::OpenRead($pdfSnupkg)
    try {
        $pdfSnupkgEntries = $pdfSnupkgZip.Entries | ForEach-Object { $_.FullName -replace '\\', '/' }
        foreach ($required in @(
            'lib/net8.0-windows7.0/CADViewerControl.PdfUnderlay.pdb',
            'lib/net10.0-windows7.0/CADViewerControl.PdfUnderlay.pdb'
        )) {
            Assert-True ($pdfSnupkgEntries -contains $required) "PdfUnderlay .snupkg missing entry: $required"
        }
        Assert-ZipEntryContainsText $pdfSnupkgZip 'lib/net10.0-windows7.0/CADViewerControl.PdfUnderlay.pdb' 'https://raw.githubusercontent.com/rymwf/CADViewerControl/' 'PdfUnderlay net10 PDB missing SourceLink GitHub raw URL'
    }
    finally {
        $pdfSnupkgZip.Dispose()
    }

    $nugetConfig = @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <config>
    <add key="globalPackagesFolder" value="$packagesDir" />
  </config>
  <packageSources>
    <clear />
    <add key="local-pack" value="$packDir" />
    <add key="local-cache" value="$nugetCache" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local-pack">
      <package pattern="CADViewerControl" />
      <package pattern="CADViewerControl.*" />
    </packageSource>
    <packageSource key="local-cache">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
"@

    $appXaml = @'
<Application x:Class="SmokeHost.App"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             Startup="OnStartup">
</Application>
'@

    $mainWindowXaml = @'
<Window x:Class="SmokeHost.MainWindow"
        xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:cad="clr-namespace:CadViewer3D;assembly=CADViewerControl"
        Title="SmokeHost" Width="400" Height="300">
    <cad:CADViewerControl x:Name="Viewer" />
</Window>
'@

    $mainWindowCs = @'
using System.Windows;

namespace SmokeHost;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }
}
'@

    $appCs = @'
using System;
using System.IO;
using System.Windows;
using CadViewer3D;

namespace SmokeHost;

public partial class App : Application
{
    private void OnStartup(object sender, StartupEventArgs e)
    {
        try
        {
            var window = new MainWindow();
            if (!window.Viewer.AutoInitialize)
                throw new InvalidOperationException("Expected AutoInitialize to default to true.");
            if (!window.Viewer.RenderOnDemand)
                throw new InvalidOperationException("Expected RenderOnDemand to default to true.");
            window.Viewer.Dispose();

            var baseDir = AppContext.BaseDirectory;
            if (!File.Exists(Path.Combine(baseDir, "ACadSharp.dll")))
                throw new InvalidOperationException("Bundled ACadSharp.dll missing from host output.");

            if (e.Args.Length >= 1 && e.Args[0] == "--smoke-core")
            {
                if (PdfUnderlayRendering.Default != null)
                    throw new InvalidOperationException("Expected PdfUnderlayRendering.Default to be null without extension package.");
                if (File.Exists(Path.Combine(baseDir, "PDFtoImage.dll")))
                    throw new InvalidOperationException("PDFtoImage.dll must not be copied when referencing core package only.");
                Shutdown(0);
                return;
            }

            if (e.Args.Length >= 2 && e.Args[0] == "--smoke-pdf")
            {
                var renderer = PdfUnderlayRendering.Default
                    ?? throw new InvalidOperationException("Expected CADViewerControl.PdfUnderlay to auto-register PdfUnderlayRendering.Default.");
                var bytes = File.ReadAllBytes(e.Args[1]);
                var image = renderer.RenderPage(bytes, 0, 128, false);
                if (image.PixelWidth <= 0 || image.PixelHeight <= 0 || image.RgbaPixels.Length != image.PixelWidth * image.PixelHeight * 4)
                    throw new InvalidOperationException("PDF underlay auto-registered renderer returned invalid image data.");
                Shutdown(0);
                return;
            }

            throw new InvalidOperationException("Expected --smoke-core or --smoke-pdf <pdf>.");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Shutdown(1);
        }
    }
}
'@

    Write-Host '==> Scenario A: Standalone minimal WPF host (core .nupkg only, net8.0-windows & net10.0-windows)...'
    $coreCsproj = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFrameworks>net8.0-windows;net10.0-windows</TargetFrameworks>
    <UseWPF>true</UseWPF>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="CADViewerControl" Version="1.0.0" />
  </ItemGroup>
</Project>
'@
    Set-Content -Path (Join-Path $coreHostDir 'nuget.config') -Value $nugetConfig -Encoding UTF8
    Set-Content -Path (Join-Path $coreHostDir 'SmokeHost.csproj') -Value $coreCsproj -Encoding UTF8
    Set-Content -Path (Join-Path $coreHostDir 'App.xaml') -Value $appXaml -Encoding UTF8
    Set-Content -Path (Join-Path $coreHostDir 'App.xaml.cs') -Value $appCs -Encoding UTF8
    Set-Content -Path (Join-Path $coreHostDir 'MainWindow.xaml') -Value $mainWindowXaml -Encoding UTF8
    Set-Content -Path (Join-Path $coreHostDir 'MainWindow.xaml.cs') -Value $mainWindowCs -Encoding UTF8

    Invoke-Checked 'dotnet' @('restore', 'SmokeHost.csproj', '--ignore-failed-sources') $coreHostDir
    Invoke-Checked 'dotnet' @('build', 'SmokeHost.csproj', '-c', 'Release', '--no-restore', '-m:1', '-nodeReuse:false') $coreHostDir
    $coreRequiredLicenses = @(
        'LICENSE',
        'NOTICE',
        'LICENSES\ACadSharp\LICENSE',
        'LICENSES\CSUtilities\LICENSE',
        'LICENSES\OpenTK\LICENSE.md'
    )
    $coreForbiddenLicenseDirs = @(
        'LICENSES\PDFium',
        'LICENSES\PDFtoImage',
        'LICENSES\SkiaSharp'
    )
    Assert-LicenseFiles (Join-Path $coreHostDir 'bin\Release\net8.0-windows') $coreRequiredLicenses $coreForbiddenLicenseDirs
    Assert-LicenseFiles (Join-Path $coreHostDir 'bin\Release\net10.0-windows') $coreRequiredLicenses $coreForbiddenLicenseDirs
    Invoke-Checked 'dotnet' @('publish', 'SmokeHost.csproj', '-c', 'Release', '-f', 'net10.0-windows', '--no-restore', '-m:1', '-nodeReuse:false') $coreHostDir
    Assert-LicenseFiles (Join-Path $coreHostDir 'bin\Release\net10.0-windows\publish') @('LICENSE', 'NOTICE', 'LICENSES\ACadSharp\LICENSE') $coreForbiddenLicenseDirs
    Invoke-GuiAndWait (Join-Path $coreHostDir 'bin\Release\net8.0-windows\SmokeHost.exe') @('--smoke-core') $coreHostDir
    Invoke-GuiAndWait (Join-Path $coreHostDir 'bin\Release\net10.0-windows\SmokeHost.exe') @('--smoke-core') $coreHostDir

    Write-Host '==> Scenario B: Standalone minimal WPF host (core + CADViewerControl.PdfUnderlay .nupkg, net10.0-windows)...'
    $pdfCsproj = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWPF>true</UseWPF>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="CADViewerControl" Version="1.0.0" />
    <PackageReference Include="CADViewerControl.PdfUnderlay" Version="1.0.0" />
  </ItemGroup>
</Project>
'@
    Set-Content -Path (Join-Path $pdfHostDir 'nuget.config') -Value $nugetConfig -Encoding UTF8
    Set-Content -Path (Join-Path $pdfHostDir 'SmokeHost.csproj') -Value $pdfCsproj -Encoding UTF8
    Set-Content -Path (Join-Path $pdfHostDir 'App.xaml') -Value $appXaml -Encoding UTF8
    Set-Content -Path (Join-Path $pdfHostDir 'App.xaml.cs') -Value $appCs -Encoding UTF8
    Set-Content -Path (Join-Path $pdfHostDir 'MainWindow.xaml') -Value $mainWindowXaml -Encoding UTF8
    Set-Content -Path (Join-Path $pdfHostDir 'MainWindow.xaml.cs') -Value $mainWindowCs -Encoding UTF8

    Invoke-Checked 'dotnet' @('restore', 'SmokeHost.csproj', '--ignore-failed-sources') $pdfHostDir
    Invoke-Checked 'dotnet' @('build', 'SmokeHost.csproj', '-c', 'Release', '--no-restore', '-m:1', '-nodeReuse:false') $pdfHostDir
    Invoke-Checked 'dotnet' @('publish', 'SmokeHost.csproj', '-c', 'Release', '-f', 'net10.0-windows', '--no-restore', '-m:1', '-nodeReuse:false') $pdfHostDir
    $pdfRequiredLicenses = @(
        'LICENSE',
        'NOTICE',
        'LICENSES\ACadSharp\LICENSE',
        'LICENSES\PDFtoImage\LICENSE.txt',
        'LICENSES\SkiaSharp\LICENSE.txt',
        'LICENSES\PDFium\LICENSE.txt'
    )
    Assert-LicenseFiles (Join-Path $pdfHostDir 'bin\Release\net10.0-windows') $pdfRequiredLicenses @()
    Assert-LicenseFiles (Join-Path $pdfHostDir 'bin\Release\net10.0-windows\publish') $pdfRequiredLicenses @()
    Invoke-GuiAndWait (Join-Path $pdfHostDir 'bin\Release\net10.0-windows\SmokeHost.exe') @('--smoke-pdf', $samplePdf) $pdfHostDir

    Write-Host 'SUCCESS: .nupkg/.snupkg archive checks, SourceLink checks, buildTransitive license checks, and standalone WPF host smoke tests passed!'
}
finally {
    if (Test-Path $tempRoot) {
        Remove-Item -Path $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
