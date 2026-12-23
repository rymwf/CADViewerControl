// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Drawing;
using System.IO;
using System.Windows.Threading;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CadViewer3D;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CSMath;
using Xunit;
using ViewerControl = CadViewer3D.CADViewerControl;

namespace CADViewerControl.Tests;

public sealed class FontResolutionTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("CADViewer_FontResolution_");
    private int nextDrawingId;

    [Fact]
    public void RuntimeFontsProvideShxAfterDrawingAndConfiguredPaths()
    {
        var fileName = $"cadviewer-runtime-{Guid.NewGuid():N}.shx";
        var drawing = WriteDrawing(fileName, "X");
        var searchDirectory = directory.CreateSubdirectory("configured-fonts");
        var options = new FontOptions(searchPaths: [searchDirectory.Name]);
        var drawingFont = Path.Combine(directory.FullName, fileName);
        var configuredFont = Path.Combine(searchDirectory.FullName, fileName);

        WithRuntimeFont(fileName, runtimeFont =>
        {
            File.WriteAllBytes(runtimeFont, StrokeFontTests.MakeUnifont('X'));
            var runtime = Load(drawing);
            Assert.Equal(DxfLoadStatus.Success, runtime.Result.Status);
            Assert.Empty(runtime.Result.Issues);
            Assert.Equal(new Vec3[]
            {
                new(0, 0, 0), new(8, 10, 0), new(0, 10, 0), new(8, 0, 0),
                new(0, 20, 0), new(8, 30, 0), new(0, 30, 0), new(8, 20, 0),
            }, runtime.Positions);

            File.WriteAllText(drawingFont, "not a font");
            File.WriteAllText(configuredFont, "not a font");
            AssertUnreadableFont(drawingFont);

            File.Delete(drawingFont);
            AssertUnreadableFont(configuredFont);

            File.Delete(configuredFont);
            File.WriteAllText(runtimeFont, "not a font");
            AssertUnreadableFont(runtimeFont);

            File.Delete(runtimeFont);
            var missing = Assert.Single(Load(drawing, options).Result.Issues);
            Assert.Equal(DxfLoadIssueKind.MissingExternalResource, missing.Kind);
            Assert.Contains("application's Fonts directory", missing.Message);
        });

        void AssertUnreadableFont(string path)
        {
            var issue = Assert.Single(Load(drawing, options).Result.Issues);
            Assert.Equal(DxfLoadIssueKind.StyleDegraded, issue.Kind);
            Assert.Contains(path, issue.Message);
        }
    }

    [SkippableFact]
    public void RuntimeFontsResolveOutlineFilesByName()
    {
        const string installedName = "times.ttf";
        var installedPath = RequireInstalledFile(installedName);
        var expected = Load(WriteDrawing(installedName));
        Assert.Equal(DxfLoadStatus.Success, expected.Result.Status);

        var fileName = $"cadviewer-runtime-{Guid.NewGuid():N}.ttf";
        var drawing = WriteDrawing(fileName);
        WithRuntimeFont(fileName, runtimeFont =>
        {
            File.Copy(installedPath, runtimeFont);
            var runtime = Load(drawing);
            Assert.Equal(DxfLoadStatus.Success, runtime.Result.Status);
            Assert.Empty(runtime.Result.Issues);
            Assert.Equal(expected.Positions, runtime.Positions);
        });
    }

    [SkippableTheory]
    [InlineData("TIMES.TTF", "HingW")]
    [InlineData("timesbd.ttf", "HingW")]
    [InlineData("simsun.ttc", "ABC中文")]
    public void InstalledOutlineFileMatchesGeometryFromTheSameFileOnDisk(string fileName, string text)
    {
        var installedPath = RequireInstalledFile(fileName);
        var drawing = WriteDrawing(fileName, text);
        var system = Load(drawing);

        var searchDirectory = directory.CreateSubdirectory("fonts");
        File.Copy(installedPath, Path.Combine(searchDirectory.FullName, fileName));
        var local = Load(drawing, new FontOptions(searchPaths: [searchDirectory.FullName]));

        Assert.Equal(DxfLoadStatus.Success, system.Result.Status);
        Assert.Equal(DxfLoadStatus.Success, local.Result.Status);
        Assert.Equal(local.Positions, system.Positions);
    }

    [SkippableFact]
    public void DrawingDirectoryAndSearchPathsOverrideTheInstalledFileInOrder()
    {
        RequireInstalledFile("times.ttf");
        var boldPath = RequireInstalledFile("timesbd.ttf");
        var arialPath = RequireInstalledFile("arial.ttf");
        var drawing = WriteDrawing("times.ttf");
        var regular = Load(drawing);
        var bold = Load(WriteDrawing("timesbd.ttf"));
        var arial = Load(WriteDrawing("arial.ttf"));
        Assert.All(new[] { regular.Result, bold.Result, arial.Result }, result => Assert.Empty(result.Issues));
        Assert.False(regular.Positions.SequenceEqual(bold.Positions));
        Assert.False(regular.Positions.SequenceEqual(arial.Positions));

        var searchDirectory = directory.CreateSubdirectory("fonts");
        var options = new FontOptions(searchPaths: [searchDirectory.FullName]);
        File.Copy(boldPath, Path.Combine(searchDirectory.FullName, "times.ttf"));
        var localPath = Path.Combine(directory.FullName, "times.ttf");
        File.Copy(arialPath, localPath);

        Assert.Equal(arial.Positions, Load(drawing, options).Positions);
        File.Delete(localPath);
        Assert.Equal(bold.Positions, Load(drawing, options).Positions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOutlineReportNamesOriginalSubstitutionAndActualFallback(bool useGenericFallback)
    {
        const string original = "cadviewer-original-style.ttf";
        const string replacement = "cadviewer-missing-substitution.otf";
        var options = new FontOptions(
            substitutions: new Dictionary<string, string> { [original] = replacement },
            fallbackLatinFontFamily: "CADViewer Missing Latin Family",
            fallbackCjkFontFamily: useGenericFallback ? "CADViewer Missing CJK Family" : FontFamily.GenericSansSerif.Name);

        var outcome = Load(WriteDrawing(original), options);
        Assert.Equal(DxfLoadStatus.PartialSuccess, outcome.Result.Status);
        var issue = Assert.Single(outcome.Result.Issues);
        Assert.Equal(DxfLoadIssueKind.MissingExternalResource, issue.Kind);
        Assert.Contains(original, issue.Message);
        Assert.Contains(replacement, issue.Message);
        Assert.Contains($"using '{FontFamily.GenericSansSerif.Name}'", issue.Message);
    }

    [SkippableFact]
    public void UnreadableLocalFontReportsDegradationAndUsesTheInstalledFile()
    {
        RequireInstalledFile("times.ttf");
        var drawing = WriteDrawing("times.ttf");
        var installed = Load(drawing);
        var localFont = Path.Combine(directory.FullName, "times.ttf");
        File.WriteAllText(localFont, "not a font");

        var actual = Load(drawing);
        Assert.Equal(installed.Positions, actual.Positions);
        Assert.Equal(DxfLoadStatus.PartialSuccess, actual.Result.Status);
        var issue = Assert.Single(actual.Result.Issues);
        Assert.Equal(DxfLoadIssueKind.StyleDegraded, issue.Kind);
        Assert.Contains(localFont, issue.Message);
        Assert.Contains("using 'Times New Roman'", issue.Message);
    }

    [Fact]
    public void UnqualifiedLegacyStyleKeepsItsFallbackWithoutAFileDiagnostic()
    {
        var fallback = FontFamily.GenericSansSerif.Name;
        var options = new FontOptions(fallbackLatinFontFamily: fallback);
        var expected = Load(WriteDrawing(fallback), options);
        var actual = Load(WriteDrawing("cadviewer-unqualified-legacy-font"), options);
        Assert.Equal(expected.Positions, actual.Positions);
        Assert.Empty(actual.Result.Issues);
    }

    [Fact]
    public async Task ReadingFileCallbackChangesFontOptionsOnlyForTheNextLoad()
    {
        const string requested = "cadviewer-callback-test-missing-font.ttf";
        var drawing = WriteDrawing(requested);
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    var viewer = new ViewerControl();
                    var readingEvents = 0;
                    viewer.LoadProgressChanged += (_, progress) =>
                    {
                        if (progress.Stage != DxfLoadProgressStage.ReadingFile || ++readingEvents != 1)
                            return;

                        Assert.True(dispatcher.CheckAccess());
                        viewer.FontOptions = new FontOptions(
                            substitutions: new Dictionary<string, string> { [requested] = BundledStrokeFonts.Latin });
                    };

                    var first = await viewer.LoadDxfAsyncCore(drawing, CancellationToken.None, ApplyWithoutGpu);
                    var next = await viewer.LoadDxfAsyncCore(drawing, CancellationToken.None, ApplyWithoutGpu);
                    Assert.Equal(2, readingEvents);
                    Assert.Contains(first.Issues, issue => issue.Kind == DxfLoadIssueKind.MissingExternalResource && issue.Message.Contains(requested));
                    Assert.Equal(DxfLoadStatus.Success, next.Status);
                    Assert.Empty(next.Issues);
                    completion.SetResult();
                }
                catch (Exception exception)
                {
                    completion.SetException(exception);
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
                }
            }));
            Dispatcher.Run();
        }) { IsBackground = true };
        owner.SetApartmentState(ApartmentState.STA);
        owner.Start();

        try
        {
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        finally
        {
            if (Dispatcher.FromThread(owner) is { HasShutdownStarted: false } dispatcher)
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
            Assert.True(owner.Join(TimeSpan.FromSeconds(5)), "The WPF owner thread did not exit.");
        }
    }

    private string WriteDrawing(string fileName, string text = "HingW")
    {
        var document = new CadDocument();
        var style = new DxfTestTextStyle("OutlineStyle", fileName);
        document.TextStyles.Add(style);
        document.Entities.Add(new TextEntity { Value = text, Height = 10, Style = style });
        document.Entities.Add(new TextEntity { Value = text, Height = 10, Style = style, InsertPoint = new XYZ(0, 20, 0) });
        var path = Path.Combine(directory.FullName, $"drawing-{++nextDrawingId}.dxf");
        using var writer = new DxfWriter(path, document);
        writer.Write();
        return path;
    }

    private static void WithRuntimeFont(string fileName, Action<string> useFont)
    {
        var fontDirectory = Path.Combine(AppContext.BaseDirectory, "Fonts");
        var createdDirectory = !Directory.Exists(fontDirectory);
        Directory.CreateDirectory(fontDirectory);
        var fontPath = Path.Combine(fontDirectory, fileName);
        try
        {
            useFont(fontPath);
        }
        finally
        {
            File.Delete(fontPath);
            if (createdDirectory && !Directory.EnumerateFileSystemEntries(fontDirectory).Any())
                Directory.Delete(fontDirectory);
        }
    }

    private static string RequireInstalledFile(string fileName)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), fileName);
        Skip.IfNot(File.Exists(path), $"Installed fixture font '{fileName}' is required.");
        return path;
    }

    private static (DxfLoadResult Result, Vec3[] Positions) Load(string path, FontOptions? options = null)
    {
        var outcome = DXFLoader.Load(path, fontOptions: options);
        try
        {
            Assert.NotNull(outcome.Scene);
            Assert.NotEmpty(outcome.Scene.Vertices);
            return (outcome.Result, outcome.Scene.Vertices.Select(vertex => vertex.Position).ToArray());
        }
        finally
        {
            ApplyWithoutGpu(outcome);
        }
    }

    private static DxfLoadResult ApplyWithoutGpu(DxfLoadOutcome outcome)
    {
        outcome.Scene?.Dispose();
        foreach (var layout in outcome.Layouts ?? [])
        {
            layout.PaperScene.Dispose();
            layout.PaperSheetScene?.Dispose();
            layout.ViewportBorderScene.Dispose();
        }
        return outcome.Result;
    }

    public void Dispose() => directory.Delete(recursive: true);
}
