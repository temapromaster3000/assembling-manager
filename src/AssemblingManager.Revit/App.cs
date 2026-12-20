using System;
using System.IO;
using System.Reflection;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;
using AssemblingManager.Core.Common;
using AssemblingManager.Revit.Commands;
using AssemblingManager.Revit.Mcp;
using AssemblingManager.Revit.Services;

namespace AssemblingManager.Revit
{
    public class App : IExternalApplication
    {
        internal static McpBridgeService McpBridge { get; private set; }

        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                string tabName = Constants.PluginName;
                application.CreateRibbonTab(tabName);

                string assemblyPath = Assembly.GetExecutingAssembly().Location;

                RibbonPanel settingsPanel = application.CreateRibbonPanel(tabName, "Настройки");
                PushButtonData settingsButtonData = new PushButtonData(
                    "Settings",
                    "Настройки",
                    assemblyPath,
                    "AssemblingManager.Revit.Commands.SettingsCommand");

                PushButton settingsButton = settingsPanel.AddItem(settingsButtonData) as PushButton;
                settingsButton.ToolTip = "Версия плагина и проверка обновлений.";
                settingsButton.LargeImage = LoadEmbeddedImage("AssemblingManager.Revit.Resources.Settings32.png");
                settingsButton.Image = LoadEmbeddedImage("AssemblingManager.Revit.Resources.Settings16.png");

                RibbonPanel assembliesPanel = application.CreateRibbonPanel(tabName, "Сборки");
                RibbonPanel sheetsPanel = application.CreateRibbonPanel(tabName, "Листы");
                RibbonPanel draftingPanel = application.CreateRibbonPanel(tabName, "Оформление");
                RibbonPanel pipesPanel = application.CreateRibbonPanel(tabName, "Трубы");

                PushButtonData buttonData = new PushButtonData(
                    "CreateAssemblyViews",
                    "Сформировать\nвиды",
                    assemblyPath,
                    "AssemblingManager.Revit.Commands.CreateAssemblyViewsCommand");

                PushButton button = assembliesPanel.AddItem(buttonData) as PushButton;
                button.ToolTip = "Создать планы, разрезы и 3D виды для всех сборок в модели.";
                button.LargeImage = LoadEmbeddedImage("AssemblingManager.Revit.Resources.CreateViews32.png");
                button.Image = LoadEmbeddedImage("AssemblingManager.Revit.Resources.CreateViews16.png");

                PushButtonData renameButtonData = new PushButtonData(
                    "RenameAssemblies",
                    "Переименовать\nвиды",
                    assemblyPath,
                    "AssemblingManager.Revit.Commands.RenameAssembliesCommand");

                PushButton renameButton = assembliesPanel.AddItem(renameButtonData) as PushButton;
                renameButton.ToolTip = "Найти переименованные сборки и привести имена видов, значение параметра и фильтры к текущему имени сборки.";
                renameButton.LargeImage = LoadEmbeddedImage("AssemblingManager.Revit.Resources.Rename32.png");
                renameButton.Image = LoadEmbeddedImage("AssemblingManager.Revit.Resources.Rename16.png");

                PushButtonData assignExistingButtonData = new PushButtonData(
                    "AssignExistingElements",
                    "Добавить\nсуществующее",
                    assemblyPath,
                    "AssemblingManager.Revit.Commands.AssignExistingElementsCommand");

                PushButton assignExistingButton = assembliesPanel.AddItem(assignExistingButtonData) as PushButton;
                assignExistingButton.ToolTip = "Записать в параметр выбранных существующих элементов (и их вложенных семейств) имя выбранной сборки, чтобы они попадали под фильтр видов этой сборки.";
                assignExistingButton.LargeImage = LoadEmbeddedImage("AssemblingManager.Revit.Resources.AddExisting32.png");
                assignExistingButton.Image = LoadEmbeddedImage("AssemblingManager.Revit.Resources.AddExisting16.png");

                PushButtonData placeViewsButtonData = new PushButtonData(
                    "PlaceViewsOnSheets",
                    "Разместить\nна листах",
                    assemblyPath,
                    "AssemblingManager.Revit.Commands.PlaceViewsOnSheetsCommand");

