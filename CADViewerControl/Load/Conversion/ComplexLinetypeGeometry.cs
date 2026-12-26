// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Extensions;
using ACadSharp.Tables;
using CSMath;
using CadViewer3D.Mathematics;
using CadViewer3D.Render;
using CadViewer3D.Scene;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerMesh = CadViewer3D.Scene.SceneGeometry;
using ViewerVertex = CadViewer3D.Scene.Vertex;
using CadViewer3D;

namespace CadViewer3D.Load
{

    internal static class ComplexLinetypeGeometry
    {
        private const double Epsilon = 1e-8;

        internal static bool TryAddLineTypeComplexGeometry(
            SceneGraph scene,
            ViewerLayer layer,
            Entity entity,
            IReadOnlyList<Vec3> path,
            XYZ entityNormal,
            ACadSharp.Tables.LineType lineType,
            IReadOnlyList<ACadSharp.Tables.LineType.Segment> complexSegments,
            LoadContext context,
            double? lineTypeScaleOverride = null,
            uint? colorOverride = null,
            float? lineWidthOverride = null,
            Func<Vec3, Vec3>? transformPoint = null,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey = null,
            bool isPlanar2D = false,
            CadViewer3D.Scene.GeometryRenderState? renderStateTemplate = null,
            bool emitSimpleStrokes = true)
        {
            if (path.Count < 2)
                return false;

            // Shape and font file resolution is restricted to the drawing directory and configured resource roots.
            try
            {
                if (!string.IsNullOrWhiteSpace(context.BaseDirectory))
                    _ = Path.GetFullPath(context.BaseDirectory);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                GeometryWriter.AddIssue(context, entity, entity, DxfLoadIssueKind.MissingExternalResource,
                    "Complex linetype resource base directory is invalid; external symbol geometry was omitted.");
                return false;
            }

            var shapeSegments = complexSegments.Where(segment => segment.IsShape).ToArray();
            var segmentStrokes = new Dictionary<ACadSharp.Tables.LineType.Segment, IReadOnlyList<ShxShapeFile.Stroke>>();
            var missingShapeStyle = "<unspecified>";
            var omittedShapes = false;
            var usedShapeFallback = false;
            foreach (var segment in shapeSegments)
            {
                if (TryGetShapeStrokes(segment, context, lineType.Name, out var strokes, out var usedFallback))
                {
                    segmentStrokes[segment] = strokes;
                    usedShapeFallback |= usedFallback;
                    continue;
                }

                omittedShapes = true;
                if (!string.IsNullOrWhiteSpace(segment.Style?.Filename))
                    missingShapeStyle = segment.Style!.Filename;
            }

            var cumulative = new double[path.Count];
            for (var i = 1; i < path.Count; i++)
                cumulative[i] = cumulative[i - 1] + (path[i] - path[i - 1]).Length;
            var pathLength = cumulative[^1];
            if (pathLength <= Epsilon)
                return false;

            var linetypeScale = lineTypeScaleOverride ?? StyleResolver.EffectiveLineTypeScale(scene, entity);
            var rawPatternLength = lineType.PatternLength;
            if (!double.IsFinite(rawPatternLength) || rawPatternLength <= Epsilon)
            {
                rawPatternLength = 0.0;
                foreach (var seg in lineType.Segments)
                    rawPatternLength += Math.Abs(seg.Length);
            }
            var patternLength = rawPatternLength * linetypeScale;
            if (!double.IsFinite(patternLength) || patternLength <= Epsilon)
                return false;

            var maximumCyclesValue = Math.Ceiling((pathLength - Epsilon) / patternLength);
            if (!double.IsFinite(maximumCyclesValue) || maximumCyclesValue > Array.MaxLength ||
                maximumCyclesValue * lineType.Segments.Count() > Array.MaxLength)
            {
                System.Diagnostics.Trace.WriteLine(
                    $"Complex linetype '{lineType.Name}' exceeds supported pattern iteration capacity; omitting it.");
                return false;
            }
            var maximumCycles = (int)maximumCyclesValue;

            var dashPoints = new List<Vec3>();
            var dots = new List<Vec3>();
            var textLoaded = true;
            var omittedText = false;
            var lineNormal = entityNormal;
            if (Math.Abs(lineNormal.X) <= Epsilon && Math.Abs(lineNormal.Y) <= Epsilon && Math.Abs(lineNormal.Z) <= Epsilon)
                lineNormal = XYZ.AxisZ;
            var normal = DxfCoordinateMap.MapVector(lineNormal);
            if (normal.LengthSquared <= 1e-12f)
                normal = Vec3.UnitZ;
            else
                normal = normal.Normalized();
            var color = colorOverride ?? StyleResolver.GetEntityColor(entity);

            Vec3 Place(Vec3 point) => transformPoint?.Invoke(point) ?? point;

            var cycleStart = 0.0;
            var cycles = 0;
            while (cycleStart < pathLength - Epsilon)
            {
                if (cycles >= maximumCycles)
                {
                    System.Diagnostics.Trace.WriteLine(
                        $"Complex linetype '{lineType.Name}' exceeded its validated pattern iteration count; omitting it.");
                    return false;
                }
                cycles++;

                var distance = cycleStart;
                foreach (var segment in lineType.Segments)
                {
                    var elementLength = Math.Abs(segment.Length) * linetypeScale;
                    var sampleDistance = distance + elementLength;

                    if (segment.IsShape)
                    {
                        if (sampleDistance <= pathLength + Epsilon &&
                            segmentStrokes.TryGetValue(segment, out var strokes) &&
                            TrySamplePathFrame(path, cumulative, sampleDistance, normal, out var anchor, out var direction, out var side))
                        {
                            var offsetX = segment.Offset.X * linetypeScale;
                            var offsetY = segment.Offset.Y * linetypeScale;
                            anchor = anchor + direction * (float)offsetX + side * (float)offsetY;
                            var shapeScale = (float)(Math.Abs(segment.Scale) * linetypeScale);
                            var useAbsoluteRotation = segment.Flags.HasFlag(ACadSharp.Tables.LineTypeShapeFlags.RotationIsAbsolute);
                            Vec3 shapeRight;
                            Vec3 shapeUp;
                            if (useAbsoluteRotation)
                            {
                                var rotCos = Math.Cos(segment.Rotation);
                                var rotSin = Math.Sin(segment.Rotation);
                                shapeRight = DxfCoordinateMap.MapVector(DxfGeometryTransform.OcsToWorld(new XY(rotCos, rotSin), lineNormal));
                                shapeUp = DxfCoordinateMap.MapVector(DxfGeometryTransform.OcsToWorld(new XY(-rotSin, rotCos), lineNormal));
                                shapeRight = shapeRight.LengthSquared > 1e-12f ? shapeRight.Normalized() : direction;
                                shapeUp = shapeUp.LengthSquared > 1e-12f ? shapeUp.Normalized() : side;
                            }
                            else
                            {
                                var cosine = (float)Math.Cos(segment.Rotation);
                                var sine = (float)Math.Sin(segment.Rotation);
                                shapeRight = direction * cosine + side * sine;
                                shapeUp = direction * (-sine) + side * cosine;
                            }

                            foreach (var stroke in strokes)
                            {
                                for (var pointIndex = 1; pointIndex < stroke.Points.Count; pointIndex++)
                                {
                                    var first = stroke.Points[pointIndex - 1];
                                    var second = stroke.Points[pointIndex];
                                    dashPoints.Add(Place(anchor + shapeRight * (first.X * shapeScale) + shapeUp * (first.Y * shapeScale)));
                                    dashPoints.Add(Place(anchor + shapeRight * (second.X * shapeScale) + shapeUp * (second.Y * shapeScale)));
                                }
                            }
                        }
                    }
                    else if (segment.IsText)
                    {
                        if (sampleDistance <= pathLength + Epsilon &&
                            TrySamplePathFrame(path, cumulative, sampleDistance, normal, out var anchor, out var direction, out var side))
                        {
                            var offsetX = segment.Offset.X * linetypeScale;
                            var offsetY = segment.Offset.Y * linetypeScale;
                            anchor = anchor + direction * (float)offsetX + side * (float)offsetY;
                            var textHeight = Math.Abs(segment.Scale) * linetypeScale;
                            var objectDirection = DxfGeometryTransform.WorldToOcs(
                                new XYZ(direction.X, direction.Y, direction.Z),
                                lineNormal);
                            var pathRotation = Math.Atan2(objectDirection.Y, objectDirection.X) * 180.0 / Math.PI;
                            var textRotation = segment.Flags.HasFlag(ACadSharp.Tables.LineTypeShapeFlags.RotationIsAbsolute)
                                ? Common.Rad2Deg(segment.Rotation)
                                : pathRotation + Common.Rad2Deg(segment.Rotation);
                            var textPosition = new XYZ(anchor.X, anchor.Y, anchor.Z);
                            // 'anchor' is already sampled from the mapped path (RTC space for model entities,
                            // or block-local space for deferred block instancing), so suppress OriginOffset here.
                            bool placed;
                            using (DxfCoordinateMap.PushOriginOffset(XYZ.Zero))
                            {
                                placed = TextPathGeometry.AddTextPath(
                                    scene,
                                    layer,
                                    segment.Text,
                                    textPosition,
                                    textHeight,
                                    textRotation,
                                    segment.Style?.Width ?? 1.0,
                                    color,
                                    segment.Style,
                                    context.Fonts,
                                    styleEntity: entity,
                                    normal: lineNormal,
                                    forceContinuousLineType: true,
                                    transformPoint: transformPoint,
                                    drawOrderKey: drawOrderKey,
                                    isPlanar2D: isPlanar2D,
                                    lineWidthOverride: lineWidthOverride);
                            }
                            if (!placed)
                            {
                                textLoaded = false;
                                omittedText = true;
                            }
                        }
                    }
                    else if (emitSimpleStrokes)
                    {
                        if (Math.Abs(segment.Length) <= Epsilon)
                        {
                            if (distance <= pathLength + Epsilon &&
                                TrySamplePathFrame(path, cumulative, distance, normal, out var dot, out _, out _))
                                dots.Add(Place(dot));
                        }
                        else if (segment.Length > Epsilon && elementLength > Epsilon && distance < pathLength - Epsilon)
                        {
                            var segmentEnd = Math.Min(sampleDistance, pathLength);
                            var segmentDashes = new List<Vec3>();
                            AppendPathDashVertices(path, cumulative, distance, segmentEnd, segmentDashes);
                            foreach (var point in segmentDashes)
                                dashPoints.Add(Place(point));
                        }
                    }

                    distance = sampleDistance;
                }

                var nextCycle = cycleStart + patternLength;
                if (!double.IsFinite(nextCycle) || nextCycle <= cycleStart)
                    return false;
                cycleStart = nextCycle;
            }

            if (omittedShapes)
            {
                GeometryWriter.AddIssue(context, entity, entity, DxfLoadIssueKind.MissingExternalResource,
                    $"SHX shape file '{missingShapeStyle}' for linetype '{lineType.Name}' is unavailable or does not contain its referenced shape; shape symbols were omitted.");
            }
            else if (omittedText || !textLoaded)
            {
                GeometryWriter.AddIssue(context, entity, entity, DxfLoadIssueKind.StyleDegraded,
                    $"Complex linetype '{lineType.Name}' contains text segments that could not be rendered; those segments were omitted.");
            }

            if (usedShapeFallback)
            {
                GeometryWriter.AddIssue(context, entity, entity, DxfLoadIssueKind.StyleDegraded,
                    $"Complex linetype '{lineType.Name}' uses approximate shapes from the bundled ltypeshp.cxf fallback.");
            }

            var loaded = false;
            if (dashPoints.Count >= 2)
            {
                var mesh = GeometryWriter.BeginMesh(scene, layer, entity, GeometryPrimitive.Lines, color, lineWidthOverride);
                if (renderStateTemplate != null)
                {
                    mesh.RenderState = renderStateTemplate.Clone();
                    mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
                }
                else
                {
                    mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
                }

                mesh.DrawOrderKey = drawOrderKey;
                mesh.IsPlanar2D = isPlanar2D;
                foreach (var point in dashPoints)
                    scene.Vertices.Add(new ViewerVertex(point));
                mesh.vertexCount = (uint)dashPoints.Count;
                loaded = true;
            }

            if (dots.Count > 0)
            {
                var mesh = GeometryWriter.BeginMesh(scene, layer, entity, GeometryPrimitive.Points, color, lineWidthOverride);
                if (renderStateTemplate != null)
                    mesh.RenderState = renderStateTemplate.Clone();
                mesh.RenderState.PointMarkerStyle = CadViewer3D.Scene.PointMarkerStyle.Native;
                mesh.RenderState.AssignedLineType = CadViewer3D.Mathematics.LineType.Continuous;
                mesh.DrawOrderKey = drawOrderKey;
                mesh.IsPlanar2D = isPlanar2D;
                foreach (var point in dots)
                    scene.Vertices.Add(new ViewerVertex(point));
                mesh.vertexCount = (uint)dots.Count;
                loaded = true;
            }

            return loaded || complexSegments.Any(segment => segment.IsText && !string.IsNullOrWhiteSpace(segment.Text) && textLoaded);
        }

