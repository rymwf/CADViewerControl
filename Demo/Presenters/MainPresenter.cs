// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CadViewer3D;
using Demo.Diagnostics;
using Microsoft.Win32;

namespace Demo.Presenters
{
    public sealed class MainPresenter : INotifyPropertyChanged, IDisposable
    {
        public const string StyleTwoDWireframe = "二维线框";
        public const string StyleWireframe = "线框";
        public const string StyleHidden = "隐藏";
        public const string StyleRealistic = "真实";
        public const string StyleConceptual = "概念";
        public const string StyleShaded = "着色";
        public const string StyleShadedWithEdges = "带边着色";
        public const string StyleGrayscale = "灰度";
        public const string StyleSketchy = "勾画";
        public const string StyleXRay = "X 射线";
        public const string UnspecifiedLayerLabel = "(未指定图层)";

        private const int MaxRecentDiagnosticLogs = 50;

        private readonly CADViewerControl _viewer;
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private readonly Stopwatch _loadTimer = new();
        private readonly List<ViewerLogEntry> _recentDiagnosticLogs = new();
        private TimeSpan? _lastLoadDuration;
        private DxfLoadResult? _lastSeenLoadResult;
        private string? _activeFilePath;
        private bool _disposed;
        private Visibility _exitViewportButtonVisibility = Visibility.Collapsed;
        private int _frameCount;
        private long _lastFpsSampleMs;
        private int _fps;
        private string _windowTitle = "DXF 三维查看器";
        private string _fileNameText = "未打开文件";
        private string _projectionText = "正交";
        private string _loadStatusText = "就绪";
        private Visibility _loadProgressVisibility = Visibility.Collapsed;
        private bool _loadProgressIsIndeterminate = true;
        private double _loadProgressValue;
        private string _entityStatsText = "图层 — · 实体 —";
        private string _fpsText = "FPS: 0";
        private string _gridSpacingText = string.Empty;
        private bool _showGrid = true;
        private bool _isOrtho = true;
        private GridSpacingInfo? _lastDisplayedGridSpacing;
        private bool? _lastDisplayedGridVisibility;
        private string _selectedVisualStyleOption = StyleTwoDWireframe;
        private string _selectedLayoutOption = "Model";
        private readonly List<EntityLayerNode> _allEntityLayers = new();
        private string _entitySearchText = string.Empty;
        private string _entitySearchSummaryText = string.Empty;
        private Visibility _clearEntitySearchVisibility = Visibility.Collapsed;
        private Visibility _entitySearchEmptyVisibility = Visibility.Collapsed;
        private int _totalEntityCount;
        private ViewerEntityDetails? _selectedEntityDetails;
        private bool _syncingTreeSelection;
        private string _selectedEntityTypeText = string.Empty;
        private string _selectedEntityHandleText = string.Empty;
        private string _selectedEntityLayerText = string.Empty;
        private string _selectedEntityBoundsText = string.Empty;

        public MainPresenter(CADViewerControl viewer)
        {
            _viewer = viewer;
            VisualStyleOptions = new ObservableCollection<string>
            {
                StyleTwoDWireframe,
                StyleWireframe,
                StyleHidden,
                StyleRealistic,
                StyleConceptual,
                StyleShaded,
                StyleShadedWithEdges,
                StyleGrayscale,
                StyleSketchy,
                StyleXRay,
            };
            LayoutOptions = new ObservableCollection<string> { "Model" };
            _showGrid = viewer.ShowGrid;
            _isOrtho = viewer.IsOrtho;
            _selectedVisualStyleOption = ToStyleOption(viewer.VisualStyle);
            EntityTree = new ObservableCollection<EntityLayerNode>();
            _viewer.SelectionChanged += OnViewerSelectionChanged;
            _viewer.ActiveLayoutChanged += OnViewerLayoutChanged;
            _viewer.LayerVisibilityChanged += OnViewerLayerVisibilityChanged;
            _viewer.ActiveViewportChanged += OnViewerActiveViewportChanged;
            _viewer.LoadProgressChanged += OnViewerLoadProgressChanged;
            _viewer.LoadCompleted += OnViewerLoadCompleted;
            _viewer.ProjectionChanged += OnViewerProjectionChanged;
            _viewer.GridSpacingChanged += OnViewerGridSpacingChanged;
            _viewer.ShowGridChanged += OnViewerShowGridChanged;
            _viewer.VisualStyleChanged += OnViewerVisualStyleChanged;
            _viewer.DiagnosticLogReceived += OnViewerDiagnosticLogReceived;
            UpdateProjectionText();
            UpdateGridSpacingText();
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _viewer.SelectionChanged -= OnViewerSelectionChanged;
            _viewer.ActiveLayoutChanged -= OnViewerLayoutChanged;
            _viewer.LayerVisibilityChanged -= OnViewerLayerVisibilityChanged;
            _viewer.ActiveViewportChanged -= OnViewerActiveViewportChanged;
            _viewer.LoadProgressChanged -= OnViewerLoadProgressChanged;
            _viewer.LoadCompleted -= OnViewerLoadCompleted;
            _viewer.ProjectionChanged -= OnViewerProjectionChanged;
            _viewer.GridSpacingChanged -= OnViewerGridSpacingChanged;
            _viewer.ShowGridChanged -= OnViewerShowGridChanged;
            _viewer.VisualStyleChanged -= OnViewerVisualStyleChanged;
            _viewer.DiagnosticLogReceived -= OnViewerDiagnosticLogReceived;
        }

