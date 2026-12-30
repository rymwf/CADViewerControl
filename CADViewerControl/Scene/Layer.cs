// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using CadViewer3D.Mathematics;

namespace CadViewer3D.Scene
{
    internal sealed class Layer : IEquatable<Layer>
    {
        public List<SceneGeometry> Drawables { get; set; } = [];
        public bool Enable { get; set; } = true;
        public bool Frozen { get; set; }
        public uint Color { get; set; } = 0xFFFFFFFFu;
        public string Name { get; } = "DefaultLayer";
        public LineType LineType = LineType.Continuous;
        public AABB AABB = new AABB();

        public Layer() { }

        public Layer(string name)
        {
            Name = name;
        }

        public bool Equals(Layer? other) => other != null && Name.Equals(other.Name, StringComparison.Ordinal);
    }
}
