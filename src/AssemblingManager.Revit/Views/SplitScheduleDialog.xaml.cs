using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using AssemblingManager.Core.Models;
using AssemblingManager.Revit.Services;

namespace AssemblingManager.Revit.Views
{
    public partial class SplitScheduleDialog : Window
    {
        private readonly List<ViewTemplateItem> _allSchedules;
        private readonly Dictionary<int, List<ScheduleSplitPlacement>> _placementsBySchedule;

        public int SelectedScheduleId { get; private set; }
        public int SelectedInstanceId { get; private set; }
        public double BottomOffsetMm { get; private set; } = 10.0;
        public bool RespectGroups { get; private set; } = true;

        public SplitScheduleDialog(
            List<ViewTemplateItem> schedules,
            Dictionary<int, List<ScheduleSplitPlacement>> placementsBySchedule)
        {
            InitializeComponent();

            _allSchedules = schedules ?? new List<ViewTemplateItem>();
            _placementsBySchedule =
                placementsBySchedule ?? new Dictionary<int, List<ScheduleSplitPlacement>>();

            SchedulesListBox.ItemsSource = _allSchedules;

            RefreshPlacements();
            UpdateSummary();
            UpdateOkState();
        }

        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            string query = SearchTextBox.Text?.Trim() ?? string.Empty;

            List<ViewTemplateItem> filtered = string.IsNullOrEmpty(query)
                ? _allSchedules
                : _allSchedules
                    .Where(item => (item.Name ?? string.Empty)
                        .IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    .ToList();

            SchedulesListBox.ItemsSource = filtered;

            RefreshPlacements();
            UpdateSummary();
            UpdateOkState();
        }

        private void SchedulesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            RefreshPlacements();
            UpdateSummary();
            UpdateOkState();
        }

        private void PlacementsComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateSummary();
            UpdateOkState();
        }

        private void BottomOffsetTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateOkState();
        }

        private void RefreshPlacements()
        {
            if (PlacementsComboBox == null)
            {
                return;
            }

            ViewTemplateItem selected = SchedulesListBox.SelectedItem as ViewTemplateItem;
            List<ScheduleSplitPlacement> placements = null;

            if (selected != null && selected.Id.HasValue)
            {
                _placementsBySchedule.TryGetValue(selected.Id.Value, out placements);
            }

            placements = placements ?? new List<ScheduleSplitPlacement>();
            PlacementsComboBox.ItemsSource = placements;

            ScheduleSplitPlacement preferred =
                placements.FirstOrDefault(placement => placement.SegmentIndex <= 0)
                ?? placements.FirstOrDefault();

            PlacementsComboBox.SelectedItem = preferred;
        }

        private void UpdateSummary()
        {
            if (SummaryTextBlock == null)
            {
                return;
            }

            ViewTemplateItem selected = SchedulesListBox.SelectedItem as ViewTemplateItem;
            if (selected == null)
            {
                SummaryTextBlock.Text = "Выберите спецификацию.";
                return;
            }

            ScheduleSplitPlacement placement =
                PlacementsComboBox.SelectedItem as ScheduleSplitPlacement;

            if (placement == null)
            {
                SummaryTextBlock.Text =
                    $"Спецификация «{selected.Name}» не размещена на листе. " +
                    "Разместите её на первом листе и повторите.";
                return;
            }

            string sheetLabel = $"{placement.SheetNumber} — {placement.SheetName}";

            if (placement.IsRotated)
            {
                SummaryTextBlock.Text =
                    $"Спецификация «{selected.Name}» на листе {sheetLabel} размещена с поворотом. " +
                    "Поворот пока не поддерживается — разместите её без поворота.";
                return;
            }

            SummaryTextBlock.Text =
                $"Спецификация «{selected.Name}» на листе {sheetLabel}. " +
                "Первый лист останется, спецификация на нём подрезается; " +
                "остальные сегменты размещаются на новых листах в ту же точку." +
                (RespectGroupsCheckBox?.IsChecked == true
                    ? " Группы не разрываются между листами."
                    : " Разбиение по строкам, без учёта групп.");
        }

        private void RespectGroupsCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            UpdateSummary();
            UpdateOkState();
        }

        private void UpdateOkState()
        {
            if (ButtonOK == null || HintTextBlock == null)
            {
                return;
            }

            bool hasSchedule =
                SchedulesListBox.SelectedItem is ViewTemplateItem item && item.Id.HasValue;
            ScheduleSplitPlacement placement =
                PlacementsComboBox.SelectedItem as ScheduleSplitPlacement;
            bool hasPlacement = placement != null;
            bool rotationOk = placement != null && !placement.IsRotated;
            bool offsetValid = TryGetBottomOffset(out _);

            ButtonOK.IsEnabled = hasSchedule && hasPlacement && rotationOk && offsetValid;

            if (ButtonOK.IsEnabled)
            {
                HintTextBlock.Text =
                    "Плагин сам посчитает количество листов и подрежет спецификацию на первом листе.";
            }
            else if (!hasSchedule)
            {
                HintTextBlock.Text = "Выберите спецификацию.";
            }
            else if (!hasPlacement)
            {
                HintTextBlock.Text = "Разместите спецификацию на листе и повторите.";
            }
            else if (!rotationOk)
            {
                HintTextBlock.Text = "Спецификация повёрнута — разместите её без поворота.";
            }
            else
            {
                HintTextBlock.Text = "Отступ должен быть числом от 0 до 1000 мм.";
            }
        }

        private bool TryGetBottomOffset(out double offsetMm)
        {
            offsetMm = 0.0;

            if (!double.TryParse(
                    BottomOffsetTextBox.Text,
                    NumberStyles.Float | NumberStyles.AllowThousands,
                    CultureInfo.CurrentCulture,
                    out double value))
            {
                return false;
            }

            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0.0 || value > 1000.0)
            {
                return false;
            }

            offsetMm = value;
            return true;
        }

        private void ButtonOK_Click(object sender, RoutedEventArgs e)
        {
            if (!(SchedulesListBox.SelectedItem is ViewTemplateItem schedule) || !schedule.Id.HasValue)
            {
                MessageBox.Show(
                    this,
                    "Выберите спецификацию.",
                    "Разбиение спецификации",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (!(PlacementsComboBox.SelectedItem is ScheduleSplitPlacement placement))
            {
                MessageBox.Show(
                    this,
                    "Разместите спецификацию на листе и повторите.",
                    "Разбиение спецификации",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (placement.IsRotated)
            {
                MessageBox.Show(
                    this,
                    "Спецификация повёрнута. Поворот пока не поддерживается — разместите её без поворота.",
                    "Разбиение спецификации",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (!TryGetBottomOffset(out double offsetMm))
            {
                MessageBox.Show(
                    this,
                    "Отступ должен быть числом от 0 до 1000 мм.",
                    "Разбиение спецификации",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                BottomOffsetTextBox.Focus();
                BottomOffsetTextBox.SelectAll();
                return;
            }

            SelectedScheduleId = schedule.Id.Value;
            SelectedInstanceId = placement.InstanceId;
            BottomOffsetMm = offsetMm;
            RespectGroups = RespectGroupsCheckBox.IsChecked == true;
            DialogResult = true;
        }

        private void ButtonCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
