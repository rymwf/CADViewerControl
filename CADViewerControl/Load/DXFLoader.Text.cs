using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using OpenTK.Graphics.OpenGL;
using OpenTK.Mathematics;
using netDxf;
using netDxf.Entities;
using netDxf.Tables;
using netDxf.Objects;
using GpuVector3 = OpenTK.Mathematics.Vector3;
using DxfPoint = netDxf.Entities.Point;
using DxfTrace = netDxf.Entities.Trace;
using DxfImage = netDxf.Entities.Image;
using CadViewer3D.Mathematics;
using SceneGraph = CadViewer3D.Scene.Scene;
using ViewerLayer = CadViewer3D.Scene.Layer;
using ViewerMesh = CadViewer3D.Scene.Mesh;
using ViewerVertex = CadViewer3D.Scene.Vertex;
using ViewerInstanceAttribute = CadViewer3D.Scene.InstanceAttribute;
using ViewerImageTexture = CadViewer3D.Scene.SceneImageTexture;
using CadViewer3D;

namespace CadViewer3D.Load
{
    internal static partial class DXFLoader
    {
        private static bool AddEntity(SceneGraph scene, Text text)
        {
            var layer = GetLayer(scene, text.Layer?.Name);
            var fontName = GetFontName(text.Style);
            var cjkFontName = GetCjkFontName(text.Style);
            var value = RemoveNonPrintableCharacters(DecodeCaretEncoding(text.Value), preserveLineBreaks: false);
            var height = (float)text.Height;
            var widthFactor = text.WidthFactor;
            var glyphBounds = FontLoader.MeasureBounds(value, fontName, cjkFontName, height);
            var width = glyphBounds.Width * widthFactor;
            if ((text.Alignment == TextAlignment.Fit || text.Alignment == TextAlignment.Aligned) && text.Width > 0 && width > Epsilon)
            {
                var scale = text.Width / width;
                if (text.Alignment == TextAlignment.Aligned)
                    height *= (float)scale;
                else
                    widthFactor *= scale;
                width = text.Width;
                glyphBounds = FontLoader.MeasureBounds(value, fontName, cjkFontName, height);
            }

            var horizontalOffset = text.Alignment switch
            {
                TextAlignment.TopCenter or TextAlignment.MiddleCenter or TextAlignment.BottomCenter or TextAlignment.BaselineCenter or TextAlignment.Middle => -(glyphBounds.Left * widthFactor + width / 2.0),
                TextAlignment.TopRight or TextAlignment.MiddleRight or TextAlignment.BottomRight or TextAlignment.BaselineRight => -(glyphBounds.Left * widthFactor + width),
                TextAlignment.TopLeft or TextAlignment.MiddleLeft or TextAlignment.BottomLeft => -glyphBounds.Left * widthFactor,
                _ => 0.0
            };
            var glyphHeight = glyphBounds.Height;
            var verticalOffset = text.Alignment switch
            {
                TextAlignment.TopLeft or TextAlignment.TopCenter or TextAlignment.TopRight => -glyphHeight,
                TextAlignment.MiddleLeft or TextAlignment.MiddleCenter or TextAlignment.MiddleRight or TextAlignment.Middle => -glyphHeight / 2.0,
                _ => 0.0
            };

            // TEXT's insertion point is its selected justification anchor; glyph tessellation uses a left baseline origin.
            var angle = Common.Deg2Rad(text.Rotation);
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var position = new netDxf.Vector3(
                text.Position.X + horizontalOffset * cos - verticalOffset * sin,
                text.Position.Y + horizontalOffset * sin + verticalOffset * cos,
                text.Position.Z);
            return AddTextPath(scene, layer, value, position, height, text.Rotation, widthFactor,
                GetColor(text.Color, text.Layer, text.Transparency), text.Style);
        }

