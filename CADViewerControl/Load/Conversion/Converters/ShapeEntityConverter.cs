// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using ACadSharp.Entities;
using ACadSharp.Tables;
using SceneGraph = CadViewer3D.Scene.Scene;
using CadViewer3D;

namespace CadViewer3D.Load
{

    internal sealed class ShapeEntityConverter : IEntityConverter
    {
        public bool TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context) =>
            entity switch
            {
                Shape shape => ConvertShape(scene, shape, context),
                Tolerance tolerance => ConvertTolerance(scene, tolerance, context),
                _ => false
            };
        private bool ConvertTolerance(SceneGraph scene, Tolerance tolerance, LoadContext context)
        {
            var value = TextEncoding.RemoveNonPrintableCharacters(TextEncoding.DecodeCaretEncoding(tolerance.Text), preserveLineBreaks: false);
            var direction = tolerance.Direction;
            var rotation = Math.Abs(direction.X) > 1e-8 || Math.Abs(direction.Y) > 1e-8
                ? Math.Atan2(direction.Y, direction.X) * 180.0 / Math.PI
                : 0.0;
            return TextPathGeometry.AddTextPath(
                scene,
                GeometryWriter.GetLayer(scene, tolerance.Layer?.Name),
                value,
                tolerance.InsertionPoint,
                tolerance.Style?.TextHeight ?? 1.0,
                rotation,
                1.0,
                StyleResolver.GetColor(tolerance.Color, tolerance.Layer, tolerance.Transparency),
                tolerance.Style?.Style ?? TextStyle.Default,
                context.Fonts,
                normal: tolerance.Normal,
                styleEntity: tolerance);
        }

        private bool ConvertShape(SceneGraph scene, Shape shape, LoadContext context)
        {
            var shapeFile = shape.ShapeStyle?.Filename;
            if (string.IsNullOrWhiteSpace(shapeFile) || !File.Exists(DXFLoader.ResolvePath(context.BaseDirectory, shapeFile)))
                GeometryWriter.AddIssue(context, shape, shape, DxfLoadIssueKind.MissingExternalResource, $"SHX shape file '{shapeFile}' is unavailable; SHAPE geometry was omitted.");
            else
                GeometryWriter.AddIssue(context, shape, shape, DxfLoadIssueKind.StyleDegraded, "SHX shape geometry is not supported; SHAPE geometry was omitted.");
            return false;
        }
    }
}
