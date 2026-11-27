// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
using System.IO;
using Xunit;

namespace CADViewerControl.Tests;

public sealed class DxfDocumentParsingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DxfReaderRoundTripsModelSpaceEntitiesInTextAndBinaryFiles(bool binary)
    {
        var source = new CadDocument(ACadVersion.AC1032);
        source.Entities.Add(new Line(new XYZ(1.25, 2.5, 0), new XYZ(3.75, 4.5, 0)));
        var path = Path.Combine(Path.GetTempPath(), $"cadviewer-acadsharp-{Guid.NewGuid():N}.dxf");

        try
        {
            DxfWriter.Write(path, source, binary);
            var parsed = DxfReader.Read(path);
            var line = Assert.Single(parsed.Entities.OfType<Line>());

            Assert.Equal(ACadVersion.AC1032, parsed.Header.Version);
            Assert.Equal(new XYZ(1.25, 2.5, 0), line.StartPoint);
            Assert.Equal(new XYZ(3.75, 4.5, 0), line.EndPoint);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
