// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using ACadSharp.Entities;
using ACadSharp.Objects;
using CadViewer3D.Mathematics;
using CadViewer3D.Scene;
using SceneData = CadViewer3D.Scene.Scene;

namespace CadViewer3D.Load;

internal readonly record struct MaterialTextureCacheKey(
    string? DiffusePath,
    string? OpacityPath,
    byte DiffuseBlend,
    byte OpacityBlend);

/// <summary>Resolves DXF material color and image channels into renderer-owned scene data.</summary>
internal static class MaterialSceneBinder
{
    internal static void Apply(
        SceneData scene,
        SceneGeometry geometry,
        Entity entity,
        Entity? sourceEntity,
        string baseDirectory,
        List<DxfLoadIssue> issues,
        Dictionary<MaterialTextureCacheKey, int>? textureCache = null)
    {
        var assignedMaterial = entity.Material;
        geometry.RenderState.MaterialIsByBlock = IsNamed(assignedMaterial, "ByBlock");
        geometry.RenderState.MaterialFollowsLayer = assignedMaterial == null || IsNamed(assignedMaterial, "ByLayer");
        var material = Resolve(entity, sourceEntity);
        if (material == null)
            return;

        var baseColor = scene.InstanceAttributes[(int)geometry.firstInstance].Color;
        var red = (byte)(baseColor & 0xFF);
        var green = (byte)((baseColor >> 8) & 0xFF);
        var blue = (byte)((baseColor >> 16) & 0xFF);
        if (material.DiffuseColorMethod == ColorMethod.Override)
        {
            var factor = Math.Clamp(material.DiffuseColorFactor, 0, 1);
            red = Blend(red, material.DiffuseColor.R, factor);
            green = Blend(green, material.DiffuseColor.G, factor);
            blue = Blend(blue, material.DiffuseColor.B, factor);
        }

        var alpha = (byte)Math.Clamp(
            (int)Math.Round(((baseColor >> 24) & 0xFF) * Math.Clamp(material.Opacity, 0, 1)),
            0,
            255);
        geometry.RenderState.MaterialColor = Common.PackUnorm4x8(red, green, blue, alpha);
        var specularColor = !material.ChannelFlags.HasFlag(MaterialChannelFlags.UseSpecular)
            ? System.Drawing.Color.Black
            : material.SpecularColorMethod == ColorMethod.Override
                ? System.Drawing.Color.FromArgb(
                    material.SpecularColor.R,
                    material.SpecularColor.G,
                    material.SpecularColor.B)
                : System.Drawing.Color.FromArgb(red, green, blue);
        var specularFactor = Math.Clamp(material.SpecularColorFactor, 0, 1);
        geometry.RenderState.MaterialSpecularColor = Common.PackUnorm4x8(
            (byte)Math.Round(specularColor.R * specularFactor),
            (byte)Math.Round(specularColor.G * specularFactor),
            (byte)Math.Round(specularColor.B * specularFactor),
            255);
        geometry.RenderState.MaterialGloss = (float)Math.Clamp(material.SpecularGlossFactor, 0, 1);
        geometry.RenderState.HasMaterial = true;
        geometry.RenderState.MaterialTextureIndex = LoadTexture(scene, material, entity, sourceEntity, baseDirectory, issues, textureCache);
        geometry.RenderState.MaterialHasTransparency = alpha < 255 ||
            geometry.RenderState.MaterialTextureIndex >= 0 &&
            TextureHasTransparency(scene.ImageTextures[geometry.RenderState.MaterialTextureIndex]);
    }

    private static Material? Resolve(Entity entity, Entity? sourceEntity)
    {
        var material = entity.Material;
        if (IsNamed(material, "ByBlock"))
        {
            material = sourceEntity?.Material;
            if (material == null || IsNamed(material, "ByBlock") || IsNamed(material, "ByLayer"))
                material = sourceEntity?.Layer?.Material;
        }
        else if (material == null || IsNamed(material, "ByLayer"))
        {
            material = entity.Layer?.Material;
        }
        if (IsNamed(material, "ByBlock"))
            material = sourceEntity?.Layer?.Material;
        return IsNamed(material, "ByBlock") || IsNamed(material, "ByLayer") || IsNamed(material, "Global")
            ? null
            : material;
    }

