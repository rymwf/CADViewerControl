// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadViewer3D;
using CadViewer3D.Load;
using CadViewer3D.Render;
using OpenTK.Mathematics;
using System;
using System.Globalization;
using System.IO;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class DxfLightImportTests
{
    [SkippableFact]
    public void LoaderUsesActiveViewportAndImportsStandardSceneLights()
    {
        var path = WriteDrawing(
            lightingUnits: 1,
            defaultLightingOn: true,
            defaultLightingType: 0,
            ambientColorIndex: 1,
            new Light { Name = "Sun", Type = LightType.Distant, Position = new CSMath.XYZ(0, 0, 10), Target = CSMath.XYZ.Zero },
            new Light { Name = "Bulb", Type = LightType.Point, Position = new CSMath.XYZ(1, 2, 3), Intensity = 3.0 },
            new Light
            {
                Name = "Spot",
                Type = LightType.Spot,
                Position = new CSMath.XYZ(2, 3, 4),
                Target = new CSMath.XYZ(2, 3, 0),
                Attenuation = LightAttenuationType.InverseSquare,
                HotspotAngle = Math.PI / 6,
                FalloffAngle = Math.PI / 4,
            });

        try
        {
            var outcome = DXFLoader.Load(path);
            Assert.True(outcome.Scene != null, outcome.Result.ErrorMessage);
            Assert.True(outcome.Result.LoadedEntityCount > 0);
            Assert.True(outcome.Scene!.Lighting.DefaultLightingEnabled);
            Assert.False(outcome.Scene.Lighting.UseTwoDefaultLights);
            Assert.Equal(1, outcome.Scene.Lighting.LightingUnits);
            Assert.Equal(new CadViewer3D.Mathematics.Vec3(1, 0, 0), outcome.Scene.Lighting.AmbientColor);
            Assert.Equal(3, outcome.Scene.Lighting.Lights.Count);
            Assert.Collection(
                outcome.Scene.Lighting.Lights,
                light => Assert.Equal(SceneLightType.Distant, light.Type),
                light => Assert.Equal(SceneLightType.Point, light.Type),
                light =>
                {
                    Assert.Equal(SceneLightType.Spot, light.Type);
                    Assert.Equal(Math.PI / 6, light.HotspotRadians, 5);
                    Assert.Equal(Math.PI / 4, light.FalloffRadians, 5);
                });
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LoaderKeepsUnspecifiedViewportAmbientSeparateFromExplicitBlack(bool binary)
    {
        var path = Path.Combine(Path.GetTempPath(), $"cadviewer-ambient-{Guid.NewGuid():N}.dxf");
        try
        {
            // AutoCAD 2026: omitted color has the same ambient contribution as RGB 51,51,51.
            Check(null, new Vector3(0.2f));
            Check(Color.Black, Vector3.Zero);
            Check(new Color(0, 0, 0), Vector3.Zero);
            Check(new Color(51, 51, 51), new Vector3(0.2f));
            Check(new Color(1), Vector3.UnitX);

            void Check(Color? ambient, Vector3 expected)
            {
                var document = new CadDocument(ACadVersion.AC1032);
                if (ambient is { } color)
                    document.VPorts[VPort.DefaultName].AmbientColor = color;
                document.Entities.Add(new Line(CSMath.XYZ.Zero, CSMath.XYZ.AxisX));
                DxfWriter.Write(path, document, binary);
                var outcome = DXFLoader.Load(path);
                using var scene = outcome.Scene;
                Assert.True(scene != null, outcome.Result.ErrorMessage);
                Assert.Equal(ambient.HasValue, scene.Lighting.AmbientColor.HasValue);
                var data = scene.Lighting.GetGpuData(Matrix4.Identity);
                Assert.Equal(new Vector4(expected, 1f), data[0]);
            }
        }
        finally { File.Delete(path); }
    }

    [SkippableFact]
    public void UnsupportedLightTypeProducesDiagnosticWithoutDroppingDrawing()
    {
        var path = WriteDrawing(
            lightingUnits: 2,
            defaultLightingOn: false,
            defaultLightingType: 1,
            ambientColorIndex: 0,
            new Light { Name = "Web", Type = (LightType)4 });

        try
        {
            var outcome = DXFLoader.Load(path);
            Assert.True(outcome.Scene != null, outcome.Result.ErrorMessage);
            Assert.Empty(outcome.Scene!.Lighting.Lights);
            Assert.Contains(outcome.Result.Issues, issue =>
                issue.EntityType == "LIGHT" &&
                issue.Kind == DxfLoadIssueKind.StyleDegraded &&
                issue.Message.Contains("type 4", StringComparison.OrdinalIgnoreCase));
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [SkippableFact]
    public void BlockLightUsesNestedInsertTransformAndArraySpacing()
    {
        var path = WriteDrawing(
            lightingUnits: 2,
            defaultLightingOn: false,
            defaultLightingType: 1,
            ambientColorIndex: 0);
        try
        {
            AddLightBlockAndInsert(path);
            var outcome = DXFLoader.Load(path);
            Assert.True(outcome.Scene != null, outcome.Result.ErrorMessage);
            Assert.DoesNotContain(outcome.Result.Issues, issue => issue.EntityType == "LIGHT");
            Assert.Equal(2, outcome.Scene!.Lighting.Lights.Count);
            // Autodesk DXF INSERT (MINSERT) groups 44/45 are unscaled OCS spacings rotated by group 50:
            // RowSpacing = 5, Rotation = 90° => offset (-5, 0, 0), so cell 1 sits at (10 - 5, 22, 0) = (5, 22, 0).
            Assert.Equal(new CadViewer3D.Mathematics.Vec3(10f, 22f, 0f), outcome.Scene.Lighting.Lights[0].Position);
            Assert.Equal(new CadViewer3D.Mathematics.Vec3(5f, 22f, 0f), outcome.Scene.Lighting.Lights[1].Position);
            Assert.Equal(new CadViewer3D.Mathematics.Vec3(10f, 22f, -0.5f), outcome.Scene.Lighting.Lights[0].Target);
            outcome.Scene.Dispose();
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string WriteDrawing(
        int lightingUnits,
        bool defaultLightingOn,
        short defaultLightingType,
        short ambientColorIndex,
        params Light[] lights)
    {
        TestAssets.SkipUnlessSampleAvailable();
        var samplePath = TestAssets.SampleDxfPath!;
        var lines = File.ReadAllLines(samplePath).ToList();

        var acadVersionIndex = lines.FindIndex(line => line.Trim().Equals("$ACADVER", StringComparison.OrdinalIgnoreCase));
        Assert.True(acadVersionIndex >= 0 && acadVersionIndex + 2 < lines.Count);
        lines.InsertRange(acadVersionIndex + 3,
        [
            "  9",
            "$LIGHTINGUNITS",
            " 70",
            lightingUnits.ToString(CultureInfo.InvariantCulture)
        ]);

        var activeViewportIndex = lines.FindIndex(line => line.Trim().Equals("*Active", StringComparison.OrdinalIgnoreCase));
        Assert.True(activeViewportIndex > 0);
        var viewportEnd = activeViewportIndex + 1;
        while (viewportEnd + 1 < lines.Count && lines[viewportEnd].Trim() != "0")
            viewportEnd += 2;
        var viewportStart = activeViewportIndex - 1;
        SetGroupValue(lines, viewportStart, viewportEnd, 292, defaultLightingOn ? "1" : "0");
        SetGroupValue(lines, viewportStart, viewportEnd, 282, defaultLightingType.ToString(CultureInfo.InvariantCulture));
        for (var index = viewportEnd - 2; index >= viewportStart; index -= 2)
        {
            if (lines[index].Trim() is not ("63" or "421" or "431"))
                continue;
            lines.RemoveRange(index, 2);
            viewportEnd -= 2;
        }
        if (ambientColorIndex != 0)
            SetGroupValue(lines, viewportStart, viewportEnd, 63, ambientColorIndex.ToString(CultureInfo.InvariantCulture));

        var entitiesNameIndex = lines.FindIndex(line => line.Trim().Equals("ENTITIES", StringComparison.OrdinalIgnoreCase));
        Assert.True(entitiesNameIndex >= 0);
        var entitiesEnd = -1;
        for (var line = entitiesNameIndex + 1; line + 1 < lines.Count; line += 2)
        {
            if (lines[line].Trim() == "0" && lines[line + 1].Trim().Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
            {
                entitiesEnd = line;
                break;
            }
        }
        Assert.True(entitiesEnd >= 0);

        var entityLines = new List<string>();
        for (var index = 0; index < lights.Length; index++)
            entityLines.AddRange(SerializeLight(lights[index], $"F{index + 1:X5}"));
        lines.InsertRange(entitiesEnd, entityLines);

        var path = Path.Combine(Path.GetTempPath(), $"cadviewer-light-{Guid.NewGuid():N}.dxf");
        File.WriteAllLines(path, lines);
        return path;
    }

    private static void SetGroupValue(List<string> lines, int start, int end, int groupCode, string value)
    {
        for (var index = start; index + 1 < end; index += 2)
        {
            if (int.TryParse(lines[index].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) && code == groupCode)
            {
                lines[index + 1] = value;
                return;
            }
        }

        lines.InsertRange(end,
        [
            groupCode.ToString(CultureInfo.InvariantCulture),
            value
        ]);
    }

    private static IEnumerable<string> SerializeLight(Light light, string handle, string owner = "1F")
    {
        var position = light.Position;
        var target = light.Target;
        var colorIndex = light.Color.GetApproxIndex();
        var pairs = new (string Code, string Value)[]
        {
            ("0", "LIGHT"),
            ("5", handle),
            ("330", owner),
            ("100", "AcDbEntity"),
            ("8", light.Layer?.Name ?? "0"),
            ("62", colorIndex.ToString(CultureInfo.InvariantCulture)),
            ("100", "AcDbLight"),
            ("90", light.Version.ToString(CultureInfo.InvariantCulture)),
            ("1", light.Name),
            ("70", ((short)light.Type).ToString(CultureInfo.InvariantCulture)),
            ("290", light.IsOn ? "1" : "0"),
            ("291", light.PlotGlyph ? "1" : "0"),
            ("40", Format(light.Intensity)),
            ("10", Format(position.X)),
            ("20", Format(position.Y)),
            ("30", Format(position.Z)),
            ("11", Format(target.X)),
            ("21", Format(target.Y)),
            ("31", Format(target.Z)),
            ("72", ((short)light.Attenuation).ToString(CultureInfo.InvariantCulture)),
            ("292", light.UseAttenuationLimits ? "1" : "0"),
            ("41", Format(light.AttenuationStartLimit)),
            ("42", Format(light.AttenuationEndLimit)),
            ("50", Format(light.HotspotAngle * 180.0 / Math.PI)),
            ("51", Format(light.FalloffAngle * 180.0 / Math.PI)),
            ("293", light.CastShadows ? "1" : "0"),
            ("73", light.ShadowType.ToString(CultureInfo.InvariantCulture)),
            ("91", light.ShadowMapSize.ToString(CultureInfo.InvariantCulture)),
            ("280", light.ShadowMapSoftness.ToString(CultureInfo.InvariantCulture)),
        };

        foreach (var pair in pairs)
        {
            yield return pair.Code;
            yield return pair.Value;
        }
    }

    private static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static void AddLightBlockAndInsert(string path)
    {
        var lines = File.ReadAllLines(path).ToList();
        var blockRecordTableStart = FindSectionTable(lines, "BLOCK_RECORD");
        var blockRecordTableEnd = FindTableEnd(lines, blockRecordTableStart);
        var entryCountIndex = FindGroup(lines, blockRecordTableStart, blockRecordTableEnd, 70);
        Assert.True(entryCountIndex >= 0);
        lines[entryCountIndex + 1] = (int.Parse(lines[entryCountIndex + 1], CultureInfo.InvariantCulture) + 1)
            .ToString(CultureInfo.InvariantCulture);
        lines.InsertRange(blockRecordTableEnd,
        [
            "0", "BLOCK_RECORD", "5", "F10001", "330", "1",
            "100", "AcDbSymbolTableRecord", "100", "AcDbBlockTableRecord",
            "2", "LightingBlock", "340", "F10002", "70", "0", "280", "1", "281", "0"
        ]);

        var blocksEnd = FindSectionEnd(lines, "BLOCKS");
        lines.InsertRange(blocksEnd,
        [
            "0", "BLOCK", "5", "F10002", "330", "F10001", "100", "AcDbEntity", "8", "0",
            "100", "AcDbBlockBegin", "2", "LightingBlock", "70", "0",
            "10", "0", "20", "0", "30", "0", "3", "LightingBlock", "1", "",
            .. SerializeLight(new Light
            {
                Name = "BlockSpot",
                Type = LightType.Spot,
                Position = new CSMath.XYZ(1, 0, 0),
                Target = new CSMath.XYZ(1, 0, -0.5),
                Intensity = 1,
            }, "F10003", "F10001"),
            "0", "ENDBLK", "5", "F10004", "330", "F10001", "100", "AcDbEntity", "8", "0", "100", "AcDbBlockEnd"
        ]);

        var entitiesEnd = FindSectionEnd(lines, "ENTITIES");
        lines.InsertRange(entitiesEnd,
        [
            "0", "INSERT", "5", "F10005", "330", "1F", "100", "AcDbEntity", "8", "0",
            "100", "AcDbBlockReference", "2", "LightingBlock",
            "10", "10", "20", "20", "30", "0",
            "41", "2", "42", "2", "43", "1", "50", "90",
            "70", "1", "71", "2", "44", "0", "45", "5"
        ]);

        File.WriteAllLines(path, lines);
    }

    private static int FindSectionTable(List<string> lines, string tableName)
    {
        var section = string.Empty;
        for (var index = 0; index + 1 < lines.Count; index += 2)
        {
            if (lines[index].Trim() != "0")
                continue;
            if (lines[index + 1].Trim().Equals("SECTION", StringComparison.OrdinalIgnoreCase) &&
                index + 3 < lines.Count && lines[index + 2].Trim() == "2")
                section = lines[index + 3].Trim();
            else if (section.Equals("TABLES", StringComparison.OrdinalIgnoreCase) &&
                     lines[index + 1].Trim().Equals("TABLE", StringComparison.OrdinalIgnoreCase) &&
                     index + 3 < lines.Count && lines[index + 2].Trim() == "2" &&
                     lines[index + 3].Trim().Equals(tableName, StringComparison.OrdinalIgnoreCase))
                return index;
            else if (lines[index + 1].Trim().Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
                section = string.Empty;
        }

        throw new InvalidOperationException($"Could not find DXF table {tableName}.");
    }

    private static int FindTableEnd(List<string> lines, int tableStart)
    {
        for (var index = tableStart + 2; index + 1 < lines.Count; index += 2)
            if (lines[index].Trim() == "0" && lines[index + 1].Trim().Equals("ENDTAB", StringComparison.OrdinalIgnoreCase))
                return index;
        throw new InvalidOperationException("Could not find ENDTAB for the DXF table.");
    }

    private static int FindSectionEnd(List<string> lines, string sectionName)
    {
        var section = string.Empty;
        for (var index = 0; index + 1 < lines.Count; index += 2)
        {
            if (lines[index].Trim() == "0" && lines[index + 1].Trim().Equals("SECTION", StringComparison.OrdinalIgnoreCase) &&
                index + 3 < lines.Count && lines[index + 2].Trim() == "2")
            {
                section = lines[index + 3].Trim();
            }
            else if (section.Equals(sectionName, StringComparison.OrdinalIgnoreCase) && lines[index].Trim() == "0" &&
                     lines[index + 1].Trim().Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        throw new InvalidOperationException($"Could not find end of DXF section {sectionName}.");
    }

    private static int FindGroup(List<string> lines, int start, int end, int groupCode)
    {
        for (var index = start; index + 1 < end; index += 2)
            if (int.TryParse(lines[index].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) && code == groupCode)
                return index;
        return -1;
    }
}
