// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CadViewer3D.Mathematics;

namespace CadViewer3D.Scene
{
    internal static class EntityPicker
    {
        internal static bool TryPickGeometry(
            SceneGeometry geometry,
            IReadOnlyList<Vertex> vertices,
            IReadOnlyList<ushort> indices,
            Vec3 rayOrigin,
            Vec3 rayDirection,
            Func<float, float> worldToleranceAtDistance,
            out int entityId,
            out float distance) =>
            TryPickGeometry(
                geometry,
                vertices,
                indices,
                rayOrigin,
                rayDirection,
                worldToleranceAtDistance,
                out entityId,
                out distance,
                out _,
                out _,
                out _);

        internal static bool TryPickGeometry(
            SceneGeometry geometry,
            IReadOnlyList<Vertex> vertices,
            IReadOnlyList<ushort> indices,
            Vec3 rayOrigin,
            Vec3 rayDirection,
            Func<float, float> worldToleranceAtDistance,
            out int entityId,
            out float distance,
            out EntityDrawOrderKey? hitDrawOrderKey,
            out bool hitIsPlanar2D,
            out bool hitIsWipeout,
            float minDistance = 0f,
            float maxDistance = float.PositiveInfinity,
            bool allowSurfaceTrianglePick = true)
        {
            entityId = -1;
            distance = float.PositiveInfinity;
            hitDrawOrderKey = null;
            hitIsPlanar2D = false;
            hitIsWipeout = false;
            if (!geometry.IsVisible)
                return false;

            if (!allowSurfaceTrianglePick &&
                geometry.primitiveType is GeometryPrimitive.Triangles or GeometryPrimitive.TriangleStrip or GeometryPrimitive.TriangleFan &&
                geometry.RenderState.Role is GeometryRenderRole.Standard or GeometryRenderRole.SurfaceMeshFill or GeometryRenderRole.Face3DFill)
            {
                if (!geometry.HasMeshEdges)
                    return false;

                var edgeDistance = float.PositiveInfinity;
                EntityGeometryRange? edgeRange = null;
                for (var index = 0; index + 1 < geometry.edgeIndexCount; index += 2)
                {
                    var firstIndex = (int)geometry.edgeFirstIndex + index;
                    var firstVertex = indices[firstIndex];
                    var secondVertex = indices[firstIndex + 1];
                    var owningRange = FindOwningVisibleRange(geometry, firstVertex, secondVertex);
                    if (owningRange == null)
                        continue;

                    var a = vertices[geometry.vertexOffset + firstVertex].Position;
                    var b = vertices[geometry.vertexOffset + secondVertex].Position;
                    if (TryRaySegment(rayOrigin, rayDirection, a, b, out var candidate, out var separation) &&
                        candidate >= minDistance && candidate <= maxDistance &&
                        separation <= worldToleranceAtDistance(candidate) && candidate < edgeDistance)
                    {
                        edgeDistance = candidate;
                        edgeRange = owningRange;
                    }
                }

                if (edgeRange == null || !float.IsFinite(edgeDistance))
                    return false;

                distance = edgeDistance;
                entityId = edgeRange.Entity.Id;
                hitDrawOrderKey = edgeRange.DrawOrderKey ?? geometry.DrawOrderKey;
                hitIsPlanar2D = edgeRange.IsPlanar2D || geometry.IsPlanar2D;
                hitIsWipeout = false;
                return true;
            }

            var isWipeout = geometry.RenderState.IsWipeout;
            foreach (var range in geometry.EntityRanges)
            {
                if (!range.IsVisible || range.VertexCount == 0 && range.IndexCount == 0)
                    continue;
                if (!TryIntersectGeometry(
                        geometry,
                        vertices,
                        indices,
                        range.FirstVertex,
                        range.VertexCount,
                        range.FirstIndex,
                        range.IndexCount,
                        rayOrigin,
                        rayDirection,
                        worldToleranceAtDistance,
                        minDistance,
                        maxDistance,
                        out var rangeDistance))
                    continue;

                var rangeOrder = range.DrawOrderKey ?? geometry.DrawOrderKey;
                var rangePlanar = range.IsPlanar2D || geometry.IsPlanar2D;
                var coplanarEps = Math.Max(1e-3f, worldToleranceAtDistance(rangeDistance) * 0.25f);
                var wins = entityId < 0 ||
                           IsBetterHit(
                               rangeDistance, rangeOrder, rangePlanar,
                               distance, hitDrawOrderKey, hitIsPlanar2D,
                               coplanarEps);
                if (wins)
                {
                    entityId = range.Entity.Id;
                    distance = rangeDistance;
                    hitDrawOrderKey = rangeOrder;
                    hitIsPlanar2D = rangePlanar;
                    hitIsWipeout = isWipeout;
                }
            }

            return entityId >= 0;
        }

