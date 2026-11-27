// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CadViewer3D;
using CadViewer3D.Render;
using CadViewer3D.Render.VisualStyles;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class RendererContextTests
{
    [Fact]
    public void PipelineStateIsOwnedByEachRendererContext()
    {
        using var first = new RendererContext();
        using var second = new RendererContext();
        var descriptor = VisualStyleCatalog.Get(VisualStyle.Shaded);

        first.Pipelines.ApplyDescriptor(descriptor);

        Assert.NotSame(first.Pipelines, second.Pipelines);
        Assert.Same(descriptor, first.Pipelines.ActiveDescriptor);
        Assert.Null(second.Pipelines.ActiveDescriptor);
    }
}
