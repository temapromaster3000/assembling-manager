#if REVIT2023_OR_GREATER
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using AssemblingManager.Core.Models;

namespace AssemblingManager.Revit.Services
{
    /// <summary>
    /// Разбивает длинную спецификацию на сегменты и раскладывает их по листам.
    /// Работает на штатном API сегментов Revit 2023+.
    /// </summary>
    public class ScheduleSplitService
    {
        private const double MillimetersToFeet = 1.0 / 304.8;
        private const double SegmentSafetyGapMm = 3.0;
        private const double MinSizeFeet = 0.02; // ~6 мм
        private const double ToleranceFeet = 0.001;
        private const int MaxSegments = 200;

        public List<ViewTemplateItem> GetSplittableSchedules(Document doc)
        {
            List<ViewTemplateItem> items = new List<ViewTemplateItem>();

            if (doc == null)
            {
                return items;
            }

            List<ViewSchedule> schedules = new FilteredElementCollector(doc)
                .OfClass(typeof(ViewSchedule))
                .Cast<ViewSchedule>()
                .Where(IsSplittableSchedule)
                .OrderBy(s => s.Name)
                .ToList();

            foreach (ViewSchedule schedule in schedules)
            {
#pragma warning disable CS0618
                int id = schedule.Id.IntegerValue;
#pragma warning restore CS0618

                items.Add(new ViewTemplateItem
                {
                    Name = schedule.Name,
                    Id = id
                });
            }

            return items;
        }

        public static bool IsSplittableSchedule(ViewSchedule schedule)
        {
            if (schedule == null || !schedule.IsValidObject)
            {
                return false;
            }

            try
            {
                if (!ScheduleService.IsAvailableSchedule(schedule))
                {
                    return false;
                }

                ScheduleDefinition definition = schedule.Definition;
                if (definition == null)
                {
                    return false;
                }

                if (definition.IsFilteredBySheet)
                {
                    return false;
                }
            }
            catch (Exception ex)
            {
                Logger.Debug($"Schedule '{schedule.Name}' is not splittable: {ex.Message}");
                return false;
            }

            return true;
        }

