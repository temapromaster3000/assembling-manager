#if REVIT2023_OR_GREATER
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
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class SplitScheduleCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uiDocument = commandData?.Application?.ActiveUIDocument;
            if (uiDocument == null)
            {
                TaskDialog.Show(Constants.PluginName, "Необходимо открыть модель.");
                return Result.Cancelled;
            }

            Document document = uiDocument.Document;

            Logger.Info("=== SplitScheduleCommand started ===");
            Logger.Info($"Log file: {Logger.GetLogFilePath()}");
            Logger.Info($"Document: {document.Title}");

            ScheduleSplitService service = new ScheduleSplitService();

            List<ViewTemplateItem> schedules;
            try
            {
                schedules = service.GetSplittableSchedules(document);
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to collect splittable schedules: {ex}");
                TaskDialog.Show(Constants.PluginName, $"Не удалось прочитать спецификации: {ex.Message}");
                return Result.Failed;
            }

            if (schedules.Count == 0)
            {
                TaskDialog.Show(
                    Constants.PluginName,
                    "В модели нет спецификаций, подходящих для разбиения. " +
                    "Спецификации с фильтром «по листу», шаблоны и спецификации ревизий не поддерживаются.");
                return Result.Cancelled;
            }

            Dictionary<int, List<ScheduleSplitPlacement>> placements;
            try
            {
                placements = service.GetPlacementsBySchedule(document);
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to collect schedule placements: {ex}");
                TaskDialog.Show(Constants.PluginName, $"Не удалось прочитать размещения спецификаций: {ex.Message}");
                return Result.Failed;
            }

            SplitScheduleDialog dialog = new SplitScheduleDialog(schedules, placements);
            if (dialog.ShowDialog() != true)
            {
                Logger.Info("User cancelled the split-schedule dialog.");
                return Result.Cancelled;
            }

#pragma warning disable CS0618
            ElementId scheduleElementId = new ElementId(dialog.SelectedScheduleId);
            ElementId anchorElementId = new ElementId(dialog.SelectedInstanceId);
