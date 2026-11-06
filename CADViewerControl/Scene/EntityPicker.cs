using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;

namespace CadViewer3D.Scene
{
    internal static class EntityPicker
    {
        internal static bool TryPickMesh(
            Mesh mesh,
            IReadOnlyList<Vertex> vertices,
            IReadOnlyList<ushort> indices,
            Vector3 rayOrigin,
            Vector3 rayDirection,
            Func<float, float> worldToleranceAtDistance,
            out int entityId,
            out float distance)
        {
            entityId = -1;
            distance = float.PositiveInfinity;
            if (!mesh.Visible)
                return false;

            if (mesh.PickRanges.Count > 0)
            {
                foreach (var range in mesh.PickRanges)
                {
                    if (!range.Visible || range.VertexCount == 0)
                        continue;
                    if (TryIntersectGeometry(
                            mesh,
                            vertices,
                            indices,
                            range.FirstVertex,
                            range.VertexCount,
                            indexed: false,
                            rayOrigin,
                            rayDirection,
                            worldToleranceAtDistance,
                            out var rangeDistance) && rangeDistance < distance)
                    {
                        entityId = range.SceneEntityId;
                        distance = rangeDistance;
                    }
                }

                return entityId >= 0;
            }

            if (mesh.SceneEntityId >= 0 && TryIntersectGeometry(
                    mesh,
                    vertices,
                    indices,
                    0,
                    mesh.vertexCount,
                    indexed: mesh.indexCount > 0,
                    rayOrigin,
                    rayDirection,
                    worldToleranceAtDistance,
                    out distance))
            {
                entityId = mesh.SceneEntityId;
            }

            return entityId >= 0;
        }

        private static bool TryIntersectGeometry(
            Mesh mesh,
            IReadOnlyList<Vertex> vertices,
            IReadOnlyList<ushort> indices,
            uint firstVertex,
            uint vertexCount,
            bool indexed,
            Vector3 rayOrigin,
            Vector3 rayDirection,
            Func<float, float> worldToleranceAtDistance,
            out float distance)
        {
            distance = float.PositiveInfinity;
            var closestDistance = float.PositiveInfinity;
            var elementCount = indexed ? (int)mesh.indexCount : (int)vertexCount;
            if (elementCount <= 0)
                return false;

            Vector3 PositionAt(int elementIndex)
            {
                var vertexIndex = indexed
                    ? mesh.vertexOffset + indices[(int)mesh.firstIndex + elementIndex]
                    : mesh.vertexOffset + (int)firstVertex + elementIndex;
                return vertices[vertexIndex].Position;
            }

            void TestLine(int first, int second)
            {
                if (TryRaySegment(rayOrigin, rayDirection, PositionAt(first), PositionAt(second), out var candidate, out var separation) &&
                    separation <= worldToleranceAtDistance(candidate) && candidate < closestDistance)
                    closestDistance = candidate;
            }

            void TestPoint(int index)
            {
                var point = PositionAt(index);
                var candidate = Vector3.Dot(point - rayOrigin, rayDirection);
                if (candidate < 0)
                    return;
                var nearest = rayOrigin + rayDirection * candidate;
                if ((point - nearest).Length <= worldToleranceAtDistance(candidate) && candidate < closestDistance)
                    closestDistance = candidate;
            }

            void TestTriangle(int first, int second, int third)
            {
                if (TryRayTriangle(rayOrigin, rayDirection, PositionAt(first), PositionAt(second), PositionAt(third), out var candidate) &&
                    candidate < closestDistance)
                    closestDistance = candidate;
            }

            switch (mesh.primitiveType)
            {
                case PrimitiveType.Points:
                    for (var i = 0; i < elementCount; i++)
                        TestPoint(i);
                    break;
                case PrimitiveType.Lines:
                    for (var i = 0; i + 1 < elementCount; i += 2)
                        TestLine(i, i + 1);
                    break;
                case PrimitiveType.LineStrip:
                    for (var i = 1; i < elementCount; i++)
                        TestLine(i - 1, i);
                    break;
                case PrimitiveType.LineLoop:
                    for (var i = 1; i < elementCount; i++)
                        TestLine(i - 1, i);
                    if (elementCount > 2)
                        TestLine(elementCount - 1, 0);
                    break;
                case PrimitiveType.Triangles:
                    for (var i = 0; i + 2 < elementCount; i += 3)
                        TestTriangle(i, i + 1, i + 2);
                    break;
                case PrimitiveType.TriangleStrip:
                    for (var i = 2; i < elementCount; i++)
                    {
                        if ((i & 1) == 0)
                            TestTriangle(i - 2, i - 1, i);
                        else
                            TestTriangle(i - 1, i - 2, i);
                    }
                    break;
                case PrimitiveType.TriangleFan:
                    for (var i = 2; i < elementCount; i++)
                        TestTriangle(0, i - 1, i);
                    break;
            }

            distance = closestDistance;
            return float.IsFinite(closestDistance);
        }

        private static bool TryRaySegment(
            Vector3 origin,
            Vector3 direction,
            Vector3 start,
            Vector3 end,
            out float rayDistance,
            out float separation)
        {
            var segment = end - start;
            var segmentLengthSquared = segment.LengthSquared;
            var offset = origin - start;
            if (segmentLengthSquared <= 1e-20f)
            {
                rayDistance = Vector3.Dot(start - origin, direction);
                if (rayDistance < 0)
                {
                    separation = float.PositiveInfinity;
                    return false;
                }
                separation = (origin + direction * rayDistance - start).Length;
                return true;
            }

            var directionDotSegment = Vector3.Dot(direction, segment);
            var directionDotOffset = Vector3.Dot(direction, offset);
            var segmentDotOffset = Vector3.Dot(segment, offset);
            var denominator = segmentLengthSquared - directionDotSegment * directionDotSegment;
            var segmentParameter = denominator > 1e-20f
                ? Math.Clamp((segmentDotOffset - directionDotSegment * directionDotOffset) / denominator, 0f, 1f)
                : 0f;
            var closestSegmentPoint = start + segment * segmentParameter;
            rayDistance = Math.Max(0f, Vector3.Dot(closestSegmentPoint - origin, direction));
            var closestRayPoint = origin + direction * rayDistance;
            separation = (closestRayPoint - closestSegmentPoint).Length;
            return float.IsFinite(rayDistance) && float.IsFinite(separation);
        }

        private static bool TryRayTriangle(
            Vector3 origin,
            Vector3 direction,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            out float distance)
        {
            var edge1 = b - a;
            var edge2 = c - a;
            var p = Vector3.Cross(direction, edge2);
            var determinant = Vector3.Dot(edge1, p);
            if (MathF.Abs(determinant) <= 1e-8f)
            {
                distance = float.PositiveInfinity;
                return false;
            }

            var inverseDeterminant = 1f / determinant;
            var fromA = origin - a;
            var u = Vector3.Dot(fromA, p) * inverseDeterminant;
            if (u < 0f || u > 1f)
            {
                distance = float.PositiveInfinity;
                return false;
            }

            var q = Vector3.Cross(fromA, edge1);
            var v = Vector3.Dot(direction, q) * inverseDeterminant;
            if (v < 0f || u + v > 1f)
            {
                distance = float.PositiveInfinity;
                return false;
            }

            distance = Vector3.Dot(edge2, q) * inverseDeterminant;
            if (distance < 0f || !float.IsFinite(distance))
            {
                distance = float.PositiveInfinity;
                return false;
            }

            return true;
        }
    }
}