        public void SplitAndPlace(
            Document doc,
            ViewSchedule schedule,
            ViewSheet masterSheet,
            double marginMm,
            ScheduleSplitResult result)
        {
            if (doc == null)
            {
                throw new ArgumentNullException(nameof(doc));
            }

            if (result == null)
            {
                throw new ArgumentNullException(nameof(result));
            }

            if (schedule == null || !schedule.IsValidObject)
            {
                throw new InvalidOperationException("Спецификация не найдена или недоступна.");
            }

            if (masterSheet == null || !masterSheet.IsValidObject)
            {
                throw new InvalidOperationException("Лист-образец не найден или недоступен.");
            }

            EnsureScheduleCanBeSplit(schedule);

            SheetService sheetService = new SheetService();
            List<ElementId> groupParameterIds = sheetService.GetSheetGroupParameterIds(doc, masterSheet);
            SheetNumberSequence numberSequence = new SheetNumberSequence(doc, masterSheet);

            DeleteExistingInstances(doc, schedule);

            if (schedule.IsSplit())
            {
                MergeAllSegments(schedule);
                result.WasMerged = true;
                doc.Regenerate();
            }

            SheetFrame frame = GetSheetFrame(doc, masterSheet);
            double margin = Math.Max(0.0, marginMm) * MillimetersToFeet;
            double left = frame.Left + margin;
            double right = frame.Right - margin;
            double bottom = frame.Bottom + margin;
            double top = frame.Top - margin;

            if (right - left <= MinSizeFeet || top - bottom <= MinSizeFeet)
            {
                throw new InvalidOperationException(
                    "Свободной площади листа не хватает: уменьшите отступ от рамки штампа или выберите лист большего формата.");
            }

            double usableHeight = top - bottom;
            double usableWidth = right - left;
            XYZ origin = new XYZ(left, top, 0.0);

            int createdSheets = 0;
            ViewSheet firstSheet = CreateSheet(
                doc,
                sheetService,
                masterSheet,
                schedule,
                numberSequence,
                0,
                groupParameterIds);
            createdSheets++;

            ScheduleSheetInstance firstInstance =
                ScheduleSheetInstance.Create(doc, firstSheet.Id, schedule.Id, origin);
            doc.Regenerate();

            AlignToTopLeft(doc, firstInstance, firstSheet, origin);
            doc.Regenerate();

            ScheduleHeights heights = MeasureScheduleHeights(schedule, firstInstance, firstSheet);

            double gap = SegmentSafetyGapMm * MillimetersToFeet;
            double segmentBodyLimit = usableHeight - heights.Title - heights.Header - gap;

            if (heights.Title + heights.Header <= ToleranceFeet)
            {
                // Не удалось измерить заголовок и шапку — закладываем запас по высоте.
                double overhead = usableHeight * 0.15;
                result.Warnings.Add(
                    "Не удалось точно измерить высоту заголовка и шапки спецификации — заложен запас 15 % высоты листа.");
                segmentBodyLimit = usableHeight - overhead - gap;
            }

            if (segmentBodyLimit <= MinSizeFeet)
            {
                throw new InvalidOperationException(
                    "Свободной высоты листа не хватает даже на одну строку спецификации.");
            }

            int desiredSegments = 1;
            if (heights.Rows > 0)
            {
                desiredSegments = (int)Math.Ceiling(heights.Rows / segmentBodyLimit);
                desiredSegments = Math.Max(1, desiredSegments);
            }

            if (heights.Total > usableHeight + ToleranceFeet && desiredSegments < 2)
            {
                desiredSegments = 2;
            }

            if (desiredSegments > MaxSegments)
            {
                desiredSegments = MaxSegments;
                result.Warnings.Add(
                    $"Спецификация очень длинная: число сегментов ограничено {MaxSegments}. Часть строк может не поместиться.");
            }

            if (desiredSegments > 1)
            {
                List<double> limits = new List<double>(desiredSegments - 1);
                for (int i = 0; i < desiredSegments - 1; i++)
                {
                    limits.Add(segmentBodyLimit);
                }

                schedule.Split(limits);
                doc.Regenerate();
            }

            int segmentCount = schedule.IsSplit() ? schedule.GetSegmentCount() : 1;

            EnsureSegmentZeroInstance(doc, schedule, firstSheet, origin);
            doc.Regenerate();

            for (int i = 1; i < segmentCount; i++)
            {
                ViewSheet sheet = CreateSheet(
                    doc,
                    sheetService,
                    masterSheet,
                    schedule,
                    numberSequence,
                    i,
                    groupParameterIds);
                createdSheets++;

                ScheduleSheetInstance.Create(doc, sheet.Id, schedule.Id, origin, i);
            }

            doc.Regenerate();

            AlignSegmentsToTopLeft(doc, schedule, segmentCount, origin);
            doc.Regenerate();

            createdSheets += ExtendOverflowingLastSegment(
                doc,
                sheetService,
                masterSheet,
                schedule,
                numberSequence,
                origin,
                usableHeight,
                segmentBodyLimit,
                groupParameterIds,
                result);

            doc.Regenerate();

            segmentCount = schedule.IsSplit() ? schedule.GetSegmentCount() : 1;

            AddOverflowWarnings(doc, schedule, segmentCount, usableHeight, result);
            AddWidthWarning(doc, schedule, segmentCount, usableWidth, result);
            FillPlacedSheets(doc, schedule, segmentCount, result);

            result.SegmentCount = segmentCount;
            result.CreatedSheetsCount = createdSheets;
        }

