// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
#if NET10_0_OR_GREATER
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Controls;
using CadViewer3D;
using Demo;
using Demo.Diagnostics;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class DemoDiagnosticReportTests
{
    [Fact]
    public void SanitizeSensitivePaths_RedactsWindowsAndUncPathsWhilePreservingFilenamesAndNonPaths()
    {
        Assert.Equal(
            "Opening '<path>\\plan 01.dxf' and \"<path>/detail 02.pdf\"",
            DiagnosticReportBuilder.SanitizeSensitivePaths(
                "Opening 'C:\\Users\\Alice\\Secret Corp\\plan 01.dxf' and \"D:/Work/Private Dir/detail 02.pdf\""));

        Assert.Equal(
            "Font file <path>\\gbcbig.shx not found.",
            DiagnosticReportBuilder.SanitizeSensitivePaths(
                "Font file C:\\Users\\Bob\\Fonts\\gbcbig.shx not found."));

        Assert.Equal(
            "Loaded <path>/sample.pdf.",
            DiagnosticReportBuilder.SanitizeSensitivePaths(
                "Loaded D:/Work/Private/sample.pdf."));

        Assert.Equal(
            "Pattern <unc>\\acadiso.pat missing.",
            DiagnosticReportBuilder.SanitizeSensitivePaths(
                "Pattern \\\\fileserver\\Confidential\\CAD\\acadiso.pat missing."));

        const string safeText = "See https://github.com/rymwf/CADViewerControl for $ACADVER AC1032 and LINE#2AB.";
        Assert.Equal(safeText, DiagnosticReportBuilder.SanitizeSensitivePaths(safeText));
    }

    [Fact]
    public void Build_FormatsPartialSuccessLoadWithSanitizedPathsAndStats()
    {
        var env = new DiagnosticEnvironmentSnapshot(
            ControlVersion: "1.0.0",
            PdfUnderlayActive: true,
            PdfUnderlayRendererName: "PdfToImageUnderlayRenderer",
            OsDescription: "Windows 11",
            OsArchitecture: "X64",
            FrameworkDescription: ".NET 10.0.0",
            ProcessArchitecture: "X64",
            IsRemoteSession: false,
            DpiText: "144x144 (150%)",
            DisplayAdapters: ["NVIDIA RTX 4060"]);

        var loadResult = new DxfLoadResult(
            status: DxfLoadStatus.PartialSuccess,
            loadedEntityCount: 42,
            skippedEntityCount: 1,
            issues:
            [
                new DxfLoadIssue(
                    "TEXT",
                    "2AB",
                    DxfLoadIssueKind.MissingExternalResource,
                    "Missing font C:\\Users\\Alice\\Secret\\simplex.shx")
            ],
            errorMessage: null,
            errorCode: DxfLoadErrorCode.None);

        var summaries = new List<ViewerEntitySummary>
        {
            new() { Id = 1, EntityType = "LINE", HasGeometry = true },
            new() { Id = 2, EntityType = "LINE", HasGeometry = true },
            new() { Id = 3, EntityType = "TEXT", HasGeometry = false }
        };

        var report = DiagnosticReportBuilder.Build(new DiagnosticReportInput(
            Environment: env,
            InitializationState: ViewerInitializationState.Initialized,
            InitializationError: null,
            ActiveLayoutName: "Model",
            LayoutCount: 2,
            VisualStyle: VisualStyle.TwoDWireframe,
            IsOrtho: true,
            ShowGrid: true,
            RenderOnDemand: true,
            IsInViewport: false,
            LayerCount: 5,
            FileName: @"C:\Users\Alice\PrivateProject\floorplan.dxf",
            LoadResult: loadResult,
            LoadDuration: TimeSpan.FromMilliseconds(123.4),
            EntitySummaries: summaries,
            RecentLogs: []));

        Assert.Contains("CADViewerControl: 1.0.0", report);
        Assert.Contains("PdfUnderlay: Active (PdfToImageUnderlayRenderer)", report);
        Assert.Contains("RemoteSession (RDP): No", report);
        Assert.Contains("DPI: 144x144 (150%)", report);
        Assert.Contains("DisplayAdapters: NVIDIA RTX 4060", report);
        Assert.Contains("File: floorplan.dxf", report);
        Assert.DoesNotContain(@"C:\Users\Alice", report);
        Assert.Contains("Status: PartialSuccess", report);
        Assert.Contains("DurationMs: 123.4", report);
        Assert.Contains("Entities: loaded=42, skipped=1", report);
        Assert.Contains("LINE: total=2 (loaded=2, skipped=0)", report);
        Assert.Contains("TEXT: total=1 (loaded=0, skipped=1)", report);
        Assert.Contains("[MissingExternalResource] TEXT (#2AB): Missing font <path>\\simplex.shx", report);
    }

    [Fact]
    public void Build_FormatsInitializationFailureAndRecentLogs()
    {
        var env = new DiagnosticEnvironmentSnapshot(
            ControlVersion: "1.0.0",
            PdfUnderlayActive: false,
            PdfUnderlayRendererName: null,
            OsDescription: "Windows 10",
            OsArchitecture: "X64",
            FrameworkDescription: ".NET 10.0.0",
            ProcessArchitecture: "X64",
            IsRemoteSession: true,
            DpiText: "96x96 (100%)",
            DisplayAdapters: []);

        var error = new ViewerInitializationError(
            "OpenGL 4.5 unavailable",
            "Missing WGL_NV_DX_interop from C:\\Drivers\\gpu\\icd.dll",
            new InvalidOperationException("Context creation failed"));

        var logs = new List<ViewerLogEntry>
        {
            new(ViewerLogLevel.Error, "Lifecycle", "Init failed in C:\\Users\\Alice\\app.log", new InvalidOperationException("boom"))
        };

        var report = DiagnosticReportBuilder.Build(new DiagnosticReportInput(
            Environment: env,
            InitializationState: ViewerInitializationState.Failed,
            InitializationError: error,
            ActiveLayoutName: null,
            LayoutCount: 0,
            VisualStyle: VisualStyle.TwoDWireframe,
            IsOrtho: true,
            ShowGrid: true,
            RenderOnDemand: true,
            IsInViewport: false,
            LayerCount: 0,
            FileName: null,
            LoadResult: null,
            LoadDuration: null,
            EntitySummaries: [],
            RecentLogs: logs));

        Assert.Contains("RemoteSession (RDP): Yes", report);
        Assert.Contains("PdfUnderlay: Inactive", report);
        Assert.Contains("InitializationState: Failed", report);
        Assert.Contains("InitializationError.Message: OpenGL 4.5 unavailable", report);
        Assert.Contains("InitializationError.Details: Missing WGL_NV_DX_interop from <path>\\icd.dll", report);
        Assert.Contains("InitializationError.Exception: System.InvalidOperationException: Context creation failed", report);
        Assert.Contains("Status: (no file loaded)", report);
        Assert.Contains("[RecentLogs]", report);
        Assert.Contains("[Error] [Lifecycle] Init failed in <path>\\app.log [InvalidOperationException]", report);
        Assert.DoesNotContain(@"C:\Users\Alice", report);
        Assert.DoesNotContain(@"C:\Drivers\gpu", report);
    }

    [Fact]
    public void Build_TruncatesIssuesBeyondFifty()
    {
        var issues = Enumerable.Range(1, 55)
            .Select(i => new DxfLoadIssue("LINE", $"{i:X}", DxfLoadIssueKind.StyleDegraded, $"Issue {i}"))
            .ToList();

        var env = new DiagnosticEnvironmentSnapshot(
            "1.0.0", false, null, "Windows 11", "X64", ".NET 10.0.0", "X64", false, "96x96 (100%)", []);

        var report = DiagnosticReportBuilder.Build(new DiagnosticReportInput(
            env,
            ViewerInitializationState.Initialized,
            null,
            "Model",
            1,
            VisualStyle.TwoDWireframe,
            true,
            true,
            true,
            false,
            1,
            "many.dxf",
            new DxfLoadResult(
                status: DxfLoadStatus.PartialSuccess,
                loadedEntityCount: 55,
                skippedEntityCount: 0,
                issues: issues),
            null,
            [],
            []));

        Assert.Contains("Issues: 55", report);
        Assert.Contains("Issue 50", report);
        Assert.DoesNotContain("Issue 51", report);
        Assert.Contains("... (5 more issues omitted)", report);
    }

    [Fact]
    public void DiagnosticReportWindow_IsEditableAndSupportsReset()
    {
        const string initialReport = "CADViewerControl Diagnostic Report\n\n[Environment]\nDPI: 100%";

        RunOnSta(() =>
        {
            var window = new DiagnosticReportWindow(initialReport);
            var textBox = Assert.IsType<TextBox>(window.FindName("ReportTextBox"));
            Assert.False(textBox.IsReadOnly);
            Assert.True(textBox.AcceptsReturn);
            Assert.Equal(initialReport, window.ReportText);

            const string updated = initialReport + "\n\n[User Notes]\nOpened in RDP session.";
            window.ReportText = updated;
            Assert.Equal(updated, window.ReportText);

            window.ResetReport();
            Assert.Equal(initialReport, window.ReportText);
            window.Close();
        });
    }

    private static void RunOnSta(Action action)
    {
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception error)
            {
                exception = error;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (exception != null)
            ExceptionDispatchInfo.Capture(exception).Throw();
    }
}
#endif