        private static EntityGeometryRange? FindOwningVisibleRange(
            SceneGeometry geometry,
            uint firstVertex,
            uint secondVertex)
        {
            foreach (var range in geometry.EntityRanges)
            {
                if (!range.IsVisible || range.VertexCount == 0)
                    continue;

                var endVertex = (ulong)range.FirstVertex + range.VertexCount;
                if (firstVertex >= range.FirstVertex && firstVertex < endVertex &&
                    secondVertex >= range.FirstVertex && secondVertex < endVertex)
                    return range;
            }

            return null;
        }

        internal static bool IsBetterHit(
            float candidateDistance,
            EntityDrawOrderKey? candidateOrder,
            bool candidateIsPlanar2D,
            float currentDistance,
            EntityDrawOrderKey? currentOrder,
            bool currentIsPlanar2D,
            float coplanarEps)
        {
            if (MathF.Abs(candidateDistance - currentDistance) <= coplanarEps)
            {
                if (candidateOrder != null && currentOrder != null)
                {
                    var cmp = candidateOrder.CompareTo(currentOrder);
                    if (cmp != 0)
                        return cmp > 0;
                }
                else if (candidateOrder != null && candidateIsPlanar2D && !currentIsPlanar2D)
                {
                    return true;
                }
            }

            return candidateDistance < currentDistance;
        }

        private static bool TryIntersectGeometry(
            SceneGeometry geometry,
            IReadOnlyList<Vertex> vertices,
            IReadOnlyList<ushort> indices,
            uint firstVertex,
            uint vertexCount,
            uint firstIndex,
            uint indexCount,
            Vec3 rayOrigin,
            Vec3 rayDirection,
            Func<float, float> worldToleranceAtDistance,
            float minDistance,
            float maxDistance,
            out float distance)
        {
            distance = float.PositiveInfinity;
            var closestDistance = float.PositiveInfinity;
            var indexed = indexCount > 0;
            var elementCount = indexed ? (int)indexCount : (int)vertexCount;
            if (elementCount <= 0)
                return false;

            Vec3 PositionAt(int elementIndex)
            {
                var vertexIndex = indexed
                    ? geometry.vertexOffset + indices[(int)geometry.firstIndex + (int)firstIndex + elementIndex]
                    : geometry.vertexOffset + (int)firstVertex + elementIndex;
                return vertices[vertexIndex].Position;
            }

            void TestLine(int first, int second)
            {
                if (TryRaySegment(rayOrigin, rayDirection, PositionAt(first), PositionAt(second), out var candidate, out var separation) &&
                    candidate >= minDistance && candidate <= maxDistance &&
                    separation <= worldToleranceAtDistance(candidate) && candidate < closestDistance)
                    closestDistance = candidate;
            }

            void TestPoint(int index)
            {
                var point = PositionAt(index);
                var candidate = Vec3.Dot(point - rayOrigin, rayDirection);
                if (candidate < minDistance || candidate > maxDistance)
                    return;
                var nearest = rayOrigin + rayDirection * candidate;
                if ((point - nearest).Length <= worldToleranceAtDistance(candidate) && candidate < closestDistance)
                    closestDistance = candidate;
            }

            void TestTriangle(int first, int second, int third)
            {
                if (TryRayTriangle(rayOrigin, rayDirection, PositionAt(first), PositionAt(second), PositionAt(third), out var candidate) &&
                    candidate >= minDistance && candidate <= maxDistance &&
                    candidate < closestDistance)
                    closestDistance = candidate;
            }

            switch (geometry.primitiveType)
            {
                case GeometryPrimitive.Points:
                    for (var i = 0; i < elementCount; i++)
                        TestPoint(i);
                    break;
                case GeometryPrimitive.Lines:
                    for (var i = 0; i + 1 < elementCount; i += 2)
                        TestLine(i, i + 1);
                    break;
                case GeometryPrimitive.LineStrip:
                    for (var i = 1; i < elementCount; i++)
                        TestLine(i - 1, i);
                    break;
                case GeometryPrimitive.LineLoop:
                    for (var i = 1; i < elementCount; i++)
                        TestLine(i - 1, i);
                    if (elementCount > 2)
                        TestLine(elementCount - 1, 0);
                    break;
                case GeometryPrimitive.Triangles:
                    for (var i = 0; i + 2 < elementCount; i += 3)
                        TestTriangle(i, i + 1, i + 2);
                    break;
                case GeometryPrimitive.TriangleStrip:
                    for (var i = 2; i < elementCount; i++)
                    {
                        if ((i & 1) == 0)
                            TestTriangle(i - 2, i - 1, i);
                        else
                            TestTriangle(i - 1, i - 2, i);
                    }
                    break;
                case GeometryPrimitive.TriangleFan:
                    for (var i = 2; i < elementCount; i++)
                        TestTriangle(0, i - 1, i);
                    break;
            }

            distance = closestDistance;
            return float.IsFinite(closestDistance);
        }

