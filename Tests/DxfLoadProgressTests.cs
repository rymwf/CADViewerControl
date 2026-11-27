// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using CadViewer3D;
using CadViewer3D.Load;
using Xunit;
using ViewerControl = CadViewer3D.CADViewerControl;

namespace CADViewerControl.Tests;

public sealed class DxfLoadProgressTests
{
    [Fact]
    public void LoaderReportsDeterminateEntityConversionAndIndeterminateFinalization()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "sample.dxf");
        if (!File.Exists(fixture))
            fixture = Path.GetFullPath(Path.Combine("Tests", "Fixtures", "sample.dxf"));

        var reports = new List<DxfLoadProgressEventArgs>();
        var outcome = DXFLoader.Load(fixture, progress: reports.Add);

        try
        {
            Assert.NotNull(outcome.Scene);
            var modelConversion = reports
                .Where(report => report.Stage == DxfLoadProgressStage.ConvertingEntities && report.Context == "Model")
                .ToArray();
            Assert.NotEmpty(modelConversion);
            Assert.All(modelConversion, report => Assert.False(report.IsIndeterminate));
            Assert.Equal(0, modelConversion[0].CurrentEntity);
            Assert.Equal(modelConversion[0].TotalEntities, modelConversion[^1].CurrentEntity);
            Assert.Equal(100, modelConversion[^1].Percentage);
            Assert.Equal(
                modelConversion.Select(report => report.CurrentEntity).OrderBy(count => count),
                modelConversion.Select(report => report.CurrentEntity));

            Assert.Contains(reports, report =>
                report.Stage == DxfLoadProgressStage.FinalizingScene &&
                report.Context == "Model" &&
                report.IsIndeterminate);
            Assert.Contains(reports, report =>
                report.Stage == DxfLoadProgressStage.ConvertingEntities &&
                report.Context == "Layout1");
        }
        finally
        {
            outcome.Scene?.Dispose();
            foreach (var layout in outcome.Layouts ?? [])
            {
                layout.PaperScene.Dispose();
                layout.ViewportBorderScene.Dispose();
            }
        }
    }

    [Fact]
    public void ZeroEntityConversionUsesIndeterminateProgress()
    {
        var report = new DxfLoadProgressEventArgs(
            "empty.dxf",
            DxfLoadProgressStage.ConvertingEntities,
            "模型空间",
            0,
            0);

        Assert.True(report.IsIndeterminate);
        Assert.Equal(0, report.Percentage);
    }

    [Fact]
    public void AsyncLoadRaisesCompletionOnViewerDispatcherWhenNotInitialized()
    {
        using var ready = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        ViewerControl? viewer = null;
        Exception? constructionError = null;
        DxfLoadResult? result = null;
        var progressEvents = new List<DxfLoadProgressEventArgs>();
        DxfLoadCompletedEventArgs? completed = null;
        var completionThreadId = -1;
        var ownerThread = new Thread(() =>
        {
            try
            {
                viewer = new ViewerControl();
                viewer.LoadProgressChanged += (_, args) => progressEvents.Add(args);
                viewer.LoadCompleted += (_, args) =>
                {
                    completed = args;
                    completionThreadId = Environment.CurrentManagedThreadId;
                };
                result = viewer.LoadDxfAsync("not-initialized.dxf").GetAwaiter().GetResult();
                ready.Set();
                release.Wait();
            }
            catch (Exception exception)
            {
                constructionError = exception;
                ready.Set();
            }
        });
        ownerThread.SetApartmentState(ApartmentState.STA);
        ownerThread.Start();

        try
        {
            Assert.True(ready.Wait(TimeSpan.FromSeconds(5)), "The WPF owner thread did not complete the load request.");
            Assert.Null(constructionError);
            Assert.NotNull(result);
            Assert.Equal(DxfLoadStatus.Failed, result.Status);
            Assert.Empty(progressEvents);
            Assert.NotNull(completed);
            Assert.Same(result, completed.Result);
            Assert.Equal("not-initialized.dxf", completed.FilePath);
            Assert.Equal(ownerThread.ManagedThreadId, completionThreadId);
        }
        finally
        {
            release.Set();
            Assert.True(ownerThread.Join(TimeSpan.FromSeconds(5)), "The WPF owner thread did not exit.");
        }
    }
}
