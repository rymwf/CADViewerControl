using System.Globalization;
using System.IO;
using System.Text;
using netDxf;

namespace CadViewer3D.Load
{
    internal static partial class DXFLoader
    {
        private static Dictionary<string, XClipFilter> ReadXClipFilters(
            string file,
            CancellationToken cancellationToken)
        {
            var insertExtensionDictionaries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var dictionaryChildren = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var filters = new Dictionary<string, XClipFilter>(StringComparer.OrdinalIgnoreCase);
            var filterExtensionDictionaries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var filterTransforms = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
            var invertedClipBoundaries = new Dictionary<string, List<netDxf.Vector3>>(StringComparer.OrdinalIgnoreCase);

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

            // netDxf currently skips OBJECTS/SPATIAL_FILTER records. Binary DXF has no
            // line-oriented fallback, so leave those files on the existing load path.
            if (headerLength == signature.Length && Encoding.ASCII.GetString(header) == BinaryDxfSignature)
                return new Dictionary<string, XClipFilter>(StringComparer.OrdinalIgnoreCase);

            stream.Position = 0;
            using var reader = new StreamReader(stream);
            var section = string.Empty;
            var expectingSectionName = false;
            var objectType = string.Empty;
            string? handle = null;
            string? insertExtensionDictionary = null;
            string? filterExtensionDictionary = null;
            var insideFilterExtensionDictionary = false;
            var children = new List<string>();
            var boundary = new List<netDxf.Vector3>();
            var invertedBoundary = new List<netDxf.Vector3>();
            double? pendingX = null;
            double? pendingY = null;
            double pendingZ = 0;
            double? invertedPendingX = null;
            double? invertedPendingY = null;
            double invertedPendingZ = 0;
            var xrecordSection = string.Empty;
            var clipEnabled = true;
            var transform = new List<double>(24);

            void FlushBoundaryPoint()
            {
                if (pendingX.HasValue && pendingY.HasValue)
                    boundary.Add(new netDxf.Vector3(pendingX.Value, pendingY.Value, pendingZ));
                pendingX = null;
                pendingY = null;
                pendingZ = 0;
            }

            void FlushInvertedBoundaryPoint()
            {
                if (invertedPendingX.HasValue && invertedPendingY.HasValue)
                    invertedBoundary.Add(new netDxf.Vector3(invertedPendingX.Value, invertedPendingY.Value, invertedPendingZ));
                invertedPendingX = null;
                invertedPendingY = null;
                invertedPendingZ = 0;
            }

            void FlushObject()
            {
                if (string.IsNullOrWhiteSpace(handle))
                    return;

                if (objectType.Equals("INSERT", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(insertExtensionDictionary))
                        insertExtensionDictionaries[handle] = insertExtensionDictionary;
                }
                else if (objectType.Equals("DICTIONARY", StringComparison.OrdinalIgnoreCase))
                {
                    if (children.Count > 0)
                        dictionaryChildren[handle] = [.. children];
                }
                else if (objectType.Equals("SPATIAL_FILTER", StringComparison.OrdinalIgnoreCase))
                {
                    FlushBoundaryPoint();
                    var filter = CreateXClipFilter(boundary, transform, clipEnabled);
                    if (filter != null)
                    {
                        filters[handle] = filter;
                        filterTransforms[handle] = [.. transform];
                        if (!string.IsNullOrWhiteSpace(filterExtensionDictionary))
                            filterExtensionDictionaries[handle] = filterExtensionDictionary;
                    }
                }
                else if (objectType.Equals("XRECORD", StringComparison.OrdinalIgnoreCase))
                {
                    FlushInvertedBoundaryPoint();
                    if (invertedBoundary.Count >= 2)
                        invertedClipBoundaries[handle] = [.. invertedBoundary];
                }
            }

            void ResetObject(string type)
            {
                FlushObject();
                objectType = type;
                handle = null;
                insertExtensionDictionary = null;
                filterExtensionDictionary = null;
                insideFilterExtensionDictionary = false;
                children.Clear();
                boundary.Clear();
                invertedBoundary.Clear();
                pendingX = null;
                pendingY = null;
                pendingZ = 0;
                invertedPendingX = null;
                invertedPendingY = null;
                invertedPendingZ = 0;
                xrecordSection = string.Empty;
                clipEnabled = true;
                transform = new List<double>(24);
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
                    if (value.Equals("SECTION", StringComparison.OrdinalIgnoreCase))
                    {
                        ResetObject(string.Empty);
                        expectingSectionName = true;
                    }
                    else if (value.Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
                    {
                        ResetObject(string.Empty);
                        section = string.Empty;
                        expectingSectionName = false;
                    }
                    else
                    {
                        expectingSectionName = false;
                        var relevantSection = section.Equals("OBJECTS", StringComparison.OrdinalIgnoreCase) ||
                                               section.Equals("ENTITIES", StringComparison.OrdinalIgnoreCase) ||
                                               section.Equals("BLOCKS", StringComparison.OrdinalIgnoreCase);
                        ResetObject(relevantSection ? value : string.Empty);
                    }

                    continue;
                }

                if (expectingSectionName && groupCode == 2)
                {
                    section = value;
                    expectingSectionName = false;
                    continue;
                }

                if (objectType.Equals("INSERT", StringComparison.OrdinalIgnoreCase))
                {
                    if (groupCode == 5)
                        handle = value;
                    else if (groupCode == 360 && string.IsNullOrWhiteSpace(insertExtensionDictionary))
                        insertExtensionDictionary = value;
                    continue;
                }

                if (objectType.Equals("XRECORD", StringComparison.OrdinalIgnoreCase))
                {
                    if (groupCode == 5)
                    {
                        handle = value;
                    }
                    else if (groupCode == 102)
                    {
                        FlushInvertedBoundaryPoint();
                        xrecordSection = value;
                    }
                    else if (xrecordSection.Equals("ACAD_INVERTEDCLIP_ROUNDTRIP", StringComparison.OrdinalIgnoreCase))
                    {
                        if (groupCode == 10 && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var x))
                        {
                            FlushInvertedBoundaryPoint();
                            invertedPendingX = x;
                        }
                        else if (groupCode == 20 && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
                        {
                            invertedPendingY = y;
                        }
                        else if (groupCode == 30 && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
                        {
                            invertedPendingZ = z;
                        }
                    }

                    continue;
                }

                if (objectType.Equals("DICTIONARY", StringComparison.OrdinalIgnoreCase))
                {
                    if (groupCode == 5)
                        handle = value;
                    else if (groupCode == 360)
                        children.Add(value);
                    continue;
                }

                if (!objectType.Equals("SPATIAL_FILTER", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (groupCode == 102)
                {
                    insideFilterExtensionDictionary = value.Equals("{ACAD_XDICTIONARY", StringComparison.OrdinalIgnoreCase);
                }
                else if (groupCode == 360 && insideFilterExtensionDictionary && string.IsNullOrWhiteSpace(filterExtensionDictionary))
                {
                    filterExtensionDictionary = value;
                }
                else if (groupCode == 5)
                {
                    handle = value;
                }
                else if (groupCode == 70 && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                {
                    // Group 70 is the number of clipping vertices in the files emitted by
                    // AutoCAD/BricsCAD; the actual count is taken from the repeated 10/20 pairs.
                }
                else if (groupCode == 71 && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var enabled))
                {
                    clipEnabled = enabled != 0;
                }
                else if (groupCode == 10 && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var x))
                {
                    FlushBoundaryPoint();
                    pendingX = x;
                }
                else if (groupCode == 20 && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
                {
                    pendingY = y;
                }
                else if (groupCode == 30 && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
                {
                    pendingZ = z;
                }
                else if (groupCode == 40 && transform.Count < 12 &&
                         double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var matrixValue))
                {
                    transform.Add(matrixValue);
                }
            }

            FlushObject();

            // Inverted XCLIP paths are serialized as a synthetic outer loop plus a round-trip record.
            // Keep the original exclusion contour so geometry clipping can subtract it explicitly.
            foreach (var (filterHandle, extensionDictionary) in filterExtensionDictionaries)
            {
                if (!filters.TryGetValue(filterHandle, out var filter) ||
                    !filterTransforms.TryGetValue(filterHandle, out var filterTransform) ||
                    !TryFindInvertedClipBoundary(extensionDictionary, dictionaryChildren, invertedClipBoundaries, out var rawExcludedBoundary))
                    continue;

                var excludedBoundary = TransformXClipBoundary(rawExcludedBoundary, filterTransform);
                if (excludedBoundary is not { Count: >= 3 })
                    continue;

                filters[filterHandle] = new XClipFilter
                {
                    Boundary = filter.Boundary,
                    ExcludedBoundary = excludedBoundary,
                    Enabled = filter.Enabled
                };
            }

            foreach (var (insertHandle, extensionDictionary) in insertExtensionDictionaries)
            {
                if (TryFindSpatialFilter(extensionDictionary, dictionaryChildren, filters, out var filter))
                    filters[insertHandle] = filter;
            }

            return filters;
        }

        private static bool TryFindInvertedClipBoundary(
            string start,
            IReadOnlyDictionary<string, List<string>> dictionaryChildren,
            IReadOnlyDictionary<string, List<netDxf.Vector3>> invertedClipBoundaries,
            out List<netDxf.Vector3> boundary)
        {
            var pending = new Stack<string>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            pending.Push(start);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                if (!visited.Add(current))
                    continue;
                if (invertedClipBoundaries.TryGetValue(current, out boundary!))
                    return true;
                if (!dictionaryChildren.TryGetValue(current, out var children))
                    continue;
                foreach (var child in children)
                    pending.Push(child);
            }

            boundary = null!;
            return false;
        }

        private static bool TryFindSpatialFilter(
            string start,
            IReadOnlyDictionary<string, List<string>> dictionaryChildren,
            IReadOnlyDictionary<string, XClipFilter> filters,
            out XClipFilter filter)
        {
            var pending = new Stack<string>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            pending.Push(start);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                if (!visited.Add(current))
                    continue;
                if (filters.TryGetValue(current, out filter!))
                    return true;
                if (!dictionaryChildren.TryGetValue(current, out var children))
                    continue;
                foreach (var child in children)
                    pending.Push(child);
            }

            filter = null!;
            return false;
        }

        private static XClipFilter? CreateXClipFilter(
            IReadOnlyList<netDxf.Vector3> rawBoundary,
            IReadOnlyList<double> transform,
            bool enabled)
        {
            var boundary = TransformXClipBoundary(rawBoundary, transform);
            if (boundary is not { Count: >= 3 })
                return null;

            return new XClipFilter { Boundary = boundary, Enabled = enabled };
        }

        private static List<netDxf.Vector2>? TransformXClipBoundary(
            IReadOnlyList<netDxf.Vector3> rawBoundary,
            IReadOnlyList<double> transform)
        {
            if (rawBoundary.Count < 2)
                return null;

            var affine = transform.Count >= 12 ? transform : IdentityAffineTransform();
            var source = rawBoundary;
            if (rawBoundary.Count == 2)
            {
                var first = rawBoundary[0];
                var second = rawBoundary[1];
                source =
                [
                    new netDxf.Vector3(first.X, first.Y, first.Z),
                    new netDxf.Vector3(second.X, first.Y, first.Z),
                    new netDxf.Vector3(second.X, second.Y, second.Z),
                    new netDxf.Vector3(first.X, second.Y, second.Z)
                ];
            }

            var boundary = new List<netDxf.Vector2>(source.Count);
            foreach (var point in source)
            {
                var x = affine[0] * point.X + affine[1] * point.Y + affine[2] * point.Z + affine[3];
                var y = affine[4] * point.X + affine[5] * point.Y + affine[6] * point.Z + affine[7];
                if (!double.IsFinite(x) || !double.IsFinite(y) ||
                    Math.Abs(x) > float.MaxValue || Math.Abs(y) > float.MaxValue)
                    return null;
                boundary.Add(new netDxf.Vector2(x, y));
            }

            return boundary;
        }

        private static List<double> IdentityAffineTransform() =>
        [
            1, 0, 0, 0,
            0, 1, 0, 0,
            0, 0, 1, 0
        ];
    }
}
