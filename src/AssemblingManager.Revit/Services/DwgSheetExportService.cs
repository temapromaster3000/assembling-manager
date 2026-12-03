using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using AssemblingManager.Core.Models;

namespace AssemblingManager.Revit.Services
{
    /// <summary>Один лист в плане экспорта: имя файла и причина пропуска (если есть).</summary>
    public class DwgExportPlanItem
    {
        public ViewSheet Sheet { get; set; }

        public string FileName { get; set; }

        public string SkipReason { get; set; }

        public bool WillExport
        {
            get { return string.IsNullOrEmpty(SkipReason); }
        }
    }

    /// <summary>
    /// Пакетный экспорт листов в DWG: один файл на лист, без внешних ссылок.
    /// Такой формат ожидает ModPlus «Объединение листов Revit».
    /// </summary>
    public class DwgSheetExportService
    {
        private const int MaxFullPathLength = 240;
        private const string DwgExtension = ".dwg";

        private static readonly HashSet<string> ReservedFileNames = new HashSet<string>(
            new[]
            {
                "CON", "PRN", "AUX", "NUL",
                "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
            },
            StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Строит план: какие файлы появятся и какие листы придётся пропустить.
        /// Имена стабилизированы (одинаковый план у диалога и у экспорта).
        /// </summary>
        public List<DwgExportPlanItem> BuildPlan(IEnumerable<ViewSheet> sheets, DwgExportSettings settings)
        {
            List<DwgExportPlanItem> plan = new List<DwgExportPlanItem>();

            if (sheets == null)
            {
                return plan;
            }

            string folder = settings != null ? settings.Folder : null;
            string prefix = settings != null && settings.FileNamePrefix != null
                ? settings.FileNamePrefix
                : string.Empty;

            HashSet<string> usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (ViewSheet sheet in sheets)
            {
                if (sheet == null)
                {
                    continue;
                }

                DwgExportPlanItem item = new DwgExportPlanItem { Sheet = sheet };

                if (sheet.IsPlaceholder)
                {
                    item.SkipReason = "лист-заполнитель";
                }
                else if (!sheet.CanBePrinted)
                {
                    item.SkipReason = "лист нельзя напечатать";
                }

                string number = sheet.SheetNumber != null ? sheet.SheetNumber.Trim() : string.Empty;
                string name = SheetService.GetSheetName(sheet);
                name = name != null ? name.Trim() : string.Empty;

                string baseName = BuildBaseName(prefix, number, name, folder);

                if (string.IsNullOrEmpty(item.SkipReason))
                {
                    baseName = MakeUnique(baseName, usedNames, folder);
                }

                item.FileName = baseName;
                plan.Add(item);
            }

            return plan;
        }

        public DwgExportResult Export(
            Document document,
            IList<DwgExportPlanItem> plan,
            DwgExportSettings settings,
            Action<int, int, string> progress,
            Func<bool> isCancellationRequested)
        {
            if (document == null)
            {
                throw new ArgumentNullException(nameof(document));
            }

            if (plan == null)
            {
                throw new ArgumentNullException(nameof(plan));
            }

            if (settings == null || string.IsNullOrWhiteSpace(settings.Folder))
            {
                throw new ArgumentException("Не выбрана папка для экспорта.", nameof(settings));
            }

            if (!OptionalFunctionalityUtils.IsDWGExportAvailable())
            {
                throw new InvalidOperationException(
                    "В установленном Revit недоступен экспорт в DWG. Проверьте установку модуля экспорта.");
            }

            string folder = settings.Folder.Trim();
            Directory.CreateDirectory(folder);

            DwgExportResult result = new DwgExportResult
            {
                Folder = folder,
                TotalCount = plan.Count
            };

            Stopwatch stopwatch = Stopwatch.StartNew();

            using (DWGExportOptions options = CreateOptions(document, settings))
            {
                options.MergedViews = true;

                for (int index = 0; index < plan.Count; index++)
                {
                    if (isCancellationRequested != null && isCancellationRequested())
                    {
                        result.Canceled = true;
                        Logger.Info("DWG export canceled by user.");
                        break;
                    }

                    DwgExportPlanItem item = plan[index];
                    string label = BuildLabel(item.Sheet);

                    progress?.Invoke(index, plan.Count, label);

                    if (!item.WillExport)
                    {
                        result.SkippedCount++;
                        result.Entries.Add(new DwgExportLogEntry
                        {
                            Kind = DwgExportEntryKind.Skipped,
                            SheetNumber = item.Sheet.SheetNumber,
                            SheetName = SheetService.GetSheetName(item.Sheet),
                            FileName = item.FileName,
                            Message = item.SkipReason
                        });

                        Logger.Warn($"DWG export skipped '{label}': {item.SkipReason}.");
                        progress?.Invoke(index + 1, plan.Count, label);
                        continue;
                    }

                    string fullPath = Path.Combine(folder, item.FileName + DwgExtension);
                    bool overwritten = File.Exists(fullPath);

                    try
                    {
                        List<ElementId> viewIds = new List<ElementId> { item.Sheet.Id };
                        bool exported = document.Export(folder, item.FileName, viewIds, options);

                        if (!exported)
                        {
                            result.FailedCount++;
                            result.Entries.Add(new DwgExportLogEntry
                            {
                                Kind = DwgExportEntryKind.Failed,
                                SheetNumber = item.Sheet.SheetNumber,
                                SheetName = SheetService.GetSheetName(item.Sheet),
                                FileName = item.FileName,
                                Message = "Revit вернул «не выполнено»."
                            });

                            Logger.Error($"DWG export returned false for '{label}'.");
                        }
                        else
                        {
                            result.ExportedCount++;

                            if (overwritten)
                            {
                                result.OverwrittenCount++;
                            }

                            result.Entries.Add(new DwgExportLogEntry
                            {
                                Kind = DwgExportEntryKind.Exported,
                                SheetNumber = item.Sheet.SheetNumber,
                                SheetName = SheetService.GetSheetName(item.Sheet),
                                FileName = item.FileName + DwgExtension
                            });

                            Logger.Info($"DWG exported '{label}' -> '{fullPath}'.");
                        }
                    }
                    catch (Exception ex)
                    {
                        result.FailedCount++;
                        result.Entries.Add(new DwgExportLogEntry
                        {
                            Kind = DwgExportEntryKind.Failed,
                            SheetNumber = item.Sheet.SheetNumber,
                            SheetName = SheetService.GetSheetName(item.Sheet),
                            FileName = item.FileName,
                            Message = ex.Message
                        });

                        Logger.Error($"DWG export failed for '{label}': {ex}");
                    }

                    progress?.Invoke(index + 1, plan.Count, label);
                }
            }

            stopwatch.Stop();
            result.Elapsed = stopwatch.Elapsed;

            Logger.Info(
                $"DWG export finished: {result.ExportedCount} exported, {result.SkippedCount} skipped, " +
                $"{result.FailedCount} failed, {result.OverwrittenCount} overwritten, " +
                $"{result.Elapsed.TotalSeconds:F1} s{(result.Canceled ? ", canceled" : string.Empty)}.");

            return result;
        }

        public int CountExistingFiles(IEnumerable<DwgExportPlanItem> plan, string folder)
        {
            if (plan == null || string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                return 0;
            }

            int count = 0;

            foreach (DwgExportPlanItem item in plan)
            {
                if (!item.WillExport || string.IsNullOrEmpty(item.FileName))
                {
                    continue;
                }

                if (File.Exists(Path.Combine(folder, item.FileName + DwgExtension)))
                {
                    count++;
                }
            }

            return count;
        }

        private static DWGExportOptions CreateOptions(Document document, DwgExportSettings settings)
        {
            if (!string.IsNullOrWhiteSpace(settings.SetupName))
            {
                try
                {
                    Logger.Info($"DWG export setup: '{settings.SetupName}'.");
                    return DWGExportOptions.GetPredefinedOptions(document, settings.SetupName);
                }
                catch (Exception ex)
                {
                    Logger.Warn(
                        $"Could not load DWG export setup '{settings.SetupName}', using defaults: {ex.Message}");
                }
            }

            return new DWGExportOptions();
        }

        private static string BuildLabel(ViewSheet sheet)
        {
            string number = sheet.SheetNumber != null ? sheet.SheetNumber.Trim() : string.Empty;
            string name = SheetService.GetSheetName(sheet);
            name = name != null ? name.Trim() : string.Empty;

            return string.IsNullOrEmpty(number) ? name : number + " — " + name;
        }

        private static string BuildBaseName(string prefix, string number, string name, string folder)
        {
            string baseName;

            if (!string.IsNullOrEmpty(number) && !string.IsNullOrEmpty(name))
            {
                baseName = number + " - " + name;
            }
            else if (!string.IsNullOrEmpty(number))
            {
                baseName = number;
            }
            else if (!string.IsNullOrEmpty(name))
            {
                baseName = name;
            }
            else
            {
                baseName = "Лист";
            }

            baseName = prefix + baseName;
            baseName = SanitizeFileName(baseName);

            int maxLength = GetMaxBaseLength(folder);
            if (baseName.Length > maxLength)
            {
                baseName = baseName.Substring(0, maxLength).Trim().TrimEnd('.');
            }

            if (baseName.Length == 0)
            {
                baseName = "Лист";
            }

            if (ReservedFileNames.Contains(baseName))
            {
                baseName = "_" + baseName;
            }

            return baseName;
        }

        private static string MakeUnique(string baseName, HashSet<string> usedNames, string folder)
        {
            string candidate = baseName;
            int suffix = 2;

            while (usedNames.Contains(candidate))
            {
                string suffixText = " (" + suffix + ")";
                int maxLength = GetMaxBaseLength(folder) - suffixText.Length;
                string trimmed = baseName.Length > maxLength
                    ? baseName.Substring(0, maxLength).TrimEnd()
                    : baseName;

                candidate = trimmed + suffixText;
                suffix++;
            }

            usedNames.Add(candidate);
            return candidate;
        }

        private static int GetMaxBaseLength(string folder)
        {
            int available = MaxFullPathLength - DwgExtension.Length;

            if (!string.IsNullOrEmpty(folder))
            {
                available -= folder.TrimEnd('\\', '/').Length + 1;
            }

            if (available < 40)
            {
                available = 40;
            }

            if (available > 170)
            {
                available = 170;
            }

            return available;
        }

        private static string SanitizeFileName(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            char[] invalidChars = Path.GetInvalidFileNameChars();
            HashSet<char> invalid = new HashSet<char>(invalidChars);
            StringBuilder builder = new StringBuilder(value.Length);
            bool previousWasSeparator = false;

            foreach (char c in value)
            {
                char output;

                if (invalid.Contains(c) || c < 0x20)
                {
                    output = '-';
                }
                else
                {
                    output = c;
                }

                if (output == '-' && previousWasSeparator)
                {
                    continue;
                }

                builder.Append(output);
                previousWasSeparator = output == '-';
            }

            string result = builder.ToString().Trim();
            result = result.TrimEnd('.', ' ');

            while (result.IndexOf("  ", StringComparison.Ordinal) >= 0)
            {
                result = result.Replace("  ", " ");
            }

            return result;
        }
    }
}
