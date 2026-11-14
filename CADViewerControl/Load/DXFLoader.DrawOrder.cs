using System.Globalization;
using System.IO;

namespace CadViewer3D.Load
{
    internal static partial class DXFLoader
    {
        private static Dictionary<string, float> ReadDrawOrderBiases(
            string file,
            IReadOnlyList<string> defaultEntityOrder,
            CancellationToken cancellationToken)
        {
            var pairs = new List<(string Entity, string SortHandle)>();
            var lines = File.ReadLines(file).GetEnumerator();
            try
            {
                while (lines.MoveNext())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!int.TryParse(lines.Current.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) ||
                        code != 0 || !lines.MoveNext() || !lines.Current.Trim().Equals("SORTENTSTABLE", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var inSortentsTable = false;
                    string? entityHandle = null;
                    while (lines.MoveNext())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var typeLine = lines.Current.Trim();
                        if (!lines.MoveNext())
                            break;
                        var value = lines.Current.Trim();
                        if (typeLine == "0")
                            break;

                        if (typeLine == "100" && value.Equals("AcDbSortentsTable", StringComparison.Ordinal))
                        {
                            inSortentsTable = true;
                            continue;
                        }
                        if (!inSortentsTable)
                            continue;

                        if (typeLine == "331")
                            entityHandle = value;
                        else if (typeLine == "5" && entityHandle != null)
                        {
                            pairs.Add((entityHandle, value));
                            entityHandle = null;
                        }
                    }
                }
            }
            finally
            {
                lines.Dispose();
            }

            if (defaultEntityOrder.Count == 0)
                return new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

            var defaultPositions = defaultEntityOrder
                .Select((handle, index) => (handle, index))
                .ToDictionary(item => item.handle, item => item.index, StringComparer.OrdinalIgnoreCase);
            var finalPositions = defaultEntityOrder
                .Select((handle, index) => (handle, index))
                .ToDictionary(item => item.handle, item => item.index, StringComparer.OrdinalIgnoreCase);

            // SORTENTSTABLE reorders its listed entities within their existing draw-order slots.
            var listedEntities = pairs
                .Where(pair => defaultPositions.ContainsKey(pair.Entity))
                .GroupBy(pair => pair.Entity, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Last())
                // SORTENTSTABLE uses ascending redraw order; larger sort handles are
                // redrawn later and therefore appear in front. Scene draw-order bias
                // increases toward the front, so preserve the ascending order here.
                .OrderBy(pair => ParseHandle(pair.SortHandle))
                .ToArray();
            var listedSlots = listedEntities
                .Select(pair => defaultPositions[pair.Entity])
                .OrderBy(index => index)
                .ToArray();
            for (var i = 0; i < listedEntities.Length; i++)
                finalPositions[listedEntities[i].Entity] = listedSlots[i];

            var maxPosition = Math.Max(1, defaultEntityOrder.Count - 1);
            return finalPositions.ToDictionary(
                pair => pair.Key,
                pair => pair.Value / (float)maxPosition * 1e-4f,
                StringComparer.OrdinalIgnoreCase);
        }

        private static ulong ParseHandle(string handle) =>
            ulong.TryParse(handle, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0UL;
    }
}
