// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using CadViewer3D;

namespace Demo.Diagnostics
{
    public sealed record DiagnosticEnvironmentSnapshot(
        string ControlVersion,
        bool PdfUnderlayActive,
        string? PdfUnderlayRendererName,
        string OsDescription,
        string OsArchitecture,
        string FrameworkDescription,
        string ProcessArchitecture,
        bool IsRemoteSession,
        string DpiText,
        IReadOnlyList<string> DisplayAdapters);

    public sealed record DiagnosticReportInput(
        DiagnosticEnvironmentSnapshot Environment,
        ViewerInitializationState InitializationState,
        ViewerInitializationError? InitializationError,
        string? ActiveLayoutName,
        int LayoutCount,
        VisualStyle VisualStyle,
        bool IsOrtho,
        bool ShowGrid,
        bool RenderOnDemand,
        bool IsInViewport,
        int LayerCount,
        string? FileName,
        DxfLoadResult? LoadResult,
        TimeSpan? LoadDuration,
        IReadOnlyList<ViewerEntitySummary> EntitySummaries,
        IReadOnlyList<ViewerLogEntry> RecentLogs);

    public static partial class DiagnosticReportBuilder
    {
        private const int SM_REMOTESESSION = 0x1000;
        private const int MaxEntityTypeRows = 15;
        private const int MaxIssueRows = 50;
        private const int MaxRecentLogRows = 30;

        private static readonly char[] TrailingPunctuation = ['.', ',', ';', ':', ')', ']', '}', '。', '，', '；', '）'];

        // Quoted Windows drive or UNC paths (may contain spaces).
        [GeneratedRegex("([\"'])(?<path>(?:\\\\\\\\[^\\\\/:*?\"<>|\\r\\n]+\\\\[^\\\\/:*?\"<>|\\r\\n]+(?:\\\\[^\"'\\r\\n]*)?|[A-Za-z]:[\\\\/][^\"'\\r\\n]*))\\1", RegexOptions.CultureInvariant)]
        private static partial Regex QuotedPathRegex();

        // Unquoted UNC paths (avoiding protocol slashes like https://).
        [GeneratedRegex("(?<![A-Za-z0-9:/])(?<path>\\\\\\\\[^\\\\/:*?\"<>|\\s\\r\\n]+\\\\[^\\\\/:*?\"<>|\\s\\r\\n]+(?:\\\\[^\\s\"'<>|\\r\\n]*)?)", RegexOptions.CultureInvariant)]
        private static partial Regex UnquotedUncPathRegex();

        // Unquoted Windows drive paths (e.g. C:\Users\Alice\foo.dxf or D:/Work/a.pdf).
        [GeneratedRegex("(?<![A-Za-z0-9_])(?<path>[A-Za-z]:[\\\\/][^\\s\"'<>|\\r\\n]*)", RegexOptions.CultureInvariant)]
        private static partial Regex UnquotedDrivePathRegex();

        public static DiagnosticEnvironmentSnapshot CaptureEnvironment(
            Visual? dpiSource = null,
            IPdfUnderlayRenderer? activePdfRenderer = null)
        {
            var assembly = typeof(CADViewerControl).Assembly;
            var controlVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? assembly.GetName().Version?.ToString()
                ?? "unknown";

            var renderer = activePdfRenderer ?? PdfUnderlayRendering.Default;
            bool pdfActive = renderer != null;
            string? rendererName = renderer?.GetType().Name;

            bool isRemoteSession = false;
            try
            {
                isRemoteSession = GetSystemMetrics(SM_REMOTESESSION) != 0;
            }
            catch
            {
                // Ignore P/Invoke failures in restricted environments.
            }

            string dpiText = "unknown";
            if (dpiSource != null)
            {
                try
                {
                    var dpi = VisualTreeHelper.GetDpi(dpiSource);
                    int percentX = (int)Math.Round(dpi.DpiScaleX * 100.0);
                    int percentY = (int)Math.Round(dpi.DpiScaleY * 100.0);
                    dpiText = percentX == percentY
                        ? $"{dpi.PixelsPerInchX:0.#}x{dpi.PixelsPerInchY:0.#} ({percentX}%)"
                        : $"{dpi.PixelsPerInchX:0.#}x{dpi.PixelsPerInchY:0.#} ({percentX}% x {percentY}%)";
                }
                catch
                {
                    // Ignore DPI lookup failures when visual is not connected.
                }
            }

            return new DiagnosticEnvironmentSnapshot(
                ControlVersion: controlVersion,
                PdfUnderlayActive: pdfActive,
                PdfUnderlayRendererName: rendererName,
                OsDescription: RuntimeInformation.OSDescription,
                OsArchitecture: RuntimeInformation.OSArchitecture.ToString(),
                FrameworkDescription: RuntimeInformation.FrameworkDescription,
                ProcessArchitecture: RuntimeInformation.ProcessArchitecture.ToString(),
                IsRemoteSession: isRemoteSession,
                DpiText: dpiText,
                DisplayAdapters: EnumerateDisplayAdapters());
        }