        private static bool AddEntity(SceneGraph scene, MText mtext, LoadContext context)
        {
            var layer = GetLayer(scene, mtext.Layer?.Name);
            var columnValues = SplitMTextColumns(mtext.Value, out var hasColumnBreaks);
            var hasColumnLayout = context.MTextColumnLayouts.TryGetValue(mtext.Handle, out var columnLayout);
            var hasUsableColumnLayout = columnLayout is { ColumnCount: > 0, ColumnWidth: > Epsilon };
            var parsedColumnTexts = hasColumnBreaks || hasUsableColumnLayout
                ? columnValues.Select(value => new MText(value).PlainText()).ToList()
                : [];
            var plainText = hasColumnBreaks || hasUsableColumnLayout
                ? string.Join("\n", parsedColumnTexts)
                : mtext.PlainText();
            var usedRawTextFallback = false;
            if (string.IsNullOrEmpty(plainText) && !string.IsNullOrEmpty(mtext.Value))
            {
                plainText = DecodeRawMText(DecodeCaretEncoding(mtext.Value), out var formattingWasReduced);
                usedRawTextFallback = true;
                if (formattingWasReduced)
                    AddIssue(context, mtext, mtext, DxfLoadIssueKind.StyleDegraded, "MTEXT formatting could not be fully interpreted; raw text was used.");
            }
            if (string.IsNullOrEmpty(plainText))
                return false;
            if (!usedRawTextFallback)
                plainText = DecodeCaretEncoding(plainText);
            plainText = RemoveNonPrintableCharacters(plainText, preserveLineBreaks: true);

            if (hasColumnBreaks)
            {
                var message = hasColumnLayout
                    ? "MTEXT column positions use the embedded DXF layout; column wrapping and automatic height flow are approximated."
                    : "MTEXT column breaks were preserved as line breaks because the embedded column layout was unavailable.";
                AddIssue(context, mtext, mtext, DxfLoadIssueKind.StyleDegraded,
                    message);
            }

            if (!usedRawTextFallback && HasUnsupportedMTextFormatting(mtext.Value))
                AddIssue(context, mtext, mtext, DxfLoadIssueKind.StyleDegraded, "MTEXT inline formatting was reduced to plain text.");

            var lineSpacing = mtext.Height * (mtext.LineSpacingFactor > 0 ? mtext.LineSpacingFactor : 1.0);
            var fontName = GetFontName(mtext.Style);
            var cjkFontName = GetCjkFontName(mtext.Style);
            var textColumns = hasUsableColumnLayout
                ? parsedColumnTexts
                : [plainText];
            var linesByColumn = textColumns
                .Select(column => WrapMText(column, fontName, cjkFontName, (float)mtext.Height, (float)mtext.RectangleWidth))
                .ToList();
            if (hasUsableColumnLayout)
                linesByColumn = DistributeMTextColumnLines(linesByColumn, columnLayout!, mtext.Height, lineSpacing);
            if (mtext.DrawingDirection == MTextDrawingDirection.TopToBottom ||
                mtext.DrawingDirection == MTextDrawingDirection.ByStyle && mtext.Style?.IsVertical == true)
                AddIssue(context, mtext, mtext, DxfLoadIssueKind.StyleDegraded, "Vertical MTEXT drawing direction is rendered left to right.");

            var widthFactor = mtext.Style?.WidthFactor ?? 1.0;
            var anchor = mtext.AttachmentPoint.ToString();
            var angle = Common.Deg2Rad(mtext.Rotation);
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            var loaded = false;
            var columnPitch = hasUsableColumnLayout ? columnLayout!.ColumnWidth + columnLayout.GutterWidth : 0.0;
            for (var columnIndex = 0; columnIndex < linesByColumn.Count; columnIndex++)
            {
                var lines = linesByColumn[columnIndex];
                if (lines.Count == 0)
                    continue;

                var layoutColumn = hasUsableColumnLayout
                    ? Math.Min(columnIndex, columnLayout!.ColumnCount - 1)
                    : 0;
                if (hasUsableColumnLayout && columnLayout!.ReversedColumnFlow)
                    layoutColumn = columnLayout.ColumnCount - 1 - layoutColumn;

                var lineBounds = lines
                    .Select(line => FontLoader.MeasureBounds(line, fontName, cjkFontName, (float)mtext.Height))
                    .ToArray();
                var glyphHeight = lineBounds.Max(bounds => bounds.Height);
                var minLeft = lineBounds.Min(bounds => bounds.Left * (float)widthFactor);
                var maxRight = lineBounds.Max(bounds => bounds.Right * (float)widthFactor);
                double horizontalOffset;
                if (anchor.EndsWith("Center", StringComparison.Ordinal))
                    horizontalOffset = -(minLeft + maxRight) / 2.0;
                else if (anchor.EndsWith("Right", StringComparison.Ordinal))
                    horizontalOffset = -maxRight;
                else
                    horizontalOffset = -minLeft;
                var verticalOffset = anchor.StartsWith("Top", StringComparison.Ordinal) ? -glyphHeight
                    : anchor.StartsWith("Middle", StringComparison.Ordinal) ? ((lines.Count - 1) * lineSpacing - glyphHeight) / 2.0
                    : (lines.Count - 1) * lineSpacing;

                for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
                {
                    var localX = horizontalOffset + layoutColumn * columnPitch;
                    var localY = verticalOffset - lineIndex * lineSpacing;
                    var position = new netDxf.Vector3(
                        mtext.Position.X + localX * cos - localY * sin,
                        mtext.Position.Y + localX * sin + localY * cos,
                        mtext.Position.Z);
                    loaded |= AddTextPath(scene, layer, lines[lineIndex], position, mtext.Height, mtext.Rotation, widthFactor, GetColor(mtext.Color, mtext.Layer, mtext.Transparency), mtext.Style);
                }
            }
            return loaded;
        }