    private static int LoadTexture(
        SceneData scene,
        Material material,
        Entity entity,
        Entity? sourceEntity,
        string baseDirectory,
        List<DxfLoadIssue> issues,
        Dictionary<MaterialTextureCacheKey, int>? textureCache)
    {
        var hasDiffuse = material.ChannelFlags.HasFlag(MaterialChannelFlags.UseDiffuse) &&
                         material.DiffuseMapSource == MapSource.UseImageFile &&
                         !string.IsNullOrWhiteSpace(material.DiffuseMapFileName);
        var hasOpacity = material.ChannelFlags.HasFlag(MaterialChannelFlags.UseOpacity) &&
                         material.OpacityMapSource == MapSource.UseImageFile &&
                         !string.IsNullOrWhiteSpace(material.OpacityMapFileName);
        if (!hasDiffuse && !hasOpacity)
        {
            if ((material.ChannelFlags.HasFlag(MaterialChannelFlags.UseDiffuse) &&
                 material.DiffuseMapSource == MapSource.Procedural) ||
                (material.ChannelFlags.HasFlag(MaterialChannelFlags.UseOpacity) &&
                 material.OpacityMapSource == MapSource.Procedural))
                AddIssue(issues, entity, sourceEntity, DxfLoadIssueKind.StyleDegraded,
                    $"Material '{material.Name}' uses a procedural map that is not supported.");
            return -1;
        }

        var diffusePath = hasDiffuse ? ResolvePath(baseDirectory, material.DiffuseMapFileName) : null;
        var opacityPath = hasOpacity ? ResolvePath(baseDirectory, material.OpacityMapFileName) : null;
        var diffuseBlend = Math.Clamp(material.DiffuseMapBlendFactor, 0, 1);
        var opacityBlend = Math.Clamp(material.OpacityMapBlendFactor, 0, 1);
        var cacheKey = new MaterialTextureCacheKey(
            diffusePath?.ToUpperInvariant(),
            opacityPath?.ToUpperInvariant(),
            (byte)Math.Round(diffuseBlend * 255),
            (byte)Math.Round(opacityBlend * 255));
        if (textureCache != null && textureCache.TryGetValue(cacheKey, out var cachedIndex))
            return cachedIndex;

        var diffuse = TryLoadTexture(diffusePath, entity, sourceEntity, material.DiffuseMapFileName, issues);
        var opacity = TryLoadTexture(opacityPath, entity, sourceEntity, material.OpacityMapFileName, issues);
        if (diffuse == null && opacity == null)
            return -1;
        if (diffuse == null && opacity != null)
        {
            var white = new byte[opacity.Width * opacity.Height * 4];
            Array.Fill(white, (byte)255);
            diffuse = new SceneImageTexture(opacity.Width, opacity.Height, white);
        }

        var pixels = (byte[])diffuse!.Pixels.Clone();
        for (var index = 0; index + 3 < pixels.Length; index += 4)
        {
            pixels[index] = Blend(255, pixels[index], diffuseBlend);
            pixels[index + 1] = Blend(255, pixels[index + 1], diffuseBlend);
            pixels[index + 2] = Blend(255, pixels[index + 2], diffuseBlend);
            if (opacity == null)
                continue;

            var x = (index / 4) % diffuse.Width;
            var y = (index / 4) / diffuse.Width;
            var opacityX = Math.Clamp(x * opacity.Width / diffuse.Width, 0, opacity.Width - 1);
            var opacityY = Math.Clamp(y * opacity.Height / diffuse.Height, 0, opacity.Height - 1);
            var opacityIndex = (opacityY * opacity.Width + opacityX) * 4;
            var luminance = (int)Math.Round(
                opacity.Pixels[opacityIndex] * 0.299 +
                opacity.Pixels[opacityIndex + 1] * 0.587 +
                opacity.Pixels[opacityIndex + 2] * 0.114);
            var mappedAlpha = luminance * opacity.Pixels[opacityIndex + 3] / 255;
            pixels[index + 3] = Blend(pixels[index + 3], (byte)mappedAlpha, opacityBlend);
        }

        var textureIndex = scene.ImageTextures.Count;
        scene.ImageTextures.Add(new SceneImageTexture(diffuse.Width, diffuse.Height, pixels));
        if (textureCache != null)
            textureCache[cacheKey] = textureIndex;
        return textureIndex;
    }

