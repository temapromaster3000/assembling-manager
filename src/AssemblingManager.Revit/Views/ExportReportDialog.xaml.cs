using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using AssemblingManager.Core.Models;

namespace AssemblingManager.Revit.Views
{
    /// <summary>
    /// Итоговый отчёт по пакетному экспорту листов в DWG.
    /// </summary>
    public partial class ExportReportDialog : Window
    {
        private readonly string _folder;

        public ExportReportDialog(DwgExportResult result)
        {
            InitializeComponent();

            _folder = result != null ? result.Folder : null;
            BuildReport(result);
        }

        private void BuildReport(DwgExportResult result)
        {
            if (result == null)
            {
                SummaryTextBlock.Text = "Нет данных об экспорте.";
                FolderTextBlock.Text = string.Empty;
                ButtonOpenFolder.IsEnabled = false;
                return;
            }

            StringBuilder summary = new StringBuilder();
            summary.Append("Экспортировано: ");
            summary.Append(result.ExportedCount);
            summary.Append(" из ");
            summary.Append(result.TotalCount);

            if (result.SkippedCount > 0)
            {
                summary.Append("   ·   Пропущено: ");
                summary.Append(result.SkippedCount);
            }

            if (result.FailedCount > 0)
            {
                summary.Append("   ·   Ошибок: ");
                summary.Append(result.FailedCount);
            }

            if (result.OverwrittenCount > 0)
            {
                summary.Append("   ·   Перезаписано: ");
                summary.Append(result.OverwrittenCount);
            }

            summary.Append("   ·   Время: ");
            summary.Append(result.Elapsed.TotalSeconds.ToString("F1", CultureInfo.CurrentCulture));
            summary.Append(" с");

            if (result.Canceled)
            {
                summary.Append("   ·   Остановлено пользователем");
            }

            SummaryTextBlock.Text = summary.ToString();
            FolderTextBlock.Text = result.Folder;
            FolderTextBlock.ToolTip = result.Folder;
            ButtonOpenFolder.IsEnabled = !string.IsNullOrEmpty(result.Folder) && Directory.Exists(result.Folder);

            StringBuilder details = new StringBuilder();

            if (result.Entries.Count == 0)
            {
                details.AppendLine("Не было обработано ни одного листа.");
            }

            foreach (DwgExportLogEntry entry in result.Entries)
            {
                string title = BuildSheetTitle(entry.SheetNumber, entry.SheetName);

                switch (entry.Kind)
                {
                    case DwgExportEntryKind.Exported:
                        details.Append("[OK] ");
                        details.Append(title);
                        details.Append("  →  ");
                        details.AppendLine(entry.FileName);
                        break;

                    case DwgExportEntryKind.Skipped:
                        details.Append("[--] ");
                        details.Append(title);
                        details.Append(": ");
                        details.AppendLine(entry.Message ?? "пропущен");
                        break;

                    case DwgExportEntryKind.Failed:
                        details.Append("[!!] ");
                        details.Append(title);
                        details.Append(": ");
                        details.AppendLine(entry.Message ?? "неизвестная ошибка");
                        break;
                }
            }

            DetailsTextBox.Text = details.ToString();
        }

        private static string BuildSheetTitle(string number, string name)
        {
            string safeNumber = number != null ? number.Trim() : string.Empty;
            string safeName = name != null ? name.Trim() : string.Empty;

            if (string.IsNullOrEmpty(safeNumber))
            {
                return string.IsNullOrEmpty(safeName) ? "Без имени" : safeName;
            }

            return string.IsNullOrEmpty(safeName)
                ? safeNumber
                : safeNumber + " — " + safeName;
        }

        private void ButtonOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_folder) || !Directory.Exists(_folder))
            {
                MessageBox.Show(
                    this,
                    "Папка экспорта не найдена.",
                    "Экспорт листов в DWG",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _folder + "\"")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    this,
                    "Не удалось открыть папку:\n" + ex.Message,
                    "Экспорт листов в DWG",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void ButtonOK_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }
    }
}
