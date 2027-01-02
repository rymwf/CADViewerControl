// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Demo.Presenters;

namespace Demo
{
    public partial class MainWindow : Window
    {
        private MainPresenter? _presenter;

        public MainWindow()
        {
            InitializeComponent();

            _presenter = new MainPresenter(CADViewerControl);
            DataContext = _presenter;
            CADViewerControl.FrameRendered += OnRender;
            Closed += OnWindowClosed;

            if (CADViewerControl.TryInit())
                CADViewerControl.Focus();

            CommandBindings.Add(new CommandBinding(ApplicationCommands.Open, (_, _) => _presenter.OpenFile()));
            InputBindings.Add(new KeyBinding(ApplicationCommands.Open, Key.O, ModifierKeys.Control));
            CommandBindings.Add(new CommandBinding(ApplicationCommands.Find, (_, _) => FocusEntitySearch()));
            InputBindings.Add(new KeyBinding(ApplicationCommands.Find, Key.F, ModifierKeys.Control));
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            Closed -= OnWindowClosed;
            CADViewerControl.FrameRendered -= OnRender;
            _presenter?.Dispose();
            _presenter = null;
            CADViewerControl.Dispose();
        }

        private void OnRender(object? sender, TimeSpan dt) => _presenter?.OnRenderTick(dt);

        private void Open_Click(object sender, RoutedEventArgs e) => _presenter?.OpenFile();

        private void Exit_Click(object sender, RoutedEventArgs e) => Close();

        private void ExitViewport_Click(object sender, RoutedEventArgs e) => _presenter?.ExitViewport();

        private void Fit_Click(object sender, RoutedEventArgs e) => _presenter?.FitContent();

        private void Reset_Click(object sender, RoutedEventArgs e) => _presenter?.ResetView();

        private void ZoomIn_Click(object sender, RoutedEventArgs e) => _presenter?.ZoomIn();

        private void ZoomOut_Click(object sender, RoutedEventArgs e) => _presenter?.ZoomOut();

        private void ToggleProjection_Click(object sender, RoutedEventArgs e) => _presenter?.ToggleProjection();

        private void Shortcuts_Click(object sender, RoutedEventArgs e) => _presenter?.ShowShortcutsHelp();

        private void DiagnosticReport_Click(object sender, RoutedEventArgs e) => _presenter?.ShowDiagnosticReport(this);

        private void Contact_Click(object sender, RoutedEventArgs e) => _presenter?.ShowContactInfo(this);

        private void LoadDetails_Click(object sender, RoutedEventArgs e) => _presenter?.ShowLoadDetails(this);

        private void EntityTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
            => _presenter?.OnEntityTreeSelectionChanged(e.NewValue);

        private void FocusEntitySearch()
        {
            EntitySearchTextBox.Focus();
            EntitySearchTextBox.SelectAll();
        }

        private void ClearEntitySearch_Click(object sender, RoutedEventArgs e)
        {
            _presenter?.ClearEntitySearch();
            EntitySearchTextBox.Focus();
        }

        private void EntitySearchTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (_presenter == null)
                return;

            if (e.Key == Key.Escape)
            {
                if (!string.IsNullOrEmpty(_presenter.EntitySearchText))
                    _presenter.ClearEntitySearch();
                else
                    CADViewerControl.Focus();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Enter)
            {
                _presenter.SelectNextSearchMatch((Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                e.Handled = true;
            }
        }

        private void EntityEye_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (_presenter == null || sender is not ToggleButton button || !button.IsEnabled)
                return;

            bool next = button.IsChecked != true;
            button.IsChecked = next;

            switch (button.DataContext)
            {
                case EntityLayerNode layer:
                    _presenter.OnLayerEyeToggled(layer, next);
                    break;
                case EntityItemNode item:
                    _presenter.OnEntityEyeToggled(item, next);
                    break;
            }
        }
    }
}
