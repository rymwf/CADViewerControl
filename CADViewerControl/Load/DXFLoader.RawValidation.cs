using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using netDxf;
using netDxf.Entities;

namespace CadViewer3D.Load
{
    internal static partial class DXFLoader
    {
        private const string BinaryDxfSignature = "AutoCAD Binary DXF\r\n\x1A\0";

        private static Dictionary<string, TextAlignmentEndpoints> ReadTextAlignmentPoints(
            string file,
            CancellationToken cancellationToken)
        {
            var alignmentPoints = new Dictionary<string, TextAlignmentEndpoints>(StringComparer.OrdinalIgnoreCase);
            using var stream = File.OpenRead(file);
            var signature = Encoding.ASCII.GetBytes(BinaryDxfSignature);
            var header = new byte[signature.Length];
            var headerLength = 0;
            while (headerLength < header.Length)
            {
                var read = stream.Read(header, headerLength, header.Length - headerLength);
                if (read == 0)
                    break;
                headerLength += read;
            }

            if (headerLength == signature.Length && Encoding.ASCII.GetString(header) == BinaryDxfSignature)
                return alignmentPoints;

            stream.Position = 0;
            using var reader = new StreamReader(stream);
            var section = string.Empty;
            var expectingSectionName = false;
            var entityType = string.Empty;
            string? handle = null;
            var horizontalAlignment = 0;
            double positionX = 0;
            double positionY = 0;
            double positionZ = 0;
            double alignmentX = 0;
            double alignmentY = 0;
            double alignmentZ = 0;
            double normalX = 0;
            double normalY = 0;
            double normalZ = 1;
            var hasPositionX = false;
            var hasPositionY = false;
            var hasAlignmentX = false;
            var hasAlignmentY = false;

            void CaptureAlignmentPoint()
            {
                if ((section.Equals("ENTITIES", StringComparison.OrdinalIgnoreCase) ||
                     section.Equals("BLOCKS", StringComparison.OrdinalIgnoreCase)) &&
                    (entityType.Equals("TEXT", StringComparison.OrdinalIgnoreCase) ||
                     entityType.Equals("ATTDEF", StringComparison.OrdinalIgnoreCase) ||
                     entityType.Equals("ATTRIB", StringComparison.OrdinalIgnoreCase)) &&
                    horizontalAlignment is 3 or 5 &&
                    hasPositionX && hasPositionY && hasAlignmentX && hasAlignmentY &&
                    !string.IsNullOrWhiteSpace(handle))
                {
                    // TEXT, ATTDEF, and ATTRIB coordinates use OCS in DXF; netDxf exposes their positions in WCS.
                    var normal = new netDxf.Vector3(normalX, normalY, normalZ);
                    if (netDxf.Vector3.IsZero(normal))
                        normal = netDxf.Vector3.UnitZ;
                    else
                        normal = netDxf.Vector3.Normalize(normal);

                    alignmentPoints[handle] = new TextAlignmentEndpoints(
                        netDxf.MathHelper.Transform(
                            new netDxf.Vector3(positionX, positionY, positionZ),
                            normal,
                            netDxf.CoordinateSystem.Object,
                            netDxf.CoordinateSystem.World),
                        netDxf.MathHelper.Transform(
                            new netDxf.Vector3(alignmentX, alignmentY, alignmentZ),
                            normal,
                            netDxf.CoordinateSystem.Object,
                            netDxf.CoordinateSystem.World));
                }
            }

            while (reader.ReadLine() is { } codeLine)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var valueLine = reader.ReadLine();
                if (valueLine is null ||
                    !int.TryParse(codeLine.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var groupCode))
                    break;

                var value = valueLine.Trim();
                if (groupCode == 0)
                {
                    CaptureAlignmentPoint();
                    handle = null;
                    horizontalAlignment = 0;
                    positionX = positionY = positionZ = 0;
                    alignmentX = alignmentY = alignmentZ = 0;
                    normalX = normalY = 0;
                    normalZ = 1;
                    hasPositionX = false;
                    hasPositionY = false;
                    hasAlignmentX = false;
                    hasAlignmentY = false;

                    if (value.Equals("SECTION", StringComparison.OrdinalIgnoreCase))
                    {
                        entityType = string.Empty;
                        expectingSectionName = true;
                    }
                    else if (value.Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
                    {
                        section = string.Empty;
                        entityType = string.Empty;
                        expectingSectionName = false;
                    }
                    else
                    {
                        expectingSectionName = false;
                        entityType = section.Equals("ENTITIES", StringComparison.OrdinalIgnoreCase) ||
                                     section.Equals("BLOCKS", StringComparison.OrdinalIgnoreCase)
                            ? value
                            : string.Empty;
                    }

                    continue;
                }

                if (expectingSectionName && groupCode == 2)
                {
                    section = value;
                    expectingSectionName = false;
                    continue;
                }

                if (!entityType.Equals("TEXT", StringComparison.OrdinalIgnoreCase) &&
                    !entityType.Equals("ATTDEF", StringComparison.OrdinalIgnoreCase) &&
                    !entityType.Equals("ATTRIB", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (groupCode == 5)
                    handle = value;
                else if (groupCode == 72 && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedAlignment))
                    horizontalAlignment = parsedAlignment;
                else if (groupCode is 10 or 20 or 30 &&
                         double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var positionCoordinate))
                {
                    if (groupCode == 10)
                    {
                        positionX = positionCoordinate;
                        hasPositionX = true;
                    }
                    else if (groupCode == 20)
                    {
                        positionY = positionCoordinate;
                        hasPositionY = true;
                    }
                    else
                    {
                        positionZ = positionCoordinate;
                    }
                }
                else if (groupCode is 11 or 21 or 31 &&
                         double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var alignmentCoordinate))
                {
                    if (groupCode == 11)
                    {
                        alignmentX = alignmentCoordinate;
                        hasAlignmentX = true;
                    }
                    else if (groupCode == 21)
                    {
                        alignmentY = alignmentCoordinate;
                        hasAlignmentY = true;
                    }
                    else
                    {
                        alignmentZ = alignmentCoordinate;
                    }
                }
                else if (groupCode is 210 or 220 or 230 &&
                         double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var normalCoordinate))
                {
                    if (groupCode == 210) normalX = normalCoordinate;
                    else if (groupCode == 220) normalY = normalCoordinate;
                    else normalZ = normalCoordinate;
                }
            }

