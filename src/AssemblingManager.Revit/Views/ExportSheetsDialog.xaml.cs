using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using AssemblingManager.Core.Models;
using AssemblingManager.Revit.Services;

namespace AssemblingManager.Revit.Views
{
    /// <summary>
    /// Окно пакетного экспорта листов: дерево с группами, поиск и настройки DWG.
    /// </summary>
    public partial class ExportSheetsDialog : Window
    {
        private const string DefaultSetupLabel = "(стандартные настройки Revit)";

        private readonly Document _document;
        private readonly List<ExportSheetTreeItem> _roots = new List<ExportSheetTreeItem>();
        private readonly DwgSheetExportService _exportService = new DwgSheetExportService();

        public List<ViewSheet> SelectedSheets { get; private set; }

        public DwgExportSettings Settings { get; private set; }

        public ExportSheetsDialog(
            Document document,
            List<SheetGroupNode> sheetRoots,
            DwgExportSettings settings)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            _document = document;
            Settings = settings ?? new DwgExportSettings();

            InitializeComponent();

            BuildTree(sheetRoots);
            SheetsTreeView.ItemsSource = _roots;

            BuildSetupList();
            LoadSettings();
            UpdateCounter();
        }

        private void BuildTree(List<SheetGroupNode> sheetRoots)
        {
            if (sheetRoots == null)
            {
                return;
            }

            foreach (SheetGroupNode node in sheetRoots)
            {
                ExportSheetTreeItem item = BuildNode(node);
                if (item == null)
                {
                    continue;
                }

                item.RefreshAvailability();
                _roots.Add(item);
            }
        }

        private static ExportSheetTreeItem BuildNode(SheetGroupNode node)
        {
            if (node == null)
            {
                return null;
            }

            if (node.IsSheet)
            {
                return ExportSheetTreeItem.CreateSheet(node.Sheet);
            }

            ExportSheetTreeItem group = ExportSheetTreeItem.CreateGroup(node.DisplayName, node.Name);

            foreach (SheetGroupNode child in node.Children)
            {
                ExportSheetTreeItem childItem = BuildNode(child);
                if (childItem != null)
                {
                    group.AddChild(childItem);
                }
            }

            return group;
        }

        private void BuildSetupList()
        {
            SetupComboBox.Items.Add(DefaultSetupLabel);

            try
            {
                IList<string> setupNames = BaseExportOptions.GetPredefinedSetupNames(_document);
                if (setupNames != null)
                {
                    foreach (string name in setupNames)
                    {
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            SetupComboBox.Items.Add(name);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not read DWG export setups: {ex.Message}");
            }

            int selectedIndex = 0;

            if (!string.IsNullOrWhiteSpace(Settings.SetupName))
            {
                for (int i = 1; i < SetupComboBox.Items.Count; i++)
                {
                    string name = SetupComboBox.Items[i] as string;
                    if (string.Equals(name, Settings.SetupName, StringComparison.Ordinal))
                    {
                        selectedIndex = i;
                        break;
                    }
                }
            }

            SetupComboBox.SelectedIndex = selectedIndex;
        }

        private void LoadSettings()
        {
            FolderTextBox.Text = string.IsNullOrWhiteSpace(Settings.Folder)
                ? GetDefaultFolder()
                : Settings.Folder;

            PrefixTextBox.Text = Settings.FileNamePrefix ?? string.Empty;
            OpenFolderCheckBox.IsChecked = Settings.OpenFolderAfterExport;
            UpdateExample();
        }

        private static string GetDefaultFolder()
        {
            try
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "DWG");
            }
            catch
            {
                return "DWG";
            }
        }

        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            string query = SearchTextBox.Text;

            foreach (ExportSheetTreeItem root in _roots)
            {
                root.ApplyFilter(query);
                root.ExpandVisibleGroups();
            }

