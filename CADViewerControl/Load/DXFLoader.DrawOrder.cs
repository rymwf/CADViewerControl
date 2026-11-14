using System.Globalization;
using System.IO;

namespace CadViewer3D.Load
{
    internal static partial class DXFLoader
    {
        private static bool SortEntitiesTableAppliesToRegen(
            string file,
            ACadSharp.Header.ObjectSortingFlags parsedFlags,
            CancellationToken cancellationToken)
        {
            var flags = ReadSortEntitiesFlags(file, parsedFlags, cancellationToken);
            // SORTENTS bit 4 (Redraw) is obsolete; AutoCAD applies the table on REGEN (bit 16).
            return flags.HasFlag(ACadSharp.Header.ObjectSortingFlags.Regen);
        }

        private static ACadSharp.Header.ObjectSortingFlags ReadSortEntitiesFlags(
            string file,
            ACadSharp.Header.ObjectSortingFlags parsedFlags,
            CancellationToken cancellationToken)
        {
            var lines = File.ReadLines(file).GetEnumerator();
            var inHeader = false;
            var foundVariable = false;
            try
            {
                while (lines.MoveNext())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var groupCode = lines.Current.Trim();
                    if (!lines.MoveNext())
                        break;
                    var value = lines.Current.Trim();

                    if (groupCode == "0" && value.Equals("SECTION", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!lines.MoveNext())
                            break;
                        var sectionGroupCode = lines.Current.Trim();
                        if (!lines.MoveNext())
                            break;
                        var sectionName = lines.Current.Trim();
                        inHeader = sectionGroupCode == "2" && sectionName.Equals("HEADER", StringComparison.OrdinalIgnoreCase);
                        continue;
                    }

                    if (groupCode == "0" && value.Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
                    {
                        if (inHeader)
                            break;
                        inHeader = false;
                        continue;
                    }

                    if (!inHeader || groupCode != "9" || !value.Equals("$SORTENTS", StringComparison.OrdinalIgnoreCase))
                        continue;

                    foundVariable = true;
                    if (!lines.MoveNext())
                        break;
                    var sortingGroupCode = lines.Current.Trim();
                    if (!lines.MoveNext())
                        break;
                    if (sortingGroupCode == "280" && byte.TryParse(lines.Current.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawFlags))
                        return (ACadSharp.Header.ObjectSortingFlags)rawFlags;
                }
            }
            finally
            {
                lines.Dispose();
            }

            // DXF/AutoCAD's default $SORTENTS value is 127 when the variable is absent.
            return foundVariable ? parsedFlags : ACadSharp.Header.ObjectSortingFlags.All;
        }

    }
}