            CaptureAlignmentPoint();
            return alignmentPoints;
        }

        private static bool ContainsUnitRadiusCircle(DxfDocument document)
        {
            // netDxf leaves invalid radii at its default value of 1, so these entities may need raw-file validation.
            static bool ContainsUnitRadiusCircle(IEnumerable<EntityObject> entities) =>
                entities.OfType<Circle>().Any(circle => circle.Radius == 1);

            return ContainsUnitRadiusCircle(document.Entities.All) ||
                   document.Blocks.Any(block => ContainsUnitRadiusCircle(block.Entities));
        }

        private static HashSet<string> FindNonPositiveCircleHandles(string file, CancellationToken cancellationToken)
        {
            var invalidHandles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var stream = File.OpenRead(file);
            var signature = Encoding.ASCII.GetBytes(BinaryDxfSignature);
            var header = new byte[signature.Length];
            var headerLength = 0;
            while (headerLength < header.Length)
            {
                var read = stream.Read(header, headerLength, header.Length - headerLength);
                if (read == 0)
                    break;
                headerLength += read;
            }

            // The raw validation below reads ASCII group-code pairs.
            if (headerLength == signature.Length && Encoding.ASCII.GetString(header) == BinaryDxfSignature)
                return invalidHandles;

            stream.Position = 0;
            using var reader = new StreamReader(stream);
            var section = string.Empty;
            var expectingSectionName = false;
            var entityType = string.Empty;
            string? handle = null;
            double? radius = null;

            void CaptureInvalidCircle()
            {
                if ((section.Equals("ENTITIES", StringComparison.OrdinalIgnoreCase) ||
                     section.Equals("BLOCKS", StringComparison.OrdinalIgnoreCase)) &&
                    entityType.Equals("CIRCLE", StringComparison.OrdinalIgnoreCase) &&
                    radius is <= 0 &&
                    !string.IsNullOrWhiteSpace(handle))
                {
                    invalidHandles.Add(handle);
                }
            }

            while (reader.ReadLine() is { } codeLine)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var valueLine = reader.ReadLine();
                if (valueLine is null ||
                    !int.TryParse(codeLine.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var groupCode))
                {
                    break;
                }

                var value = valueLine.Trim();
                if (groupCode == 0)
                {
                    CaptureInvalidCircle();
                    handle = null;
                    radius = null;

                    if (value.Equals("SECTION", StringComparison.OrdinalIgnoreCase))
                    {
                        entityType = string.Empty;
                        expectingSectionName = true;
                    }
                    else if (value.Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
                    {
                        section = string.Empty;
                        entityType = string.Empty;
                        expectingSectionName = false;
                    }
                    else
                    {
                        expectingSectionName = false;
                        entityType = section.Equals("ENTITIES", StringComparison.OrdinalIgnoreCase) ||
                                     section.Equals("BLOCKS", StringComparison.OrdinalIgnoreCase)
                            ? value
                            : string.Empty;
                    }

                    continue;
                }

                if (expectingSectionName && groupCode == 2)
                {
                    section = value;
                    expectingSectionName = false;
                    continue;
                }

                if (!entityType.Equals("CIRCLE", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (groupCode == 5)
                    handle = value;
                else if (groupCode == 40 &&
                         double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedRadius))
                    radius = parsedRadius;
            }

            CaptureInvalidCircle();
            return invalidHandles;
        }

        private static Dictionary<string, MTextColumnLayout> ReadMTextColumnLayouts(
            string file,
            CancellationToken cancellationToken)
        {
            var layouts = new Dictionary<string, MTextColumnLayout>(StringComparer.OrdinalIgnoreCase);
            using var stream = File.OpenRead(file);
            var signature = Encoding.ASCII.GetBytes(BinaryDxfSignature);
            var header = new byte[signature.Length];
            var headerLength = 0;
            while (headerLength < header.Length)
            {
                var read = stream.Read(header, headerLength, header.Length - headerLength);
                if (read == 0)
                    break;
                headerLength += read;
            }

            if (headerLength == signature.Length && Encoding.ASCII.GetString(header) == BinaryDxfSignature)
                return layouts;

            stream.Position = 0;
            using var reader = new StreamReader(stream);
            var section = string.Empty;
            var expectingSectionName = false;
            var entityType = string.Empty;
            string? handle = null;
            var inEmbeddedObject = false;
            var hasEmbeddedObject = false;
            var inAcadXData = false;
            var xdataSection = string.Empty;
            var hasColumnInfo = false;
            int? pendingColumnInfoCode = null;
            var pendingColumnHeightCount = 0;
            var pendingDefinedHeight = false;
            var columnType = 0;
            var columnCount = 0;
            var columnWidth = 0.0;
            var gutterWidth = 0.0;
            var totalWidth = 0.0;
            var definedHeight = 0.0;
            var automaticHeight = false;
            var reversedColumnFlow = false;
            var columnHeights = new List<double>();

            void CaptureColumnLayout()
            {
                if ((section.Equals("ENTITIES", StringComparison.OrdinalIgnoreCase) ||
                     section.Equals("BLOCKS", StringComparison.OrdinalIgnoreCase)) &&
                    entityType.Equals("MTEXT", StringComparison.OrdinalIgnoreCase) &&
                    (hasEmbeddedObject || hasColumnInfo) &&
                    !string.IsNullOrWhiteSpace(handle) &&
                    columnWidth > Epsilon)
                {
                    var count = columnCount;
                    if (count <= 0 && totalWidth > 0)
                    {
                        var columnPitch = columnWidth + gutterWidth;
                        if (columnPitch > Epsilon)
                            count = Math.Max(1, (int)Math.Round((totalWidth + gutterWidth) / columnPitch));
                    }

                    if (count > 0)
                        layouts[handle] = new MTextColumnLayout(
                            columnType,
                            count,
                            columnWidth,
                            gutterWidth,
                            definedHeight,
                            automaticHeight,
                            columnHeights.ToArray(),
                            reversedColumnFlow);
                }
            }

            while (reader.ReadLine() is { } codeLine)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var valueLine = reader.ReadLine();
                if (valueLine is null ||
                    !int.TryParse(codeLine.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var groupCode))
                {
                    break;
                }

                var value = valueLine.Trim();
                if (groupCode == 0)
                {
                    CaptureColumnLayout();
                    handle = null;
                    inEmbeddedObject = false;
                    hasEmbeddedObject = false;
                    inAcadXData = false;
                    xdataSection = string.Empty;
                    hasColumnInfo = false;
                    pendingColumnInfoCode = null;
                    pendingColumnHeightCount = 0;
                    pendingDefinedHeight = false;
                    columnType = 0;
                    columnCount = 0;
                    columnWidth = 0;
                    gutterWidth = 0;
                    totalWidth = 0;
                    definedHeight = 0;
                    automaticHeight = false;
                    reversedColumnFlow = false;
                    columnHeights.Clear();

                    if (value.Equals("SECTION", StringComparison.OrdinalIgnoreCase))
                    {
                        entityType = string.Empty;
                        expectingSectionName = true;
                    }
                    else if (value.Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
                    {
                        section = string.Empty;
                        entityType = string.Empty;
                        expectingSectionName = false;
                    }
                    else
                    {
                        expectingSectionName = false;
                        entityType = section.Equals("ENTITIES", StringComparison.OrdinalIgnoreCase) ||
                                     section.Equals("BLOCKS", StringComparison.OrdinalIgnoreCase)
                            ? value
                            : string.Empty;
                    }

                    continue;
                }

                if (expectingSectionName && groupCode == 2)
                {
                    section = value;
                    expectingSectionName = false;
                    continue;
                }

                if (!entityType.Equals("MTEXT", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (groupCode == 5)
                {
                    handle = value;
                    continue;
                }

                if (groupCode == 101)
                {
                    inEmbeddedObject = value.Equals("Embedded Object", StringComparison.OrdinalIgnoreCase);
                    hasEmbeddedObject |= inEmbeddedObject;
                    continue;
                }

                if (groupCode == 1001)
                {
                    inAcadXData = value.Equals("ACAD", StringComparison.OrdinalIgnoreCase);
                    xdataSection = string.Empty;
                    pendingColumnInfoCode = null;
                    pendingColumnHeightCount = 0;
                    pendingDefinedHeight = false;
                    continue;
                }

                if (inAcadXData && groupCode == 1000)
                {
                    if (value.Equals("ACAD_MTEXT_COLUMN_INFO_BEGIN", StringComparison.OrdinalIgnoreCase))
                    {
                        xdataSection = "ColumnInfo";
                        hasColumnInfo = true;
                        pendingColumnInfoCode = null;
                        pendingColumnHeightCount = 0;
                    }
                    else if (value.Equals("ACAD_MTEXT_COLUMN_INFO_END", StringComparison.OrdinalIgnoreCase))
                    {
                        xdataSection = string.Empty;
                        pendingColumnInfoCode = null;
                        pendingColumnHeightCount = 0;
                    }
                    else if (value.Equals("ACAD_MTEXT_DEFINED_HEIGHT_BEGIN", StringComparison.OrdinalIgnoreCase))
                    {
                        xdataSection = "DefinedHeight";
                        pendingDefinedHeight = false;
                    }
                    else if (value.Equals("ACAD_MTEXT_DEFINED_HEIGHT_END", StringComparison.OrdinalIgnoreCase))
                    {
                        xdataSection = string.Empty;
                        pendingDefinedHeight = false;
                    }
                    else if (value.Equals("ACAD_MTEXT_COLUMNS_BEGIN", StringComparison.OrdinalIgnoreCase) ||
                             value.Equals("ACAD_MTEXT_COLUMNS_END", StringComparison.OrdinalIgnoreCase))
                    {
                        xdataSection = string.Empty;
                    }

                    continue;
                }

                if (inAcadXData && xdataSection.Equals("ColumnInfo", StringComparison.Ordinal))
                {
                    if (pendingColumnHeightCount > 0 && groupCode == 1040 &&
                        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedHeight))
                    {
                        columnHeights.Add(parsedHeight);
                        pendingColumnHeightCount--;
                        continue;
                    }

                    if (groupCode == 1070 && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedColumnInfoValue))
                    {
                        if (pendingColumnInfoCode is null)
                        {
                            pendingColumnInfoCode = parsedColumnInfoValue;
                            continue;
                        }

                        var infoCode = pendingColumnInfoCode.Value;
                        pendingColumnInfoCode = null;
                        switch (infoCode)
                        {
                            case 75:
                                columnType = parsedColumnInfoValue;
                                break;
                            case 76:
                                columnCount = parsedColumnInfoValue;
                                break;
                            case 78:
                                reversedColumnFlow = parsedColumnInfoValue != 0;
                                break;
                            case 79:
                                automaticHeight = parsedColumnInfoValue != 0;
                                break;
                            case 50:
                                pendingColumnHeightCount = Math.Max(0, parsedColumnInfoValue);
                                break;
                        }

                        continue;
                    }

                    if (groupCode == 1040 && pendingColumnInfoCode is { } realInfoCode &&
                        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedColumnInfoReal))
                    {
                        if (realInfoCode == 48)
                            columnWidth = parsedColumnInfoReal;
                        else if (realInfoCode == 49)
                            gutterWidth = parsedColumnInfoReal;
                        pendingColumnInfoCode = null;
                    }

                    continue;
                }

                if (inAcadXData && xdataSection.Equals("DefinedHeight", StringComparison.Ordinal))
                {
                    if (groupCode == 1070 && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var definedHeightCode))
                        pendingDefinedHeight = definedHeightCode == 46;
                    else if (groupCode == 1040 && pendingDefinedHeight &&
                             double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDefinedHeight))
                    {
                        definedHeight = parsedDefinedHeight;
                        pendingDefinedHeight = false;
                    }

                    continue;
                }

                if (!inEmbeddedObject)
                    continue;

                if (groupCode == 42 && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedTotalWidth))
                    totalWidth = parsedTotalWidth;
                else if (groupCode == 41 && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDefinedHeight))
                    definedHeight = parsedDefinedHeight;
                else if (groupCode == 44 && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedColumnWidth))
                    columnWidth = parsedColumnWidth;
                else if (groupCode == 45 && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedGutterWidth))
                    gutterWidth = parsedGutterWidth;
                else if (groupCode == 72 && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedColumnCount))
                    columnCount = parsedColumnCount;
                else if (groupCode == 71 && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedColumnType))
                    columnType = parsedColumnType;
                else if (groupCode == 73 && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedAutomaticHeight))
                    automaticHeight = parsedAutomaticHeight != 0;
                else if (groupCode == 74 && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedColumnFlow))
                    reversedColumnFlow = parsedColumnFlow != 0;
                else if (groupCode == 46 && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedColumnHeight))
                    columnHeights.Add(parsedColumnHeight);
            }

            CaptureColumnLayout();
            return layouts;
        }
    }
}
