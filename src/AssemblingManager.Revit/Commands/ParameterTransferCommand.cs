using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using AssemblingManager.Core.Common;
using AssemblingManager.Revit.Services;
using AssemblingManager.Revit.Views;

namespace AssemblingManager.Revit.Commands
{
    [Transaction(TransactionMode.Manual)]
    [Regeneration(RegenerationOption.Manual)]
    public class ParameterTransferCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIApplication uiApplication = commandData?.Application;
            UIDocument uiDocument = uiApplication?.ActiveUIDocument;
            Document document = uiDocument?.Document;

            if (document == null)
            {
                TaskDialog.Show(Constants.PluginName, "Необходимо открыть модель.");
                return Result.Cancelled;
            }

            Logger.Info("=== ParameterTransferCommand started ===");
            Logger.Info($"Document: {document.Title}");

            ParameterTransferService service = new ParameterTransferService();
            ModelParameterCatalog modelCatalog;

            try
            {
                modelCatalog = Logger.Time("ParameterTransfer.BuildModelCatalog", () => service.BuildModelParameterCatalog(document));
                Logger.Info($"Model parameter catalog built: {modelCatalog.Parameters.Count} parameters, {modelCatalog.ElementIds.Count} elements.");
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to build model parameter catalog: {ex}");
                TaskDialog.Show(
                    Constants.PluginName,
                    $"Не удалось прочитать параметры модели: {ex.Message}");
                return Result.Failed;
            }

            List<ElementId> selectedFamilyIds = CollectPreselectedFamilyInstances(uiDocument, document);
            int initialTabIndex = 0;

