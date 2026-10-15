namespace CadViewer3D
{
    /// <summary>Viewport display / shading style for DXF geometry.</summary>
    public enum VisualStyle
    {
        /// <summary>Draw filled primitives as outlines (polygon line mode).</summary>
        Wireframe,

        /// <summary>Flat entity colors with filled surfaces.</summary>
        Shaded,

        /// <summary>Simple Lambert lighting on surfaces using vertex normals.</summary>
        Realistic
    }
}