                PushButton placeViewsButton = sheetsPanel.AddItem(placeViewsButtonData) as PushButton;
                placeViewsButton.ToolTip = "Скопировать лист-образец для каждого объекта из выбранной группы видов и разместить виды вокруг листа.";
                placeViewsButton.LargeImage = LoadEmbeddedImage("AssemblingManager.Revit.Resources.PlaceSheets32.png");
                placeViewsButton.Image = LoadEmbeddedImage("AssemblingManager.Revit.Resources.PlaceSheets16.png");

#if REVIT2023_OR_GREATER
                PushButtonData splitScheduleButtonData = new PushButtonData(
                    "SplitSchedule",
                    "Разбить\nспецификацию",
                    assemblyPath,
                    "AssemblingManager.Revit.Commands.SplitScheduleCommand");

                PushButton splitScheduleButton = sheetsPanel.AddItem(splitScheduleButtonData) as PushButton;
                splitScheduleButton.ToolTip = "Разбить длинную спецификацию на сегменты по высоте листа. Сначала разместите спецификацию на первом листе.";
                splitScheduleButton.LargeImage = LoadEmbeddedImage("AssemblingManager.Revit.Resources.SplitSchedule32.png");
                splitScheduleButton.Image = LoadEmbeddedImage("AssemblingManager.Revit.Resources.SplitSchedule16.png");
#endif

                PushButtonData sortSheetsButtonData = new PushButtonData(
                    "SortSheets",
                    "Сортировка листов",
                    assemblyPath,
                    "AssemblingManager.Revit.Commands.SortSheetsCommand");

                PushButton sortSheetsButton = sheetsPanel.AddItem(sortSheetsButtonData) as PushButton;
                sortSheetsButton.ToolTip = "Удалить пустые листы, привести имена листов к именам сборок и перенумеровать листы выбранной группы.";
                sortSheetsButton.LargeImage = LoadEmbeddedImage("AssemblingManager.Revit.Resources.SortSheets32.png");
                sortSheetsButton.Image = LoadEmbeddedImage("AssemblingManager.Revit.Resources.SortSheets16.png");

                PushButtonData exportDwgButtonData = new PushButtonData(
                    "ExportSheetsDwg",
                    "Экспорт\nв DWG",
                    assemblyPath,
                    "AssemblingManager.Revit.Commands.ExportSheetsCommand");

                PushButton exportDwgButton = sheetsPanel.AddItem(exportDwgButtonData) as PushButton;
                exportDwgButton.ToolTip = "Пакетно выгрузить выбранные листы в отдельные DWG без внешних ссылок. Подходит для сборки в один файл через ModPlus.";
                exportDwgButton.LargeImage = LoadEmbeddedImage("AssemblingManager.Revit.Resources.ExportDwg32.png");
                exportDwgButton.Image = LoadEmbeddedImage("AssemblingManager.Revit.Resources.ExportDwg16.png");

                PushButtonData positionsButtonData = new PushButtonData(
                    "AssignAssemblyPositions",
                    "Проставить\nпозиции",
                    assemblyPath,
                    "AssemblingManager.Revit.Commands.AssignAssemblyPositionsCommand");

                PushButton positionsButton = draftingPanel.AddItem(positionsButtonData) as PushButton;
                positionsButton.ToolTip = "Проставить номера позиций по строкам выбранных спецификаций и пропустить строки по ключевым словам.";
                positionsButton.LargeImage = LoadEmbeddedImage("AssemblingManager.Revit.Resources.Positions32.png");
                positionsButton.Image = LoadEmbeddedImage("AssemblingManager.Revit.Resources.Positions16.png");

                PushButtonData parameterTransferButtonData = new PushButtonData(
                    "ParameterTransfer",
                    "Перенести\nпараметры",
                    assemblyPath,
                    "AssemblingManager.Revit.Commands.ParameterTransferCommand");

                PushButton parameterTransferButton = draftingPanel.AddItem(parameterTransferButtonData) as PushButton;
                parameterTransferButton.ToolTip = "Перенести значение параметра модели в параметр проекта или записать значение параметра выбранных семейств в их вложенные общие семейства.";
                parameterTransferButton.LargeImage = LoadEmbeddedImage("AssemblingManager.Revit.Resources.ParameterTransfer32.png");
                parameterTransferButton.Image = LoadEmbeddedImage("AssemblingManager.Revit.Resources.ParameterTransfer16.png");

