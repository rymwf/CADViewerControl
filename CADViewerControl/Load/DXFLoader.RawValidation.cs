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
    }
}
