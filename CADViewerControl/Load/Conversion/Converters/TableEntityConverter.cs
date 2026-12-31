// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Objects;
using ACadSharp.Tables;
using CSMath;
using CSMath.Extensions;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
using SceneGraph = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Load
{
    internal sealed class TableEntityConverter : IEntityConverter
    {
        public EntityConversionStatus TryConvert(SceneGraph scene, Entity entity, Entity sourceEntity, LoadContext context)
        {
            if (entity is not TableEntity table)
                return EntityConversionStatus.NotHandled;

            // When the cached *T anonymous block is present, defer to BlockEntityConverter.
            if (table.Block != null && table.Block.Entities.Count > 0)
                return EntityConversionStatus.NotHandled;

            return ConvertTableFallback(scene, table, context)
                ? EntityConversionStatus.Converted
                : EntityConversionStatus.NoGeometry;
        }

        private static bool ConvertTableFallback(SceneGraph scene, TableEntity table, LoadContext context)
        {
            // When the cached *T anonymous block is present, defer to BlockEntityConverter.
            if (table.Block != null && table.Block.Entities.Count > 0)
                return false;

            var rowCount = table.Rows.Count;
            var colCount = Math.Max(table.Columns.Count, rowCount > 0 ? table.Rows.Max(r => r.Cells.Count) : 0);
            if (rowCount == 0 || colCount == 0)
                return false;

            GeometryWriter.AddIssue(
                context,
                table,
                table,
                DxfLoadIssueKind.StyleDegraded,
                "TABLE block cache was unavailable; table geometry was synthesized from cell data.");

            var colPositions = new double[colCount + 1];
            for (var c = 0; c < colCount; c++)
            {
                var width = c < table.Columns.Count && table.Columns[c].Width > 1e-6
                    ? table.Columns[c].Width
                    : 10.0;
                colPositions[c + 1] = colPositions[c] + width;
            }

            var flowUp = table.Style?.FlowDirection == TableFlowDirectionType.Up;
            var rowSign = flowUp ? 1.0 : -1.0;
            var rowPositions = new double[rowCount + 1];
            for (var r = 0; r < rowCount; r++)
            {
                var height = table.Rows[r].Height > 1e-6 ? table.Rows[r].Height : 5.0;
                rowPositions[r + 1] = rowPositions[r] + rowSign * height;
            }

            // Build merged-cell ownership map (top, left, bottom, right).
            var mergeOwner = new (int Top, int Left, int Bottom, int Right)?[rowCount, colCount];
            void RegisterMerge(int top, int left, int bottom, int right)
            {
                top = Math.Clamp(top, 0, rowCount - 1);
                bottom = Math.Clamp(bottom, top, rowCount - 1);
                left = Math.Clamp(left, 0, colCount - 1);
                right = Math.Clamp(right, left, colCount - 1);
                if (top == bottom && left == right)
                    return;
                for (var r = top; r <= bottom; r++)
                {
                    for (var c = left; c <= right; c++)
                        mergeOwner[r, c] = (top, left, bottom, right);
                }
            }

            foreach (var range in table.MergedCellRanges)
                RegisterMerge(range.TopRowIndex, range.LeftColumnIndex, range.BottomRowIndex, range.RightColumnIndex);

            for (var r = 0; r < rowCount; r++)
            {
                var cells = table.Rows[r].Cells;
                for (var c = 0; c < Math.Min(colCount, cells.Count); c++)
                {
                    var cell = cells[c];
                    if (cell.BorderWidth > 1 || cell.BorderHeight > 1)
                    {
                        var spanW = Math.Max(1, cell.BorderWidth);
                        var spanH = Math.Max(1, cell.BorderHeight);
                        RegisterMerge(r, c, r + spanH - 1, c + spanW - 1);
                    }
                }
            }

            bool SameMerge(int r1, int c1, int r2, int c2)
            {
                if (r1 < 0 || r1 >= rowCount || c1 < 0 || c1 >= colCount ||
                    r2 < 0 || r2 >= rowCount || c2 < 0 || c2 >= colCount)
                    return false;
                var a = mergeOwner[r1, c1];
                var b = mergeOwner[r2, c2];
                return a.HasValue && b.HasValue && a.Value == b.Value;
            }

            var normal = table.Normal.GetLengthSquared() > 1e-12 ? table.Normal.Normalize() : XYZ.AxisZ;
            var origin = DxfGeometryTransform.OcsToWorld(table.InsertPoint, normal);
            var scaleX = Math.Abs(table.XScale) > 1e-9 ? table.XScale : 1.0;
            var scaleY = Math.Abs(table.YScale) > 1e-9 ? table.YScale : 1.0;
            double rotationDeg;
            if (table.HorizontalDirection.GetLengthSquared() > 1e-12)
            {
                var ocsDir = DxfGeometryTransform.WorldToOcs(table.HorizontalDirection, normal);
                rotationDeg = ocsDir.X * ocsDir.X + ocsDir.Y * ocsDir.Y > 1e-12
                    ? Math.Atan2(ocsDir.Y, ocsDir.X) * 180.0 / Math.PI
                    : Common.Rad2Deg(table.Rotation);
            }
            else
            {
                rotationDeg = Common.Rad2Deg(table.Rotation);
            }

            Vec3 MapLocal(double x, double y) =>
                DxfCoordinateMap.Map(DxfCoordinateMap.AddPlanarOffsetToWorld(origin, x * scaleX, y * scaleY, rotationDeg, normal));

            var layer = GeometryWriter.GetLayer(scene, table.Layer?.Name);
            var color = StyleResolver.GetColor(table.Color, table.Layer, table.Transparency);
            var segments = new List<Vec3>();

            // Horizontal borders (skip interior segments shared inside a merged cell).
            for (var r = 0; r <= rowCount; r++)
            {
                var y = rowPositions[r];
                for (var c = 0; c < colCount; c++)
                {
                    if (r > 0 && r < rowCount && SameMerge(r - 1, c, r, c))
                        continue;
                    segments.Add(MapLocal(colPositions[c], y));
                    segments.Add(MapLocal(colPositions[c + 1], y));
                }
            }

            // Vertical borders (skip interior segments shared inside a merged cell).
            for (var c = 0; c <= colCount; c++)
            {
                var x = colPositions[c];
                for (var r = 0; r < rowCount; r++)
                {
                    if (c > 0 && c < colCount && SameMerge(r, c - 1, r, c))
                        continue;
                    segments.Add(MapLocal(x, rowPositions[r]));
                    segments.Add(MapLocal(x, rowPositions[r + 1]));
                }
            }

            var loaded = GeometryWriter.AddLineSegments(
                scene,
                layer,
                segments,
                table,
                GeometryRenderRole.AnnotationLine,
                color,
                context);

            var alignmentDir = DxfGeometryTransform.OcsToWorld(
                new XYZ(Math.Cos(Common.Deg2Rad(rotationDeg)), Math.Sin(Common.Deg2Rad(rotationDeg)), 0),
                normal);

            for (var r = 0; r < rowCount; r++)
            {
                var cells = table.Rows[r].Cells;
                for (var c = 0; c < Math.Min(colCount, cells.Count); c++)
                {
                    if (mergeOwner[r, c] is { } owner && (owner.Top != r || owner.Left != c))
                        continue;

                    var cell = cells[c];
                    var topRow = mergeOwner[r, c]?.Top ?? r;
                    var bottomRow = mergeOwner[r, c]?.Bottom ?? r;
                    var leftCol = mergeOwner[r, c]?.Left ?? c;
                    var rightCol = mergeOwner[r, c]?.Right ?? c;

                    var x0 = colPositions[leftCol];
                    var x1 = colPositions[rightCol + 1];
                    var y0 = Math.Min(rowPositions[topRow], rowPositions[bottomRow + 1]);
                    var y1 = Math.Max(rowPositions[topRow], rowPositions[bottomRow + 1]);
                    var cellWidth = Math.Abs(x1 - x0) * Math.Abs(scaleX);
                    var cellHeight = Math.Abs(y1 - y0) * Math.Abs(scaleY);
                    var centerWorld = DxfCoordinateMap.AddPlanarOffsetToWorld(
                        origin,
                        (x0 + x1) * 0.5 * scaleX,
                        (y0 + y1) * 0.5 * scaleY,
                        rotationDeg,
                        normal);

                    foreach (var content in cell.Contents)
                    {
                        var rawValue = content.CadValue?.Value;
                        if (rawValue is BlockRecord cellBlock)
                        {
                            var blockScale = cell.BlockScale > 1e-6 ? cell.BlockScale : 1.0;
                            var blockInsert = new Insert(cellBlock)
                            {
                                InsertPoint = DxfGeometryTransform.WorldToOcs(centerWorld, normal),
                                Normal = normal,
                                Rotation = Common.Rad2Deg(cell.Rotation) * Math.PI / 180.0 + Common.Deg2Rad(rotationDeg),
                                XScale = blockScale * scaleX,
                                YScale = blockScale * scaleY,
                                ZScale = blockScale,
                                Color = table.Color,
                                Layer = table.Layer,
                                Transparency = table.Transparency
                            };
                            loaded |= DXFLoader.ConvertNestedEntity(scene, blockInsert, table, context);
                            continue;
                        }

                        var text = rawValue?.ToString();
                        if (string.IsNullOrWhiteSpace(text))
                            continue;

                        var styleTextHeight = content.Format?.TextHeight ?? 0.0;
                        var height = styleTextHeight > 1e-6 && styleTextHeight < cellHeight
                            ? styleTextHeight * Math.Abs(scaleY)
                            : Math.Max(1e-3, cellHeight * 0.45);
                        var margin = Math.Min(cellWidth * 0.1, height * 0.5);
                        var mtext = new MText(text)
                        {
                            InsertPoint = centerWorld,
                            AlignmentPoint = alignmentDir,
                            Height = height,
                            RectangleWidth = Math.Max(0, cellWidth - 2.0 * margin),
                            AttachmentPoint = AttachmentPointType.MiddleCenter,
                            Normal = normal,
                            Style = content.Format?.TextStyle ?? TextStyle.Default,
                            Color = table.Color,
                            Layer = table.Layer,
                            Transparency = table.Transparency
                        };
                        loaded |= MTextEntityConverter.ConvertMText(scene, mtext, context);
                    }
                }
            }

            return loaded;
        }
    }
}