        internal static void AppendPathDashVertices(
            IReadOnlyList<Vec3> path,
            IReadOnlyList<double> cumulative,
            double startDistance,
            double endDistance,
            List<Vec3> linePoints)
        {
            var dashes = new List<(Vec3 Start, Vec3 End)>();
            LinetypeApplier.AppendPathInterval(path, cumulative, startDistance, endDistance, dashes, int.MaxValue);
            foreach (var (start, end) in dashes)
            {
                linePoints.Add(start);
                linePoints.Add(end);
            }
        }

        internal static bool TrySamplePathFrame(
            IReadOnlyList<Vec3> path,
            IReadOnlyList<double> cumulative,
            double distance,
            Vec3 normal,
            out Vec3 point,
            out Vec3 direction,
            out Vec3 side)
        {
            point = default;
            direction = default;
            side = default;
            if (!LinetypeApplier.TrySamplePath(path, cumulative, distance, out point))
                return false;

            var sample = Math.Min(Math.Max(distance, 0), cumulative[^1]);
            var found = false;
            for (var i = 1; i < path.Count; i++)
            {
                if (cumulative[i] + Epsilon < sample && i < path.Count - 1)
                    continue;
                var delta = path[i] - path[i - 1];
                if (delta.LengthSquared <= 1e-12f)
                    continue;
                direction = delta.Normalized();
                found = true;
                break;
            }

            if (!found)
                return false;

            side = Vec3.Cross(normal, direction);
            if (side.LengthSquared <= 1e-12f)
                side = Vec3.Cross(Math.Abs(direction.Z) < 0.9f ? Vec3.UnitZ : Vec3.UnitY, direction);
            if (side.LengthSquared <= 1e-12f)
                return false;
            side = side.Normalized();
            return true;
        }

