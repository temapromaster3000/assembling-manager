using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using AssemblingManager.Revit.Services;

namespace AssemblingManager.Revit.Views
{
    public partial class ParameterTransferDialog : Window
    {
        private readonly Document _document;
        private readonly ParameterTransferService _service;
        private readonly ModelParameterCatalog _modelCatalog;
        private readonly SelectedFamilyCatalog _selectedFamilyCatalog;

        private ICollectionView _sourceView;
        private ICollectionView _destinationView;
        private ICollectionView _selectedParameterView;

        private ParameterOption _selectedSource;
        private ParameterOption _selectedDestination;
        private ParameterOption _selectedFamilyParameter;
        private string _lastSourceKey;

        private bool _initializing = true;

        public bool PickFamiliesRequested { get; private set; }

        public int AcceptedTabIndex { get; private set; }

        public ParameterOption AcceptedSourceParameter { get; private set; }

        public ParameterOption AcceptedDestinationParameter { get; private set; }

        public ParameterTransferDialog(
            Document document,
            ParameterTransferService service,
            ModelParameterCatalog modelCatalog,
            SelectedFamilyCatalog selectedFamilyCatalog,
            int initialTabIndex)
        {
            InitializeComponent();

            _document = document;
            _service = service;
            _modelCatalog = modelCatalog ?? new ModelParameterCatalog();
            _selectedFamilyCatalog = selectedFamilyCatalog ?? new SelectedFamilyCatalog();

            SourceListView.ItemsSource = _modelCatalog.Parameters;
            _sourceView = CollectionViewSource.GetDefaultView(SourceListView.ItemsSource);
            _sourceView.Filter = FilterSourceParameter;

            SelectedParameterListView.ItemsSource = _selectedFamilyCatalog.Parameters;
            _selectedParameterView = CollectionViewSource.GetDefaultView(SelectedParameterListView.ItemsSource);
            _selectedParameterView.Filter = FilterSelectedParameter;

            UpdateSelectedFamiliesSummary();

            MainTabControl.SelectedIndex = initialTabIndex == 1 ? 1 : 0;

            _initializing = false;

            SourceStatusTextBlock.Text = "Выберите исходный параметр из списка.";
            DestinationStatusTextBlock.Text = "Список параметров-приёмников появится после выбора исходного параметра.";
            UpdateSelectedParameterStatus();
            UpdateUiState();
        }

        private void UpdateSelectedFamiliesSummary()
        {
            if (SelectedFamiliesTextBlock == null)
            {
                return;
            }

            if (_selectedFamilyCatalog.SelectedFamilyCount == 0)
            {
                SelectedFamiliesTextBlock.Text = "Семейства не выбраны. Нажмите «Выбрать семейства в модели…» и выберите одно или несколько семейств.";
            }
            else if (_selectedFamilyCatalog.NestedSharedCount == 0)
            {
                SelectedFamiliesTextBlock.Text = $"Выбрано семейств: {_selectedFamilyCatalog.SelectedFamilyCount}. Общих вложенных семейств не найдено.";
            }
            else
            {
                SelectedFamiliesTextBlock.Text = $"Выбрано семейств: {_selectedFamilyCatalog.SelectedFamilyCount}. Общих вложенных семейств: {_selectedFamilyCatalog.NestedSharedCount}.";
            }
        }

        private void SourceListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing)
            {
                return;
            }

            ParameterOption source = SourceListView.SelectedItem as ParameterOption;
            _selectedSource = source;

            if (source == null)
            {
                _lastSourceKey = null;
                _selectedDestination = null;
                _destinationView = null;
                DestinationListView.ItemsSource = null;
                SourceStatusTextBlock.Text = "Выберите исходный параметр из списка.";
                DestinationStatusTextBlock.Text = "Список параметров-приёмников появится после выбора исходного параметра.";
                UpdateUiState();
                return;
            }

            bool sourceChanged = !string.Equals(_lastSourceKey, source.Key, StringComparison.Ordinal);

            if (sourceChanged)
            {
                _lastSourceKey = source.Key;
                _selectedDestination = null;
                _destinationView = null;
                DestinationListView.ItemsSource = null;
                DestinationStatusTextBlock.Text = "Идёт подсчёт параметра по модели…";
                UpdateUiState();
            }