#pragma warning restore CS0618

            ViewSchedule schedule = document.GetElement(scheduleElementId) as ViewSchedule;
            ScheduleSheetInstance anchor = document.GetElement(anchorElementId) as ScheduleSheetInstance;

            if (schedule == null || anchor == null || anchor.ScheduleId != schedule.Id)
            {
                TaskDialog.Show(
                    Constants.PluginName,
                    "Не удалось найти выбранную спецификацию или её размещение. " +
                    "Разместите спецификацию на листе и повторите.");
                return Result.Failed;
            }

            if (!ScheduleSplitService.IsSplittableSchedule(schedule))
            {
                TaskDialog.Show(
                    Constants.PluginName,
                    "Выбранная спецификация не подходит для разбиения. " +
                    "Проверьте, что она не является шаблоном, спецификацией ревизий " +
                    "или спецификацией с фильтром «по листу».");
                return Result.Cancelled;
            }

            if (anchor.Rotation != ViewportRotation.None)
            {
                TaskDialog.Show(
                    Constants.PluginName,
                    "Спецификация размещена с поворотом. Поворот пока не поддерживается: " +
                    "разместите её без поворота и повторите.");
                return Result.Cancelled;
            }

            int existingInstances = CountExistingInstances(document, schedule);
            if (existingInstances > 0)
            {
                TaskDialog confirmation = new TaskDialog(Constants.PluginName)
                {
                    MainInstruction = "Спецификация будет разбита заново",
                    MainContent =
                        $"Найдено размещений: {existingInstances}. Прежние размещения будут удалены. " +
                        "Первый лист останется, спецификация на нём будет подрезана. " +
                        "Остальные сегменты будут размещены на новых листах.",
                    CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                    DefaultButton = TaskDialogResult.No
                };

                if (confirmation.Show() != TaskDialogResult.Yes)
                {
                    Logger.Info("User declined to remove existing schedule instances.");
                    return Result.Cancelled;
                }
            }

            ScheduleSplitResult result = new ScheduleSplitResult();
            Stopwatch stopwatch = Stopwatch.StartNew();

            using (TransactionGroup transactionGroup =
                new TransactionGroup(document, "Assembling Manager: разбить спецификацию"))
            {
                transactionGroup.Start();

                try
                {
                    using (Transaction transaction = new Transaction(document, "Разбить спецификацию на листы"))
                    {
                        FailureHandlingOptions failureOptions = transaction.GetFailureHandlingOptions();
                        failureOptions.SetFailuresPreprocessor(new FailurePreprocessor());
                        transaction.SetFailureHandlingOptions(failureOptions);

                        transaction.Start();

                        service.SplitAndPlace(
                            document,
                            schedule,
                            anchor.Id,
                            dialog.BottomOffsetMm,
                            dialog.RespectGroups,
                            result);

                        transaction.Commit();
                    }

                    transactionGroup.Assimilate();
                }
                catch (Exception ex)
                {
                    Logger.Error($"Split schedule failed: {ex}");
                    transactionGroup.RollBack();
                    message = ex.Message;
                    TaskDialog.Show(
                        Constants.PluginName,
                        $"Не удалось разбить спецификацию:\n{ex.Message}");
                    return Result.Failed;
                }
            }

            stopwatch.Stop();
            result.Elapsed = stopwatch.Elapsed;

            Logger.Info(
                $"=== SplitScheduleCommand finished: segments={result.SegmentCount}, " +
                $"newSheets={result.CreatedSheetsCount}, warnings={result.Warnings.Count}, " +
                $"time={result.Elapsed.TotalSeconds:F2} s ===");

            ShowSummary(result);
            return Result.Succeeded;
        }

        private static int CountExistingInstances(Document document, ViewSchedule schedule)
        {
            return new FilteredElementCollector(document)
                .OfClass(typeof(ScheduleSheetInstance))
                .Cast<ScheduleSheetInstance>()
                .Count(instance => instance.ScheduleId == schedule.Id);
        }

        private static void ShowSummary(ScheduleSplitResult result)
        {
            const int maxLines = 40;

            TaskDialog dialog = new TaskDialog(Constants.PluginName)
            {
                MainInstruction =
                    $"Спецификация разбита на {result.SegmentCount} сегмент(ов).",
                MainContent =
                    $"Новых листов: {result.CreatedSheetsCount}. " +
                    $"Время: {result.Elapsed.TotalSeconds:F1} с."
            };

            if (result.WasMerged)
            {
                dialog.MainContent += "\nПрежнее разбиение слито и построено заново.";
            }

            ScheduleSplitSheet firstSheet =
                result.Sheets.FirstOrDefault(sheet => sheet.SegmentIndex == 0);
            if (firstSheet != null)
            {
                dialog.MainContent +=
                    $"\nПервый лист: {firstSheet.SheetNumber} — {firstSheet.SheetName} " +
                    "(спецификация подрезана).";
            }

            if (result.GroupCount > 0)
            {
                dialog.MainContent +=
                    $"\nГрупп: {result.GroupCount}" +
                    (result.SplitGroupCount > 0
                        ? $", из них длинных (разбито между листами): {result.SplitGroupCount}."
                        : ".");
            }

            List<string> details = new List<string>();

            foreach (ScheduleSplitSheet sheet in result.Sheets.Take(maxLines))
            {
                details.Add($"{sheet.SheetNumber} — {sheet.SheetName} (сегмент {sheet.SegmentIndex + 1})");
            }

            if (result.Sheets.Count > maxLines)
            {
                details.Add($"… и ещё {result.Sheets.Count - maxLines} (полный список в логе)");
            }

            if (result.Warnings.Count > 0)
            {
                details.Add(string.Empty);
                details.Add("Предупреждения:");

                foreach (string warning in result.Warnings.Take(maxLines))
                {
                    details.Add("- " + warning);
                }

                if (result.Warnings.Count > maxLines)
                {
                    details.Add($"… и ещё {result.Warnings.Count - maxLines} (полный список в логе)");
                }
            }

            if (details.Count > 0)
            {
                dialog.ExpandedContent = string.Join("\n", details);
            }

            dialog.Show();
        }
    }
}
#endif
