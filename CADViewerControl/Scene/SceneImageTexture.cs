namespace CadViewer3D.Scene
{
    /// <summary>CPU-side image pixels decoded from a DXF external image.</summary>
    internal sealed class SceneImageTexture
    {
        public int Width { get; }
        public int Height { get; }
        public byte[] Pixels { get; }

        public SceneImageTexture(int width, int height, byte[] pixels)
        {
            Width = width;
            Height = height;
            Pixels = pixels;
        }
    }
}
