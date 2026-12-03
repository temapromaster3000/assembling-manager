using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using Autodesk.Revit.DB;
using AssemblingManager.Revit.Services;

namespace AssemblingManager.Revit.Views
{
    /// <summary>
    /// Узел дерева листов для окна экспорта: группа или лист.
    /// Галочка группы тройная и управляет всеми листами внутри.
    /// </summary>
    public class ExportSheetTreeItem : INotifyPropertyChanged
    {
        private bool? _isChecked;
        private bool _isVisible = true;
        private bool _isExpanded = true;
        private bool _suppressPropagation;
        private bool _canExport = true;

        public ViewSheet Sheet { get; private set; }

        public ElementId SheetId
        {
            get { return Sheet != null ? Sheet.Id : ElementId.InvalidElementId; }
        }

        public string SheetNumber { get; private set; }

        public string SheetName { get; private set; }

        public string DisplayName { get; private set; }

        public string SearchText { get; private set; }

        public bool IsSheet
        {
            get { return Sheet != null; }
        }

        /// <summary>Можно ли экспортировать лист (не заполнитель и печатается).</summary>
        public bool CanExport
        {
            get { return _canExport; }
            private set
            {
                if (_canExport == value)
                {
                    return;
                }

                _canExport = value;
                OnPropertyChanged(nameof(CanExport));
            }
        }

        public string DisabledReason { get; private set; }

        public ExportSheetTreeItem Parent { get; set; }

        public ObservableCollection<ExportSheetTreeItem> Children { get; private set; }

        private ExportSheetTreeItem()
        {
            Children = new ObservableCollection<ExportSheetTreeItem>();
            CanExport = true;
        }

        public static ExportSheetTreeItem CreateGroup(string displayName, string searchText = null)
        {
            return new ExportSheetTreeItem
            {
                DisplayName = displayName,
                SearchText = (searchText ?? displayName ?? string.Empty).ToLowerInvariant(),
                IsChecked = false
            };
        }

        public static ExportSheetTreeItem CreateSheet(ViewSheet sheet)
        {
            string number = sheet.SheetNumber != null ? sheet.SheetNumber.Trim() : string.Empty;
            string name = SheetService.GetSheetName(sheet);
            name = name != null ? name.Trim() : string.Empty;

            bool canExport = !sheet.IsPlaceholder && sheet.CanBePrinted;
            string reason = null;

            if (sheet.IsPlaceholder)
            {
                reason = "Лист-заполнитель: экспорт невозможен.";
            }
            else if (!sheet.CanBePrinted)
            {
                reason = "Лист нельзя напечатать/экспортировать.";
            }

            string display = string.IsNullOrEmpty(number)
                ? name
                : (string.IsNullOrEmpty(name) ? number : number + " — " + name);

            if (!canExport)
            {
                display += " (не экспортируется)";
            }

            return new ExportSheetTreeItem
            {
                Sheet = sheet,
                SheetNumber = number,
                SheetName = name,
                DisplayName = display,
                SearchText = (number + " " + name).ToLowerInvariant(),
                CanExport = canExport,
                DisabledReason = reason,
                IsChecked = false
            };
        }

        public bool? IsChecked
        {
            get { return _isChecked; }
            set
            {
                bool? target = value;

                // Группа не должна уходить в «неопределённое» состояние по клику:
                // из него тройная галочка циклична и путает пользователя.
                if (!target.HasValue)
                {
                    target = false;
                }

                if (_isChecked == target)
                {
                    return;
                }

                _isChecked = target;
                OnPropertyChanged(nameof(IsChecked));

                if (_suppressPropagation)
                {
                    return;
                }

                if (IsSheet)
                {
                    if (Parent != null)
                    {
                        Parent.RecalculateState();
                    }

                    return;
                }

                SetCheckedForAll(target.Value);

                if (Parent != null)
                {
                    Parent.RecalculateState();
                }
            }
        }

        public bool IsVisible
        {
            get { return _isVisible; }
            set
            {
                if (_isVisible == value)
                {
                    return;
                }

                _isVisible = value;
                OnPropertyChanged(nameof(IsVisible));
            }
        }

        public bool IsExpanded
        {
            get { return _isExpanded; }
            set
            {
                if (_isExpanded == value)
                {
                    return;
                }

                _isExpanded = value;
                OnPropertyChanged(nameof(IsExpanded));
            }
        }

        public int EligibleCount
        {
            get
            {
                if (IsSheet)
                {
                    return CanExport ? 1 : 0;
                }

                return Children.Sum(child => child.EligibleCount);
            }
        }

        public int CheckedCount
        {
            get
            {
                if (IsSheet)
                {
                    return CanExport && _isChecked == true ? 1 : 0;
                }

                return Children.Sum(child => child.CheckedCount);
            }
        }

        public void AddChild(ExportSheetTreeItem child)
        {
            child.Parent = this;
            Children.Add(child);
            RecalculateState();
        }