        private static List<List<string>> DistributeMTextColumnLines(
            IReadOnlyList<List<string>> sourceColumns,
            MTextColumnLayout layout,
            double textHeight,
            double lineSpacing)
        {
            var columns = Enumerable.Range(0, layout.ColumnCount)
                .Select(_ => new List<string>())
                .ToList();
            var columnIndex = 0;

            for (var sourceColumnIndex = 0; sourceColumnIndex < sourceColumns.Count; sourceColumnIndex++)
            {
                foreach (var line in sourceColumns[sourceColumnIndex])
                {
                    while (columnIndex < layout.ColumnCount - 1 &&
                           columns[columnIndex].Count >= GetMTextColumnLineCapacity(layout, columnIndex, textHeight, lineSpacing))
                    {
                        if (columns[columnIndex].Count > 0 && columns[columnIndex][^1].Length > 0)
                            columns[columnIndex].Add(string.Empty);
                        columnIndex++;
                    }

                    columns[columnIndex].Add(line);
                }

                // \N starts the next column. Once the last physical column is reached,
                // extra breaks stay there, matching linked-column MTEXT in older DXF files.
                if (sourceColumnIndex + 1 < sourceColumns.Count && columnIndex < layout.ColumnCount - 1)
                {
                    if (columns[columnIndex].Count > 0 && columns[columnIndex][^1].Length > 0)
                        columns[columnIndex].Add(string.Empty);
                    columnIndex++;
                }
            }

            return columns;
        }

        private static int GetMTextColumnLineCapacity(
            MTextColumnLayout layout,
            int columnIndex,
            double textHeight,
            double lineSpacing)
        {
            var columnHeight = layout.ColumnType == 2 && !layout.AutomaticHeight &&
                               columnIndex < layout.ColumnHeights.Length && layout.ColumnHeights[columnIndex] > 0
                ? layout.ColumnHeights[columnIndex]
                : layout.DefinedHeight;
            if (columnHeight <= 0)
                return int.MaxValue;

            // DXF's default MText line pitch is 4/3 of character height; group 44 scales it.
            var defaultLinePitch = Math.Max(lineSpacing, Epsilon) * 4.0 / 3.0;
            return Math.Max(1, (int)Math.Floor((columnHeight + Epsilon) / defaultLinePitch));
        }