        private static void EnsureScheduleCanBeSplit(ViewSchedule schedule)
        {
            if (schedule.IsTemplate)
            {
                throw new InvalidOperationException("Шаблон вида нельзя разбить на листы.");
            }

            if (schedule.IsTitleblockRevisionSchedule)
            {
                throw new InvalidOperationException("Спецификацию ревизий в штампе нельзя разбить на листы.");
            }

            if (schedule.IsInternalKeynoteSchedule)
            {
                throw new InvalidOperationException("Внутреннюю спецификацию ключевых примечаний нельзя разбить на листы.");
            }

            ScheduleDefinition definition = schedule.Definition;
            if (definition == null)
            {
                throw new InvalidOperationException("У спецификации нет настроек — разбиение невозможно.");
            }

            if (definition.IsFilteredBySheet)
            {
                throw new InvalidOperationException(
                    "Спецификация с фильтром «по листу» не поддерживает разбиение. Отключите фильтр и повторите.");
            }
        }

        private static void DeleteExistingInstances(Document doc, ViewSchedule schedule)
        {
            List<ElementId> instanceIds = new FilteredElementCollector(doc)
                .OfClass(typeof(ScheduleSheetInstance))
                .Cast<ScheduleSheetInstance>()
                .Where(instance => instance.ScheduleId == schedule.Id)
                .Select(instance => instance.Id)
                .ToList();

            if (instanceIds.Count > 0)
            {
                doc.Delete(instanceIds);
                Logger.Info($"Deleted {instanceIds.Count} existing schedule instance(s) of '{schedule.Name}'.");
            }
        }

        private static void MergeAllSegments(ViewSchedule schedule)
        {
            int guard = 0;

            while (schedule.IsSplit() && guard++ < MaxSegments)
            {
                int count = schedule.GetSegmentCount();
                if (count <= 1)
                {
                    break;
                }

                schedule.MergeSegments(count - 1, count - 2);
            }

            Logger.Info($"Merged segments of schedule '{schedule.Name}'.");
        }

        private static ViewSheet CreateSheet(
            Document doc,
            SheetService sheetService,
            ViewSheet masterSheet,
            ViewSchedule schedule,
            SheetNumberSequence numberSequence,
            int segmentIndex,
            IList<ElementId> groupParameterIds)
        {
            string sheetName = BuildSheetName(schedule, segmentIndex);
            string sheetNumber = numberSequence.Next();

            ViewSheet sheet = sheetService.CreateSheetCopy(
                doc,
                masterSheet,
                sheetName,
                sheetNumber,
                groupParameterIds);

            Logger.Info($"Created sheet '{sheetNumber}' ('{sheetName}') for schedule '{schedule.Name}', segment {segmentIndex}.");
            return sheet;
        }

        private static string BuildSheetName(ViewSchedule schedule, int segmentIndex)
        {
            string baseName = schedule.Name;
            if (string.IsNullOrWhiteSpace(baseName))
            {
                baseName = "Спецификация";
            }

            string name = SheetService.SanitizeSheetName($"{baseName.Trim()} {segmentIndex + 1}");
            return string.IsNullOrWhiteSpace(name) ? "Спецификация" : name;
        }

        private static void EnsureSegmentZeroInstance(
            Document doc,
            ViewSchedule schedule,
            ViewSheet sheet,
            XYZ origin)
        {
            if (schedule.GetScheduleInstances(0).Count > 0)
            {
                return;
            }

            ScheduleSheetInstance.Create(doc, sheet.Id, schedule.Id, origin, 0);
        }