        public static string SanitizeSensitivePaths(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            string result = QuotedPathRegex().Replace(text, match =>
            {
                string quote = match.Groups[1].Value;
                string path = match.Groups["path"].Value;
                return quote + RedactSinglePath(path) + quote;
            });

            result = UnquotedUncPathRegex().Replace(result, match =>
                RedactUnquotedMatch(match.Groups["path"].Value));

            result = UnquotedDrivePathRegex().Replace(result, match =>
                RedactUnquotedMatch(match.Groups["path"].Value));

            return result;
        }

        public static string Build(DiagnosticReportInput input)
        {
            var env = input.Environment;
            var sb = new StringBuilder(1024);

            sb.AppendLine("CADViewerControl Diagnostic Report");
            sb.AppendLine("==================================");
            sb.AppendLine();

            sb.AppendLine("[Environment]");
            sb.AppendLine($"CADViewerControl: {env.ControlVersion}");
            sb.AppendLine(env.PdfUnderlayActive
                ? $"PdfUnderlay: Active ({env.PdfUnderlayRendererName ?? "custom"})"
                : "PdfUnderlay: Inactive");
            sb.AppendLine($"OS: {env.OsDescription} ({env.OsArchitecture})");
            sb.AppendLine($".NET: {env.FrameworkDescription} ({env.ProcessArchitecture})");
            sb.AppendLine($"RemoteSession (RDP): {(env.IsRemoteSession ? "Yes" : "No")}");
            sb.AppendLine($"DPI: {env.DpiText}");
            sb.AppendLine(env.DisplayAdapters.Count > 0
                ? $"DisplayAdapters: {string.Join("; ", env.DisplayAdapters)}"
                : "DisplayAdapters: (unavailable)");
            sb.AppendLine();

            sb.AppendLine("[Viewer]");
            sb.AppendLine($"InitializationState: {input.InitializationState}");
            if (input.InitializationError != null)
            {
                sb.AppendLine($"InitializationError.Message: {SanitizeSensitivePaths(input.InitializationError.Message)}");
                if (!string.IsNullOrWhiteSpace(input.InitializationError.Details))
                    sb.AppendLine($"InitializationError.Details: {SanitizeSensitivePaths(input.InitializationError.Details)}");
                if (input.InitializationError.Exception != null)
                {
                    var ex = input.InitializationError.Exception;
                    sb.AppendLine($"InitializationError.Exception: {ex.GetType().FullName}: {SanitizeSensitivePaths(ex.Message)}");
                }
            }
            sb.AppendLine($"ActiveLayout: {(string.IsNullOrWhiteSpace(input.ActiveLayoutName) ? "(none)" : input.ActiveLayoutName)} (total: {input.LayoutCount})");
            sb.AppendLine($"VisualStyle: {input.VisualStyle}");
            sb.AppendLine($"Projection: {(input.IsOrtho ? "Ortho" : "Perspective")}");
            sb.AppendLine($"ShowGrid: {input.ShowGrid}");
            sb.AppendLine($"RenderOnDemand: {input.RenderOnDemand}");
            sb.AppendLine($"IsInViewport: {input.IsInViewport}");
            sb.AppendLine($"LayerCount: {input.LayerCount}");
            sb.AppendLine();

            sb.AppendLine("[LastLoad]");
            if (input.LoadResult == null)
            {
                sb.AppendLine("Status: (no file loaded)");
            }
            else
            {
                var load = input.LoadResult;
                string safeFileName = string.IsNullOrWhiteSpace(input.FileName)
                    ? "(unknown)"
                    : GetSafeFileName(input.FileName);
                sb.AppendLine($"File: {safeFileName}");
                sb.AppendLine($"Status: {load.Status}");
                sb.AppendLine($"ErrorCode: {load.ErrorCode}");
                if (input.LoadDuration.HasValue)
                    sb.AppendLine($"DurationMs: {input.LoadDuration.Value.TotalMilliseconds:0.0}");
                sb.AppendLine($"Entities: loaded={load.LoadedEntityCount}, skipped={load.SkippedEntityCount}");
                if (!string.IsNullOrWhiteSpace(load.ErrorMessage))
                    sb.AppendLine($"ErrorMessage: {SanitizeSensitivePaths(load.ErrorMessage)}");

                if (input.EntitySummaries.Count > 0)
                {
                    var typeGroups = input.EntitySummaries
                        .GroupBy(s => string.IsNullOrWhiteSpace(s.EntityType) ? "(unknown)" : s.EntityType!)
                        .Select(g => new
                        {
                            Type = g.Key,
                            Loaded = g.Count(s => s.HasGeometry),
                            Skipped = g.Count(s => !s.HasGeometry),
                            Total = g.Count()
                        })
                        .OrderByDescending(g => g.Total)
                        .ThenBy(g => g.Type, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    sb.AppendLine("EntityTypes:");
                    foreach (var row in typeGroups.Take(MaxEntityTypeRows))
                    {
                        sb.AppendLine($"  - {row.Type}: total={row.Total} (loaded={row.Loaded}, skipped={row.Skipped})");
                    }
                    if (typeGroups.Count > MaxEntityTypeRows)
                        sb.AppendLine($"  ... +{typeGroups.Count - MaxEntityTypeRows} more");
                }

                sb.AppendLine($"Issues: {load.Issues.Count}");
                if (load.Issues.Count > 0)
                {
                    foreach (var issue in load.Issues.Take(MaxIssueRows))
                    {
                        string entityType = string.IsNullOrWhiteSpace(issue.EntityType) ? "—" : issue.EntityType;
                        string handlePart = string.IsNullOrWhiteSpace(issue.EntityHandle) ? string.Empty : $" (#{issue.EntityHandle})";
                        sb.AppendLine($"  - [{issue.Kind}] {entityType}{handlePart}: {SanitizeSensitivePaths(issue.Message)}");
                    }
                    if (load.Issues.Count > MaxIssueRows)
                        sb.AppendLine($"  ... ({load.Issues.Count - MaxIssueRows} more issues omitted)");
                }
            }

            if (input.RecentLogs.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("[RecentLogs]");
                int skip = Math.Max(0, input.RecentLogs.Count - MaxRecentLogRows);
                for (int i = skip; i < input.RecentLogs.Count; i++)
                {
                    var entry = input.RecentLogs[i];
                    string exPart = entry.Exception != null ? $" [{entry.Exception.GetType().Name}]" : string.Empty;
                    sb.AppendLine($"  - [{entry.Level}] [{entry.Category}] {SanitizeSensitivePaths(entry.Message)}{exPart}");
                }
            }

            return sb.ToString().TrimEnd();
        }

        private static string GetSafeFileName(string value)
        {
            string trimmed = value.Trim();
            int lastSep = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
            return lastSep >= 0 && lastSep < trimmed.Length - 1
                ? trimmed[(lastSep + 1)..]
                : (Path.GetFileName(trimmed) is { Length: > 0 } name ? name : trimmed);
        }

        private static string RedactUnquotedMatch(string raw)
        {
            int end = raw.Length;
            while (end > 0 && Array.IndexOf(TrailingPunctuation, raw[end - 1]) >= 0)
                end--;

            string path = raw[..end];
            string suffix = raw[end..];
            return RedactSinglePath(path) + suffix;
        }

        private static string RedactSinglePath(string path)
        {
            bool isUnc = path.StartsWith(@"\\", StringComparison.Ordinal);
            char sep = path.Contains('/') && !path.Contains('\\') ? '/' : '\\';
            string prefix = isUnc ? "<unc>" : "<path>";

            if (path.EndsWith('\\') || path.EndsWith('/'))
                return $"{prefix}{sep}";

            int lastSep = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/'));
            if (lastSep < 0 || lastSep >= path.Length - 1)
                return $"{prefix}{sep}";

            string fileName = path[(lastSep + 1)..];
            return $"{prefix}{sep}{fileName}";
        }

        private static IReadOnlyList<string> EnumerateDisplayAdapters()
        {
            var adapters = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                for (uint i = 0; i < 16; i++)
                {
                    var device = new DISPLAY_DEVICE
                    {
                        cb = Marshal.SizeOf<DISPLAY_DEVICE>()
                    };
                    if (!EnumDisplayDevices(null, i, ref device, 0))
                        break;

                    string name = device.DeviceString?.Trim() ?? string.Empty;
                    if (name.Length > 0 && seen.Add(name))
                        adapters.Add(name);
                }
            }
            catch
            {
                // Return whatever adapters were discovered without throwing.
            }
            return adapters;
        }

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumDisplayDevices(
            string? lpDevice,
            uint iDevNum,
            ref DISPLAY_DEVICE lpDisplayDevice,
            uint dwFlags);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DISPLAY_DEVICE
        {
            public int cb;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string DeviceName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceString;
            public uint StateFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceID;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string DeviceKey;
        }
    }
}