        public ObservableCollection<string> VisualStyleOptions { get; }

        public ObservableCollection<string> LayoutOptions { get; }

        public string SelectedLayoutOption
        {
            get => _selectedLayoutOption;
            set
            {
                if (string.IsNullOrWhiteSpace(value) || !_viewer.SetActiveLayout(value))
                    return;
                SetField(ref _selectedLayoutOption, value);
            }
        }

        public ObservableCollection<EntityLayerNode> EntityTree { get; }

        public string EntitySearchText
        {
            get => _entitySearchText;
            set
            {
                var normalized = value ?? string.Empty;
                if (!SetField(ref _entitySearchText, normalized))
                    return;
                ClearEntitySearchVisibility = string.IsNullOrEmpty(normalized)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                ApplyEntitySearchFilter();
            }
        }

        public string EntitySearchSummaryText
        {
            get => _entitySearchSummaryText;
            private set => SetField(ref _entitySearchSummaryText, value);
        }

        public Visibility ClearEntitySearchVisibility
        {
            get => _clearEntitySearchVisibility;
            private set => SetField(ref _clearEntitySearchVisibility, value);
        }

        public Visibility EntitySearchEmptyVisibility
        {
            get => _entitySearchEmptyVisibility;
            private set => SetField(ref _entitySearchEmptyVisibility, value);
        }

        public ViewerEntityDetails? SelectedEntityDetails
        {
            get => _selectedEntityDetails;
            private set
            {
                if (ReferenceEquals(_selectedEntityDetails, value))
                    return;
                _selectedEntityDetails = value;
                OnPropertyChanged();
            }
        }

        public string SelectedEntityTypeText
        {
            get => _selectedEntityTypeText;
            private set => SetField(ref _selectedEntityTypeText, value);
        }

        public string SelectedEntityHandleText
        {
            get => _selectedEntityHandleText;
            private set => SetField(ref _selectedEntityHandleText, value);
        }

        public string SelectedEntityLayerText
        {
            get => _selectedEntityLayerText;
            private set => SetField(ref _selectedEntityLayerText, value);
        }

        public string SelectedEntityBoundsText
        {
            get => _selectedEntityBoundsText;
            private set => SetField(ref _selectedEntityBoundsText, value);
        }

        public string SelectedVisualStyleOption
        {
            get => _selectedVisualStyleOption;
            set
            {
                var option = !string.IsNullOrEmpty(value) && VisualStyleOptions.Contains(value)
                    ? value
                    : StyleTwoDWireframe;
                if (!SetField(ref _selectedVisualStyleOption, option))
                    return;
                _viewer.VisualStyle = FromStyleOption(option);
            }
        }

        public string WindowTitle
        {
            get => _windowTitle;
            private set => SetField(ref _windowTitle, value);
        }

        public string FileNameText
        {
            get => _fileNameText;
            private set => SetField(ref _fileNameText, value);
        }

        public string ProjectionText
        {
            get => _projectionText;
            private set => SetField(ref _projectionText, value);
        }

        public string LoadStatusText
        {
            get => _loadStatusText;
            private set => SetField(ref _loadStatusText, value);
        }

        public Visibility LoadProgressVisibility
        {
            get => _loadProgressVisibility;
            private set => SetField(ref _loadProgressVisibility, value);
        }

        public bool LoadProgressIsIndeterminate
        {
            get => _loadProgressIsIndeterminate;
            private set => SetField(ref _loadProgressIsIndeterminate, value);
        }

        public double LoadProgressValue
        {
            get => _loadProgressValue;
            private set => SetField(ref _loadProgressValue, value);
        }

        public string EntityStatsText
        {
            get => _entityStatsText;
            private set => SetField(ref _entityStatsText, value);
        }

        public string FpsText
        {
            get => _fpsText;
            private set => SetField(ref _fpsText, value);
        }

        public string GridSpacingText
        {
            get => _gridSpacingText;
            private set => SetField(ref _gridSpacingText, value);
        }

        public Visibility ExitViewportButtonVisibility
        {
            get => _exitViewportButtonVisibility;
            private set => SetField(ref _exitViewportButtonVisibility, value);
        }

        public void ExitViewport() => _viewer.ExitActiveViewport();

        public bool ShowGrid
        {
            get => _showGrid;
            set
            {
                if (!SetField(ref _showGrid, value))
                    return;
                _viewer.ShowGrid = value;
            }
        }