        private static bool TryRaySegment(
            Vec3 origin,
            Vec3 direction,
            Vec3 start,
            Vec3 end,
            out float rayDistance,
            out float separation)
        {
            var segment = end - start;
            var segmentLengthSquared = segment.LengthSquared;
            var offset = origin - start;
            var d0 = Vec3.Dot(start - origin, direction);
            var d1 = Vec3.Dot(end - origin, direction);
            if (d0 < 0f && d1 < 0f)
            {
                rayDistance = float.PositiveInfinity;
                separation = float.PositiveInfinity;
                return false;
            }

            if (segmentLengthSquared <= 1e-20f)
            {
                rayDistance = d0;
                if (rayDistance < 0f)
                {
                    separation = float.PositiveInfinity;
                    return false;
                }
                separation = (origin + direction * rayDistance - start).Length;
                return true;
            }

            var directionDotSegment = d1 - d0;
            var uLow = 0f;
            var uHigh = 1f;
            if (d0 < 0f)
                uLow = Math.Clamp(-d0 / directionDotSegment, 0f, 1f);
            else if (d1 < 0f)
                uHigh = Math.Clamp(-d0 / directionDotSegment, 0f, 1f);
            if (uLow > uHigh)
            {
                rayDistance = float.PositiveInfinity;
                separation = float.PositiveInfinity;
                return false;
            }

            var directionDotOffset = Vec3.Dot(direction, offset);
            var segmentDotOffset = Vec3.Dot(segment, offset);
            var denominator = segmentLengthSquared - directionDotSegment * directionDotSegment;
            var segmentParameter = denominator > 1e-12f * segmentLengthSquared
                ? Math.Clamp((segmentDotOffset - directionDotSegment * directionDotOffset) / denominator, uLow, uHigh)
                : (d0 <= d1 ? uLow : uHigh);
            var closestSegmentPoint = start + segment * segmentParameter;
            rayDistance = Math.Max(0f, Vec3.Dot(closestSegmentPoint - origin, direction));
            var closestRayPoint = origin + direction * rayDistance;
            separation = (closestRayPoint - closestSegmentPoint).Length;
            return float.IsFinite(rayDistance) && float.IsFinite(separation);
        }

        private static bool TryRayTriangle(
            Vec3 origin,
            Vec3 direction,
            Vec3 a,
            Vec3 b,
            Vec3 c,
            out float distance)
        {
            var edge1 = b - a;
            var edge2 = c - a;
            var triArea2 = Vec3.Cross(edge1, edge2).Length;
            var p = Vec3.Cross(direction, edge2);
            var determinant = Vec3.Dot(edge1, p);
            if (triArea2 <= 1e-20f || MathF.Abs(determinant) <= 1e-6f * triArea2)
            {
                distance = float.PositiveInfinity;
                return false;
            }

            var inverseDeterminant = 1f / determinant;
            var fromA = origin - a;
            var u = Vec3.Dot(fromA, p) * inverseDeterminant;
            if (u < 0f || u > 1f)
            {
                distance = float.PositiveInfinity;
                return false;
            }

            var q = Vec3.Cross(fromA, edge1);
            var v = Vec3.Dot(direction, q) * inverseDeterminant;
            if (v < 0f || u + v > 1f)
            {
                distance = float.PositiveInfinity;
                return false;
            }

            distance = Vec3.Dot(edge2, q) * inverseDeterminant;
            if (distance < 0f || !float.IsFinite(distance))
            {
                distance = float.PositiveInfinity;
                return false;
            }

            return true;
        }
    }
}
