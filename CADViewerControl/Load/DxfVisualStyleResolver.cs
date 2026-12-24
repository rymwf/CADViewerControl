// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using System.IO;
using System.Text;
using ACadSharp;
using ACadSharp.Objects;
using CadVisualStyle = CadViewer3D.VisualStyle;
using DxfVisualStyle = ACadSharp.Objects.VisualStyle;

namespace CadViewer3D.Load
{
    /// <summary>
    /// Resolves DXF VISUALSTYLE records to the viewer's visual style presets.
    /// Group 70 uses AcGiVisualStyle::Type values; names are the ACAD_VISUALSTYLE dictionary keys.
    /// </summary>
    internal static class DxfVisualStyleResolver
    {
        internal static CadVisualStyle? Resolve(DxfVisualStyle? style)
        {
            if (style == null)
                return null;

            // AcGiVisualStyle::Type (DXF VISUALSTYLE group 70).
            return style.Type switch
            {
                4 => CadVisualStyle.TwoDWireframe,
                5 => CadVisualStyle.Wireframe,
                6 => CadVisualStyle.Hidden,
                8 => CadVisualStyle.Realistic,
                9 => CadVisualStyle.Conceptual,
                23 => CadVisualStyle.Grayscale,
                24 => CadVisualStyle.Sketchy,
                25 => CadVisualStyle.XRay,
                26 => CadVisualStyle.ShadedWithEdges,
                27 => CadVisualStyle.Shaded,
                _ => ResolveByName(style.Name),
            };
        }

        internal static CadVisualStyle? Resolve(CadDocument document, string file, CancellationToken cancellationToken)
        {
            var handle = TryReadActiveViewportStyleHandle(file, cancellationToken);
            if (handle.HasValue &&
                document.TryGetCadObject<DxfVisualStyle>(handle.Value, out var style))
            {
                return Resolve(style);
            }

            var vport = document.VPorts.FirstOrDefault(candidate =>
                candidate.Name.Equals(ACadSharp.Tables.VPort.DefaultName, StringComparison.OrdinalIgnoreCase));
            return Resolve(vport?.VisualStyle);
        }

        private static CadVisualStyle? ResolveByName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;

            return name.Trim().ToUpperInvariant() switch
            {
                "2DWIREFRAME" => CadVisualStyle.TwoDWireframe,
                "WIREFRAME" => CadVisualStyle.Wireframe,
                "HIDDEN" => CadVisualStyle.Hidden,
                "REALISTIC" => CadVisualStyle.Realistic,
                "CONCEPTUAL" => CadVisualStyle.Conceptual,
                "SHADED" => CadVisualStyle.Shaded,
                "SHADED WITH EDGES" => CadVisualStyle.ShadedWithEdges,
                "SHADES OF GRAY" => CadVisualStyle.Grayscale,
                "SKETCHY" => CadVisualStyle.Sketchy,
                "X-RAY" or "XRAY" => CadVisualStyle.XRay,
                _ => null,
            };
        }

        /// <summary>
        /// ACadSharp does not currently copy the VPORT group 348 style handle onto VPort.CadVisualStyle.
        /// Read the active VPORT handle from text DXF until that template path is fixed.
        /// </summary>
        private static ulong? TryReadActiveViewportStyleHandle(string file, CancellationToken cancellationToken)
        {
            if (!File.Exists(file))
                return null;

            using var stream = File.OpenRead(file);
            var signature = Encoding.ASCII.GetBytes("AutoCAD Binary DXF\r\n\x1A\0");
            var header = new byte[signature.Length];
            var headerLength = 0;
            while (headerLength < header.Length)
            {
                var read = stream.Read(header, headerLength, header.Length - headerLength);
                if (read == 0)
                    break;
                headerLength += read;
            }

            if (headerLength == signature.Length && Encoding.ASCII.GetString(header) == "AutoCAD Binary DXF\r\n\x1A\0")
                return null;

            stream.Position = 0;
            using var reader = new StreamReader(stream);
            var section = string.Empty;
            var expectingSectionName = false;
            var inVPort = false;
            var isActiveVPort = false;
            ulong? vportStyleHandle = null;

            ulong? FlushVPort()
            {
                var result = isActiveVPort ? vportStyleHandle : null;
                inVPort = false;
                isActiveVPort = false;
                vportStyleHandle = null;
                return result;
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
                    if (inVPort)
                    {
                        var activeStyle = FlushVPort();
                        if (activeStyle.HasValue)
                            return activeStyle;
                    }

                    if (value.Equals("SECTION", StringComparison.OrdinalIgnoreCase))
                    {
                        expectingSectionName = true;
                    }
                    else if (value.Equals("ENDSEC", StringComparison.OrdinalIgnoreCase))
                    {
                        if (section.Equals("TABLES", StringComparison.OrdinalIgnoreCase))
                            return null;
                        section = string.Empty;
                        expectingSectionName = false;
                    }
                    else if (section.Equals("TABLES", StringComparison.OrdinalIgnoreCase) &&
                             value.Equals("VPORT", StringComparison.OrdinalIgnoreCase))
                    {
                        inVPort = true;
                    }

                    continue;
                }

                if (expectingSectionName && groupCode == 2)
                {
                    section = value;
                    expectingSectionName = false;
                    continue;
                }

                if (!inVPort)
                    continue;

                if (groupCode == 2)
                {
                    isActiveVPort = value.Equals(ACadSharp.Tables.VPort.DefaultName, StringComparison.OrdinalIgnoreCase);
                }
                else if (groupCode == 348 && ulong.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var handle))
                {
                    vportStyleHandle = handle;
                }
            }

            return inVPort ? FlushVPort() : null;
        }
    }
}
