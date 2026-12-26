// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Objects;
using CSMath;

namespace CadViewer3D.Load
{
    internal static class XClipConversion
    {
        internal static Dictionary<string, XClipFilter> ReadXClipFilters(
            CadDocument document,
            CancellationToken cancellationToken)
        {
            var filters = new Dictionary<string, XClipFilter>(StringComparer.OrdinalIgnoreCase);

            void VisitInsert(Insert insert)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var handle = GeometryWriter.HandleOf(insert);
                if (string.IsNullOrEmpty(handle) || insert.XDictionary == null)
                    return;

                var spatialFilter = FindObject<SpatialFilter>(insert.XDictionary);
                if (spatialFilter == null)
                    return;

                var rawBoundary = spatialFilter.BoundaryPoints
                    .Select(p => new XYZ(p.X, p.Y, 0.0))
                    .ToArray();
                var inv = spatialFilter.InverseInsertTransform;
                double[] transform =
                [
                    inv.M00, inv.M10, inv.M20, inv.M30,
                    inv.M01, inv.M11, inv.M21, inv.M31,
                    inv.M02, inv.M12, inv.M22, inv.M32
                ];

                var boundary = TransformXClipBoundary(rawBoundary, transform, spatialFilter.Normal, spatialFilter.Origin);
                if (boundary is not { Count: >= 3 })
                    return;

                List<XY>? excludedBoundary = null;
                if (spatialFilter.XDictionary != null)
                {
                    var xrecord = FindObject<XRecord>(spatialFilter.XDictionary);
                    var rawExcluded = ReadInvertedClipBoundary(xrecord);
                    if (rawExcluded.Count >= 2)
                    {
                        var transformedExcluded = TransformXClipBoundary(
                            rawExcluded,
                            transform,
                            spatialFilter.Normal,
                            spatialFilter.Origin);
                        if (transformedExcluded is { Count: >= 3 })
                            excludedBoundary = transformedExcluded;
                    }
                }

                filters[handle] = new XClipFilter
                {
                    Boundary = boundary,
                    ExcludedBoundary = excludedBoundary,
                    Enabled = spatialFilter.DisplayBoundary
                };
            }

            foreach (var entity in document.Entities)
            {
                if (entity is Insert insert)
                    VisitInsert(insert);
            }

            foreach (var blockRecord in document.BlockRecords)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var entity in blockRecord.Entities)
                {
                    if (entity is Insert insert)
                        VisitInsert(insert);
                }
            }

            return filters;
        }

        private static T? FindObject<T>(CadDictionary root) where T : NonGraphicalObject
        {
            var pending = new Stack<CadDictionary>();
            var visited = new HashSet<CadDictionary>(ReferenceEqualityComparer.Instance);
            pending.Push(root);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                if (!visited.Add(current))
                    continue;

                foreach (var entry in current)
                {
                    if (entry is T match)
                        return match;
                    if (entry is CadDictionary child)
                        pending.Push(child);
                }
            }

            return null;
        }

        private static List<XYZ> ReadInvertedClipBoundary(XRecord? xrecord)
        {
            var result = new List<XYZ>();
            if (xrecord == null)
                return result;

            var inSection = false;
            foreach (var entry in xrecord.Entries)
            {
                if (entry.Code == 102)
                {
                    var marker = entry.Value as string;
                    inSection = string.Equals(marker, "ACAD_INVERTEDCLIP_ROUNDTRIP", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (!inSection)
                    continue;

                if (entry.Code == 10 && entry.Value is XYZ pt)
                    result.Add(pt);
            }

            return result;
        }

        private static List<XY>? TransformXClipBoundary(
            IReadOnlyList<XYZ> rawBoundary,
            IReadOnlyList<double> transform,
            XYZ clipNormal,
            XYZ clipOrigin)
        {
            if (rawBoundary.Count < 2)
                return null;

            var affine = transform.Count >= 12 ? transform : IdentityAffineTransform();
            var source = rawBoundary;
            if (rawBoundary.Count == 2)
            {
                var first = rawBoundary[0];
                var second = rawBoundary[1];
                source =
                [
                    new XYZ(first.X, first.Y, first.Z),
                    new XYZ(second.X, first.Y, first.Z),
                    new XYZ(second.X, second.Y, second.Z),
                    new XYZ(first.X, second.Y, second.Z)
                ];
            }

            var normalLengthSq = clipNormal.X * clipNormal.X + clipNormal.Y * clipNormal.Y + clipNormal.Z * clipNormal.Z;
            var safeNormal = double.IsFinite(normalLengthSq) && normalLengthSq > 1e-12
                ? clipNormal
                : XYZ.AxisZ;
            var isIdentityEcs =
                Math.Abs(clipOrigin.X) <= 1e-12 &&
                Math.Abs(clipOrigin.Y) <= 1e-12 &&
                Math.Abs(clipOrigin.Z) <= 1e-12 &&
                Math.Abs(safeNormal.X) <= 1e-12 &&
                Math.Abs(safeNormal.Y) <= 1e-12 &&
                safeNormal.Z > 0;

            var boundary = new List<XY>(source.Count);
            foreach (var point in source)
            {
                var world = isIdentityEcs ? point : clipOrigin + DxfGeometryTransform.OcsToWorld(point, safeNormal);
                var x = affine[0] * world.X + affine[1] * world.Y + affine[2] * world.Z + affine[3];
                var y = affine[4] * world.X + affine[5] * world.Y + affine[6] * world.Z + affine[7];
                if (!double.IsFinite(x) || !double.IsFinite(y) ||
                    Math.Abs(x) > float.MaxValue || Math.Abs(y) > float.MaxValue)
                    return null;
                boundary.Add(new XY(x, y));
            }

            return boundary;
        }

        private static List<double> IdentityAffineTransform() =>
        [
            1, 0, 0, 0,
            0, 1, 0, 0,
            0, 0, 1, 0
        ];
    }
}
