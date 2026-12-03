using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using AssemblingManager.Core.Common;
using AssemblingManager.Core.Models;
using AssemblingManager.Revit.Services;
using AssemblingManager.Revit.Views;

namespace AssemblingManager.Revit.Commands
{
    /// <summary>
    /// Пакетный экспорт выбранных листов в отдельные DWG (один файл на лист,
    /// без внешних ссылок). Подходит для последующей сборки в ModPlus.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class ExportSheetsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIApplication uiApplication = commandData.Application;
            Document document = uiApplication.ActiveUIDocument?.Document;

            if (document == null)
            {
                TaskDialog.Show(Constants.PluginName, "Необходимо открыть модель.");
                return Result.Cancelled;
            }

            Logger.Info("=== ExportSheetsCommand started ===");
            Logger.Info($"Log file: {Logger.GetLogFilePath()}");
            Logger.Info($"Document: {document.Title}");

            if (!OptionalFunctionalityUtils.IsDWGExportAvailable())
            {
                Logger.Warn("DWG export is not available in this Revit installation.");
                TaskDialog.Show(
                    Constants.PluginName,
                    "В установленном Revit недоступен экспорт в DWG.\n" +
                    "Проверьте установку модуля экспорта (в Revit LT экспорт DWG недоступен).");
                return Result.Failed;
            }

            BrowserGroupService browserGroupService = new BrowserGroupService();
            List<SheetGroupNode> sheetRoots;

            try
            {
                sheetRoots = Logger.Time("BuildSheetTree", () => browserGroupService.BuildSheetTree(document));
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to build sheet tree: {ex}");
                TaskDialog.Show(Constants.PluginName, $"Не удалось прочитать структуру диспетчера листов: {ex.Message}");
                return Result.Failed;
            }

            int totalSheets = sheetRoots.Sum(root => root.CountSheets());

            if (totalSheets == 0)
            {
                Logger.Warn("No sheets found. Command cancelled.");
                TaskDialog.Show(Constants.PluginName, "В модели нет листов.");
                return Result.Cancelled;
            }

            DwgExportSettings settings = ExportSettingsStorage.Load();

            ExportSheetsDialog dialog = new ExportSheetsDialog(document, sheetRoots, settings);
            bool? dialogResult = dialog.ShowDialog();

            if (dialogResult != true
                || dialog.SelectedSheets == null
                || dialog.SelectedSheets.Count == 0)
            {
                Logger.Info("User cancelled the DWG export dialog.");
                return Result.Cancelled;
            }

            settings = dialog.Settings;

            DwgSheetExportService exportService = new DwgSheetExportService();
            List<DwgExportPlanItem> plan = exportService.BuildPlan(dialog.SelectedSheets, settings);

            Logger.Info(
                $"DWG export planned: {plan.Count} sheets, {plan.Count(item => item.WillExport)} to export, " +
                $"folder '{settings.Folder}', setup '{settings.SetupName ?? "(default)"}'.");

            ExportSettingsStorage.Save(settings);

            int existingCount = exportService.CountExistingFiles(plan, settings.Folder);

            if (existingCount > 0)
            {
                TaskDialog confirmation = new TaskDialog(Constants.PluginName);
                confirmation.MainInstruction = $"В папке уже есть файлы: {existingCount}.";
                confirmation.MainContent = "Перезаписать их новыми DWG?";
                confirmation.CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No;
                confirmation.DefaultButton = TaskDialogResult.No;

                if (confirmation.Show() != TaskDialogResult.Yes)
                {
                    Logger.Info("User declined to overwrite existing DWG files.");
                    return Result.Cancelled;
                }
            }

            DwgExportResult result = null;
            ExportProgressDialog progressDialog = new ExportProgressDialog(plan.Count);

            try
            {
                progressDialog.Show();
                progressDialog.Pump();

                result = exportService.Export(
                    document,
                    plan,
                    settings,
                    (done, total, label) =>
                    {
                        progressDialog.SetProgress(done, total, label);
                        progressDialog.Pump();
                    },
                    () => progressDialog.IsCancellationRequested);
            }
            catch (Exception ex)
            {
                Logger.Error($"DWG export failed: {ex}");
                TaskDialog.Show(Constants.PluginName, $"Экспорт не выполнен: {ex.Message}");
                return Result.Failed;
            }
            finally
            {
                progressDialog.Finish();
            }

            Logger.Info(
                $"=== ExportSheetsCommand finished: {result.ExportedCount} exported, " +
                $"{result.SkippedCount} skipped, {result.FailedCount} failed ===");

            ExportReportDialog reportDialog = new ExportReportDialog(result);
            reportDialog.ShowDialog();

            if (settings.OpenFolderAfterExport && result.ExportedCount > 0)
            {
                OpenFolder(result.Folder);
            }

            return Result.Succeeded;
        }

        private static void OpenFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder))
            {
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not open export folder '{folder}': {ex.Message}");
            }
        }
    }
}
