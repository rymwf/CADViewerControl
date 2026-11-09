using System.IO;
using System.Linq;
using System.Text;
using netDxf;
using netDxf.Entities;
using netDxf.Header;
using netDxf.IO;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class DxfDocumentRawDataTests
{
    [Fact]
    public void LoadTextFilePreservesOrderedRepeatedAndUnknownEntityGroupCodes()
    {
        byte[] sourceBytes = CreateTextDxfWithUnknownEntity();
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.dxf");
        File.WriteAllBytes(path, sourceBytes);

        try
        {
            DxfDocument document = DxfDocument.Load(path);

            Assert.NotNull(document);
            Assert.Equal(DxfVersion.AutoCad2018, document.DrawingVariables.AcadVer);
            Assert.NotEmpty(document.RawGroupCodes);
            Assert.True(document.HasRawData);

            int customEntityIndex = document.RawGroupCodes.ToList().FindIndex(
                group => group.Code == 0 && Equals(group.Value, "CUSTOM_ENTITY"));
            Assert.True(customEntityIndex >= 0);

            var customEntityGroups = document.RawGroupCodes
                .Skip(customEntityIndex)
                .TakeWhile((group, index) => index == 0 || group.Code != 0)
                .ToList();

            Assert.Equal(new[] { "1.25", "2.5" }, customEntityGroups
                .Where(group => group.Code == 10)
                .Select(group => (string)group.Value));
            Assert.Equal("café", customEntityGroups.Single(group => group.Code == 1).Value);
            Assert.Equal("7", customEntityGroups.Single(group => group.Code == 70).Value);
            Assert.Equal("90000", customEntityGroups.Single(group => group.Code == 90).Value);
            Assert.Equal("12345678901", customEntityGroups.Single(group => group.Code == 160).Value);
            Assert.Equal("1", customEntityGroups.Single(group => group.Code == 290).Value);
            Assert.Equal("A1B2", customEntityGroups.Single(group => group.Code == 310).Value);

            using var restored = new MemoryStream();
            document.CopyOriginalTo(restored);
            Assert.Equal(sourceBytes, restored.ToArray());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void LoadBinaryStreamPreservesDecodedGroupCodesAndOriginalBytes()
    {
        using var stream = new MemoryStream();
        var source = new DxfDocument(DxfVersion.AutoCad2018);
        source.Entities.Add(new Line(new Vector2(1.25, 2.5), new Vector2(3.75, 4.5)));
        Assert.True(source.Save(stream, true));
        byte[] sourceBytes = stream.ToArray();
        stream.Position = 0;

        DxfDocument document = DxfDocument.Load(stream);

        Assert.NotNull(document);
        Assert.True(document.HasRawData);
        Assert.Contains(document.RawGroupCodes, group => group.Code == 10 && Math.Abs((double)group.Value - 1.25) < 1e-9);
        Assert.Contains(document.RawGroupCodes, group => group.Code == 20 && Math.Abs((double)group.Value - 2.5) < 1e-9);

        using var restored = new MemoryStream();
        document.CopyOriginalTo(restored);
        Assert.Equal(sourceBytes, restored.ToArray());
    }

    [Theory]
    [InlineData("AC1014")]
    [InlineData("AC1033")]
    public void LoadRejectsVersionsOutsideTheSupportedRange(string version)
    {
        string source = $"0\nSECTION\n2\nHEADER\n9\n$ACADVER\n1\n{version}\n0\nENDSEC\n0\nEOF\n";
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(source));

        Assert.Throws<DxfVersionNotSupportedException>(() =>
        {
            DxfDocument.Load(stream);
        });
    }

    [Fact]
    public void InMemoryDocumentDoesNotClaimToRetainOriginalBytes()
    {
        var document = new DxfDocument();
        using var destination = new MemoryStream();

        Assert.False(document.HasRawData);
        Assert.Empty(document.RawGroupCodes);
        Assert.Throws<InvalidOperationException>(() =>
        {
            document.CopyOriginalTo(destination);
        });
    }

    private static byte[] CreateTextDxfWithUnknownEntity()
    {
        using var stream = new MemoryStream();
        var source = new DxfDocument(DxfVersion.AutoCad2018);
        source.Entities.Add(new Line(new Vector2(1, 2), new Vector2(3, 4)));
        Assert.True(source.Save(stream, false));

        string text = Encoding.UTF8.GetString(stream.ToArray());
        string newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string[] lines = text.Split(new[] { newline }, StringSplitOptions.None);

        int entitiesStart = -1;
        for (int i = 0; i < lines.Length - 1; i++)
        {
            if (lines[i] == "2" && lines[i + 1] == "ENTITIES")
            {
                entitiesStart = i + 2;
                break;
            }
        }
        Assert.True(entitiesStart >= 0);

        int entitiesEnd = -1;
        for (int i = entitiesStart; i < lines.Length - 1; i++)
        {
            if (lines[i] == "0" && lines[i + 1] == "ENDSEC")
            {
                entitiesEnd = i;
                break;
            }
        }
        Assert.True(entitiesEnd >= 0);

        string[] customEntity =
        {
            "0", "CUSTOM_ENTITY",
            "5", "FFF0",
            "100", "AcDbEntity",
            "8", "0",
            "100", "AcDbCustom",
            "1", "café",
            "10", "1.25",
            "10", "2.5",
            "70", "7",
            "90", "90000",
            "160", "12345678901",
            "290", "1",
            "310", "A1B2"
        };

        string updatedText = string.Join(newline,
            lines.Take(entitiesEnd)
                .Concat(customEntity)
                .Concat(lines.Skip(entitiesEnd)));
        return Encoding.UTF8.GetBytes(updatedText);
    }
}