                PushButtonData neighborAxesButtonData = new PushButtonData(
                    "PlaceNeighborAxes",
                    "Ближайшие\nоси",
                    assemblyPath,
                    "AssemblingManager.Revit.Commands.PlaceNeighborAxesCommand");

                PushButton neighborAxesButton = draftingPanel.AddItem(neighborAxesButtonData) as PushButton;
                neighborAxesButton.ToolTip = "На планах и разрезах выбранных сборок, где видна только одна ось, поставить маркер «Ближайшие оси - марка» с именами соседних осей.";
                neighborAxesButton.LargeImage = LoadEmbeddedImage("AssemblingManager.Revit.Resources.NeighborAxes32.png");
                neighborAxesButton.Image = LoadEmbeddedImage("AssemblingManager.Revit.Resources.NeighborAxes16.png");

                PushButtonData pipeAxesButtonData = new PushButtonData(
                    "PipeAxesLines",
                    "Оси\nтрубопроводов",
                    assemblyPath,
                    "AssemblingManager.Revit.Commands.PipeAxisLinesCommand");

                PushButton pipeAxesButton = draftingPanel.AddItem(pipeAxesButtonData) as PushButton;
                pipeAxesButton.ToolTip = "Построить осевые линии трубопроводов на планах и разрезах выбранных сборок аннотационными линиями выбранного стиля (дисциплина вида не меняется).";
                pipeAxesButton.LargeImage = LoadEmbeddedImage("AssemblingManager.Revit.Resources.PipeAxes32.png");
                pipeAxesButton.Image = LoadEmbeddedImage("AssemblingManager.Revit.Resources.PipeAxes16.png");

                PushButtonData checkElevationsButtonData = new PushButtonData(
                    "CheckElevations",
                    "Проверка\nотметок",
                    assemblyPath,
                    "AssemblingManager.Revit.Commands.CheckElevationsCommand");

                PushButton checkElevationsButton = draftingPanel.AddItem(checkElevationsButtonData) as PushButton;
                checkElevationsButton.ToolTip = "Проверить комплект листов: найти листы, ни на одном виде которых нет высотных отметок.";
                checkElevationsButton.LargeImage = LoadEmbeddedImage("AssemblingManager.Revit.Resources.CheckElevations32.png");
                checkElevationsButton.Image = LoadEmbeddedImage("AssemblingManager.Revit.Resources.CheckElevations16.png");

                PushButtonData sortamentsButtonData = new PushButtonData(
                    "Sortaments",
                    "Сортаменты",
                    assemblyPath,
                    "AssemblingManager.Revit.Commands.SortamentsCommand");

                PushButton sortamentsButton = pipesPanel.AddItem(sortamentsButtonData) as PushButton;
                sortamentsButton.ToolTip = "Просмотр и редактирование каталогов размеров трубопроводов.";
                sortamentsButton.LargeImage = LoadEmbeddedImage("AssemblingManager.Revit.Resources.Sortaments32.png");
                sortamentsButton.Image = LoadEmbeddedImage("AssemblingManager.Revit.Resources.Sortaments16.png");

                try
                {
                    McpBridge = new McpBridgeService(application.ControlledApplication.VersionNumber);
                    McpBridge.StartIfEnabled();
                }
                catch (Exception ex)
                {
                    Logger.Error("[MCP] Bridge initialization failed: " + ex);
                }

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                TaskDialog.Show(Constants.PluginName, $"Ошибка при создании вкладки: {ex.Message}");
                return Result.Failed;
            }
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            CheckElevationsCommand.CloseActiveDialog();

            try
            {
                McpBridge?.Dispose();
                McpBridge = null;
            }
            catch (Exception ex)
            {
                Logger.Error("[MCP] Bridge shutdown failed: " + ex);
            }

            return Result.Succeeded;
        }

        private static BitmapImage LoadEmbeddedImage(string resourceName)
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            using Stream stream = assembly.GetManifestResourceStream(resourceName);
            if (stream == null)
            {
                return null;
            }

            BitmapImage image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
    }
}