        private static List<string> WrapMText(string value, string fontName, string cjkFontName, float height, float rectangleWidth)
        {
            var wrapped = new List<string>();
            foreach (var paragraph in value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
            {
                if (rectangleWidth <= 0 || string.IsNullOrEmpty(paragraph))
                {
                    wrapped.Add(paragraph);
                    continue;
                }

                var current = string.Empty;
                foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var candidate = string.IsNullOrEmpty(current) ? word : $"{current} {word}";
                    var candidateWidth = FontLoader.MeasureBounds(candidate, fontName, cjkFontName, height).Width;
                    if (current.Length > 0 && candidateWidth > rectangleWidth)
                    {
                        wrapped.Add(current);
                        current = word;
                    }
                    else
                    {
                        current = candidate;
                    }
                }
                wrapped.Add(current);
            }
            return wrapped;
        }

        private static bool AddTextPath(
            SceneGraph scene,
            ViewerLayer layer,
            string value,
            netDxf.Vector3 position,
            double height,
            double rotation,
            double widthFactor,
            uint color,
            TextStyle? style)
        {
            if (string.IsNullOrWhiteSpace(value) || height <= 0)
                return false;

            var path = FontLoader.GetFontPath(value, GetFontName(style), GetCjkFontName(style), (float)height);
            if (path.Length < 6)
                return false;

            var angle = Common.Deg2Rad(rotation);
            var cos = (float)Math.Cos(angle);
            var sin = (float)Math.Sin(angle);
            var points = new List<GpuVector3>(path.Length / 2);
            for (var i = 0; i < path.Length; i += 2)
            {
                var x = path[i] * (float)widthFactor;
                var y = path[i + 1];
                points.Add(Map(new netDxf.Vector3(
                    position.X + x * cos - y * sin,
                    position.Y + x * sin + y * cos,
                    position.Z)));
            }
            return AddTriangles(scene, layer, points, new Line(), color, keepFilledInWireframe: true);
        }

        private static string GetFontName(TextStyle? style)
        {
            if (!string.IsNullOrWhiteSpace(style?.FontFamilyName))
                return style.FontFamilyName;

            var font = style?.FontFile;
            if (string.Equals(Path.GetExtension(font), ".shx", StringComparison.OrdinalIgnoreCase))
                return "Arial";

            var fontFamily = Path.GetFileNameWithoutExtension(font);
            return string.IsNullOrWhiteSpace(fontFamily) ? "Arial" : fontFamily;
        }

        private static string GetCjkFontName(TextStyle? style)
        {
            if (!string.IsNullOrWhiteSpace(style?.FontFamilyName))
                return style.FontFamilyName;

            var bigFont = style?.BigFont;
            if (!string.IsNullOrWhiteSpace(bigFont))
            {
                if (string.Equals(Path.GetExtension(bigFont), ".shx", StringComparison.OrdinalIgnoreCase))
                    return "FangSong";

                var bigFontFamily = Path.GetFileNameWithoutExtension(bigFont);
                if (!string.IsNullOrWhiteSpace(bigFontFamily))
                    return bigFontFamily;
            }

            var font = style?.FontFile;
            if (!string.IsNullOrWhiteSpace(font) &&
                !string.Equals(Path.GetExtension(font), ".shx", StringComparison.OrdinalIgnoreCase))
                return Path.GetFileNameWithoutExtension(font);

            return "FangSong";
        }

        private static string DecodeCaretEncoding(string value)
        {
            var decoded = new StringBuilder(value.Length);
            for (var index = 0; index < value.Length; index++)
            {
                var current = value[index];
                if (current != '^' || index + 1 >= value.Length || value[index + 1] == '\n')
                {
                    decoded.Append(current);
                    continue;
                }

                var encodedCharacter = value[++index];
                // Offset from '@' and wrap to preserve DXF's caret mapping for control and punctuation characters.
                decoded.Append((char)((encodedCharacter - 64 + 126) % 126));
            }

            return decoded.ToString();
        }

