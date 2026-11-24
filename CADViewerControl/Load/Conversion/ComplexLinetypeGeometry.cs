using System.IO;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Extensions;
using ACadSharp.Tables;
using CSMath;
using GpuVector3 = OpenTK.Mathematics.Vector3;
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
            IReadOnlyList<GpuVector3> path,
            XYZ entityNormal,
            ACadSharp.Tables.LineType lineType,
            IReadOnlyList<ACadSharp.Tables.LineType.Segment> complexSegments,
            LoadContext context,
            double? lineTypeScaleOverride = null,
            uint? colorOverride = null,
            float? lineWidthOverride = null,
            Func<GpuVector3, GpuVector3>? transformPoint = null,
            CadViewer3D.Scene.EntityDrawOrderKey? drawOrderKey = null,
            bool isPlanar2D = false,
            CadViewer3D.Scene.GeometryRenderState? renderStateTemplate = null,
            bool emitSimpleStrokes = true)
        {
            if (path.Count < 2)
                return false;

            var shapeSegments = complexSegments.Where(segment => segment.IsShape).ToArray();
            var segmentStrokes = new Dictionary<ACadSharp.Tables.LineType.Segment, IReadOnlyList<ShxShapeFile.Stroke>>();
            var missingShapeStyle = "<unspecified>";
            var omittedShapes = false;
            foreach (var segment in shapeSegments)
            {
                if (TryGetShapeStrokes(segment, context, lineType.Name, out var strokes))
                {
                    segmentStrokes[segment] = strokes;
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
            var patternLength = lineType.PatternLength * linetypeScale;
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

            var dashPoints = new List<GpuVector3>();
            var dots = new List<GpuVector3>();
            var textLoaded = true;
            var omittedText = false;
            var lineNormal = entityNormal;
            if (Math.Abs(lineNormal.X) <= Epsilon && Math.Abs(lineNormal.Y) <= Epsilon && Math.Abs(lineNormal.Z) <= Epsilon)
                lineNormal = XYZ.AxisZ;
            var normal = DxfCoordinateMap.Map(lineNormal);
            if (normal.LengthSquared <= 1e-12f)
                normal = GpuVector3.UnitZ;
            else
                normal.Normalize();
            var color = colorOverride ?? StyleResolver.GetEntityColor(entity);

            GpuVector3 Place(GpuVector3 point) => transformPoint?.Invoke(point) ?? point;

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
                    if (!TrySamplePathFrame(path, cumulative, distance + elementLength, normal, out var anchor, out var direction, out var side))
                    {
                        distance += elementLength;
                        continue;
                    }

                    if (segment.IsShape)
                    {
                        if (segmentStrokes.TryGetValue(segment, out var strokes))
                        {
                            var offsetX = segment.Offset.X * linetypeScale;
                            var offsetY = segment.Offset.Y * linetypeScale;
                            anchor = anchor + direction * (float)offsetX + side * (float)offsetY;
                            var shapeScale = (float)(Math.Abs(segment.Scale) * linetypeScale);
                            var cosine = (float)Math.Cos(segment.Rotation);
                            var sine = (float)Math.Sin(segment.Rotation);
                            foreach (var stroke in strokes)
                            {
                                for (var pointIndex = 1; pointIndex < stroke.Points.Count; pointIndex++)
                                {
                                    var first = TransformShapePoint(stroke.Points[pointIndex - 1]);
                                    var second = TransformShapePoint(stroke.Points[pointIndex]);
                                    dashPoints.Add(Place(anchor + direction * first.X + side * first.Y));
                                    dashPoints.Add(Place(anchor + direction * second.X + side * second.Y));
                                }
                            }

                            Vector2 TransformShapePoint(Vector2 point)
                            {
                                var x = point.X * shapeScale;
                                var y = point.Y * shapeScale;
                                return new Vector2(x * cosine - y * sine, x * sine + y * cosine);
                            }
                        }
                    }
                    else if (segment.IsText)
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
                        var placed = TextPathGeometry.AddTextPath(
                            scene,
                            layer,
                            segment.Text,
                            textPosition,
                            textHeight,
                            textRotation,
                            segment.Style?.Width ?? 1.0,
                            color,
                            segment.Style,
                            styleEntity: entity,
                            normal: lineNormal,
                            forceContinuousLineType: true,
                            transformPoint: transformPoint,
                            drawOrderKey: drawOrderKey,
                            isPlanar2D: isPlanar2D,
                            lineWidthOverride: lineWidthOverride);
                        if (!placed)
                        {
                            textLoaded = false;
                            omittedText = true;
                        }
                    }
                    else if (emitSimpleStrokes && !segment.IsShape && !segment.IsText)
                    {
                        if (Math.Abs(segment.Length) <= Epsilon)
                        {
                            if (TrySamplePathFrame(path, cumulative, distance, normal, out var dot, out _, out _))
                                dots.Add(Place(dot));
                        }
                        else if (segment.Length > Epsilon && elementLength > Epsilon)
                        {
                            var segmentEnd = Math.Min(distance + elementLength, pathLength);
                            var segmentDashes = new List<GpuVector3>();
                            AppendPathDashVertices(path, cumulative, distance, segmentEnd, segmentDashes);
                            foreach (var point in segmentDashes)
                                dashPoints.Add(Place(point));
                        }
                    }

                    distance += elementLength;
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

            var loaded = false;
            if (dashPoints.Count >= 2)
            {
                var mesh = GeometryWriter.BeginMesh(scene, layer, entity, PrimitiveType.Lines, color, lineWidthOverride);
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
                var mesh = GeometryWriter.BeginMesh(scene, layer, entity, PrimitiveType.Points, color, lineWidthOverride);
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
            IReadOnlyList<GpuVector3> path,
            IReadOnlyList<double> cumulative,
            double startDistance,
            double endDistance,
            List<GpuVector3> linePoints)
        {
            var dashes = new List<(GpuVector3 Start, GpuVector3 End)>();
            LinetypeApplier.AppendPathInterval(path, cumulative, startDistance, endDistance, dashes, int.MaxValue);
            foreach (var (start, end) in dashes)
            {
                linePoints.Add(start);
                linePoints.Add(end);
            }
        }

        internal static bool TrySamplePathFrame(
            IReadOnlyList<GpuVector3> path,
            IReadOnlyList<double> cumulative,
            double distance,
            GpuVector3 normal,
            out GpuVector3 point,
            out GpuVector3 direction,
            out GpuVector3 side)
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

            side = GpuVector3.Cross(normal, direction);
            if (side.LengthSquared <= 1e-12f)
                side = GpuVector3.Cross(Math.Abs(direction.Z) < 0.9f ? GpuVector3.UnitZ : GpuVector3.UnitY, direction);
            if (side.LengthSquared <= 1e-12f)
                return false;
            side.Normalize();
            return true;
        }

        internal static bool TryGetShapeStrokes(
            ACadSharp.Tables.LineType.Segment segment,
            LoadContext context,
            string lineTypeName,
            out IReadOnlyList<ShxShapeFile.Stroke> strokes)
        {
            var styleFilename = segment.Style?.Filename;
            if (!string.IsNullOrWhiteSpace(styleFilename))
            {
                var resolvedPath = DXFLoader.ResolvePath(context.BaseDirectory, styleFilename);
                if (File.Exists(resolvedPath) && ShxShapeFile.TryLoad(resolvedPath, out var externalShapeFile) &&
                    externalShapeFile!.TryRender(segment.ShapeNumber, out strokes))
                    return true;

                if (Path.GetFileName(styleFilename).Equals("ltypeshp.shx", StringComparison.OrdinalIgnoreCase) &&
                    ShxShapeFile.GetEmbeddedLineTypeFont().TryRender(segment.ShapeNumber, out strokes))
                    return true;
            }

            if ((string.IsNullOrWhiteSpace(styleFilename) ||
                 lineTypeName.Equals("BATTING", StringComparison.OrdinalIgnoreCase) ||
                 lineTypeName.Equals("BATTMAN", StringComparison.OrdinalIgnoreCase) ||
                 lineTypeName.Equals("BATTING_LINE", StringComparison.OrdinalIgnoreCase)) &&
                ShxShapeFile.GetEmbeddedLineTypeFont().TryRender(segment.ShapeNumber, out strokes))
                return true;

            strokes = [];
            return false;
        }


    }
}