        private static int ExtendOverflowingLastSegment(
            Document doc,
            SheetService sheetService,
            ViewSheet masterSheet,
            ViewSchedule schedule,
            SheetNumberSequence numberSequence,
            XYZ origin,
            double usableHeight,
            double segmentBodyLimit,
            IList<ElementId> groupParameterIds,
            ScheduleSplitResult result)
        {
            int created = 0;
            int guard = 0;

            while (schedule.IsSplit() && guard++ < MaxSegments)
            {
                int segmentCount = schedule.GetSegmentCount();
                if (segmentCount <= 0)
                {
                    break;
                }

                int lastIndex = segmentCount - 1;
                ScheduleSheetInstance lastInstance = GetFirstInstance(doc, schedule, lastIndex);
                if (lastInstance == null)
                {
                    break;
                }

                ViewSheet lastSheet = doc.GetElement(lastInstance.OwnerViewId) as ViewSheet;
                BoundingBoxXYZ box = lastInstance.get_BoundingBox(lastSheet);
                if (box == null)
                {
                    break;
                }

                double height = box.Max.Y - box.Min.Y;
                if (height <= usableHeight + ToleranceFeet)
                {
                    break;
                }

                double splitHeight = segmentBodyLimit;
                if (splitHeight <= MinSizeFeet)
                {
                    break;
                }

                if (splitHeight >= height - MinSizeFeet)
                {
                    splitHeight = height - MinSizeFeet;
                }

                if (splitHeight <= MinSizeFeet)
                {
                    break;
                }

                try
                {
                    schedule.SplitSegment(lastIndex, new List<double> { splitHeight });
                }
                catch (Exception ex)
                {
                    Logger.Warn($"Could not split overflowing segment {lastIndex} of '{schedule.Name}': {ex.Message}");
                    result.Warnings.Add(
                        $"Не удалось разделить переполненный последний сегмент: {ex.Message}. Проверьте лист вручную.");
                    break;
                }

                doc.Regenerate();

                int newIndex = schedule.GetSegmentCount() - 1;
                ViewSheet newSheet = CreateSheet(
                    doc,
                    sheetService,
                    masterSheet,
                    schedule,
                    numberSequence,
                    newIndex,
                    groupParameterIds);

                ScheduleSheetInstance newInstance =
                    ScheduleSheetInstance.Create(doc, newSheet.Id, schedule.Id, origin, newIndex);
                created++;

                Logger.Info($"Last segment {lastIndex} overflowed ({height:F3} ft > {usableHeight:F3} ft), added segment {newIndex}.");

                doc.Regenerate();
                AlignToTopLeft(doc, newInstance, newSheet, origin);
                doc.Regenerate();
            }

            return created;
        }

        private static ScheduleSheetInstance GetFirstInstance(Document doc, ViewSchedule schedule, int segmentIndex)
        {
            IList<ElementId> ids = schedule.GetScheduleInstances(segmentIndex);
            if (ids == null || ids.Count == 0)
            {
                return null;
            }

            foreach (ElementId id in ids)
            {
                ScheduleSheetInstance instance = doc.GetElement(id) as ScheduleSheetInstance;
                if (instance != null)
                {
                    return instance;
                }
            }

            return null;
        }