        internal static bool TryGetShapeStrokes(
            ACadSharp.Tables.LineType.Segment segment,
            LoadContext context,
            string lineTypeName,
            out IReadOnlyList<ShxShapeFile.Stroke> strokes,
            out bool usedFallback) =>
            TryGetShapeStrokes(
                segment,
                context,
                lineTypeName,
                Path.Combine(AppContext.BaseDirectory, "Fonts"),
                out strokes,
                out usedFallback);

        internal static bool TryGetShapeStrokes(
            ACadSharp.Tables.LineType.Segment segment,
            LoadContext context,
            string lineTypeName,
            string applicationFontsDirectory,
            out IReadOnlyList<ShxShapeFile.Stroke> strokes,
            out bool usedFallback)
        {
            usedFallback = false;
            var styleFilename = segment.Style?.Filename;
            if (!string.IsNullOrWhiteSpace(styleFilename))
            {
                foreach (var candidatePath in EnumerateShapeFileCandidates(
                             styleFilename,
                             context.BaseDirectory,
                             context.Fonts.Options.SearchPaths,
                             applicationFontsDirectory))
                {
                    if (TryLoadShapeFile(context, candidatePath, out var externalShapeFile) &&
                        externalShapeFile!.TryRender(segment.ShapeNumber, out strokes))
                        return true;
                }
            }

            if ((string.IsNullOrWhiteSpace(styleFilename) ||
                 string.Equals(Path.GetFileName(styleFilename), "ltypeshp.shx", StringComparison.OrdinalIgnoreCase) ||
                 lineTypeName.Equals("BATTING", StringComparison.OrdinalIgnoreCase) ||
                 lineTypeName.Equals("BATTMAN", StringComparison.OrdinalIgnoreCase) ||
                 lineTypeName.Equals("BATTING_LINE", StringComparison.OrdinalIgnoreCase)) &&
                CxfLinetypeShapes.TryGet(segment.ShapeNumber, out strokes))
            {
                usedFallback = true;
                return true;
            }

            strokes = [];
            return false;
        }

