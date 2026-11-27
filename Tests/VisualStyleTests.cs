// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CadViewer3D;
using CadViewer3D.Mathematics;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
using Demo.Presenters;
using System.Globalization;
using OpenTK.Graphics.OpenGL;
using System.Runtime.ExceptionServices;
using System.Threading;
using Xunit;
using ViewerControl = CadViewer3D.CADViewerControl;

namespace CADViewerControl.Tests;

public sealed class VisualStyleTests
{
    [Fact]
    public void TwoDWireframeUsesUnlitFacesAndMeshEdges()
    {
        var descriptor = VisualStyleCatalog.Get(VisualStyle.TwoDWireframe);

        Assert.Equal(FaceMode.Solid, descriptor.FaceMode);
        Assert.Equal(LightingModel.Off, descriptor.LightingModel);
        Assert.Equal(EdgeMode.MeshEdges, descriptor.EdgeMode);
        Assert.False(descriptor.ShowFace3DFill);
        Assert.False(descriptor.ShowUcsIcon);
        Assert.True(descriptor.ShowLineweightAndLinetype);
    }

    [Fact]
    public void FaceAndEdgePassesAcceptTheirTwoDWireframeBatches()
    {
        var face = CreateBatch(GeometryPrimitive.Triangles);
        var nativeLine = CreateBatch(GeometryPrimitive.Lines);
        var nativePoint = CreateBatch(GeometryPrimitive.Points);
        var meshEdge = CreateBatch(GeometryPrimitive.Lines, DrawBatchKind.MeshEdges);

        Assert.True(Scene.SceneDrawFilter.FacesAndNativeLinesWithoutAnnotations.Accepts(face));
        Assert.True(Scene.SceneDrawFilter.FacesAndNativeLinesWithoutAnnotations.Accepts(nativeLine));
        Assert.True(Scene.SceneDrawFilter.NativeLinesOnly.Accepts(nativePoint));
        Assert.True(Scene.SceneDrawFilter.MeshEdgesOnly.Accepts(meshEdge));
    }

    [Fact]
    public void TwoDWireframeHidesOnlyFace3DFill()
    {
        var descriptor = VisualStyleCatalog.Get(VisualStyle.TwoDWireframe);
        var filter = Scene.SceneDrawFilter.FacesAndNativeLinesWithoutAnnotations with
        {
            ExcludeFace3DFill = !descriptor.ShowFace3DFill
        };
        var face3DFill = CreateBatch(GeometryPrimitive.Triangles, isFace3DFill: true);
        var ordinaryFace = CreateBatch(GeometryPrimitive.Triangles);
        var face3DEdge = CreateBatch(GeometryPrimitive.Lines);

        Assert.False(filter.Accepts(face3DFill));
        Assert.True(filter.Accepts(ordinaryFace));
        Assert.True(filter.Accepts(face3DEdge));
        Assert.True(Scene.SceneDrawFilter.FacesAndNativeLinesWithoutAnnotations.Accepts(face3DFill));
    }

    [Fact]
    public void WipeoutMeshesAreExcludedFromNormalPassesAndSelectedForMaskPass()
    {
        var wipeout = CreateBatch(GeometryPrimitive.Triangles, isWipeout: true);
        var ordinaryFace = CreateBatch(GeometryPrimitive.Triangles);

        Assert.False(Scene.SceneDrawFilter.FacesAndNativeLinesWithoutAnnotations.Accepts(wipeout));
        Assert.False(Scene.SceneDrawFilter.SolidFacesOnly.Accepts(wipeout));
        Assert.True(Scene.SceneDrawFilter.WipeoutsOnly.Accepts(wipeout));
        Assert.False(Scene.SceneDrawFilter.WipeoutsOnly.Accepts(ordinaryFace));
    }

    [Fact]
    public void ViewerAndDemoDefaultToTwoDWireframeAndNormalizeUnknownSelection()
    {
        RunOnSta(() =>
        {
            var viewer = new ViewerControl();
            var presenter = new MainPresenter(viewer);
            var gridTextUpdates = 0;
            presenter.PropertyChanged += (_, eventArgs) =>
            {
                if (eventArgs.PropertyName == nameof(MainPresenter.GridSpacingText))
                    gridTextUpdates++;
            };

            string ExpectedGridText()
            {
                var spacing = viewer.CurrentGridSpacing;
                return $"网格: {spacing.MinorStep.ToString("G6", CultureInfo.CurrentCulture)} / {spacing.MajorStep.ToString("G6", CultureInfo.CurrentCulture)}";
            }

            Assert.Equal(VisualStyle.TwoDWireframe, viewer.VisualStyle);
            Assert.Equal(MainPresenter.StyleTwoDWireframe, presenter.SelectedVisualStyleOption);
            Assert.Equal(ExpectedGridText(), presenter.GridSpacingText);

            presenter.ShowGrid = false;
            presenter.OnRenderTick(TimeSpan.Zero);
            Assert.Equal("网格关闭", presenter.GridSpacingText);

            presenter.ShowGrid = true;
            presenter.OnRenderTick(TimeSpan.Zero);
            Assert.Equal(ExpectedGridText(), presenter.GridSpacingText);
            presenter.OnRenderTick(TimeSpan.Zero);
            Assert.Equal(2, gridTextUpdates);

            presenter.SelectedVisualStyleOption = MainPresenter.StyleShaded;
            presenter.SelectedVisualStyleOption = "unknown";

            Assert.Equal(MainPresenter.StyleTwoDWireframe, presenter.SelectedVisualStyleOption);
            Assert.Equal(VisualStyle.TwoDWireframe, viewer.VisualStyle);
            Assert.Equal(System.Windows.Media.Color.FromRgb(33, 40, 48), viewer.ViewportBackgroundColor);

            var viewportColor = System.Windows.Media.Color.FromRgb(18, 52, 86);
            viewer.ViewportBackgroundColor = viewportColor;
            Assert.Equal(viewportColor, viewer.ViewportBackgroundColor);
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

    private static ChunkDrawBatch CreateBatch(
        GeometryPrimitive primitiveType,
        DrawBatchKind kind = DrawBatchKind.Geometry,
        bool isWipeout = false,
        bool isFace3DFill = false) => new()
    {
        Chunk = new SpatialChunk(),
        Layer = new Layer("test"),
        LayerOrder = 0,
        Key = new DrawBatchKey(
            new GeometryRenderKey(
                LineType.ByLayer,
                -1,
                isWipeout ? GeometryRenderRole.Wipeout :
                isFace3DFill ? GeometryRenderRole.Face3DFill : GeometryRenderRole.Standard,
                PointMarkerStyle.Native),
            primitiveType,
            UsesIndices: kind == DrawBatchKind.MeshEdges,
            kind),
    };
}
