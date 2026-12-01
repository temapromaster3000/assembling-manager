using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using AssemblingManager.Revit.Services;

namespace AssemblingManager.Revit.Views
{
    public partial class SplitScheduleDialog : Window
    {
        private readonly List<ViewTemplateItem> _allSchedules;

        public int SelectedScheduleId { get; private set; }
        public ElementId SelectedSheetId { get; private set; }
        public double MarginMm { get; private set; } = 20.0;

        public SplitScheduleDialog(List<ViewTemplateItem> schedules, List<ViewSheet> sheets)
        {
            InitializeComponent();

            _allSchedules = schedules ?? new List<ViewTemplateItem>();
            SchedulesListBox.ItemsSource = _allSchedules;

            List<SheetListItem> sheetItems = (sheets ?? new List<ViewSheet>())
                .Select(sheet => new SheetListItem
                {
                    Sheet = sheet,
                    DisplayName = $"{sheet.SheetNumber} — {sheet.Name}"
                })
                .ToList();

            SheetsComboBox.ItemsSource = sheetItems;
            if (sheetItems.Count > 0)
            {
                SheetsComboBox.SelectedIndex = 0;
            }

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

            if (SchedulesListBox.SelectedItem == null)
            {
                UpdateSummary();
                UpdateOkState();
            }
        }

        private void SchedulesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateSummary();
            UpdateOkState();
        }

        private void SheetsComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateOkState();
        }

        private void MarginTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateOkState();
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

            SummaryTextBlock.Text =
                $"Выбрана спецификация «{selected.Name}». Листы будут созданы копией выбранного образца.";
        }

        private void UpdateOkState()
        {
            if (ButtonOK == null || HintTextBlock == null)
            {
                return;
            }

            bool hasSchedule = SchedulesListBox.SelectedItem is ViewTemplateItem item && item.Id.HasValue;
            bool hasSheet = SheetsComboBox.SelectedItem is SheetListItem;
            bool marginValid = TryGetMargin(out _);

            ButtonOK.IsEnabled = hasSchedule && hasSheet && marginValid;

            if (ButtonOK.IsEnabled)
            {
                HintTextBlock.Text = "Будет создано столько листов, сколько нужно для размещения всех строк.";
            }
            else if (!marginValid)
            {
                HintTextBlock.Text = "Отступ должен быть числом от 0 до 100 мм.";
            }
            else
            {
                HintTextBlock.Text = "Выберите спецификацию и лист-образец.";
            }
        }

        private bool TryGetMargin(out double marginMm)
        {
            marginMm = 0.0;

            if (!double.TryParse(
                    MarginTextBox.Text,
                    NumberStyles.Float | NumberStyles.AllowThousands,
                    CultureInfo.CurrentCulture,
                    out double value))
            {
                return false;
            }

            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0.0 || value > 100.0)
            {
                return false;
            }

            marginMm = value;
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

            if (!(SheetsComboBox.SelectedItem is SheetListItem sheet))
            {
                MessageBox.Show(
                    this,
                    "Выберите лист-образец.",
                    "Разбиение спецификации",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (!TryGetMargin(out double marginMm))
            {
                MessageBox.Show(
                    this,
                    "Отступ должен быть числом от 0 до 100 мм.",
                    "Разбиение спецификации",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                MarginTextBox.Focus();
                MarginTextBox.SelectAll();
                return;
            }

            SelectedScheduleId = schedule.Id.Value;
            SelectedSheetId = sheet.Sheet.Id;
            MarginMm = marginMm;
            DialogResult = true;
        }

        private void ButtonCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }

    public class SheetListItem
    {
        public ViewSheet Sheet { get; set; }
        public string DisplayName { get; set; }
    }
}
