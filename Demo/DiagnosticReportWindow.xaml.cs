// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace Demo
{
    public partial class DiagnosticReportWindow : Window
    {
        private static readonly Brush SuccessBrush = new SolidColorBrush(Color.FromRgb(0x1B, 0x5E, 0x20));
        private static readonly Brush ErrorBrush = new SolidColorBrush(Color.FromRgb(0xB0, 0x00, 0x20));
        private static readonly Brush NeutralBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55));

        private readonly string _initialReport;

        public DiagnosticReportWindow(string initialReport)
        {
            InitializeComponent();
            _initialReport = initialReport ?? string.Empty;
            ReportTextBox.Text = _initialReport;
        }

        public string ReportText
        {
            get => ReportTextBox.Text;
            set => ReportTextBox.Text = value ?? string.Empty;
        }

        public void ResetReport()
        {
            ReportTextBox.Text = _initialReport;
            FeedbackText.Foreground = NeutralBrush;
            FeedbackText.Text = "已恢复原始诊断报告";
        }

        private void Reset_Click(object sender, RoutedEventArgs e) => ResetReport();

        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(ReportTextBox.Text);
                FeedbackText.Foreground = SuccessBrush;
                FeedbackText.Text = "已复制到剪贴板，可直接粘贴到 GitHub Issue。";
            }
            catch (ExternalException ex)
            {
                FeedbackText.Foreground = ErrorBrush;
                FeedbackText.Text = $"无法访问剪贴板：{ex.Message}";
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}