        private static string RemoveNonPrintableCharacters(string value, bool preserveLineBreaks)
        {
            var cleaned = new StringBuilder(value.Length);
            foreach (var character in value)
            {
                if (character is '\r' or '\n')
                {
                    if (preserveLineBreaks)
                        cleaned.Append(character);
                    continue;
                }

                if (character == '\t')
                {
                    cleaned.Append(' ');
                    continue;
                }

                if (!char.IsControl(character))
                    cleaned.Append(character);
            }

            return cleaned.ToString();
        }

        private static string DecodeRawMText(string value, out bool formattingWasReduced)
        {
            var plainText = new StringBuilder(value.Length);
            formattingWasReduced = false;
            for (var index = 0; index < value.Length; index++)
            {
                var current = value[index];
                if (current == '\\' && index + 1 < value.Length)
                {
                    var next = value[index + 1];
                    if (next == '\\')
                    {
                        plainText.Append('\\');
                        index++;
                        continue;
                    }

                    if (next is 'P' or 'p')
                    {
                        plainText.Append('\n');
                        index++;
                        continue;
                    }

                    if (next == ':')
                    {
                        plainText.Append("\\:");
                        index++;
                        continue;
                    }

                    formattingWasReduced = true;
                    plainText.Append(next);
                    index++;
                    continue;
                }

                if (current is '{' or '}')
                    formattingWasReduced = true;
                else
                    plainText.Append(current);
            }

            return plainText.ToString();
        }

        private static List<string> SplitMTextColumns(string value, out bool foundColumnBreak)
        {
            var columns = new List<string>();
            var currentColumn = new StringBuilder(value.Length);
            foundColumnBreak = false;
            for (var index = 0; index < value.Length; index++)
            {
                if (value[index] != '\\' || index + 1 >= value.Length)
                {
                    currentColumn.Append(value[index]);
                    continue;
                }

                var next = value[index + 1];
                if (next == '\\')
                {
                    currentColumn.Append("\\\\");
                    index++;
                }
                else if (next == 'N')
                {
                    columns.Add(currentColumn.ToString());
                    currentColumn.Clear();
                    foundColumnBreak = true;
                    index++;
                }
                else
                {
                    currentColumn.Append(value[index]);
                }
            }

            columns.Add(currentColumn.ToString());
            return columns;
        }

        private static bool HasUnsupportedMTextFormatting(string value)
        {
            for (var index = 0; index < value.Length; index++)
            {
                if (value[index] is '{' or '}')
                    return true;

                if (value[index] != '\\' || index + 1 >= value.Length)
                    continue;

                var next = value[index + 1];
                if (next is '\\' or 'P' or 'p' or 'N' or ':')
                {
                    index++;
                    continue;
                }

                return true;
            }

            return false;
        }


        private static bool AddEntity(SceneGraph scene, Leader leader, LoadContext context)
        {
            var layer = GetLayer(scene, leader.Layer?.Name);
            var points = leader.Vertexes.Select(point => Map(new netDxf.Vector2(point.X, point.Y), leader.Normal, leader.Elevation)).ToList();
            var loaded = AddLineStrip(scene, layer, points, leader, false, GetColor(leader.LineColor, leader.Layer, leader.Transparency));
            if (loaded && leader.ShowArrowhead && points.Count >= 2)
            {
                var tip = points[0];
                var basePoint = points[1];
                var direction = tip - basePoint;
                if (direction.LengthSquared > 1e-12f)
                {
                    direction.Normalize();
                    var side = GpuVector3.Cross(direction, GpuVector3.UnitZ);
                    if (side.LengthSquared < 1e-12f)
                        side = GpuVector3.UnitY;
                    side.Normalize();
                    var size = Math.Max(1f, (float)(leader.Style?.ArrowSize ?? 1.0));
                    AddTriangles(scene, layer, [tip, tip - direction * size + side * size * 0.4f, tip - direction * size - side * size * 0.4f], leader, GetColor(leader.LineColor, leader.Layer, leader.Transparency));
                }
            }
            if (leader.Annotation != null)
                loaded |= AddEntity(scene, leader.Annotation, leader, context);
            return loaded;
        }

