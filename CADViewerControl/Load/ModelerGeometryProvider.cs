// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using ACadSharp.Entities;
using ACadSharp.Entities.ProxyGraphics;
using CSMath;

namespace CadViewer3D.Load;

/// <summary>Geometry prepared for rendering without interpreting the source ACIS SAT/SAB payload.</summary>
internal sealed class ModelerGeometryData
{
    internal List<XYZ> Vertices { get; } = [];
    internal List<int[]> Faces { get; } = [];
    internal Dictionary<int, List<int[]>> FaceHoles { get; } = [];
    internal List<(XYZ[] Points, bool Closed)> Wires { get; } = [];
}

/// <summary>Extension seam for supplying tessellated or proxy geometry for ACIS modeler entities.</summary>
internal interface IModelerGeometryProvider
{
    bool TryGetGeometry(ModelerGeometry source, out ModelerGeometryData geometry);
}

/// <summary>Uses decoded ACadSharp proxy graphics and wire data while leaving SAT/SAB evaluation to a future provider.</summary>
internal sealed class ProxyModelerGeometryProvider : IModelerGeometryProvider
{
    public bool TryGetGeometry(ModelerGeometry source, out ModelerGeometryData geometry)
    {
        geometry = new ModelerGeometryData();
        foreach (var proxy in source.ProxyGeometries)
        {
            switch (proxy)
            {
                case ProxyShell shell:
                {
                    var offset = geometry.Vertices.Count;
                    geometry.Vertices.AddRange(shell.Vertices);
                    var lastOuterFaceIndex = -1;
                    for (var index = 0; index < shell.Faces.Count; index++)
                    {
                        var face = shell.Faces[index];
                        if (shell.Holes.Contains(index))
                        {
                            if (lastOuterFaceIndex >= 0 && face.Length >= 3)
                            {
                                if (!geometry.FaceHoles.TryGetValue(lastOuterFaceIndex, out var holes))
                                {
                                    holes = [];
                                    geometry.FaceHoles[lastOuterFaceIndex] = holes;
                                }
                                holes.Add(face.Select(vertex => checked(offset + vertex)).ToArray());
                            }
                            continue;
                        }
                        if (face.Length >= 3)
                        {
                            geometry.Faces.Add(face.Select(vertex => checked(offset + vertex)).ToArray());
                            lastOuterFaceIndex = geometry.Faces.Count - 1;
                        }
                    }
                    break;
                }
                case ProxyMesh mesh when mesh.RowCount >= 2 && mesh.ColumnCount >= 2 &&
                                         mesh.Vertices.Count >= mesh.RowCount * mesh.ColumnCount:
                {
                    var offset = geometry.Vertices.Count;
                    geometry.Vertices.AddRange(mesh.Vertices);
                    for (var row = 0; row < mesh.RowCount - 1; row++)
                    for (var column = 0; column < mesh.ColumnCount - 1; column++)
                    {
                        var first = offset + row * mesh.ColumnCount + column;
                        geometry.Faces.Add([
                            first,
                            first + 1,
                            first + mesh.ColumnCount + 1,
                            first + mesh.ColumnCount
                        ]);
                    }
                    break;
                }
                case ProxyPolyline polyline when polyline.Points.Count >= 2:
                    geometry.Wires.Add((polyline.Points.ToArray(), false));
                    break;
                case ProxyPolygon polygon when polygon.Points is { Count: >= 2 }:
                    geometry.Wires.Add((polygon.Points.ToArray(), true));
                    break;
            }
        }

        foreach (var wire in source.Wires)
        {
            if (wire.Points.Count >= 2)
                geometry.Wires.Add((wire.Points.ToArray(), false));
        }

        return geometry.Vertices.Count >= 3 && geometry.Faces.Count > 0 || geometry.Wires.Count > 0;
    }
}