            ParameterScanResult scan;
            SourceStatusTextBlock.Text = $"Подсчёт параметра «{source.Name}» по элементам модели…";
            SourceStatusTextBlock.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.Render);

            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                scan = Logger.Time(
                    "ParameterTransfer.ScanModelParameter",
                    () => _service.GetOrScanModelParameter(_document, _modelCatalog, source));
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to scan model parameter '{source.Name}': {ex}");
                SourceStatusTextBlock.Text = $"Не удалось подсчитать параметр «{source.Name}»: {ex.Message}";
                DestinationStatusTextBlock.Text = string.Empty;
                UpdateUiState();
                return;
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }

            SourceStatusTextBlock.Text =
                $"«{source.Name}» ({source.KindDisplay}, {source.TypeDisplay}): есть у {scan.ElementsWithParameter} эл. модели, заполнен у {scan.FilledCount}.";

            if (sourceChanged)
            {
                List<ParameterOption> destinations = _service.GetCompatibleDestinationParameters(_document, source);
                DestinationListView.ItemsSource = destinations;
                _destinationView = CollectionViewSource.GetDefaultView(destinations);
                _destinationView.Filter = FilterDestinationParameter;
                _destinationView.Refresh();

                if (destinations.Count == 0)
                {
                    DestinationStatusTextBlock.Text = "Подходящих параметров проекта совместимого типа не найдено.";
                }
                else
                {
                    DestinationStatusTextBlock.Text = $"Найдено параметров проекта совместимого типа: {destinations.Count}. Выберите, куда записать значение.";
                }
            }

            UpdateUiState();
        }

        private void DestinationListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing)
            {
                return;
            }

            _selectedDestination = DestinationListView.SelectedItem as ParameterOption;

            if (_selectedDestination != null)
            {
                DestinationStatusTextBlock.Text =
                    $"Куда записать: «{_selectedDestination.Name}» ({_selectedDestination.KindDisplay}, {_selectedDestination.TypeDisplay}).";
            }
            else if (_selectedSource != null)
            {
                DestinationStatusTextBlock.Text = "Выберите параметр-приёмник из списка.";
            }

            UpdateUiState();
        }

        private void SelectedParameterListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing)
            {
                return;
            }

            _selectedFamilyParameter = SelectedParameterListView.SelectedItem as ParameterOption;
            UpdateSelectedParameterStatus();
            UpdateUiState();
        }

        private void UpdateSelectedParameterStatus()
        {
            if (SelectedParameterStatusTextBlock == null)
            {
                return;
            }

            if (_selectedFamilyCatalog.SelectedFamilyCount == 0)
            {
                SelectedParameterStatusTextBlock.Text = "Сначала выберите семейства в модели.";
                return;
            }

            if (_selectedFamilyParameter == null)
            {
                SelectedParameterStatusTextBlock.Text = "Выберите параметр, значение которого нужно записать вложенным семействам.";
                return;
            }

            string text =
                $"«{_selectedFamilyParameter.Name}» ({_selectedFamilyParameter.KindDisplay}, {_selectedFamilyParameter.TypeDisplay}): " +
                $"есть у {_selectedFamilyParameter.ElementsWithParameter} из {_selectedFamilyCatalog.SelectedFamilyCount} выбранных семейств, " +
                $"заполнен у {_selectedFamilyParameter.FilledCount}.";

            if (_selectedFamilyCatalog.NestedSharedCount == 0)
            {
                text += " У выбранных семейств нет общих вложенных семейств.";
            }

            SelectedParameterStatusTextBlock.Text = text;
        }

        private void UpdateUiState()
        {
            if (PrimaryButton == null || MainTabControl == null)
            {
                return;
            }

            bool tab1 = MainTabControl.SelectedIndex == 0;

            if (tab1)
            {
                PrimaryButton.Content = "Перенести значения";
                PrimaryButton.IsEnabled = _selectedSource != null && _selectedDestination != null;
                BottomHintTextBlock.Text = "Значения будут записаны в элементы модели и их общие вложенные семейства (значение родителя).";
            }
            else
            {
                PrimaryButton.Content = "Записать вложенным";
                PrimaryButton.IsEnabled =
                    _selectedFamilyParameter != null
                    && _selectedFamilyCatalog.SelectedFamilyCount > 0
                    && _selectedFamilyCatalog.NestedSharedCount > 0;
                BottomHintTextBlock.Text = "Значения будут записаны только во вложенные общие семейства выбранных семейств.";
            }
        }

        private void MainTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing)
            {
                return;
            }

            if (!ReferenceEquals(e.OriginalSource, MainTabControl))
            {
                return;
            }

            UpdateUiState();
        }

        private void ButtonPickFamilies_Click(object sender, RoutedEventArgs e)
        {
            PickFamiliesRequested = true;
            DialogResult = false;
            Close();
        }

        private void ButtonCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void PrimaryButton_Click(object sender, RoutedEventArgs e)
        {
            if (MainTabControl.SelectedIndex == 0)
            {
                if (_selectedSource == null || _selectedDestination == null)
                {
                    MessageBox.Show(
                        this,
                        "Выберите исходный параметр и параметр-приёмник.",
                        "Перенос параметров",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                AcceptedTabIndex = 0;
                AcceptedSourceParameter = _selectedSource;
                AcceptedDestinationParameter = _selectedDestination;
            }
            else
            {
                if (_selectedFamilyParameter == null)
                {
                    MessageBox.Show(
                        this,
                        "Выберите параметр, значение которого нужно записать вложенным семействам.",
                        "Перенос параметров",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                if (_selectedFamilyCatalog.SelectedFamilyCount == 0)
                {
                    MessageBox.Show(
                        this,
                        "Сначала выберите семейства в модели.",
                        "Перенос параметров",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                if (_selectedFamilyCatalog.NestedSharedCount == 0)
                {
                    MessageBox.Show(
                        this,
                        "У выбранных семейств не найдено общих вложенных семейств — записывать некуда.",
                        "Перенос параметров",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                AcceptedTabIndex = 1;
                AcceptedSourceParameter = _selectedFamilyParameter;
                AcceptedDestinationParameter = null;
            }

            DialogResult = true;
            Close();
        }

        private bool FilterSourceParameter(object obj)
        {
            ParameterOption option = obj as ParameterOption;
            if (option == null)
            {
                return false;
            }

            string search = SourceSearchTextBox != null ? SourceSearchTextBox.Text : null;
            if (string.IsNullOrWhiteSpace(search))
            {
                return true;
            }

            return ContainsIgnoreCase(option.Name, search)
                || ContainsIgnoreCase(option.TypeDisplay, search)
                || ContainsIgnoreCase(option.KindDisplay, search);
        }

        private bool FilterDestinationParameter(object obj)
        {
            ParameterOption option = obj as ParameterOption;
            if (option == null)
            {
                return false;
            }

            string search = DestinationSearchTextBox != null ? DestinationSearchTextBox.Text : null;
            if (string.IsNullOrWhiteSpace(search))
            {
                return true;
            }

            return ContainsIgnoreCase(option.Name, search)
                || ContainsIgnoreCase(option.TypeDisplay, search)
                || ContainsIgnoreCase(option.KindDisplay, search);
        }

        private bool FilterSelectedParameter(object obj)
        {
            ParameterOption option = obj as ParameterOption;
            if (option == null)
            {
                return false;
            }

            string search = SelectedParameterSearchTextBox != null ? SelectedParameterSearchTextBox.Text : null;
            if (string.IsNullOrWhiteSpace(search))
            {
                return true;
            }

            return ContainsIgnoreCase(option.Name, search)
                || ContainsIgnoreCase(option.TypeDisplay, search)
                || ContainsIgnoreCase(option.KindDisplay, search);
        }

        private static bool ContainsIgnoreCase(string text, string search)
        {
            return !string.IsNullOrEmpty(text)
                && text.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void SourceSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_sourceView != null)
            {
                _sourceView.Refresh();
            }
        }

        private void DestinationSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_destinationView != null)
            {
                _destinationView.Refresh();
            }
        }

        private void SelectedParameterSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_selectedParameterView != null)
            {
                _selectedParameterView.Refresh();
            }
        }

        private void SearchTextBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                TextBox textBox = sender as TextBox;
                if (textBox != null)
                {
                    textBox.Text = string.Empty;
                }
            }
        }

        private void ButtonClearSourceSearch_Click(object sender, RoutedEventArgs e)
        {
            SourceSearchTextBox.Text = string.Empty;
            SourceSearchTextBox.Focus();
        }

        private void ButtonClearDestinationSearch_Click(object sender, RoutedEventArgs e)
        {
            DestinationSearchTextBox.Text = string.Empty;
            DestinationSearchTextBox.Focus();
        }

        private void ButtonClearSelectedParameterSearch_Click(object sender, RoutedEventArgs e)
        {
            SelectedParameterSearchTextBox.Text = string.Empty;
            SelectedParameterSearchTextBox.Focus();
        }
    }
}