        private static bool AddEntity(SceneGraph scene, Tolerance tolerance)
        {
            var value = RemoveNonPrintableCharacters(DecodeCaretEncoding(tolerance.ToStringRepresentation()), preserveLineBreaks: false);
            return AddTextPath(
                scene,
                GetLayer(scene, tolerance.Layer?.Name),
                value,
                tolerance.Position,
                tolerance.TextHeight,
                tolerance.Rotation,
                1.0,
                GetColor(tolerance.Color, tolerance.Layer, tolerance.Transparency),
                tolerance.Style?.TextStyle ?? TextStyle.Default);
        }

        private static bool AddEntity(SceneGraph scene, Dimension dimension, LoadContext context)
        {
            var blockHasExplicitColors = dimension.Block?.Entities.Any(entity =>
                !entity.Color.IsByBlock && !entity.Color.IsByLayer) == true;
            if (!blockHasExplicitColors)
                dimension.Update();

            if (dimension.Block != null && dimension.Block.Entities.Count > 0)
            {
                var loaded = false;
                foreach (var child in dimension.Block.Entities)
                    loaded |= AddEntity(scene, child, dimension, context);
                return loaded;
            }

            var text = string.IsNullOrWhiteSpace(dimension.UserText)
                ? dimension.Measurement.ToString("G", System.Globalization.CultureInfo.InvariantCulture)
                : dimension.UserText;
            text = RemoveNonPrintableCharacters(DecodeCaretEncoding(text), preserveLineBreaks: false);
            AddIssue(context, dimension, dimension, DxfLoadIssueKind.StyleDegraded, "Dimension block was unavailable; only dimension text was rendered.");
            return AddTextPath(
                scene,
                GetLayer(scene, dimension.Layer?.Name),
                text,
                new netDxf.Vector3(dimension.TextReferencePoint.X, dimension.TextReferencePoint.Y, dimension.Elevation),
                dimension.Style?.TextHeight > 0 ? dimension.Style.TextHeight : 1,
                dimension.TextRotation,
                1.0,
                GetColor(dimension.Color, dimension.Layer, dimension.Transparency),
                dimension.Style?.TextStyle ?? TextStyle.Default);
        }


        private static bool AddEntity(SceneGraph scene, Shape shape, LoadContext context)
        {
            var layer = GetLayer(scene, shape.Layer?.Name);
            var size = (float)Math.Max(shape.Size, 1.0);
            var center = Map(shape.Position);
            var right = new GpuVector3((float)Math.Cos(Common.Deg2Rad(shape.Rotation)), (float)Math.Sin(Common.Deg2Rad(shape.Rotation)), 0) * size;
            var up = new GpuVector3(-right.Y, right.X, 0) * size;
            var points = new[] { center - right - up, center + right - up, center + right + up, center - right + up };
            var loaded = AddLineStrip(scene, layer, points, shape, true);
            var shapeFile = shape.Style?.File;
            if (string.IsNullOrWhiteSpace(shapeFile) || !File.Exists(ResolvePath(context.BaseDirectory, shapeFile)))
                AddIssue(context, shape, shape, DxfLoadIssueKind.MissingExternalResource, $"SHX shape file '{shapeFile}' is unavailable; a placeholder outline was used.");
            else
                AddIssue(context, shape, shape, DxfLoadIssueKind.StyleDegraded, "SHX shape geometry is represented by a placeholder outline.");
            return loaded;
        }


    }
}
