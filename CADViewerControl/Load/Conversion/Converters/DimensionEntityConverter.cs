// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CSMath;
using SceneGraph = CadViewer3D.Scene.Scene;
using CadViewer3D.Mathematics;
using CadViewer3D;

namespace CadViewer3D.Load
{

    internal sealed class DimensionEntityConverter : IEntityConverter
    {
        public bool TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context) =>
            entity is Dimension dimension && ConvertDimension(scene, dimension, context);
        private bool ConvertDimension(SceneGraph scene, Dimension dimension, LoadContext context)
        {
            if (dimension.Block != null && dimension.Block.Entities.Count > 0)
            {
                var loaded = false;
                foreach (var child in dimension.Block.Entities)
                {
                    // DimensionBlock keeps reference points on the non-plotting Defpoints layer;
                    // they are construction data and must not become visible POINT geometry.
                    if (child is ACadSharp.Entities.Point &&
                        child.Layer is { PlotFlag: false } pointLayer &&
                        string.Equals(pointLayer.Name, "Defpoints", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var dimensionChild = child;
                    if (child.Color.IsByBlock)
                    {
                        // Anonymous dimension blocks store their generated geometry as BYBLOCK.
                        // Resolve it against the owning DIMENSION before rendering, without mutating
                        // the document's shared block entities.
                        dimensionChild = (Entity)child.Clone();
                        dimensionChild.Color = dimension.GetActiveColor();
                    }

                    loaded |= DXFLoader.ConvertNestedEntity(scene, dimensionChild, dimension, context);
                }
                return loaded;
            }

            var text = string.IsNullOrWhiteSpace(dimension.Text)
                ? dimension.Measurement.ToString("G", System.Globalization.CultureInfo.InvariantCulture)
                : dimension.Text;
            text = TextEncoding.RemoveNonPrintableCharacters(TextEncoding.DecodeCaretEncoding(text), preserveLineBreaks: false);
            GeometryWriter.AddIssue(context, dimension, dimension, DxfLoadIssueKind.StyleDegraded, "Dimension block was unavailable; only dimension text was rendered.");
            return TextPathGeometry.AddTextPath(
                scene,
                GeometryWriter.GetLayer(scene, dimension.Layer?.Name),
                text,
                DxfGeometryTransform.OcsToWorld(dimension.TextMiddlePoint, dimension.Normal),
                dimension.Style?.TextHeight > 0 ? dimension.Style.TextHeight : 1,
                Common.Rad2Deg(dimension.TextRotation),
                1.0,
                StyleResolver.GetColor(dimension.Color, dimension.Layer, dimension.Transparency),
                dimension.Style?.Style ?? TextStyle.Default,
                context.Fonts,
                normal: dimension.Normal,
                styleEntity: dimension);
        }
    }
}
