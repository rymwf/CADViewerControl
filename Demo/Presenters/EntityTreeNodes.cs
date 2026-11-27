// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Demo.Presenters
{
    public sealed class EntityLayerNode : INotifyPropertyChanged
    {
        private bool _isVisible = true;
        private bool _isSelected;

        public EntityLayerNode(string name, bool canToggleVisibility, bool isVisible = true)
        {
            Name = name;
            CanToggleVisibility = canToggleVisibility;
            _isVisible = isVisible;
            Children = new ObservableCollection<EntityItemNode>();
        }

        public string Name { get; }

        public ObservableCollection<EntityItemNode> Children { get; }

        public string DisplayName => $"{Name} ({Children.Count})";

        public bool CanToggleVisibility { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value)
                    return;
                _isSelected = value;
                OnPropertyChanged();
            }
        }

        public bool IsVisible
        {
            get => _isVisible;
            set
            {
                if (_isVisible == value)
                    return;
                _isVisible = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public sealed class EntityItemNode : INotifyPropertyChanged
    {
        private bool _isVisible = true;
        private bool _isSelected;

        public EntityItemNode(int id, string displayName, bool hasGeometry, bool isVisible = true)
        {
            Id = id;
            DisplayName = displayName;
            HasGeometry = hasGeometry;
            CanToggleVisibility = hasGeometry;
            _isVisible = isVisible;
        }

        public int Id { get; }

        public string DisplayName { get; }

        public bool HasGeometry { get; }

        public bool CanToggleVisibility { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value)
                    return;
                _isSelected = value;
                OnPropertyChanged();
            }
        }

        public bool IsVisible
        {
            get => _isVisible;
            set
            {
                if (_isVisible == value)
                    return;
                _isVisible = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