        internal static IReadOnlyList<string> EnumerateShapeFileCandidates(
            string styleFilename,
            string baseDirectory,
            IReadOnlyList<string> searchPaths,
            string applicationFontsDirectory)
        {
            var trimmed = styleFilename.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(trimmed))
                return [];

            var candidates = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void TryAdd(string path)
            {
                if (seen.Add(path))
                    candidates.Add(path);
            }

            bool isRooted;
            try
            {
                if (DXFLoader.IsUnsafeExternalPath(trimmed))
                    return [];
                isRooted = Path.IsPathRooted(trimmed);
                if (isRooted)
                {
                    var rootedFull = Path.GetFullPath(trimmed);
                    if (!string.IsNullOrWhiteSpace(baseDirectory) &&
                        DXFLoader.IsPathWithinDirectory(rootedFull, Path.GetFullPath(baseDirectory)))
                        TryAdd(rootedFull);
                }
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                isRooted = false;
            }

            var hasBaseDirectory = !string.IsNullOrWhiteSpace(baseDirectory);
            var searchDirectories = new List<string>();
            if (hasBaseDirectory)
                searchDirectories.Add(baseDirectory);

            foreach (var searchPath in searchPaths)
            {
                if (string.IsNullOrWhiteSpace(searchPath))
                    continue;
                try
                {
                    searchDirectories.Add(hasBaseDirectory
                        ? Path.GetFullPath(searchPath, baseDirectory)
                        : Path.GetFullPath(searchPath));
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    // FontCatalog reports invalid configured paths while resolving text styles.
                }
            }