            UpdateCounter();
        }

        private void SearchTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                SearchTextBox.Text = string.Empty;
            }
        }

        private void ButtonClearSearch_Click(object sender, RoutedEventArgs e)
        {
            SearchTextBox.Text = string.Empty;
            SearchTextBox.Focus();
        }

        private void SheetCheckBox_Click(object sender, RoutedEventArgs e)
        {
            // Галочка уже переключилась, но привязка могла обновиться чуть позже.
            Dispatcher.BeginInvoke(
                new Action(() =>
                {
                    UpdateCounter();
                    UpdateExample();
                }),
                DispatcherPriority.Background);
        }

        private void ButtonSelectAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (ExportSheetTreeItem root in _roots)
            {
                root.SetCheckedForVisible(true);
            }

            UpdateCounter();
            UpdateExample();
        }

        private void ButtonClearAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (ExportSheetTreeItem root in _roots)
            {
                root.SetCheckedForAll(false);
            }

            UpdateCounter();
            UpdateExample();
        }

        private void UpdateCounter()
        {
            int selected = _roots.Sum(root => root.CheckedCount);
            int total = _roots.Sum(root => root.EligibleCount);

            SelectionCountTextBlock.Text = $"Выбрано: {selected} из {total}";
            ButtonExport.IsEnabled = selected > 0;
        }

        private void UpdateExample()
        {
            List<ViewSheet> sample = new List<ViewSheet>();
            foreach (ExportSheetTreeItem root in _roots)
            {
                root.CollectSelectedSheets(sample);
                if (sample.Count > 0)
                {
                    break;
                }
            }

            ViewSheet sheet = sample.FirstOrDefault() ?? FindFirstExportableSheet();

            if (sheet == null)
            {
                ExampleTextBlock.Text = string.Empty;
                return;
            }

            DwgExportSettings previewSettings = new DwgExportSettings
            {
                Folder = FolderTextBox.Text,
                FileNamePrefix = PrefixTextBox.Text
            };

            List<DwgExportPlanItem> plan = _exportService.BuildPlan(new[] { sheet }, previewSettings);
            string fileName = plan.Count > 0 ? plan[0].FileName : string.Empty;

            ExampleTextBlock.Text = string.IsNullOrEmpty(fileName)
                ? string.Empty
                : "Пример: " + fileName + ".dwg";
        }

        private ViewSheet FindFirstExportableSheet()
        {
            foreach (ExportSheetTreeItem root in _roots)
            {
                ViewSheet sheet = FindFirstExportableSheet(root);
                if (sheet != null)
                {
                    return sheet;
                }
            }

            return null;
        }

        private static ViewSheet FindFirstExportableSheet(ExportSheetTreeItem item)
        {
            if (item.IsSheet)
            {
                return item.CanExport ? item.Sheet : null;
            }

            foreach (ExportSheetTreeItem child in item.Children)
            {
                ViewSheet sheet = FindFirstExportableSheet(child);
                if (sheet != null)
                {
                    return sheet;
                }
            }

            return null;
        }

        private void PrefixTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateExample();
        }

        private void FolderTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateExample();
        }

        private void ButtonBrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            using (System.Windows.Forms.FolderBrowserDialog dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.Description = "Папка для выгрузки DWG";
                dialog.ShowNewFolderButton = true;

                string current = (FolderTextBox.Text ?? string.Empty).Trim();
                if (Directory.Exists(current))
                {
                    dialog.SelectedPath = current;
                }

                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    FolderTextBox.Text = dialog.SelectedPath;
                }
            }
        }

        private void ButtonExport_Click(object sender, RoutedEventArgs e)
        {
            List<ViewSheet> selected = new List<ViewSheet>();

            foreach (ExportSheetTreeItem root in _roots)
            {
                root.CollectSelectedSheets(selected);
            }

            if (selected.Count == 0)
            {
                MessageBox.Show(
                    this,
                    "Не выбрано ни одного листа.",
                    "Экспорт листов в DWG",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            string folder = (FolderTextBox.Text ?? string.Empty).Trim();

            if (folder.Length == 0)
            {
                MessageBox.Show(
                    this,
                    "Укажите папку для выгрузки DWG.",
                    "Экспорт листов в DWG",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                FolderTextBox.Focus();
                return;
            }

            try
            {
                folder = Path.GetFullPath(folder);
                Directory.CreateDirectory(folder);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    this,
                    "Не удалось создать папку:\n" + ex.Message,
                    "Экспорт листов в DWG",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                FolderTextBox.Focus();
                return;
            }

            Settings = new DwgExportSettings
            {
                Folder = folder,
                SetupName = GetSelectedSetupName(),
                FileNamePrefix = (PrefixTextBox.Text ?? string.Empty).Trim(),
                OpenFolderAfterExport = OpenFolderCheckBox.IsChecked == true
            };

            SelectedSheets = selected;
            DialogResult = true;
            Close();
        }

        private string GetSelectedSetupName()
        {
            if (SetupComboBox.SelectedIndex <= 0)
            {
                return null;
            }

            return SetupComboBox.SelectedItem as string;
        }

        private void ButtonCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