        /// <summary>Группа активна, только если внутри есть хотя бы один экспортируемый лист.</summary>
        public void RefreshAvailability()
        {
            if (IsSheet)
            {
                return;
            }

            foreach (ExportSheetTreeItem child in Children)
            {
                child.RefreshAvailability();
            }

            CanExport = EligibleCount > 0;

            if (!CanExport)
            {
                DisabledReason = "В группе нет листов, доступных для экспорта.";
            }

            OnPropertyChanged(nameof(DisabledReason));
        }

        public void RecalculateState()
        {
            if (IsSheet)
            {
                return;
            }

            int eligible = 0;
            int chosen = 0;

            foreach (ExportSheetTreeItem child in Children)
            {
                eligible += child.EligibleCount;
                chosen += child.CheckedCount;
            }

            bool? state;
            if (eligible == 0 || chosen == 0)
            {
                state = false;
            }
            else if (chosen == eligible)
            {
                state = true;
            }
            else
            {
                state = null;
            }

            if (_isChecked != state)
            {
                _isChecked = state;
                OnPropertyChanged(nameof(IsChecked));
            }

            if (Parent != null)
            {
                Parent.RecalculateState();
            }
        }

        public void SetCheckedForAll(bool value)
        {
            if (IsSheet)
            {
                if (!CanExport)
                {
                    return;
                }

                if (_isChecked != value)
                {
                    _isChecked = value;
                    OnPropertyChanged(nameof(IsChecked));
                }

                return;
            }

            _suppressPropagation = true;

            foreach (ExportSheetTreeItem child in Children)
            {
                child.SetCheckedForAll(value);
            }

            _suppressPropagation = false;

            int eligible = 0;
            int chosen = 0;

            foreach (ExportSheetTreeItem child in Children)
            {
                eligible += child.EligibleCount;
                chosen += child.CheckedCount;
            }

            bool? state = eligible == 0 || chosen == 0
                ? false
                : (chosen == eligible ? (bool?)true : null);

            if (_isChecked != state)
            {
                _isChecked = state;
                OnPropertyChanged(nameof(IsChecked));
            }
        }

        /// <summary>
        /// Фильтр по номеру/имени. Если совпало имя группы — показываем все её листы.
        /// Возвращает true, если узел должен быть виден.
        /// </summary>
        public bool ApplyFilter(string query)
        {
            string text = (query ?? string.Empty).Trim().ToLowerInvariant();

            if (text.Length == 0)
            {
                SetVisibleRecursive(true);
                return true;
            }

            bool selfMatches = !string.IsNullOrEmpty(SearchText)
                && SearchText.IndexOf(text, System.StringComparison.Ordinal) >= 0;

            if (selfMatches)
            {
                SetVisibleRecursive(true);
                return true;
            }

            if (IsSheet)
            {
                IsVisible = false;
                return false;
            }

            bool anyVisible = false;

            foreach (ExportSheetTreeItem child in Children)
            {
                if (child.ApplyFilter(text))
                {
                    anyVisible = true;
                }
            }

            IsVisible = anyVisible;
            return anyVisible;
        }

        public void ExpandVisibleGroups()
        {
            if (!IsSheet)
            {
                if (IsVisible)
                {
                    IsExpanded = true;
                }

                foreach (ExportSheetTreeItem child in Children)
                {
                    if (child.IsVisible)
                    {
                        child.ExpandVisibleGroups();
                    }
                }
            }
        }

        public int CollectSelectedSheets(List<ViewSheet> result)
        {
            if (result == null)
            {
                return 0;
            }

            if (IsSheet)
            {
                if (CanExport && _isChecked == true)
                {
                    result.Add(Sheet);
                    return 1;
                }

                return 0;
            }

            int count = 0;

            foreach (ExportSheetTreeItem child in Children)
            {
                count += child.CollectSelectedSheets(result);
            }

            return count;
        }

        /// <summary>Выбрать/снять только видимые листы (учитывает поиск).</summary>
        public void SetCheckedForVisible(bool value)
        {
            if (IsSheet)
            {
                if (IsVisible && CanExport)
                {
                    if (_isChecked != value)
                    {
                        _isChecked = value;
                        OnPropertyChanged(nameof(IsChecked));
                    }
                }

                return;
            }

            _suppressPropagation = true;

            foreach (ExportSheetTreeItem child in Children)
            {
                if (child.IsVisible)
                {
                    child.SetCheckedForVisible(value);
                }
            }

            _suppressPropagation = false;

            RecalculateState();
        }

        public void SetVisibleRecursive(bool visible)
        {
            IsVisible = visible;

            foreach (ExportSheetTreeItem child in Children)
            {
                child.SetVisibleRecursive(visible);
            }
        }

        private void OnPropertyChanged(string propertyName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(propertyName));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }
}
