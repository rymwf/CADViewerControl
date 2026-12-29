// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CadViewer3D;
using CadViewer3D.Load;
using CadViewer3D.Mathematics;
using CadViewer3D.Render.VisualStyles;
using CadViewer3D.Scene;
#if NET10_0_OR_GREATER
using Demo.Presenters;
#endif
using DxfVisualStyle = ACadSharp.Objects.VisualStyle;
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

    [Theory]
    [InlineData(4, VisualStyle.TwoDWireframe)]
    [InlineData(5, VisualStyle.Wireframe)]
    [InlineData(6, VisualStyle.Hidden)]
    [InlineData(8, VisualStyle.Realistic)]
    [InlineData(9, VisualStyle.Conceptual)]
    [InlineData(23, VisualStyle.Grayscale)]
    [InlineData(24, VisualStyle.Sketchy)]
    [InlineData(25, VisualStyle.XRay)]
    [InlineData(26, VisualStyle.ShadedWithEdges)]
    [InlineData(27, VisualStyle.Shaded)]
    public void DxfVisualStyleTypesMapToViewerPresets(int type, VisualStyle expected)
    {
        var style = new DxfVisualStyle("test") { Type = type };

        Assert.Equal(expected, DxfVisualStyleResolver.Resolve(style));
    }

    [Fact]
    public void DxfVisualStyleNamesAreUsedWhenTypeIsNotABuiltInPreset()
    {
        Assert.Equal(VisualStyle.Conceptual,
            DxfVisualStyleResolver.Resolve(new DxfVisualStyle("Conceptual") { Type = 10 }));
        Assert.Null(DxfVisualStyleResolver.Resolve(new DxfVisualStyle("Conceptual with edges") { Type = 10 }));
        Assert.Null(DxfVisualStyleResolver.Resolve(new DxfVisualStyle("custom") { Type = 10 }));
    }

    [Fact]
    public void StyleRenderPlanSeparatesModelEdgesAnnotationsAndDepthPrepass()
    {
        var shaded = StyleRenderPlan.From(VisualStyleCatalog.Get(VisualStyle.Shaded));
        var hidden = StyleRenderPlan.From(VisualStyleCatalog.Get(VisualStyle.Hidden));
        var sketchy = StyleRenderPlan.From(VisualStyleCatalog.Get(VisualStyle.Sketchy));
        var annotation = CreateBatch(GeometryPrimitive.Triangles, role: GeometryRenderRole.AnnotationFill);

        Assert.True(shaded.DrawModelFaces);
        Assert.False(shaded.DrawModelEdges);
        Assert.False(shaded.DrawHiddenLineDepthPrepass);
        Assert.False(shaded.FaceFilter(false).Accepts(annotation));
        Assert.True(shaded.FilledAnnotationsFilter.Accepts(annotation));

        Assert.False(hidden.DrawModelFaces);
        Assert.True(hidden.DrawHiddenLineDepthPrepass);
        Assert.False(hidden.DepthPrepassFilter.Accepts(annotation));

        // AutoCAD Sketchy has Face Style None: it draws sketchy model edges without face fills.
        Assert.False(sketchy.DrawModelFaces);
        Assert.True(sketchy.DrawModelEdges);
        Assert.False(sketchy.ShowFill2D);
    }

    [Theory]
    [InlineData(VisualStyle.TwoDWireframe, true, true)]
    [InlineData(VisualStyle.Wireframe, true, false)]
    [InlineData(VisualStyle.Hidden, false, false)]
    [InlineData(VisualStyle.Shaded, true, false)]
    [InlineData(VisualStyle.Sketchy, false, false)]
    [InlineData(VisualStyle.XRay, true, false)]
    public void StyleRenderPlanGatesFill2DAndPdfUnderlayContent(
        VisualStyle style,
        bool showFill2D,
        bool showPdfUnderlay)
    {
        var plan = StyleRenderPlan.From(VisualStyleCatalog.Get(style));
        var fill2D = CreateBatch(GeometryPrimitive.Triangles, role: GeometryRenderRole.Fill2D);
        var underlay = CreateBatch(GeometryPrimitive.Triangles, role: GeometryRenderRole.PdfUnderlay);
        var raster = CreateBatch(GeometryPrimitive.Triangles, role: GeometryRenderRole.RasterImage);
        var annotation = CreateBatch(GeometryPrimitive.Triangles, role: GeometryRenderRole.AnnotationFill);

        Assert.Equal(showFill2D, plan.FilledAnnotationsFilter.Accepts(fill2D));
        Assert.Equal(showPdfUnderlay, plan.FilledAnnotationsFilter.Accepts(underlay));
        Assert.True(plan.FilledAnnotationsFilter.Accepts(raster));
        Assert.True(plan.FilledAnnotationsFilter.Accepts(annotation));
    }

    [Theory]
    [InlineData(VisualStyle.TwoDWireframe, true, true)]
    [InlineData(VisualStyle.Wireframe, false, true)]
    [InlineData(VisualStyle.Hidden, false, true)]
    [InlineData(VisualStyle.Shaded, true, false)]
    [InlineData(VisualStyle.ShadedWithEdges, true, true)]
    [InlineData(VisualStyle.Realistic, true, false)]
    [InlineData(VisualStyle.Conceptual, true, true)]
    [InlineData(VisualStyle.Grayscale, true, true)]
    [InlineData(VisualStyle.XRay, true, true)]
    [InlineData(VisualStyle.Sketchy, false, true)]
    public void WidePolylineFillAndOutlineFollowVisualStyleRoleRules(
        VisualStyle style,
        bool fillVisible,
        bool outlineVisible)
    {
        var plan = StyleRenderPlan.From(VisualStyleCatalog.Get(style));
        var fill = CreateBatch(GeometryPrimitive.Triangles, role: GeometryRenderRole.WidePolylineFill);
        var outline = CreateBatch(GeometryPrimitive.Lines, role: GeometryRenderRole.WidePolylineOutline);

        Assert.Equal(fillVisible, plan.ShowWidePolylineFill);
        Assert.Equal(fillVisible, plan.IsAnnotationRoleVisible(GeometryRenderRole.WidePolylineFill));
        Assert.Equal(fillVisible, plan.FilledAnnotationsFilter.Accepts(fill));
        Assert.Equal(fillVisible, plan.WidePolylineFillFilter.Accepts(fill));
        Assert.Equal(VisualStyleCatalog.Get(style).FaceOpacity, plan.WidePolylineFillDescriptor.FaceOpacity);
        Assert.False(plan.WidePolylineFillFilter.Accepts(outline));
        Assert.False(plan.FaceFilter(false).Accepts(fill));

        Assert.Equal(outlineVisible, plan.ShowWidePolylineOutline);
        Assert.Equal(outlineVisible, VisualStyleCatalog.Get(style).EdgeMode != EdgeMode.Off);
        Assert.Equal(outlineVisible, plan.FaceFilter(false).Accepts(outline));
        Assert.Equal(outlineVisible, plan.NativeLinesFilter.Accepts(outline));
        Assert.False(plan.FilledAnnotationsFilter.Accepts(outline));
    }

    [Theory]
    [InlineData(VisualStyle.TwoDWireframe, false)]
    [InlineData(VisualStyle.Wireframe, false)]
    [InlineData(VisualStyle.Hidden, false)]
    [InlineData(VisualStyle.Shaded, false)]
    [InlineData(VisualStyle.ShadedWithEdges, false)]
    [InlineData(VisualStyle.Realistic, false)]
    [InlineData(VisualStyle.Conceptual, false)]
    [InlineData(VisualStyle.Grayscale, true)]
    [InlineData(VisualStyle.XRay, true)]
    [InlineData(VisualStyle.Sketchy, true)]
    public void WidePolylineEdgeColorOverrideMatchesAutoCad2026(VisualStyle style, bool whiteOverride)
    {
        var descriptor = VisualStyleCatalog.Get(style);
        var plan = StyleRenderPlan.From(descriptor);

        if (whiteOverride)
            Assert.Equal(0xFFFFFFFFu, descriptor.EdgeColorOverride);
        else
            Assert.Null(descriptor.EdgeColorOverride);
        Assert.Equal(descriptor.EdgeColorOverride, plan.CreateSketchyEdgeDescriptor().EdgeColorOverride);
    }

    [Theory]
    [InlineData(VisualStyle.TwoDWireframe, false)]
    [InlineData(VisualStyle.Wireframe, false)]
    [InlineData(VisualStyle.Hidden, false)]
    [InlineData(VisualStyle.Shaded, true)]
    [InlineData(VisualStyle.ShadedWithEdges, true)]
    [InlineData(VisualStyle.Realistic, true)]
    [InlineData(VisualStyle.Conceptual, true)]
    [InlineData(VisualStyle.Grayscale, true)]
    [InlineData(VisualStyle.XRay, true)]
    [InlineData(VisualStyle.Sketchy, false)]
    public void PdfUnderlayPlaceholderAndFrameFollowVisualStyle(VisualStyle style, bool placeholderVisible)
    {
        var plan = StyleRenderPlan.From(VisualStyleCatalog.Get(style));
        var placeholder = CreateBatch(GeometryPrimitive.Triangles, role: GeometryRenderRole.PdfUnderlayPlaceholder);
        var frame = CreateBatch(GeometryPrimitive.Lines, role: GeometryRenderRole.PdfUnderlayFrame);

        Assert.Equal(placeholderVisible, plan.ShowPdfUnderlayPlaceholder);
        Assert.Equal(placeholderVisible, plan.FaceFilter(false).Accepts(placeholder));
        Assert.False(plan.FilledAnnotationsFilter.Accepts(placeholder));
        Assert.True(plan.ShowPdfUnderlayFrame);
        Assert.True(plan.FaceFilter(false).Accepts(frame));
        Assert.True(plan.NativeLinesFilter.Accepts(frame));
    }

    [Theory]
    [InlineData(VisualStyle.TwoDWireframe, (int)EdgeStyleModel.Isolines)]
    [InlineData(VisualStyle.Wireframe, (int)EdgeStyleModel.Isolines)]
    [InlineData(VisualStyle.Hidden, (int)EdgeStyleModel.FacetEdges)]
    [InlineData(VisualStyle.Shaded, (int)EdgeStyleModel.None)]
    [InlineData(VisualStyle.ShadedWithEdges, (int)EdgeStyleModel.Isolines)]
    [InlineData(VisualStyle.Realistic, (int)EdgeStyleModel.None)]
    [InlineData(VisualStyle.Conceptual, (int)EdgeStyleModel.FacetEdges)]
    [InlineData(VisualStyle.Grayscale, (int)EdgeStyleModel.FacetEdges)]
    [InlineData(VisualStyle.XRay, (int)EdgeStyleModel.Isolines)]
    [InlineData(VisualStyle.Sketchy, (int)EdgeStyleModel.FacetEdges)]
    public void SurfaceEdgeStyleFollowsAutoCadVisualStyle(VisualStyle style, int expectedValue)
    {
        var expected = (EdgeStyleModel)expectedValue;
        var descriptor = VisualStyleCatalog.Get(style);
        var plan = StyleRenderPlan.From(descriptor);
        var isoline = CreateBatch(GeometryPrimitive.Lines, DrawBatchKind.MeshEdges,
            role: GeometryRenderRole.SurfaceMeshIsoline);
        var facet = CreateBatch(GeometryPrimitive.Lines, DrawBatchKind.MeshEdges,
            role: GeometryRenderRole.SurfaceMeshFacetEdge);
        var silhouette = CreateBatch(GeometryPrimitive.Lines, DrawBatchKind.MeshEdges,
            role: GeometryRenderRole.SurfaceMeshSilhouetteEdge);

        Assert.Equal(expected, descriptor.EdgeStyleModel);
        Assert.Equal(expected == EdgeStyleModel.Isolines, plan.MeshEdgesFilter.Accepts(isoline));
        Assert.Equal(expected == EdgeStyleModel.FacetEdges, plan.MeshEdgesFilter.Accepts(facet));
        Assert.Equal(expected == EdgeStyleModel.FacetEdges, plan.MeshEdgesFilter.Accepts(silhouette));
        if (expected == EdgeStyleModel.FacetEdges)
        {
            Assert.True(descriptor.ShowSilhouetteEdges);
            Assert.Equal(VisualStyleDescriptor.DefaultFacetCreaseAngleDegrees, descriptor.EdgeCreaseAngleDegrees);
        }
    }

    [Theory]
    [InlineData(VisualStyle.TwoDWireframe, true, false, false)]
    [InlineData(VisualStyle.Hidden, false, true, true)]
    [InlineData(VisualStyle.Conceptual, false, true, true)]
    [InlineData(VisualStyle.Grayscale, false, true, true)]
    [InlineData(VisualStyle.XRay, true, false, false)]
    [InlineData(VisualStyle.Sketchy, false, true, true)]
    public void FacetEdgeStylesKeepSilhouettesButHideSmoothIsolines(
        VisualStyle style,
        bool showIsolines,
        bool showFacetEdges,
        bool showSilhouettes)
    {
        var plan = StyleRenderPlan.From(VisualStyleCatalog.Get(style));
        var nativeEdge = CreateBatch(GeometryPrimitive.Lines, role: GeometryRenderRole.SurfaceMeshEdge);
        var isoline = CreateBatch(GeometryPrimitive.Lines, DrawBatchKind.MeshEdges,
            role: GeometryRenderRole.SurfaceMeshIsoline);
        var facet = CreateBatch(GeometryPrimitive.Lines, DrawBatchKind.MeshEdges,
            role: GeometryRenderRole.SurfaceMeshFacetEdge);
        var silhouette = CreateBatch(GeometryPrimitive.Lines, DrawBatchKind.MeshEdges,
            role: GeometryRenderRole.SurfaceMeshSilhouetteEdge);

        Assert.True(plan.MeshEdgesFilter.Accepts(nativeEdge));
        Assert.Equal(showIsolines, plan.MeshEdgesFilter.Accepts(isoline));
        Assert.Equal(showFacetEdges, plan.MeshEdgesFilter.Accepts(facet));
        Assert.Equal(showSilhouettes, plan.MeshEdgesFilter.Accepts(silhouette));
    }

    [Theory]
    [InlineData(VisualStyle.Shaded, (int)LightingModel.Lambert)]
    [InlineData(VisualStyle.ShadedWithEdges, (int)LightingModel.Lambert)]
    [InlineData(VisualStyle.Grayscale, (int)LightingModel.Lambert)]
    [InlineData(VisualStyle.XRay, (int)LightingModel.Lambert)]
    [InlineData(VisualStyle.Conceptual, (int)LightingModel.Conceptual)]
    [InlineData(VisualStyle.Realistic, (int)LightingModel.Material)]
    public void FaceLightingModelFollowsAutoCadVisualStyle(VisualStyle style, int expectedValue)
    {
        Assert.Equal((LightingModel)expectedValue, VisualStyleCatalog.Get(style).LightingModel);
    }

    [Fact]
    public void SampleVisualStyleLightingUsesCalibratedDefaultLightsAndXRayOpacity()
    {
        var shaded = VisualStyleCatalog.Get(VisualStyle.Shaded);
        Assert.Equal(0.102f, shaded.LightingAmbient, 4);
        Assert.Equal(200f / 255f, shaded.LightingDiffusePrimary, 4);
        Assert.Equal(112.2f / 255f, shaded.LightingDiffuseSecondary, 4);
        Assert.Equal(25.05f, shaded.SpecularExponent, 4);
        Assert.True(shaded.SpecularPrimary > 0f);
        Assert.True(shaded.SpecularSecondary > 0f);

        var xray = VisualStyleCatalog.Get(VisualStyle.XRay);
        Assert.Equal(0.5f, xray.FaceOpacity, 4);
        Assert.Equal(0.2f, xray.LightingAmbient, 4);
        Assert.Equal(147f / 255f, xray.LightingDiffusePrimary, 4);
        Assert.Equal(89f / 255f, xray.LightingDiffuseSecondary, 4);
        Assert.Equal(0f, xray.SpecularPrimary, 4);
        Assert.Equal(0f, xray.SpecularSecondary, 4);

        var realistic = VisualStyleCatalog.Get(VisualStyle.Realistic);
        Assert.NotEqual(0u, realistic.DefaultMaterialSpecularColor);
        Assert.InRange(realistic.DefaultMaterialGloss, 0.13f, 0.14f);
    }

    [Fact]
    public void AllNonTwoDDrawingStylesHidePdfUnderlayContent()
    {
        Assert.True(VisualStyleCatalog.Get(VisualStyle.TwoDWireframe).ShowPdfUnderlayContent);
        foreach (var style in Enum.GetValues<VisualStyle>().Where(style => style != VisualStyle.TwoDWireframe))
            Assert.False(VisualStyleCatalog.Get(style).ShowPdfUnderlayContent, $"{style} must hide PDF underlay content.");
    }

    [Fact]
    public void HiddenAndSketchyHideSolidFillsAndGradients()
    {
        Assert.False(VisualStyleCatalog.Get(VisualStyle.Hidden).ShowFill2D);
        Assert.False(VisualStyleCatalog.Get(VisualStyle.Sketchy).ShowFill2D);
        foreach (var style in Enum.GetValues<VisualStyle>().Where(style =>
                     style is not (VisualStyle.Hidden or VisualStyle.Sketchy)))
            Assert.True(VisualStyleCatalog.Get(style).ShowFill2D, $"{style} must display solid fills and gradients.");
    }

    [Fact]
    public void DepthPrepassExcludesAnnotationFills()
    {
        var filter = Scene.SceneDrawFilter.SolidFacesOnly with { ExcludeAnnotationFill = true };
        var annotation = CreateBatch(GeometryPrimitive.Triangles, role: GeometryRenderRole.AnnotationFill);
        var annotationLine = CreateBatch(GeometryPrimitive.Lines, role: GeometryRenderRole.AnnotationLine);
        var fill2D = CreateBatch(GeometryPrimitive.Triangles, role: GeometryRenderRole.Fill2D);
        var raster = CreateBatch(GeometryPrimitive.Triangles, role: GeometryRenderRole.RasterImage);
        var underlay = CreateBatch(GeometryPrimitive.Triangles, role: GeometryRenderRole.PdfUnderlay);
        var modelFace = CreateBatch(GeometryPrimitive.Triangles, isFace3DFill: true);

        Assert.False(filter.Accepts(annotation));
        Assert.False(filter.Accepts(annotationLine));
        Assert.False(filter.Accepts(fill2D));
        Assert.False(filter.Accepts(raster));
        Assert.False(filter.Accepts(underlay));
        Assert.True(Scene.SceneDrawFilter.FilledAnnotationsOnly.Accepts(annotationLine));
        Assert.True(filter.Accepts(modelFace));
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

#if NET10_0_OR_GREATER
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
#endif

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
        bool isFace3DFill = false,
        bool isAnnotationFill = false,
        bool isAnnotationLine = false,
        GeometryRenderRole? role = null) => new()
    {
        Chunk = new SpatialChunk(),
        Layer = new Layer("test"),
        LayerOrder = 0,
        Key = new DrawBatchKey(
            new GeometryRenderKey(
                LineType.ByLayer,
                -1,
                role ?? (isWipeout ? GeometryRenderRole.Wipeout :
                isFace3DFill ? GeometryRenderRole.Face3DFill :
                isAnnotationFill ? GeometryRenderRole.AnnotationFill :
                isAnnotationLine ? GeometryRenderRole.AnnotationLine : GeometryRenderRole.Standard),
                PointMarkerStyle.Native),
            primitiveType,
            UsesIndices: kind == DrawBatchKind.MeshEdges,
            kind),
    };
}