        public bool IsOrtho
        {
            get => _isOrtho;
            set
            {
                if (_isOrtho == value)
                    return;
                _viewer.IsOrtho = value;
                _isOrtho = _viewer.IsOrtho;
                OnPropertyChanged();
                UpdateProjectionText();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public void OpenFile()
        {
            var dialog = new OpenFileDialog
            {
                Filter = "DXF 文件 (*.dxf)|*.dxf|所有文件 (*.*)|*.*",
                Title = "打开 DXF 文件"
            };

            if (dialog.ShowDialog() != true)
                return;

            _ = LoadPathAsync(dialog.FileName);
        }

        public void FitContent() => _viewer.CenterAndFitContent();

        public void ResetView() => _viewer.ResetView();

        public void ZoomIn() => _viewer.ZoomIn();

        public void ZoomOut() => _viewer.ZoomOut();

        public void ToggleProjection()
        {
            _viewer.ToggleProjection();
            SyncProjectionFromViewer();
        }

        public void OnRenderTick(TimeSpan _)
        {
            _frameCount++;
            long now = _stopwatch.ElapsedMilliseconds;
            long elapsed = now - _lastFpsSampleMs;
            if (elapsed >= 1000)
            {
                _fps = (int)(_frameCount * 1000.0 / elapsed);
                _frameCount = 0;
                _lastFpsSampleMs = now;
                FpsText = $"FPS: {_fps}";
            }

            // State updates are event-driven; OnRenderTick only samples FPS.
        }

        public void ShowShortcutsHelp()
        {
            MessageBox.Show(
                "打开文件：菜单/工具栏「打开」，或将 .dxf 拖入视口\n" +
                "Space：正交 / 透视切换\n" +
                "滚轮：缩放\n" +
                "正交模式：中键拖动平移，左键单击选择\n" +
                "透视模式：左键拖动旋转，中键/右键拖动平移，左键单击选择\n" +
                "Esc：退出图纸空间激活视口\n" +
                "工具栏样式：二维线框 / 线框 / 隐藏 / 真实 / 概念 / 着色 / 带边着色 / 灰度 / 勾画 / X 射线\n" +
                "Ctrl+F：搜索左侧实体\n" +
                "左侧实体树：按图层浏览，选中实体可缩放至\n" +
                "左侧眼睛：切换图层/实体可见性\n" +
                "数字键 0 / 1–9：默认关闭，可通过 InteractionOptions.EnableLayerHotkeys 启用\n" +
                "适应：全部内容\n" +
                "加载详情：视图菜单或点击状态栏统计/状态",
                "快捷键说明",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        public void ShowLoadDetails(Window? owner = null)
        {
            var result = _viewer.LastDxfLoadResult;
            if (result == null)
            {
                MessageBox.Show(
                    owner,
                    "尚未加载文件。",
                    "加载详情",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var fileName = string.IsNullOrEmpty(_viewer.LastLoadedPath)
                ? FileNameText
                : Path.GetFileName(_viewer.LastLoadedPath);
            var dialog = new LoadDetailsWindow(
                fileName,
                _viewer.GetLayerCount(),
                result,
                _viewer.GetEntitySummaries(),
                w => ShowDiagnosticReport(w))
            {
                Owner = owner ?? Application.Current?.MainWindow
            };
            dialog.ShowDialog();
        }

        public void ShowContactInfo(Window? owner = null)
        {
            MessageBox.Show(
                owner ?? Application.Current?.MainWindow,
                "GitHub Issues：https://github.com/rymwf/CADViewerControl/issues\n" +
                "邮箱：yangzs8888@hotmail.com\n" +
                "微信：dongzhen_123（添加好友请备注 CADViewerControl）\n\n" +
                "欢迎用于：\n" +
                "• 图纸显示异常或 OpenGL 兼容问题反馈\n" +
                "• 涉密 DXF 图纸私下排查（仅本地调试，排查后删除）\n" +
                "• 闭源集成与商业授权咨询",
                "联系与反馈",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        public void ShowDiagnosticReport(Window? owner = null)
        {
            var targetOwner = owner ?? Application.Current?.MainWindow;
            string report = BuildDiagnosticReport(targetOwner);
            var dialog = new DiagnosticReportWindow(report)
            {
                Owner = targetOwner
            };
            dialog.ShowDialog();
        }

        public string BuildDiagnosticReport(Visual? dpiSource = null)
        {
            var result = _lastSeenLoadResult ?? _viewer.LastDxfLoadResult;
            var fileName = !string.IsNullOrEmpty(_viewer.LastLoadedPath)
                ? Path.GetFileName(_viewer.LastLoadedPath)
                : (!string.IsNullOrEmpty(_activeFilePath) ? Path.GetFileName(_activeFilePath) : null);

            var environment = DiagnosticReportBuilder.CaptureEnvironment(
                dpiSource ?? Application.Current?.MainWindow,
                _viewer.PdfUnderlayRenderer);

            return DiagnosticReportBuilder.Build(new DiagnosticReportInput(
                Environment: environment,
                InitializationState: _viewer.InitializationState,
                InitializationError: _viewer.InitializationError,
                ActiveLayoutName: _viewer.ActiveLayoutName,
                LayoutCount: _viewer.LayoutNames.Count,
                VisualStyle: _viewer.VisualStyle,
                IsOrtho: _viewer.IsOrtho,
                ShowGrid: _viewer.ShowGrid,
                RenderOnDemand: _viewer.RenderOnDemand,
                IsInViewport: _viewer.IsInViewport,
                LayerCount: _viewer.GetLayerCount(),
                FileName: fileName,
                LoadResult: result,
                LoadDuration: _lastLoadDuration,
                EntitySummaries: _viewer.GetEntitySummaries(),
                RecentLogs: _recentDiagnosticLogs));
        }

        public void CopyDiagnosticReport(Window? owner = null)
        {
            var targetOwner = owner ?? Application.Current?.MainWindow;
            string report = BuildDiagnosticReport(targetOwner);
            try
            {
                Clipboard.SetText(report);
                MessageBox.Show(
                    targetOwner,
                    "已复制诊断报告到剪贴板（已自动隐藏本地目录路径），可直接粘贴到 GitHub Issue。",
                    "复制诊断报告",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (ExternalException ex)
            {
                MessageBox.Show(
                    targetOwner,
                    $"无法访问剪贴板：{ex.Message}",
                    "复制诊断报告",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        public void ClearEntitySearch() => EntitySearchText = string.Empty;

        public bool SelectNextSearchMatch(bool backwards = false)
        {
            var matches = new List<EntityItemNode>();
            foreach (var layer in EntityTree)
            {
                foreach (var item in layer.Children)
                {
                    if (item.HasGeometry)
                        matches.Add(item);
                }
            }

            if (matches.Count == 0)
                return false;

            int? currentId = _viewer.SelectedEntity?.Id;
            int currentIndex = currentId.HasValue
                ? matches.FindIndex(item => item.Id == currentId.Value)
                : -1;
            int targetIndex = currentIndex < 0
                ? (backwards ? matches.Count - 1 : 0)
                : (currentIndex + (backwards ? -1 : 1) + matches.Count) % matches.Count;

            var target = matches[targetIndex];
            _viewer.SelectActiveLayoutEntity(target.Id);
            _viewer.CenterAndFitActiveLayoutEntity(target.Id);
            SyncTreeSelection(target.Id);
            return true;
        }

        public void OnEntityTreeSelectionChanged(object? selected)
        {
            if (_syncingTreeSelection)
                return;

            if (selected is EntityItemNode item && item.HasGeometry)
            {
                _viewer.SelectActiveLayoutEntity(item.Id);
                _viewer.CenterAndFitActiveLayoutEntity(item.Id);
                SyncTreeSelection(item.Id);
                return;
            }

            _viewer.ClearEntitySelection();
            SyncTreeSelection(null);
        }

        public void OnLayerEyeToggled(EntityLayerNode node, bool isVisible)
        {
            if (!node.CanToggleVisibility)
            {
                node.IsVisible = true;
                return;
            }

            // Virtual group: no Scene layer named "(未指定图层)", toggle child entities instead.
            if (node.Name == UnspecifiedLayerLabel)
            {
                foreach (var child in node.Children)
                {
                    if (!child.CanToggleVisibility)
                        continue;
                    if (_viewer.SetActiveLayoutEntityVisibility(child.Id, isVisible))
                        child.IsVisible = isVisible;
                }

                node.IsVisible = isVisible;
                return;
            }

            _viewer.SetActiveLayoutLayerVisibility(node.Name, isVisible);
            node.IsVisible = isVisible;
            // Visual cascade only: keep entity.Visible; restore when layer is shown again.
            var sourceLayer = _allEntityLayers.FirstOrDefault(layer => layer.Name == node.Name);
            if (sourceLayer != null && !ReferenceEquals(sourceLayer, node))
            {
                sourceLayer.IsVisible = isVisible;
                ApplyLayerChildrenEyeVisual(sourceLayer, isVisible);
            }
            else
            {
                ApplyLayerChildrenEyeVisual(node, isVisible);
            }
        }

        public void OnEntityEyeToggled(EntityItemNode node, bool isVisible)
        {
            if (!node.CanToggleVisibility)
            {
                node.IsVisible = EffectiveEntityEyeVisible(node);
                return;
            }

            var parent = FindParentLayer(node);
            // Real layer off: child eyes are visually cascaded shut; ignore clicks so we don't
            // silently flip entity.Visible underneath a closed parent.
            if (parent != null && parent.Name != UnspecifiedLayerLabel && !parent.IsVisible)
            {
                node.IsVisible = false;
                return;
            }

            if (!_viewer.SetActiveLayoutEntityVisibility(node.Id, isVisible))
            {
                node.IsVisible = EffectiveEntityEyeVisible(node);
                return;
            }

            node.IsVisible = isVisible;
            if (parent?.Name == UnspecifiedLayerLabel)
                SyncUnspecifiedLayerEyeFromChildren();
        }

        private async Task LoadPathAsync(string path)
        {
            _loadTimer.Restart();
            try
            {
                await _viewer.LoadDxfAsync(path).ConfigureAwait(true);
                _viewer.Focus();
            }
            catch (Exception ex)
            {
                if (_loadTimer.IsRunning)
                {
                    _loadTimer.Stop();
                    _lastLoadDuration = _loadTimer.Elapsed;
                }
                LoadProgressVisibility = Visibility.Collapsed;
                LoadProgressIsIndeterminate = false;
                LoadStatusText = $"加载失败：{ex.Message}";
            }
        }

        private void OnViewerLayoutChanged(object? sender, EventArgs e)
        {
            SyncLayoutOptions();
            ExitViewportButtonVisibility = _viewer.IsInViewport ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnViewerLayerVisibilityChanged(object? sender, EventArgs e) => SyncEntityTreeLayerVisibility();

        private void OnViewerActiveViewportChanged(object? sender, EventArgs e) =>
            ExitViewportButtonVisibility = _viewer.IsInViewport ? Visibility.Visible : Visibility.Collapsed;

        private void OnViewerProjectionChanged(object? sender, EventArgs e) => SyncProjectionFromViewer();

        private void OnViewerGridSpacingChanged(object? sender, EventArgs e) => UpdateGridSpacingText();

        private void OnViewerShowGridChanged(object? sender, EventArgs e)
        {
            var show = _viewer.ShowGrid;
            if (_showGrid != show)
            {
                _showGrid = show;
                OnPropertyChanged(nameof(ShowGrid));
            }
            UpdateGridSpacingText();
        }

        private void OnViewerVisualStyleChanged(object? sender, EventArgs e)
        {
            var option = ToStyleOption(_viewer.VisualStyle);
            if (_selectedVisualStyleOption != option)
            {
                _selectedVisualStyleOption = option;
                OnPropertyChanged(nameof(SelectedVisualStyleOption));
            }
        }

        private void OnViewerDiagnosticLogReceived(object? sender, ViewerLogEntry entry)
        {
            if (_recentDiagnosticLogs.Count >= MaxRecentDiagnosticLogs)
                _recentDiagnosticLogs.RemoveAt(0);
            _recentDiagnosticLogs.Add(entry);
        }

        private void OnViewerLoadProgressChanged(object? sender, DxfLoadProgressEventArgs e)
        {
            if (!_loadTimer.IsRunning)
                _loadTimer.Restart();
            LoadProgressVisibility = Visibility.Visible;
            LoadProgressIsIndeterminate = e.IsIndeterminate;
            LoadProgressValue = e.Percentage;
            LoadStatusText = e.Stage switch
            {
                DxfLoadProgressStage.ReadingFile => "正在读取 DXF…",
                DxfLoadProgressStage.ConvertingEntities => e.TotalEntities > 0
                    ? $"正在转换{GetLoadContextLabel(e.Context)} {e.CurrentEntity:N0}/{e.TotalEntities:N0}"
                    : $"正在转换{GetLoadContextLabel(e.Context)}…",
                DxfLoadProgressStage.FinalizingScene => $"正在整理{GetLoadContextLabel(e.Context)}…",
                DxfLoadProgressStage.UploadingToGpu => "正在上传场景至 GPU…",
                _ => "正在加载…"
            };
        }

        private static string GetLoadContextLabel(string context) =>
            string.Equals(context, "Model", StringComparison.Ordinal)
                ? "模型空间"
                : $"布局 {context}";

        private void OnViewerLoadCompleted(object? sender, DxfLoadCompletedEventArgs e)
        {
            if (_loadTimer.IsRunning)
            {
                _loadTimer.Stop();
                _lastLoadDuration = _loadTimer.Elapsed;
            }
            _lastSeenLoadResult = e.Result;
            if (e.Result.IsSuccess)
            {
                _activeFilePath = e.FilePath;
                FileNameText = Path.GetFileName(e.FilePath);
                WindowTitle = $"DXF 三维查看器 — {FileNameText}";
            }
            else if (_viewer.GetLayerCount() == 0 && _activeFilePath == null)
            {
                FileNameText = "未打开文件";
                WindowTitle = "DXF 三维查看器";
            }
            LoadProgressVisibility = Visibility.Collapsed;
            LoadProgressIsIndeterminate = false;
            ApplyLoadResult(e.Result);
        }

        private void SyncLayoutOptions()
        {
            // Clearing the list drops the ComboBox selection even when the active name stays the same.
            var names = _viewer.LayoutNames;
            for (var i = 0; i < names.Count; i++)
            {
                if (i < LayoutOptions.Count && LayoutOptions[i] == names[i])
                    continue;

                var previousIndex = LayoutOptions.IndexOf(names[i]);
                if (previousIndex >= 0)
                    LayoutOptions.Move(previousIndex, i);
                else
                    LayoutOptions.Insert(i, names[i]);
            }
            while (LayoutOptions.Count > names.Count)
                LayoutOptions.RemoveAt(LayoutOptions.Count - 1);

            _selectedLayoutOption = _viewer.ActiveLayoutName;
            OnPropertyChanged(nameof(SelectedLayoutOption));
        }

        private static void ShowMissingExternalResourceWarning(DxfLoadResult result)
        {
            var issues = result.Issues
                .Where(issue => issue.Kind == DxfLoadIssueKind.MissingExternalResource)
                .ToArray();
            if (issues.Length == 0)
                return;

            var resourceGroups = issues
                .GroupBy(issue => issue.Message, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var lines = resourceGroups
                .Take(8)
                .Select(group => group.Count() > 1
                    ? $"• {group.Key}（涉及 {group.Count()} 个实体）"
                    : $"• {group.Key}")
                .ToList();
            if (resourceGroups.Length > lines.Count)
                lines.Add($"• 另有 {resourceGroups.Length - lines.Count} 项未列出");

            var message =
                "图纸已加载，但部分外部资源未找到，相关内容无法显示：\n\n" +
                string.Join(Environment.NewLine, lines) +
                "\n\n点击状态栏的加载状态可查看涉及的实体和完整问题列表。";
            Action showWarning = () =>
            {
                var owner = Application.Current?.MainWindow;
                if (owner == null)
                    MessageBox.Show(message, "缺少外部资源", MessageBoxButton.OK, MessageBoxImage.Warning);
                else
                    MessageBox.Show(owner, message, "缺少外部资源", MessageBoxButton.OK, MessageBoxImage.Warning);
            };

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null)
                showWarning();
            else
                dispatcher.BeginInvoke(DispatcherPriority.Background, showWarning);
        }

        private void ApplyLoadResult(DxfLoadResult result)
        {
            int layerCount = _viewer.GetLayerCount();
            EntityStatsText =
                $"图层 {layerCount} · 实体 {result.LoadedEntityCount} / 跳过 {result.SkippedEntityCount}";

            LoadStatusText = result.Status switch
            {
                DxfLoadStatus.Success => "加载成功",
                DxfLoadStatus.PartialSuccess => GetPartialSuccessStatus(result),
                DxfLoadStatus.Cancelled => "已取消加载",
                DxfLoadStatus.Superseded => "加载已被新请求取代",
                DxfLoadStatus.Failed => string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? "加载失败"
                    : $"加载失败：{result.ErrorMessage}",
                _ => "未知状态"
            };

            if (result.IsSuccess)
            {
                _selectedVisualStyleOption = ToStyleOption(_viewer.VisualStyle);
                OnPropertyChanged(nameof(SelectedVisualStyleOption));
                RefreshEntityTree();
            }
            else if (layerCount > 0)
            {
                // Keep the previous entity tree and layer visibility intact when a failed load left the current scene active.
            }
            else
            {
                ClearEntityTree();
            }
            SyncTreeSelection(_viewer.SelectedEntity?.Id);
            ShowMissingExternalResourceWarning(result);
        }

        private static string GetPartialSuccessStatus(DxfLoadResult result)
        {
            int missingResourceCount = result.Issues.Count(issue => issue.Kind == DxfLoadIssueKind.MissingExternalResource);
            return missingResourceCount > 0
                ? $"部分成功（缺少外部资源 {missingResourceCount} 项）"
                : $"部分成功（问题 {result.Issues.Count}）";
        }

        private void ClearEntityTree()
        {
            _allEntityLayers.Clear();
            _totalEntityCount = 0;
            _syncingTreeSelection = true;
            try
            {
                EntityTree.Clear();
            }
            finally
            {
                _syncingTreeSelection = false;
            }

            bool hasQuery = !string.IsNullOrWhiteSpace(_entitySearchText);
            EntitySearchSummaryText = hasQuery ? "无匹配实体" : string.Empty;
            EntitySearchEmptyVisibility = hasQuery ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RefreshEntityTree()
        {
            _allEntityLayers.Clear();

            var summaries = _viewer.GetActiveLayoutEntitySummaries();
            _totalEntityCount = summaries.Count;
            if (summaries.Count > 0)
            {
                var groups = summaries
                    .GroupBy(s => string.IsNullOrWhiteSpace(s.LayerName) ? UnspecifiedLayerLabel : s.LayerName!)
                    .OrderBy(g => g.Key == UnspecifiedLayerLabel ? 1 : 0)
                    .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

                foreach (var group in groups)
                {
                    bool isUnspecified = group.Key == UnspecifiedLayerLabel;
                    bool layerGateVisible = isUnspecified || _viewer.GetActiveLayoutLayerVisibility(group.Key);
                    var children = group
                        .OrderBy(s => s.Id)
                        .Select(summary => CreateEntityItemNode(summary, layerGateVisible))
                        .ToList();
                    bool canToggleLayer = !isUnspecified || children.Any(child => child.CanToggleVisibility);
                    bool layerVisible = isUnspecified
                        ? children.Where(child => child.CanToggleVisibility).All(child => child.IsVisible)
                        : layerGateVisible;

                    var layerNode = new EntityLayerNode(group.Key, canToggleLayer, layerVisible);
                    foreach (var child in children)
                        layerNode.Children.Add(child);
                    _allEntityLayers.Add(layerNode);
                }
            }

            ApplyEntitySearchFilter();
        }

        private void ApplyEntitySearchFilter()
        {
            var query = _entitySearchText.Trim();
            var tokens = query.Length == 0
                ? Array.Empty<string>()
                : query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

            _syncingTreeSelection = true;
            try
            {
                EntityTree.Clear();

                if (tokens.Length == 0)
                {
                    foreach (var layer in _allEntityLayers)
                        EntityTree.Add(layer);
                    EntitySearchSummaryText = string.Empty;
                    EntitySearchEmptyVisibility = Visibility.Collapsed;
                }
                else
                {
                    int matchedCount = 0;
                    foreach (var sourceLayer in _allEntityLayers)
                    {
                        var matchingChildren = sourceLayer.Children
                            .Where(child => MatchesAllTokens(sourceLayer.Name, child.DisplayName, tokens))
                            .ToList();
                        if (matchingChildren.Count == 0)
                            continue;

                        matchedCount += matchingChildren.Count;
                        bool isUnspecified = sourceLayer.Name == UnspecifiedLayerLabel;
                        bool canToggleLayer = isUnspecified
                            ? matchingChildren.Any(child => child.CanToggleVisibility)
                            : sourceLayer.CanToggleVisibility;
                        bool layerVisible = isUnspecified
                            ? matchingChildren.Where(child => child.CanToggleVisibility).All(child => child.IsVisible)
                            : sourceLayer.IsVisible;

                        var filteredLayer = new EntityLayerNode(
                            sourceLayer.Name,
                            canToggleLayer,
                            layerVisible,
                            totalChildCount: sourceLayer.Children.Count,
                            isExpanded: true);
                        foreach (var child in matchingChildren)
                            filteredLayer.Children.Add(child);
                        EntityTree.Add(filteredLayer);
                    }

                    EntitySearchSummaryText = matchedCount > 0
                        ? $"匹配 {matchedCount} / {_totalEntityCount}"
                        : "无匹配实体";
                    EntitySearchEmptyVisibility = matchedCount == 0
                        ? Visibility.Visible
                        : Visibility.Collapsed;
                }
            }
            finally
            {
                _syncingTreeSelection = false;
            }

            SyncTreeSelection(_viewer.SelectedEntity?.Id);
        }

        private static bool MatchesAllTokens(string layerName, string itemDisplayName, string[] tokens)
        {
            foreach (var token in tokens)
            {
                if (!layerName.Contains(token, StringComparison.OrdinalIgnoreCase) &&
                    !itemDisplayName.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        private void OnViewerSelectionChanged(object? sender, ViewerEntitySelectionChangedEventArgs e)
        {
            SelectedEntityDetails = e.CurrentEntity;
            SelectedEntityTypeText = e.CurrentEntity?.EntityType ?? string.Empty;
            SelectedEntityHandleText = e.CurrentEntity?.Handle is { Length: > 0 } handle ? $"#{handle}" : string.Empty;
            SelectedEntityLayerText = e.CurrentEntity?.LayerName ?? string.Empty;
            SelectedEntityBoundsText = e.CurrentEntity?.Bounds is { } bounds
                ? $"({bounds.MinX:G6}, {bounds.MinY:G6}, {bounds.MinZ:G6}) – ({bounds.MaxX:G6}, {bounds.MaxY:G6}, {bounds.MaxZ:G6})"
                : string.Empty;
            SyncTreeSelection(e.CurrentEntity?.Id);
        }

        private void SyncTreeSelection(int? selectedId)
        {
            _syncingTreeSelection = true;
            try
            {
                foreach (var layer in _allEntityLayers)
                    SyncLayerTreeSelection(layer, selectedId);

                foreach (var layer in EntityTree)
                {
                    if (!_allEntityLayers.Contains(layer))
                        SyncLayerTreeSelection(layer, selectedId);
                }
            }
            finally
            {
                _syncingTreeSelection = false;
            }
        }

        private static void SyncLayerTreeSelection(EntityLayerNode layer, int? selectedId)
        {
            layer.IsSelected = false;
            foreach (var item in layer.Children)
                item.IsSelected = item.Id == selectedId;
        }

        private EntityItemNode CreateEntityItemNode(ViewerEntitySummary summary, bool layerGateVisible)
        {
            var type = string.IsNullOrWhiteSpace(summary.EntityType) ? "Entity" : summary.EntityType;
            var handle = string.IsNullOrWhiteSpace(summary.Handle)
                ? $"#{summary.Id}"
                : $"#{summary.Handle}";
            var label = summary.HasGeometry
                ? $"{type}  {handle}"
                : $"{type}  {handle}（跳过）";
            bool isVisible = summary.HasGeometry
                && layerGateVisible
                && _viewer.GetActiveLayoutEntityVisibility(summary.Id);
            return new EntityItemNode(summary.Id, label, summary.HasGeometry, isVisible);
        }

        private void ApplyLayerChildrenEyeVisual(EntityLayerNode layerNode, bool layerVisible)
        {
            foreach (var child in layerNode.Children)
            {
                if (!child.CanToggleVisibility)
                    continue;

                child.IsVisible = layerVisible && _viewer.GetActiveLayoutEntityVisibility(child.Id);
            }
        }

        private EntityLayerNode? FindParentLayer(EntityItemNode item)
        {
            foreach (var layer in EntityTree)
            {
                if (layer.Children.Contains(item))
                    return layer;
            }

            return null;
        }

        /// <summary>
        /// Eye UI for an entity: AND of layer gate (real layers) and entity.Visible.
        /// </summary>
        private bool EffectiveEntityEyeVisible(EntityItemNode node)
        {
            if (!node.HasGeometry)
                return false;

            bool entityVisible = _viewer.GetActiveLayoutEntityVisibility(node.Id);
            var parent = FindParentLayer(node);
            if (parent == null || parent.Name == UnspecifiedLayerLabel)
                return entityVisible;

            return parent.IsVisible && entityVisible;
        }

        private void SyncUnspecifiedLayerEyeFromChildren()
        {
            SyncUnspecifiedLayerNode(EntityTree.FirstOrDefault(node => node.Name == UnspecifiedLayerLabel));
            var sourceUnspecified = _allEntityLayers.FirstOrDefault(node => node.Name == UnspecifiedLayerLabel);
            if (sourceUnspecified != null && !EntityTree.Contains(sourceUnspecified))
                SyncUnspecifiedLayerNode(sourceUnspecified);
        }

        private static void SyncUnspecifiedLayerNode(EntityLayerNode? unspecified)
        {
            if (unspecified == null || !unspecified.CanToggleVisibility)
                return;

            var toggleable = unspecified.Children.Where(child => child.CanToggleVisibility).ToArray();
            if (toggleable.Length == 0)
                return;

            unspecified.IsVisible = toggleable.All(child => child.IsVisible);
        }

        private void SyncEntityTreeLayerVisibility()
        {
            foreach (var layerNode in EntityTree)
                SyncLayerNodeVisibility(layerNode);

            foreach (var sourceLayer in _allEntityLayers)
            {
                if (!EntityTree.Contains(sourceLayer))
                    SyncLayerNodeVisibility(sourceLayer);
            }
        }

        private void SyncLayerNodeVisibility(EntityLayerNode layerNode)
        {
            if (!layerNode.CanToggleVisibility)
                return;

            if (layerNode.Name == UnspecifiedLayerLabel)
            {
                var toggleable = layerNode.Children.Where(child => child.CanToggleVisibility).ToArray();
                layerNode.IsVisible = toggleable.Length == 0 || toggleable.All(child => child.IsVisible);
                return;
            }

            bool layerVisible = _viewer.GetActiveLayoutLayerVisibility(layerNode.Name);
            if (layerNode.IsVisible == layerVisible)
                return;

            layerNode.IsVisible = layerVisible;
            ApplyLayerChildrenEyeVisual(layerNode, layerVisible);
        }

        private void SyncProjectionFromViewer()
        {
            bool ortho = _viewer.IsOrtho;
            if (_isOrtho == ortho)
                return;
            _isOrtho = ortho;
            OnPropertyChanged(nameof(IsOrtho));
            UpdateProjectionText();
        }

        private void UpdateProjectionText()
        {
            ProjectionText = _isOrtho ? "正交" : "透视";
        }

        private void UpdateGridSpacingText()
        {
            if (!_viewer.ShowGrid)
            {
                if (_lastDisplayedGridVisibility == false)
                    return;

                _lastDisplayedGridVisibility = false;
                _lastDisplayedGridSpacing = null;
                GridSpacingText = "网格关闭";
                return;
            }

            var spacing = _viewer.CurrentGridSpacing;
            if (_lastDisplayedGridVisibility == true && _lastDisplayedGridSpacing == spacing)
                return;

            _lastDisplayedGridVisibility = true;
            _lastDisplayedGridSpacing = spacing;
            var minor = spacing.MinorStep.ToString("G6", CultureInfo.CurrentCulture);
            var major = spacing.MajorStep.ToString("G6", CultureInfo.CurrentCulture);
            GridSpacingText = $"网格: {minor} / {major}";
        }

        private static string ToStyleOption(VisualStyle style) => style switch
        {
            VisualStyle.TwoDWireframe => StyleTwoDWireframe,
            VisualStyle.Wireframe => StyleWireframe,
            VisualStyle.Hidden => StyleHidden,
            VisualStyle.Realistic => StyleRealistic,
            VisualStyle.Conceptual => StyleConceptual,
            VisualStyle.ShadedWithEdges => StyleShadedWithEdges,
            VisualStyle.Grayscale => StyleGrayscale,
            VisualStyle.Sketchy => StyleSketchy,
            VisualStyle.XRay => StyleXRay,
            _ => StyleShaded
        };

        private static VisualStyle FromStyleOption(string? option) => option switch
        {
            StyleTwoDWireframe => VisualStyle.TwoDWireframe,
            StyleWireframe => VisualStyle.Wireframe,
            StyleHidden => VisualStyle.Hidden,
            StyleRealistic => VisualStyle.Realistic,
            StyleConceptual => VisualStyle.Conceptual,
            StyleShaded => VisualStyle.Shaded,
            StyleShadedWithEdges => VisualStyle.ShadedWithEdges,
            StyleGrayscale => VisualStyle.Grayscale,
            StyleSketchy => VisualStyle.Sketchy,
            StyleXRay => VisualStyle.XRay,
            _ => VisualStyle.TwoDWireframe
        };

        private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return false;
            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