        private static ScheduleHeights MeasureScheduleHeights(
            ViewSchedule schedule,
            ScheduleSheetInstance instance,
            ViewSheet sheet)
        {
            ScheduleHeights heights = new ScheduleHeights();

            try
            {
                using (ScheduleHeightsOnSheet measured = schedule.GetScheduleHeightsOnSheet())
                {
                    if (measured != null)
                    {
                        heights.Title = measured.TitleHeight;
                        heights.Header = measured.ColumnHeaderHeight;

                        IList<double> bodyRows = measured.GetBodyRowHeights();
                        if (bodyRows != null)
                        {
                            heights.Rows = bodyRows.Sum();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not measure schedule heights for '{schedule.Name}': {ex.Message}");
            }

            BoundingBoxXYZ box = instance.get_BoundingBox(sheet);
            if (box != null)
            {
                heights.Total = Math.Max(0.0, box.Max.Y - box.Min.Y);
            }

            if (heights.Title + heights.Header + heights.Rows <= ToleranceFeet && heights.Total > 0.0)
            {
                heights.Title = 0.0;
                heights.Header = 0.0;
                heights.Rows = heights.Total;
            }

            return heights;
        }

        private static void AlignSegmentsToTopLeft(
            Document doc,
            ViewSchedule schedule,
            int segmentCount,
            XYZ topLeft)
        {
            for (int i = 0; i < segmentCount; i++)
            {
                ScheduleSheetInstance instance = GetFirstInstance(doc, schedule, i);
                if (instance == null)
                {
                    continue;
                }

                ViewSheet sheet = doc.GetElement(instance.OwnerViewId) as ViewSheet;
                AlignToTopLeft(doc, instance, sheet, topLeft);
            }
        }

        /// <summary>
        /// Выравнивает верхний левый угол размещённой спецификации по заданной точке.
        /// Точка вставки ScheduleSheetInstance.Create может трактоваться по-разному,
        /// поэтому позицию доводим по фактическому габариту.
        /// </summary>
        private static void AlignToTopLeft(
            Document doc,
            ScheduleSheetInstance instance,
            ViewSheet sheet,
            XYZ topLeft)
        {
            if (instance == null || sheet == null || topLeft == null)
            {
                return;
            }

            try
            {
                BoundingBoxXYZ box = instance.get_BoundingBox(sheet);
                if (box == null)
                {
                    return;
                }

                double dx = topLeft.X - box.Min.X;
                double dy = topLeft.Y - box.Max.Y;

                if (Math.Abs(dx) <= ToleranceFeet && Math.Abs(dy) <= ToleranceFeet)
                {
                    return;
                }

                ElementTransformUtils.MoveElement(doc, instance.Id, new XYZ(dx, dy, 0.0));
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not align schedule instance {instance.Id} on sheet '{sheet.SheetNumber}': {ex.Message}");
            }
        }

        private static void AddOverflowWarnings(
            Document doc,
            ViewSchedule schedule,
            int segmentCount,
            double usableHeight,
            ScheduleSplitResult result)
        {
            int reported = 0;

            for (int i = 0; i < segmentCount; i++)
            {
                ScheduleSheetInstance instance = GetFirstInstance(doc, schedule, i);
                if (instance == null)
                {
                    continue;
                }

                ViewSheet sheet = doc.GetElement(instance.OwnerViewId) as ViewSheet;
                BoundingBoxXYZ box = instance.get_BoundingBox(sheet);
                if (box == null)
                {
                    continue;
                }

                double height = box.Max.Y - box.Min.Y;
                if (height <= usableHeight + ToleranceFeet)
                {
                    continue;
                }

                result.Warnings.Add(
                    $"Сегмент {i + 1} выше свободной высоты листа " +
                    $"({height / MillimetersToFeet:F0} мм против {usableHeight / MillimetersToFeet:F0} мм). " +
                    "Проверьте лист вручную.");

                if (++reported >= 5)
                {
                    break;
                }
            }
        }

        private static void AddWidthWarning(
            Document doc,
            ViewSchedule schedule,
            int segmentCount,
            double usableWidth,
            ScheduleSplitResult result)
        {
            double maxWidth = 0.0;

            for (int i = 0; i < segmentCount; i++)
            {
                ScheduleSheetInstance instance = GetFirstInstance(doc, schedule, i);
                if (instance == null)
                {
                    continue;
                }

                ViewSheet sheet = doc.GetElement(instance.OwnerViewId) as ViewSheet;
                BoundingBoxXYZ box = instance.get_BoundingBox(sheet);
                if (box == null)
                {
                    continue;
                }

                maxWidth = Math.Max(maxWidth, box.Max.X - box.Min.X);
            }

            if (maxWidth > usableWidth + ToleranceFeet)
            {
                double widthMm = maxWidth / MillimetersToFeet;
                double usableMm = usableWidth / MillimetersToFeet;
                result.Warnings.Add(
                    $"Ширина спецификации ({widthMm:F0} мм) больше свободной ширины листа ({usableMm:F0} мм). " +
                    "Уменьшите ширину столбцов или выберите лист большего формата.");
            }
        }

        private static void FillPlacedSheets(
            Document doc,
            ViewSchedule schedule,
            int segmentCount,
            ScheduleSplitResult result)
        {
            result.Sheets.Clear();

            for (int i = 0; i < segmentCount; i++)
            {
                ScheduleSheetInstance instance = GetFirstInstance(doc, schedule, i);
                if (instance == null)
                {
                    continue;
                }

                ViewSheet sheet = doc.GetElement(instance.OwnerViewId) as ViewSheet;
                if (sheet == null)
                {
                    continue;
                }

                result.Sheets.Add(new ScheduleSplitSheet
                {
                    SheetNumber = sheet.SheetNumber,
                    SheetName = sheet.Name,
                    SegmentIndex = i
                });
            }
        }

        private static SheetFrame GetSheetFrame(Document doc, ViewSheet sheet)
        {
            FamilyInstance titleBlock = new FilteredElementCollector(doc, sheet.Id)
                .OfCategory(BuiltInCategory.OST_TitleBlocks)
                .OfClass(typeof(FamilyInstance))
                .Cast<FamilyInstance>()
                .FirstOrDefault();

            if (titleBlock != null)
            {
                BoundingBoxXYZ box = titleBlock.get_BoundingBox(sheet);
                if (box != null && box.Max.X > box.Min.X && box.Max.Y > box.Min.Y)
                {
                    return new SheetFrame
                    {
                        Left = box.Min.X,
                        Right = box.Max.X,
                        Bottom = box.Min.Y,
                        Top = box.Max.Y
                    };
                }
            }

            BoundingBoxUV outline = sheet.Outline;
            return new SheetFrame
            {
                Left = outline.Min.U,
                Right = outline.Max.U,
                Bottom = outline.Min.V,
                Top = outline.Max.V
            };
        }

        private sealed class ScheduleHeights
        {
            public double Title { get; set; }
            public double Header { get; set; }
            public double Rows { get; set; }
            public double Total { get; set; }
        }

        private struct SheetFrame
        {
            public double Left;
            public double Right;
            public double Bottom;
            public double Top;
        }

        /// <summary>
        /// Выдаёт свободные номера листов, продолжая нумерацию листа-образца.
        /// </summary>
        private sealed class SheetNumberSequence
        {
            private readonly HashSet<string> _used;
            private readonly string _prefix;
            private readonly int _width;
            private long _next;

            public SheetNumberSequence(Document doc, ViewSheet masterSheet)
            {
                _used = new HashSet<string>(
                    new FilteredElementCollector(doc)
                        .OfClass(typeof(ViewSheet))
                        .Cast<ViewSheet>()
                        .Select(sheet => sheet.SheetNumber?.Trim() ?? string.Empty)
                        .Where(number => number.Length > 0),
                    StringComparer.OrdinalIgnoreCase);

                string baseNumber = masterSheet.SheetNumber?.Trim() ?? string.Empty;
                int digitStart = baseNumber.Length;
                while (digitStart > 0 && char.IsDigit(baseNumber[digitStart - 1]))
                {
                    digitStart--;
                }

                if (digitStart < baseNumber.Length
                    && long.TryParse(baseNumber.Substring(digitStart), out long parsed))
                {
                    _prefix = baseNumber.Substring(0, digitStart);
                    _width = baseNumber.Length - digitStart;
                    _next = parsed + 1;
                }
                else
                {
                    _prefix = baseNumber + "-";
                    _width = 2;
                    _next = 1;
                }

                long max = _next - 1;
                foreach (string number in _used)
                {
                    if (!number.StartsWith(_prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string suffix = number.Substring(_prefix.Length);
                    if (suffix.Length == 0 || !suffix.All(char.IsDigit))
                    {
                        continue;
                    }

                    if (long.TryParse(suffix, out long value) && value > max)
                    {
                        max = value;
                    }
                }

                _next = max + 1;
            }

            public string Next()
            {
                while (true)
                {
                    string candidate = _width > 0
                        ? _prefix + _next.ToString("D" + _width)
                        : _prefix + _next;

                    _next++;

                    if (_used.Add(candidate))
                    {
                        return candidate;
                    }
                }
            }
        }
    }
}
#endif