            if (!string.IsNullOrWhiteSpace(applicationFontsDirectory))
                searchDirectories.Add(applicationFontsDirectory);

            string? fileNameOnly = null;
            try
            {
                fileNameOnly = Path.GetFileName(trimmed);
            }
            catch (ArgumentException)
            {
                fileNameOnly = null;
            }

            var includeFileNameOnly = !string.IsNullOrWhiteSpace(fileNameOnly) &&
                (isRooted || !string.Equals(fileNameOnly, trimmed, StringComparison.OrdinalIgnoreCase));

            foreach (var directory in searchDirectories)
            {
                if (!isRooted)
                {
                    try
                    {
                        var candidate = Path.GetFullPath(trimmed, directory);
                        if (DXFLoader.IsPathWithinDirectory(candidate, Path.GetFullPath(directory)))
                            TryAdd(candidate);
                    }
                    catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                    }
                }

                if (includeFileNameOnly)
                {
                    try
                    {
                        var candidate = Path.GetFullPath(fileNameOnly!, directory);
                        if (DXFLoader.IsPathWithinDirectory(candidate, Path.GetFullPath(directory)))
                            TryAdd(candidate);
                    }
                    catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                    }
                }
            }

            return candidates;
        }

        private static bool TryLoadShapeFile(
            LoadContext context,
            string path,
            out ShxShapeFile? shapeFile)
        {
            if (context.LinetypeShapeFiles.TryGetValue(path, out shapeFile))
                return shapeFile != null;

            shapeFile = File.Exists(path) && ShxShapeFile.TryLoad(path, out var loaded)
                ? loaded
                : null;
            context.LinetypeShapeFiles[path] = shapeFile;
            return shapeFile != null;
        }


    }
}
