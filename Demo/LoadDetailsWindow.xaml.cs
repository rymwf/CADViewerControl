// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using CadViewer3D;

namespace Demo
{
    public partial class LoadDetailsWindow : Window
    {
        private readonly Action<Window>? _onCopyDiagnosticReport;

        public LoadDetailsWindow(
            string? fileName,
            int layerCount,
            DxfLoadResult result,
            IReadOnlyList<ViewerEntitySummary> summaries,
            Action<Window>? onCopyDiagnosticReport = null)
        {
            InitializeComponent();
            _onCopyDiagnosticReport = onCopyDiagnosticReport;
            CopyDiagnosticReportButton.Visibility = onCopyDiagnosticReport != null
                ? Visibility.Visible
                : Visibility.Collapsed;
            DataContext = LoadDetailsViewModel.From(fileName, layerCount, result, summaries);
        }

        private void CopyDiagnosticReport_Click(object sender, RoutedEventArgs e) => _onCopyDiagnosticReport?.Invoke(this);

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }

    public sealed class LoadDetailsViewModel
    {
        public string WindowTitle { get; init; } = "加载详情";
        public string SummaryText { get; init; } = string.Empty;
        public string StatusText { get; init; } = string.Empty;
        public string? ErrorMessage { get; init; }
        public Visibility ErrorVisibility { get; init; } = Visibility.Collapsed;
        public IReadOnlyList<EntityTypeStatRow> EntityTypeStats { get; init; } = [];
        public IReadOnlyList<LoadIssueRow> Issues { get; init; } = [];

        public static LoadDetailsViewModel From(
            string? fileName,
            int layerCount,
            DxfLoadResult result,
            IReadOnlyList<ViewerEntitySummary> summaries)
        {
            var title = string.IsNullOrWhiteSpace(fileName)
                ? "加载详情"
                : $"加载详情 — {fileName}";

            var status = result.Status switch
            {
                DxfLoadStatus.Success => "状态：加载成功",
                DxfLoadStatus.PartialSuccess => $"状态：部分成功（问题 {result.Issues.Count}）",
                DxfLoadStatus.Failed => "状态：加载失败",
                _ => "状态：未知"
            };

            var typeStats = summaries
                .GroupBy(s => string.IsNullOrWhiteSpace(s.EntityType) ? "—" : s.EntityType!)
                .Select(g =>
                {
                    int loaded = g.Count(s => s.HasGeometry);
                    int skipped = g.Count() - loaded;
                    return new EntityTypeStatRow(g.Key, loaded, skipped, g.Count());
                })
                .OrderByDescending(row => row.TotalCount)
                .ThenBy(row => row.EntityType, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var rows = new List<LoadIssueRow>(result.Issues.Count);
            foreach (var issue in result.Issues)
            {
                rows.Add(new LoadIssueRow(
                    string.IsNullOrWhiteSpace(issue.EntityType) ? "—" : issue.EntityType,
                    string.IsNullOrWhiteSpace(issue.EntityHandle) ? "—" : issue.EntityHandle!,
                    FormatKind(issue.Kind),
                    issue.Message));
            }

            bool hasError = !string.IsNullOrWhiteSpace(result.ErrorMessage);
            return new LoadDetailsViewModel
            {
                WindowTitle = title,
                SummaryText =
                    $"图层 {layerCount} · 实体 {result.LoadedEntityCount} / 跳过 {result.SkippedEntityCount}",
                StatusText = status,
                ErrorMessage = hasError ? $"错误：{result.ErrorMessage}" : null,
                ErrorVisibility = hasError ? Visibility.Visible : Visibility.Collapsed,
                EntityTypeStats = typeStats,
                Issues = rows
            };
        }

        private static string FormatKind(DxfLoadIssueKind kind) => kind switch
        {
            DxfLoadIssueKind.UnsupportedEntity => "不支持",
            DxfLoadIssueKind.ConversionFailed => "转换失败",
            DxfLoadIssueKind.MissingExternalResource => "缺少外部资源",
            DxfLoadIssueKind.StyleDegraded => "样式降级",
            _ => kind.ToString()
        };
    }

    public sealed record EntityTypeStatRow(
        string EntityType,
        int LoadedCount,
        int SkippedCount,
        int TotalCount);

    public sealed record LoadIssueRow(
        string EntityType,
        string Handle,
        string Kind,
        string Message);
}