            while (true)
            {
                SelectedFamilyCatalog familyCatalog;

                try
                {
                    familyCatalog = service.BuildSelectedFamilyCatalog(document, selectedFamilyIds);
                }
                catch (Exception ex)
                {
                    Logger.Error($"Failed to build selected family parameter catalog: {ex}");
                    TaskDialog.Show(
                        Constants.PluginName,
                        $"Не удалось прочитать параметры выбранных семейств: {ex.Message}");
                    return Result.Failed;
                }

                ParameterTransferDialog dialog = new ParameterTransferDialog(
                    document,
                    service,
                    modelCatalog,
                    familyCatalog,
                    initialTabIndex);

                bool? dialogResult = dialog.ShowDialog();

                if (dialog.PickFamiliesRequested)
                {
                    Logger.Info("Family selection requested from dialog.");

                    IList<Reference> references;

                    try
                    {
                        references = uiDocument.Selection.PickObjects(
                            ObjectType.Element,
                            new FamilyInstanceSelectionFilter(),
                            "Выберите одно или несколько семейств в модели (Ctrl — несколько), затем нажмите «Готово».");
                    }
                    catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                    {
                        Logger.Info("Family selection cancelled by user.");
                        initialTabIndex = 1;
                        continue;
                    }
                    catch (Exception ex)
                    {
                        Logger.Error($"Family selection failed: {ex}");
                        TaskDialog.Show(
                            Constants.PluginName,
                            $"Не удалось выбрать семейства: {ex.Message}");
                        initialTabIndex = 1;
                        continue;
                    }

                    List<ElementId> pickedIds = references
                        .Where(r => r != null && r.ElementId != null)
                        .Select(r => r.ElementId)
                        .Distinct()
                        .ToList();

                    List<ElementId> validFamilyIds = new List<ElementId>();
                    foreach (ElementId id in pickedIds)
                    {
                        if (document.GetElement(id) is FamilyInstance)
                        {
                            validFamilyIds.Add(id);
                        }
                    }

                    selectedFamilyIds = validFamilyIds;
                    initialTabIndex = 1;
                    Logger.Info($"Picked {selectedFamilyIds.Count} family instances.");
                    continue;
                }

                if (dialogResult != true)
                {
                    Logger.Info("Parameter transfer cancelled by user.");
                    return Result.Cancelled;
                }

                if (dialog.AcceptedTabIndex == 0)
                {
                    return ExecuteModelTransfer(
                        document,
                        service,
                        modelCatalog,
                        dialog.AcceptedSourceParameter,
                        dialog.AcceptedDestinationParameter,
                        ref message);
                }

                return ExecuteNestedTransfer(
                    document,
                    service,
                    selectedFamilyIds,
                    dialog.AcceptedSourceParameter,
                    ref message);
            }
        }

        private static Result ExecuteModelTransfer(
            Document document,
            ParameterTransferService service,
            ModelParameterCatalog catalog,
            ParameterOption source,
            ParameterOption destination,
            ref string message)
        {
            Logger.Info(
                $"Model transfer started: source '{source.Name}' ({source.KindDisplay}, {source.TypeDisplay}), " +
                $"destination '{destination.Name}' ({destination.KindDisplay}, {destination.TypeDisplay}).");

            ParameterTransferPreview preview;

            try
            {
                preview = Logger.Time(
                    "ParameterTransfer.PrepareModelTransfer",
                    () => service.PrepareModelTransfer(document, catalog, source, destination));
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to prepare model transfer: {ex}");
                message = ex.Message;
                return Result.Failed;
            }

            LogPreview(preview);

            if (!ConfirmOverwrite(preview, "Перенести значения"))
            {
                Logger.Info("User declined overwriting existing destination values.");
                return Result.Cancelled;
            }

            ParameterTransferResult result;

            try
            {
                result = Logger.Time(
                    "ParameterTransfer.ApplyModelTransfer",
                    () => service.ApplyTransfer(document, preview, source, destination));
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to apply model transfer: {ex}");
                message = ex.Message;
                return Result.Failed;
            }

            Logger.Info(
                $"Model transfer finished: written {result.WrittenCount} of {result.PlannedWriteCount} planned " +
                $"(nested: {result.WrittenNestedCount}, own: {result.WrittenOwnCount}), failed: {result.FailedCount}.");

            ShowSummary(result);
            return Result.Succeeded;
        }

        private static Result ExecuteNestedTransfer(
            Document document,
            ParameterTransferService service,
            IList<ElementId> selectedFamilyIds,
            ParameterOption source,
            ref string message)
        {
            Logger.Info(
                $"Nested transfer started: source '{source.Name}' ({source.KindDisplay}, {source.TypeDisplay}), " +
                $"selected families: {selectedFamilyIds.Count}.");

            ParameterTransferPreview preview;

            try
            {
                preview = Logger.Time(
                    "ParameterTransfer.PrepareNestedTransfer",
                    () => service.PrepareNestedTransfer(document, selectedFamilyIds, source));
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to prepare nested transfer: {ex}");
                message = ex.Message;
                return Result.Failed;
            }

            LogPreview(preview);

            if (!ConfirmOverwrite(preview, "Записать вложенным"))
            {
                Logger.Info("User declined overwriting existing destination values.");
                return Result.Cancelled;
            }

            ParameterTransferResult result;

            try
            {
                result = Logger.Time(
                    "ParameterTransfer.ApplyNestedTransfer",
                    () => service.ApplyTransfer(document, preview, source, null));
            }
            catch (Exception ex)
            {
                Logger.Error($"Failed to apply nested transfer: {ex}");
                message = ex.Message;
                return Result.Failed;
            }

            Logger.Info(
                $"Nested transfer finished: written {result.WrittenCount} of {result.PlannedWriteCount} planned, " +
                $"failed: {result.FailedCount}.");

            ShowSummary(result);
            return Result.Succeeded;
        }

        private static List<ElementId> CollectPreselectedFamilyInstances(UIDocument uiDocument, Document document)
        {
            List<ElementId> result = new List<ElementId>();

            try
            {
                foreach (ElementId id in uiDocument.Selection.GetElementIds())
                {
                    if (id == null || id == ElementId.InvalidElementId)
                    {
                        continue;
                    }

                    Element element = document.GetElement(id);
                    if (element is FamilyInstance)
                    {
                        result.Add(id);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not read current selection: {ex.Message}");
            }

            return result;
        }

        private static bool ConfirmOverwrite(ParameterTransferPreview preview, string title)
        {
            if (preview.OverwriteCount <= 0)
            {
                return true;
            }

            string destination = string.IsNullOrEmpty(preview.DestinationParameterName)
                ? "параметр-приёмник"
                : $"параметр «{preview.DestinationParameterName}»";

            string text =
                $"У {preview.OverwriteCount} из {preview.Writes.Count} элементов, которые планируется заполнить, " +
                $"{destination} уже заполнен другим значением.{Environment.NewLine}{Environment.NewLine}" +
                "Перезаписать существующие значения?";

            MessageBoxResult answer = MessageBox.Show(
                text,
                title,
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            return answer == MessageBoxResult.Yes;
        }

        private static void LogPreview(ParameterTransferPreview preview)
        {
            Logger.Info(
                $"Preview: source='{preview.SourceParameterName}', destination='{preview.DestinationParameterName}', " +
                $"selectedFamilies={preview.SelectedFamilyCount}, sourceFilled={preview.SourceFilledCount}, " +
                $"sourceRoots={preview.SourceRootCount}, targets={preview.TargetCount}, writes={preview.Writes.Count}, " +
                $"overwrite={preview.OverwriteCount}, same={preview.AlreadySameCount}, " +
                $"missing={preview.SkippedMissingParameterCount} [{string.Join(", ", preview.MissingParameterCategories)}], " +
                $"readOnly={preview.SkippedReadOnlyCount}, incompatible={preview.SkippedIncompatibleCount}, " +
                $"sourceMissing={preview.SkippedSourceMissingCount}, sourceEmpty={preview.SkippedSourceEmptyCount}.");
        }

        private static void ShowSummary(ParameterTransferResult result)
        {
            string title = result.IsNestedTransfer ? "Записать вложенным" : "Перенести значения";
            MessageBox.Show(
                BuildSummary(result),
                title,
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private static string BuildSummary(ParameterTransferResult result)
        {
            List<string> lines = new List<string>();

            if (!result.IsNestedTransfer)
            {
                lines.Add($"Параметр-источник: «{result.SourceParameterName}».");
                lines.Add($"Параметр-приёмник: «{result.DestinationParameterName}».");
                lines.Add($"Исходный параметр заполнен у {result.SourceFilledCount} эл. модели (источников значений: {result.SourceRootCount}).");
                lines.Add($"Обработано элементов (включая вложенные общие семейства): {result.TargetCount}.");
            }
            else
            {
                lines.Add($"Параметр: «{result.SourceParameterName}».");
                lines.Add($"Выбрано семейств: {result.SelectedFamilyCount}; с заполненным параметром: {result.SourceFilledCount} (источников значений: {result.SourceRootCount}).");
                lines.Add($"Обработано вложенных общих семейств: {result.TargetCount}.");
            }

            lines.Add(string.Empty);
            lines.Add(
                $"Записано значений: {result.WrittenCount} из {result.PlannedWriteCount} запланированных " +
                $"(вложенным общим семействам: {result.WrittenNestedCount}, корневым элементам: {result.WrittenOwnCount}).");

            if (result.AlreadySameCount > 0)
            {
                lines.Add($"Уже совпадало значений: {result.AlreadySameCount}.");
            }

            if (result.OverwriteCount > 0)
            {
                lines.Add($"Перезаписано уже заполненных значений: {result.OverwriteCount}.");
            }

            if (result.SkippedMissingParameterCount > 0)
            {
                string categories = string.Empty;

                if (result.MissingParameterCategories != null && result.MissingParameterCategories.Count > 0)
                {
                    List<string> shown = result.MissingParameterCategories.Take(8).ToList();
                    categories = $" (категории: {string.Join(", ", shown)}";

                    if (result.MissingParameterCategories.Count > shown.Count)
                    {
                        categories += $" и ещё {result.MissingParameterCategories.Count - shown.Count}";
                    }

                    categories += ")";
                }

                lines.Add($"Пропущено (нет нужного параметра): {result.SkippedMissingParameterCount}{categories}.");
            }

            if (result.SkippedReadOnlyCount > 0)
            {
                lines.Add($"Пропущено (параметр только для чтения): {result.SkippedReadOnlyCount}.");
            }

            if (result.SkippedIncompatibleCount > 0)
            {
                lines.Add($"Пропущено (тип параметра не совпадает): {result.SkippedIncompatibleCount}.");
            }

            if (result.SkippedSourceMissingCount > 0)
            {
                lines.Add($"Пропущено выбранных семейств (нет исходного параметра): {result.SkippedSourceMissingCount}.");
            }

            if (result.SkippedSourceEmptyCount > 0)
            {
                lines.Add($"Пропущено выбранных семейств (исходный параметр не заполнен): {result.SkippedSourceEmptyCount}.");
            }

            if (result.FailedCount > 0)
            {
                lines.Add($"Не удалось записать: {result.FailedCount} (подробности в логе).");
            }

            if (result.WrittenCount == 0 && result.FailedCount == 0)
            {
                lines.Add("Изменений нет.");
            }

            return string.Join(Environment.NewLine, lines);
        }

        private sealed class FamilyInstanceSelectionFilter : ISelectionFilter
        {
            public bool AllowElement(Element elem)
            {
                return elem is FamilyInstance;
            }

            public bool AllowReference(Reference reference, XYZ position)
            {
                return true;
            }
        }
    }
}