    private static SceneImageTexture? TryLoadTexture(
        string? path,
        Entity entity,
        Entity? sourceEntity,
        string? sourcePath,
        List<DxfLoadIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            return null;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            AddIssue(issues, entity, sourceEntity, DxfLoadIssueKind.MissingExternalResource,
                $"Material texture '{sourcePath}' was not found; material color was used.");
            return null;
        }

        try
        {
            using var source = new Bitmap(path!);
            using var bitmap = new Bitmap(source.Width, source.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                graphics.DrawImage(source, 0, 0, source.Width, source.Height);

            var bounds = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
            var data = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                var sourcePixels = new byte[Math.Abs(data.Stride) * data.Height];
                Marshal.Copy(data.Scan0, sourcePixels, 0, sourcePixels.Length);
                var rgba = new byte[bitmap.Width * bitmap.Height * 4];
                for (var y = 0; y < bitmap.Height; y++)
                {
                    var sourceY = data.Stride >= 0 ? y : bitmap.Height - 1 - y;
                    var destinationY = bitmap.Height - 1 - y;
                    for (var x = 0; x < bitmap.Width; x++)
                    {
                        var sourceOffset = sourceY * Math.Abs(data.Stride) + x * 4;
                        var targetOffset = (destinationY * bitmap.Width + x) * 4;
                        rgba[targetOffset] = sourcePixels[sourceOffset + 2];
                        rgba[targetOffset + 1] = sourcePixels[sourceOffset + 1];
                        rgba[targetOffset + 2] = sourcePixels[sourceOffset];
                        rgba[targetOffset + 3] = sourcePixels[sourceOffset + 3];
                    }
                }
                return new SceneImageTexture(bitmap.Width, bitmap.Height, rgba);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }
        catch (Exception exception)
        {
            AddIssue(issues, entity, sourceEntity, DxfLoadIssueKind.MissingExternalResource,
                $"Material texture '{sourcePath}' could not be decoded: {exception.Message}");
            return null;
        }
    }

    private static string? ResolvePath(string baseDirectory, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;
        return Path.GetFullPath(path.Trim().Trim('"'), baseDirectory);
    }

    private static void AddIssue(
        List<DxfLoadIssue> issues,
        Entity entity,
        Entity? sourceEntity,
        DxfLoadIssueKind kind,
        string message)
    {
        var handle = sourceEntity?.Handle is > 0 and var value ? value.ToString("X", System.Globalization.CultureInfo.InvariantCulture) : null;
        issues.Add(new DxfLoadIssue(entity.ObjectName, handle, kind, message));
    }

    private static bool IsNamed(Material? material, string name) =>
        string.Equals(material?.Name, name, StringComparison.OrdinalIgnoreCase);

    private static byte Blend(byte current, byte target, double factor) =>
        (byte)Math.Clamp((int)Math.Round(current * (1 - factor) + target * factor), 0, 255);

    private static bool TextureHasTransparency(SceneImageTexture texture)
    {
        for (var index = 3; index < texture.Pixels.Length; index += 4)
            if (texture.Pixels[index] < 255)
                return true;
        return false;
    }
}
