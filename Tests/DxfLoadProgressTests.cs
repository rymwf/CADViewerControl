// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using System.Windows.Threading;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CadViewer3D;
using CadViewer3D.Load;
using CSMath;
using Xunit;
using ViewerControl = CadViewer3D.CADViewerControl;

namespace CADViewerControl.Tests;

public sealed class DxfLoadProgressTests
{
    [SkippableFact]
    public void LoaderReportsDeterminateEntityConversionAndIndeterminateFinalization()
    {
        TestAssets.SkipUnlessSampleAvailable();
        var fixture = TestAssets.SampleDxfPath!;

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
                layout.PaperSheetScene?.Dispose();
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
    public async Task AsyncLoadPublishesUploadingStageOnceAndIsolatesProgressCallbackFailures()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vport-load-progress-{Guid.NewGuid():N}.dxf");
        try
        {
            var document = new CadDocument();
            document.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(10, 0, 0)));
            DxfWriter.Write(path, document, binary: false);

            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var owner = new Thread(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                dispatcher.BeginInvoke(new Action(async () =>
                {
                    try
                    {
                        var viewer = new ViewerControl();
                        var stages = new List<DxfLoadProgressStage>();
                        var completedCount = 0;
                        viewer.LoadProgressChanged += (_, progress) =>
                        {
                            stages.Add(progress.Stage);
                            if (progress.Stage == DxfLoadProgressStage.ReadingFile)
                                throw new InvalidOperationException("Progress callback failure.");
                        };
                        viewer.LoadCompleted += (_, _) => completedCount++;

                        var result = await viewer.LoadDxfAsyncCore(path, CancellationToken.None, outcome =>
                        {
                            outcome.Scene?.Dispose();
                            foreach (var layout in outcome.Layouts ?? [])
                            {
                                layout.PaperScene.Dispose();
                                layout.PaperSheetScene?.Dispose();
                                layout.ViewportBorderScene.Dispose();
                            }
                            return outcome.Result;
                        });

                        Assert.Equal(DxfLoadStatus.Success, result.Status);
                        Assert.Equal(1, stages.Count(stage => stage == DxfLoadProgressStage.UploadingToGpu));
                        Assert.Equal(1, completedCount);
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
            })
            {
                IsBackground = true
            };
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
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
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
