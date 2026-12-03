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
    /// Точку вставки задаёт пользователь: он сам размещает спецификацию на первом
    /// листе, а плагин читает это размещение и подрезает спецификацию по высоте.
    /// </summary>
    public class ScheduleSplitService
    {
        private const double MillimetersToFeet = 1.0 / 304.8;
        private const double SegmentSafetyGapMm = 0.5;
        private const double SegmentFitMarginMm = 1.0;
        private const double MinSizeFeet = 0.02; // ~6 мм
        private const double ToleranceFeet = 0.001;
        private const double BoundingBoxToleranceFeet = 5.0 / 304.8; // запас на буфер bbox
        private const int MaxSegments = 200;
        private const int MaxExistingSegments = 10000;
        private const int MaxOverflowSplits = 20;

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
                items.Add(new ViewTemplateItem
                {
                    Name = schedule.Name,
                    Id = GetElementIdValue(schedule.Id)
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

        /// <summary>
        /// Собирает все размещения спецификаций по листам, сгруппированные по id спецификации.
        /// Нужно диалогу, чтобы показать, на каком листе спецификация уже стоит.
        /// </summary>
        public Dictionary<int, List<ScheduleSplitPlacement>> GetPlacementsBySchedule(Document doc)
        {
            Dictionary<int, List<ScheduleSplitPlacement>> placements =
                new Dictionary<int, List<ScheduleSplitPlacement>>();

            if (doc == null)
            {
                return placements;
            }

            List<ScheduleSheetInstance> instances = new FilteredElementCollector(doc)
                .OfClass(typeof(ScheduleSheetInstance))
                .Cast<ScheduleSheetInstance>()
                .Where(instance => !instance.IsTitleblockRevisionSchedule)
                .ToList();

            foreach (ScheduleSheetInstance instance in instances)
            {
                ViewSheet sheet = doc.GetElement(instance.OwnerViewId) as ViewSheet;
                if (sheet == null)
                {
                    continue;
                }

                int scheduleId = GetElementIdValue(instance.ScheduleId);
                if (scheduleId < 0)
                {
                    continue;
                }

                if (!placements.TryGetValue(scheduleId, out List<ScheduleSplitPlacement> list))
                {
                    list = new List<ScheduleSplitPlacement>();
                    placements[scheduleId] = list;
                }

                list.Add(new ScheduleSplitPlacement
                {
                    InstanceId = GetElementIdValue(instance.Id),
                    SheetId = GetElementIdValue(sheet.Id),
                    SheetNumber = sheet.SheetNumber,
                    SheetName = sheet.Name,
                    SegmentIndex = instance.SegmentIndex,
                    IsRotated = instance.Rotation != ViewportRotation.None
                });
            }

            foreach (List<ScheduleSplitPlacement> list in placements.Values)
            {
                list.Sort((left, right) =>
                {
                    int bySegment = left.SegmentIndex.CompareTo(right.SegmentIndex);
                    if (bySegment != 0)
                    {
                        return bySegment;
                    }

                    return string.Compare(
                        left.SheetNumber,
                        right.SheetNumber,
                        StringComparison.OrdinalIgnoreCase);
                });
            }

            return placements;
        }

        /// <summary>
        /// Разбивает спецификацию, используя существующее размещение как точку вставки.
        /// Первый лист не пересоздаётся: на нём остаётся подрезанный первый сегмент.
        /// </summary>
        public void SplitAndPlace(
            Document doc,
            ViewSchedule schedule,
            ElementId anchorInstanceId,
            double bottomOffsetMm,
            bool respectGroups,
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

            EnsureScheduleCanBeSplit(schedule);

            ScheduleSheetInstance anchor = doc.GetElement(anchorInstanceId) as ScheduleSheetInstance;
            if (anchor == null || !anchor.IsValidObject)
            {
                throw new InvalidOperationException(
                    "Размещение спецификации не найдено. Разместите спецификацию на листе и повторите.");
            }

            if (anchor.ScheduleId != schedule.Id)
            {
                throw new InvalidOperationException(
                    "Выбранное размещение относится к другой спецификации. Выберите спецификацию заново.");
            }

            if (anchor.Rotation != ViewportRotation.None)
            {
                throw new InvalidOperationException(
                    "Спецификация размещена с поворотом. Поворот пока не поддерживается: " +
                    "разместите её без поворота и повторите.");
            }

            ViewSheet anchorSheet = doc.GetElement(anchor.OwnerViewId) as ViewSheet;
            if (anchorSheet == null)
            {
                throw new InvalidOperationException("Не удалось определить лист размещения спецификации.");
            }

            XYZ anchorPoint = anchor.Point;
            if (anchorPoint == null)
            {
                throw new InvalidOperationException("Не удалось прочитать точку вставки спецификации.");
            }

            double bottomOffset = Math.Max(0.0, bottomOffsetMm) * MillimetersToFeet;

            // ViewSheet.Outline включает все элементы на листе, в том числе длинную
            // спецификацию, уходящую за край. Поэтому границу берём по рамке титульного блока.
            SheetFrame frame = GetSheetFrame(doc, anchorSheet);
            double bottomBoundary = frame.Bottom + bottomOffset;

            if (anchorPoint.Y - bottomBoundary <= MinSizeFeet)
            {
                throw new InvalidOperationException(
                    "На листе не хватает места: спецификация размещена слишком близко к нижней границе. " +
                    "Разместите её выше или уменьшите отступ от низа рамки.");
            }

            BoundingBoxUV sheetOutline = anchorSheet.Outline;
            Logger.Info(
                $"Anchor for '{schedule.Name}': sheet '{anchorSheet.SheetNumber}', " +
                $"point ({anchorPoint.X:F3}, {anchorPoint.Y:F3}) ft, offset {bottomOffsetMm:F1} mm.");
            Logger.Info(
                $"Sheet frame '{anchorSheet.SheetNumber}': left={frame.Left:F3}, right={frame.Right:F3}, " +
                $"bottom={frame.Bottom:F3}, top={frame.Top:F3} ft; titleblock={frame.HasTitleBlock}; " +
                $"outline=({sheetOutline.Min.U:F3},{sheetOutline.Min.V:F3})-" +
                $"({sheetOutline.Max.U:F3},{sheetOutline.Max.V:F3}) ft.");

            if (!frame.HasTitleBlock)
            {
                result.Warnings.Add(
                    "На первом листе нет титульного блока. Нижняя граница взята по outline листа " +
                    "и может включать размещённую спецификацию — проверьте оформление.");
            }

            SheetService sheetService = new SheetService();

            ElementId targetCollectionId = ElementId.InvalidElementId;
#if REVIT2025_OR_GREATER
            targetCollectionId = anchorSheet.SheetCollectionId;

            if (targetCollectionId == null
                || targetCollectionId == ElementId.InvalidElementId)
            {
                targetCollectionId =
                    CreateSheetCollectionForSeries(doc, schedule, result);

                if (targetCollectionId != null
                    && targetCollectionId != ElementId.InvalidElementId)
                {
                    try
                    {
                        anchorSheet.SheetCollectionId = targetCollectionId;
                        Logger.Info(
                            $"Moved first sheet '{anchorSheet.SheetNumber}' " +
                            "to the new sheet collection.");
                    }
                    catch (Exception ex)
                    {
                        Logger.Warn(
                            $"Could not move first sheet '{anchorSheet.SheetNumber}' " +
                            $"to the new sheet collection: {ex.Message}");
                        result.Warnings.Add(
                            "Не удалось перенести первый лист в новую коллекцию листов: " +
                            ex.Message + ". Нумерация может быть с пропусками.");
                    }
                }
            }
#endif

            SheetNumberSequence numberSequence =
                new SheetNumberSequence(doc, anchorSheet, targetCollectionId);

            // Сливаем прежнее разбиение до замера: так высоты строк относятся ко всей спецификации.
            if (schedule.IsSplit())
            {
                MergeAllSegments(schedule);
                result.WasMerged = true;
                doc.Regenerate();
            }

            bool groupingConfigured = respectGroups && HasGroupHeadersConfigured(schedule);
            ScheduleHeights heights = MeasureScheduleHeights(
                doc,
                schedule,
                anchorSheet,
                anchorPoint,
                groupingConfigured,
                result);

            double titleHeight = heights.Title;
            double headerHeight = heights.Header;
            double gap = SegmentSafetyGapMm * MillimetersToFeet;
            double availableTotal = anchorPoint.Y - bottomBoundary;
            double realBodyLimit = availableTotal - titleHeight - headerHeight;
            double bodyLimit = realBodyLimit - gap;

            Logger.Info(
                $"Schedule heights: title={titleHeight / MillimetersToFeet:F1} mm, " +
                $"header={headerHeight / MillimetersToFeet:F1} mm, " +
                $"body rows={heights.RowHeights.Count}, " +
                $"body sum={heights.Rows / MillimetersToFeet:F1} mm, " +
                $"bbox total={heights.Total / MillimetersToFeet:F1} mm.");
            Logger.Info(
                $"Available: bottom={bottomBoundary / MillimetersToFeet:F1} mm, " +
                $"total={availableTotal / MillimetersToFeet:F1} mm, " +
                $"real body={realBodyLimit / MillimetersToFeet:F1} mm, " +
                $"body limit={bodyLimit / MillimetersToFeet:F1} mm.");

            if (bodyLimit <= MinSizeFeet)
            {
                throw new InvalidOperationException(
                    "Свободной высоты листа не хватает даже на одну строку спецификации. " +
                    "Уменьшите отступ от низа рамки или разместите спецификацию выше.");
            }

            List<double> limits;
            bool groupsUsed = false;

            if (groupingConfigured && heights.BodyRowsAligned && heights.HasGroupHeaders)
            {
                List<ScheduleGroup> groups = BuildGroups(heights.BodyRows, heights.Header);
                LogBodyRows(heights.BodyRows);
                LogGroups(groups, bodyLimit);

                limits = PackGroups(groups, bodyLimit, realBodyLimit, result);
                result.GroupCount = groups.Count;
                groupsUsed = true;

                Logger.Info(
                    $"Group-aware packing: {groups.Count} group(s), " +
                    $"{result.SplitGroupCount} long group(s) split.");
            }
            else
            {
                if (groupingConfigured)
                {
                    result.Warnings.Add(
                        "Заголовки групп не распознаны — разбиение выполнено по строкам. " +
                        "В логе есть первые строки таблицы для диагностики.");
                    LogBodyRows(heights.BodyRows);
                }

                limits = BuildSegmentLimits(heights, bodyLimit, result);
                Logger.Info("Row-based packing (groups are not used).");
            }

            Logger.Info(
                $"Planned segments: {limits.Count + 1}; body limits: {FormatLimits(limits)}; " +
                $"groups used={groupsUsed}.");

            DeleteExistingInstances(doc, schedule);
            doc.Regenerate();

            if (limits.Count > 0)
            {
                schedule.Split(limits);
                doc.Regenerate();
            }

            int segmentCount = schedule.IsSplit() ? schedule.GetSegmentCount() : 1;

            Logger.Info($"Split '{schedule.Name}' into {segmentCount} segment(s).");
            for (int i = 0; i < segmentCount; i++)
            {
                try
                {
                    double borderHeight = schedule.GetSegmentHeight(i);
                    if (borderHeight < 1.0e9)
                    {
                        Logger.Info(
                            $"  Segment {i} border height: {borderHeight / MillimetersToFeet:F1} mm.");
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warn($"Could not read height of segment {i}: {ex.Message}");
                }
            }

            // Первый сегмент возвращаем на исходный лист в ту же точку.
            ScheduleSheetInstance firstInstance = limits.Count > 0
                ? ScheduleSheetInstance.Create(doc, anchorSheet.Id, schedule.Id, anchorPoint, 0)
                : ScheduleSheetInstance.Create(doc, anchorSheet.Id, schedule.Id, anchorPoint);

            EnsurePoint(firstInstance, anchorPoint);

            doc.Regenerate();

            int createdSheets = 0;
            for (int i = 1; i < segmentCount; i++)
            {
                ViewSheet sheet = CreateSheet(
                    doc,
                    sheetService,
                    anchorSheet,
                    schedule,
                    numberSequence,
                    i,
                    targetCollectionId);
                createdSheets++;

                ScheduleSheetInstance segmentInstance =
                    ScheduleSheetInstance.Create(doc, sheet.Id, schedule.Id, anchorPoint, i);
                EnsurePoint(segmentInstance, anchorPoint);
            }

            doc.Regenerate();

            createdSheets += ExtendOverflowingLastSegment(
                doc,
                sheetService,
                anchorSheet,
                schedule,
                numberSequence,
                anchorPoint,
                titleHeight + headerHeight,
                bottomOffset,
                targetCollectionId,
                result);

            doc.Regenerate();

            segmentCount = schedule.IsSplit() ? schedule.GetSegmentCount() : 1;

            AddOverflowWarnings(
                doc,
                schedule,
                segmentCount,
                anchorPoint,
                bottomOffset,
                result);
            AddWidthWarning(doc, schedule, segmentCount, result);
            FillPlacedSheets(doc, schedule, segmentCount, result);
            LogSegmentBoxes(doc, schedule, segmentCount);

            if (result.WasMerged && segmentCount == 1)
            {
                result.Warnings.Add(
                    "После слияния спецификация помещается на одном листе. " +
                    "Прежние лишние листы не удалялись — проверьте модель.");
            }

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

            while (schedule.IsSplit() && guard++ < MaxExistingSegments)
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
            ElementId targetCollectionId)
        {
            string sheetName = BuildSheetName(schedule, segmentIndex);
            string sheetNumber = numberSequence.Next();

            ViewSheet sheet = sheetService.CreateSheetCopyWithAllParameters(
                doc,
                masterSheet,
                sheetName,
                sheetNumber,
                targetCollectionId);

            DeleteNonTitleBlockScheduleInstances(doc, sheet);

            Logger.Info(
                $"Created sheet '{sheetNumber}' ('{sheetName}') for schedule '{schedule.Name}', " +
                $"segment {segmentIndex}.");
            return sheet;
        }

        private static void DeleteNonTitleBlockScheduleInstances(
            Document doc,
            ViewSheet sheet)
        {
            List<ElementId> ids = new FilteredElementCollector(doc, sheet.Id)
                .OfClass(typeof(ScheduleSheetInstance))
                .Cast<ScheduleSheetInstance>()
                .Where(instance => !instance.IsTitleblockRevisionSchedule)
                .Select(instance => instance.Id)
                .ToList();

            if (ids.Count > 0)
            {
                doc.Delete(ids);
                Logger.Info(
                    $"Removed {ids.Count} copied schedule instance(s) from " +
                    $"new sheet '{sheet.SheetNumber}'.");
            }
        }

#if REVIT2025_OR_GREATER
        private static ElementId CreateSheetCollectionForSeries(
            Document doc,
            ViewSchedule schedule,
            ScheduleSplitResult result)
        {
            string baseName = string.IsNullOrWhiteSpace(schedule?.Name)
                ? "Спецификация"
                : schedule.Name.Trim();

            string name = SheetService.SanitizeSheetName(
                $"Assembling Manager — {baseName}");

            if (string.IsNullOrWhiteSpace(name))
            {
                name = "Assembling Manager";
            }

            if (name.Length > 80)
            {
                name = name.Substring(0, 80).Trim();
            }

            HashSet<string> usedNames = new HashSet<string>(
                new FilteredElementCollector(doc)
                    .OfClass(typeof(SheetCollection))
                    .Cast<SheetCollection>()
                    .Select(collection => collection.Name ?? string.Empty)
                    .Where(existing => existing.Length > 0),
                StringComparer.OrdinalIgnoreCase);

            string candidate = name;
            int suffix = 2;
            while (usedNames.Contains(candidate))
            {
                candidate = $"{name} ({suffix++})";
            }

            try
            {
                SheetCollection collection =
                    SheetCollection.Create(doc, candidate);

                Logger.Info(
                    $"Created sheet collection '{candidate}' for the split series.");

                return collection.Id;
            }
            catch (Exception ex)
            {
                Logger.Warn(
                    $"Could not create sheet collection '{candidate}': {ex.Message}");
                result.Warnings.Add(
                    $"Не удалось создать коллекцию листов '{candidate}': " +
                    ex.Message + ". Нумерация будет общей для проекта.");
                return ElementId.InvalidElementId;
            }
        }
#endif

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

        /// <summary>
        /// Дополнительная страховка: если последний сегмент всё же выше листа,
        /// дробим его ещё раз и создаём ещё один лист.
        /// </summary>
        private static int ExtendOverflowingLastSegment(
            Document doc,
            SheetService sheetService,
            ViewSheet anchorSheet,
            ViewSchedule schedule,
            SheetNumberSequence numberSequence,
            XYZ anchorPoint,
            double overheadHeight,
            double bottomOffset,
            ElementId targetCollectionId,
            ScheduleSplitResult result)
        {
            int created = 0;
            int guard = 0;

            while (schedule.IsSplit() && guard++ < MaxOverflowSplits)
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
                BoundingBoxXYZ box = lastSheet != null ? lastInstance.get_BoundingBox(lastSheet) : null;
                if (box == null)
                {
                    break;
                }

                SheetFrame lastFrame = GetSheetFrame(doc, lastSheet);
                double lastBottomBoundary = lastFrame.Bottom + bottomOffset;
                double lastAvailableTotal = anchorPoint.Y - lastBottomBoundary;
                double lastBodyLimit =
                    lastAvailableTotal - overheadHeight - SegmentSafetyGapMm * MillimetersToFeet;

                if (lastBodyLimit <= MinSizeFeet)
                {
                    result.Warnings.Add(
                        $"На листе {lastSheet.SheetNumber} не хватает высоты для сегмента. " +
                        "Проверьте размер листа.");
                    break;
                }

                double height = box.Max.Y - box.Min.Y;
                if (height <= lastAvailableTotal + BoundingBoxToleranceFeet)
                {
                    break;
                }

                double bodyHeight = Math.Max(0.0, height - overheadHeight);
                if (bodyHeight <= lastBodyLimit + BoundingBoxToleranceFeet)
                {
                    break;
                }

                double splitHeight = lastBodyLimit;
                if (splitHeight >= bodyHeight - MinSizeFeet)
                {
                    splitHeight = bodyHeight - MinSizeFeet;
                }

                if (splitHeight <= MinSizeFeet)
                {
                    break;
                }

                int beforeCount = segmentCount;

                try
                {
                    schedule.SplitSegment(lastIndex, new List<double> { splitHeight });
                }
                catch (Exception ex)
                {
                    Logger.Warn(
                        $"Could not split overflowing segment {lastIndex} of '{schedule.Name}': {ex.Message}");
                    result.Warnings.Add(
                        $"Не удалось разделить переполненный последний сегмент: {ex.Message}. " +
                        "Проверьте лист вручную.");
                    break;
                }

                doc.Regenerate();

                int newIndex = schedule.GetSegmentCount() - 1;
                if (newIndex <= lastIndex || schedule.GetSegmentCount() <= beforeCount)
                {
                    break;
                }

                // Если старый сегмент остался без строк, дробление бесполезно:
                // значит одна строка выше страницы. Возвращаем всё как было.
                BoundingBoxXYZ oldBox = lastInstance.IsValidObject
                    ? lastInstance.get_BoundingBox(lastSheet)
                    : null;
                double oldBodyHeight = oldBox != null
                    ? Math.Max(0.0, oldBox.Max.Y - oldBox.Min.Y - overheadHeight)
                    : 0.0;

                if (oldBodyHeight <= MinSizeFeet)
                {
                    schedule.MergeSegments(newIndex, lastIndex);
                    doc.Regenerate();
                    result.Warnings.Add(
                        "Не удалось поделить последний сегмент: одна строка выше полезной высоты листа. " +
                        "Проверьте лист вручную.");
                    break;
                }

                ViewSheet newSheet = CreateSheet(
                    doc,
                    sheetService,
                    anchorSheet,
                    schedule,
                    numberSequence,
                    newIndex,
                    targetCollectionId);

                ScheduleSheetInstance newInstance =
                    ScheduleSheetInstance.Create(doc, newSheet.Id, schedule.Id, anchorPoint, newIndex);
                EnsurePoint(newInstance, anchorPoint);
                created++;

                Logger.Info(
                    $"Last segment {lastIndex} overflowed ({height:F3} ft > " +
                    $"{lastAvailableTotal:F3} ft), added segment {newIndex}.");

                doc.Regenerate();
            }

            return created;
        }

        private static void EnsurePoint(ScheduleSheetInstance instance, XYZ point)
        {
            if (instance == null || !instance.IsValidObject || point == null)
            {
                return;
            }

            try
            {
                XYZ current = instance.Point;
                if (current == null || !current.IsAlmostEqualTo(point, ToleranceFeet))
                {
                    instance.Point = point;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not set point of schedule instance {instance.Id}: {ex.Message}");
            }
        }

        private static ScheduleSheetInstance GetFirstInstance(
            Document doc,
            ViewSchedule schedule,
            int segmentIndex)
        {
            IList<ElementId> ids = null;

            try
            {
                ids = schedule.GetScheduleInstances(segmentIndex);
            }
            catch (Exception ex)
            {
                Logger.Warn(
                    $"Could not get schedule instances for segment {segmentIndex} of '{schedule.Name}': " +
                    ex.Message);
            }

            if (ids != null)
            {
                foreach (ElementId id in ids)
                {
                    ScheduleSheetInstance instance = doc.GetElement(id) as ScheduleSheetInstance;
                    if (instance != null)
                    {
                        return instance;
                    }
                }
            }

            // Для неразбитой спецификации индекс сегмента может быть -1.
            if (segmentIndex <= 0 && !schedule.IsSplit())
            {
                return new FilteredElementCollector(doc)
                    .OfClass(typeof(ScheduleSheetInstance))
                    .Cast<ScheduleSheetInstance>()
                    .FirstOrDefault(instance => instance.ScheduleId == schedule.Id);
            }

            return null;
        }

        private static ScheduleSheetInstance GetAnyInstance(Document doc, ViewSchedule schedule)
        {
            return new FilteredElementCollector(doc)
                .OfClass(typeof(ScheduleSheetInstance))
                .Cast<ScheduleSheetInstance>()
                .FirstOrDefault(instance =>
                    instance.ScheduleId == schedule.Id && !instance.IsTitleblockRevisionSchedule);
        }

        private static ScheduleHeights MeasureScheduleHeights(
            Document doc,
            ViewSchedule schedule,
            ViewSheet sheet,
            XYZ anchorPoint,
            bool readBodyRows,
            ScheduleSplitResult result)
        {
            ScheduleHeights heights = new ScheduleHeights();

            ScheduleSheetInstance existing = GetAnyInstance(doc, schedule);
            if (existing != null)
            {
                ViewSheet existingSheet = doc.GetElement(existing.OwnerViewId) as ViewSheet;
                BoundingBoxXYZ existingBox =
                    existingSheet != null ? existing.get_BoundingBox(existingSheet) : null;
                if (existingBox != null)
                {
                    heights.Total = Math.Max(0.0, existingBox.Max.Y - existingBox.Min.Y);
                }
            }

            if (TryReadHeights(schedule, heights))
            {
                NormalizeVisibility(schedule, heights);
                if (readBodyRows)
                {
                    ReadBodyRows(schedule, heights);
                }
                ApplyTotalHeightFallback(heights);
                return heights;
            }

            // Запасной путь: временно размещаем спецификацию, чтобы измерить её.
            ScheduleSheetInstance temp = null;
            try
            {
                temp = ScheduleSheetInstance.Create(doc, sheet.Id, schedule.Id, anchorPoint);
                doc.Regenerate();

                BoundingBoxXYZ box = temp.get_BoundingBox(sheet);
                if (box != null)
                {
                    heights.Total = Math.Max(0.0, box.Max.Y - box.Min.Y);
                }

                if (TryReadHeights(schedule, heights))
                {
                    NormalizeVisibility(schedule, heights);
                    if (readBodyRows)
                    {
                        ReadBodyRows(schedule, heights);
                    }
                    ApplyTotalHeightFallback(heights);
                    return heights;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn(
                    $"Could not measure schedule '{schedule.Name}' with a temporary placement: {ex.Message}");
            }
            finally
            {
                if (temp != null && temp.IsValidObject)
                {
                    doc.Delete(temp.Id);
                    doc.Regenerate();
                }
            }

            if (heights.Total > 0.0)
            {
                heights.Title = 0.0;
                heights.Header = 0.0;
                heights.Rows = heights.Total;
                result.Warnings.Add(
                    "Не удалось точно измерить высоту заголовка и шапки спецификации. " +
                    "Заложен запас по высоте — проверьте листы вручную.");
            }
            else
            {
                result.Warnings.Add(
                    "Не удалось измерить высоту спецификации. Разбиение может быть неточным — " +
                    "проверьте листы вручную.");
            }

            return heights;
        }

        private static bool TryReadHeights(ViewSchedule schedule, ScheduleHeights heights)
        {
            try
            {
                using (ScheduleHeightsOnSheet measured = schedule.GetScheduleHeightsOnSheet())
                {
                    if (measured == null)
                    {
                        return false;
                    }

                    heights.Title = Math.Max(0.0, measured.TitleHeight);
                    heights.Header = Math.Max(0.0, measured.ColumnHeaderHeight);

                    IList<double> rows = measured.GetBodyRowHeights();
                    heights.RowHeights.Clear();

                    if (rows != null)
                    {
                        foreach (double row in rows)
                        {
                            // Нулевые строки тоже сохраняем: они нужны для
                            // сопоставления с TableSectionData.Body.
                            heights.RowHeights.Add(row);
                        }
                    }

                    heights.Rows = heights.RowHeights.Sum();
                    return true;
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not read schedule heights for '{schedule.Name}': {ex.Message}");
                return false;
            }
        }

        private static void NormalizeVisibility(ViewSchedule schedule, ScheduleHeights heights)
        {
            ScheduleDefinition definition = schedule.Definition;
            if (definition == null)
            {
                return;
            }

            if (!definition.ShowTitle)
            {
                heights.Title = 0.0;
            }

            if (!definition.ShowHeaders)
            {
                heights.Header = 0.0;
            }
        }

        private static void ApplyTotalHeightFallback(ScheduleHeights heights)
        {
            double known = heights.Title + heights.Header;

            if (heights.RowHeights.Count == 0 && heights.Total > known + MinSizeFeet)
            {
                heights.Rows = heights.Total - known;
            }
        }

        private static bool HasGroupHeadersConfigured(ViewSchedule schedule)
        {
            try
            {
                ScheduleDefinition definition = schedule.Definition;
                if (definition == null)
                {
                    return false;
                }

                IList<ScheduleSortGroupField> fields = definition.GetSortGroupFields();
                return fields != null && fields.Any(field => field.ShowHeader);
            }
            catch (Exception ex)
            {
                Logger.Warn(
                    $"Could not read sort/group fields of '{schedule.Name}': {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Читает строки тела таблицы и размечает заголовки групп.
        /// Заголовок группы — строка с одной непустой текстовой ячейкой.
        /// </summary>
        private static void ReadBodyRows(ViewSchedule schedule, ScheduleHeights heights)
        {
            heights.BodyRows.Clear();
            heights.BodyRowsAligned = false;
            heights.HasGroupHeaders = false;

            if (heights.RowHeights.Count == 0)
            {
                return;
            }

            TableData table = null;
            TableSectionData body = null;

            try
            {
                table = schedule.GetTableData();
                if (table == null)
                {
                    return;
                }

                body = table.GetSectionData(SectionType.Body);
                if (body == null)
                {
                    return;
                }

                if (body.NeedsRefresh)
                {
                    body.RefreshData();
                }

                int firstRow = body.FirstRowNumber;
                int lastRow = body.LastRowNumber;
                int totalRows = lastRow - firstRow + 1;
                int sheetRows = heights.RowHeights.Count;
                int offset = totalRows - sheetRows;
                int startRow = firstRow + offset;

                if (offset < 0 || startRow > lastRow)
                {
                    Logger.Warn(
                        $"Schedule table body rows {firstRow}..{lastRow} ({totalRows}) " +
                        $"do not match {sheetRows} measured row height(s). " +
                        "Group detection disabled.");
                    return;
                }

                int sectionFirstColumn = body.FirstColumnNumber;
                int sectionLastColumn = body.LastColumnNumber;
                int columns = sectionLastColumn - sectionFirstColumn + 1;

                for (int row = startRow; row <= lastRow; row++)
                {
                    int nonEmpty = 0;
                    int firstNonEmptyColumn = -1;
                    string firstText = string.Empty;

                    for (int column = sectionFirstColumn; column <= sectionLastColumn; column++)
                    {
                        string text = body.GetCellText(row, column);
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            nonEmpty++;
                            if (firstNonEmptyColumn < 0)
                            {
                                firstNonEmptyColumn = column;
                                firstText = text.Trim();
                            }
                        }
                    }

                    int index = row - startRow;
                    BodyRowInfo info = new BodyRowInfo
                    {
                        Index = index,
                        Height = heights.RowHeights[index],
                        NonEmptyCells = nonEmpty,
                        FirstText = firstText
                    };

                    if (firstNonEmptyColumn >= 0)
                    {
                        info.FirstCellType = body.GetCellType(row, firstNonEmptyColumn);
                        info.IsGroupHeader =
                            nonEmpty == 1 && info.FirstCellType == CellType.Text;
                    }

                    heights.BodyRows.Add(info);
                }

                int groupHeaderCount = heights.BodyRows.Count(row => row.IsGroupHeader);
                heights.HasGroupHeaders = groupHeaderCount > 0;
                heights.BodyRowsAligned =
                    heights.BodyRows.Count == heights.RowHeights.Count;

                if (groupHeaderCount > 0 && groupHeaderCount >= heights.BodyRows.Count)
                {
                    Logger.Warn(
                        "Every body row looks like a group header; " +
                        "group detection disabled.");
                    heights.HasGroupHeaders = false;
                    heights.BodyRowsAligned = false;
                }

                Logger.Info(
                    $"Table body: rows {firstRow}..{lastRow} ({totalRows}), " +
                    $"sheet heights: {sheetRows}, offset: {offset}, " +
                    $"columns: {columns}, group headers: " +
                    $"{heights.BodyRows.Count(row => row.IsGroupHeader)}.");

                double expectedBody = heights.Total > 0.0
                    ? heights.Total - heights.Title - heights.Header
                    : 0.0;

                if (expectedBody > 0.0)
                {
                    double tolerance = 10.0 / 304.8;
                    bool matchesBody =
                        Math.Abs(expectedBody - heights.Rows) <= tolerance;
                    bool matchesBodyPlusHeader =
                        heights.Header > 0.0 &&
                        Math.Abs(expectedBody + heights.Header - heights.Rows) <= tolerance;

                    if (matchesBodyPlusHeader)
                    {
                        Logger.Info(
                            "Row heights include the column header rows; " +
                            "they will be skipped before grouping.");
                    }
                    else if (!matchesBody)
                    {
                        Logger.Warn(
                            $"Body height mismatch: expected " +
                            $"{expectedBody / MillimetersToFeet:F1} mm, row sum " +
                            $"{heights.Rows / MillimetersToFeet:F1} mm. " +
                            "Group detection disabled.");
                        heights.BodyRowsAligned = false;
                        heights.HasGroupHeaders = false;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn(
                    $"Could not read schedule table body for '{schedule.Name}': {ex.Message}");
                heights.BodyRowsAligned = false;
                heights.HasGroupHeaders = false;
            }
            finally
            {
                body?.Dispose();
                table?.Dispose();
            }
        }

        private static void LogBodyRows(IList<BodyRowInfo> rows)
        {
            Logger.Info($"Body rows for grouping: {rows.Count} row(s).");

            int preview = Math.Min(rows.Count, 20);
            for (int i = 0; i < preview; i++)
            {
                BodyRowInfo row = rows[i];
                Logger.Info(
                    $"  Row {row.Index}: height={row.Height / MillimetersToFeet:F1} mm, " +
                    $"nonEmpty={row.NonEmptyCells}, type={row.FirstCellType}, " +
                    $"text='{row.FirstText}', header={row.IsGroupHeader}.");
            }

            if (rows.Count > preview)
            {
                Logger.Info($"  ... and {rows.Count - preview} more row(s).");
            }

            int headers = rows.Count(row => row.IsGroupHeader);
            int logged = 0;

            foreach (BodyRowInfo row in rows.Where(row => row.IsGroupHeader))
            {
                Logger.Info(
                    $"  Group header row {row.Index}: '{row.FirstText}', " +
                    $"height={row.Height / MillimetersToFeet:F1} mm.");

                if (++logged >= 50)
                {
                    Logger.Info($"  ... and {headers - logged} more group header(s).");
                    break;
                }
            }
        }

        private static List<ScheduleGroup> BuildGroups(
            IList<BodyRowInfo> rows,
            double columnHeaderHeight)
        {
            int start = 0;

            // Если GetBodyRowHeights() включает строки шапки столбцов,
            // их нужно пропустить: Revit повторяет шапку на каждом сегменте.
            if (columnHeaderHeight > ToleranceFeet)
            {
                int firstHeader = -1;
                for (int i = 0; i < rows.Count; i++)
                {
                    if (rows[i].IsGroupHeader)
                    {
                        firstHeader = i;
                        break;
                    }
                }

                if (firstHeader > 0)
                {
                    double leadingHeight = 0.0;
                    for (int i = 0; i < firstHeader; i++)
                    {
                        leadingHeight += rows[i].Height;
                    }

                    if (Math.Abs(leadingHeight - columnHeaderHeight) <= 5.0 / 304.8)
                    {
                        start = firstHeader;
                        Logger.Info(
                            $"Skipped {start} leading body row(s) matching the column header height.");
                    }
                }
            }

            List<ScheduleGroup> groups = new List<ScheduleGroup>();
            ScheduleGroup current = null;

            for (int i = start; i < rows.Count; i++)
            {
                BodyRowInfo row = rows[i];

                if (row.IsGroupHeader || current == null)
                {
                    current = new ScheduleGroup
                    {
                        StartRow = row.Index,
                        Title = string.IsNullOrWhiteSpace(row.FirstText)
                            ? null
                            : row.FirstText
                    };
                    groups.Add(current);
                }

                current.EndRow = row.Index;
                current.RowHeights.Add(row.Height);
                current.Height += row.Height;
            }

            return groups;
        }

        private static void LogGroups(IList<ScheduleGroup> groups, double bodyLimit)
        {
            Logger.Info(
                $"Groups detected: {groups.Count}, " +
                $"body limit: {bodyLimit / MillimetersToFeet:F1} mm.");

            int logged = 0;
            foreach (ScheduleGroup group in groups)
            {
                bool isLong = group.Height > bodyLimit + ToleranceFeet;
                Logger.Info(
                    $"  Group '{group.Title ?? "<без заголовка>"}': " +
                    $"rows {group.StartRow}..{group.EndRow}, " +
                    $"height={group.Height / MillimetersToFeet:F1} mm, long={isLong}.");

                if (++logged >= 50)
                {
                    Logger.Info($"  ... and {groups.Count - logged} more group(s).");
                    break;
                }
            }
        }

        /// <summary>
        /// Упаковывает группы по страницам: короткая группа всегда целиком,
        /// длинная — по строкам. После длинной группы следующая может занять
        /// остаток листа, только если помещается целиком.
        /// </summary>
        private static List<double> PackGroups(
            IList<ScheduleGroup> groups,
            double bodyLimit,
            double realBodyLimit,
            ScheduleSplitResult result)
        {
            List<double> segments = new List<double>();
            double current = 0.0;
            int splitGroups = 0;
            int oversizedRows = 0;

            foreach (ScheduleGroup group in groups)
            {
                bool isLong = group.Height > bodyLimit + ToleranceFeet;
                group.IsLong = isLong;

                if (!isLong)
                {
                    if (current > ToleranceFeet &&
                        current + group.Height > bodyLimit + ToleranceFeet)
                    {
                        segments.Add(current);
                        current = 0.0;
                    }

                    current += group.Height;
                    continue;
                }

                splitGroups++;

                // Длинная группа начинается с новой страницы, чтобы её заголовок
                // не оказался в самом низу листа.
                if (current > ToleranceFeet)
                {
                    segments.Add(current);
                    current = 0.0;
                }

                foreach (double rowHeight in group.RowHeights)
                {
                    if (rowHeight > bodyLimit + ToleranceFeet)
                    {
                        if (current > ToleranceFeet)
                        {
                            segments.Add(current);
                            current = 0.0;
                        }

                        segments.Add(rowHeight);
                        oversizedRows++;
                        continue;
                    }

                    if (current > ToleranceFeet &&
                        current + rowHeight > bodyLimit + ToleranceFeet)
                    {
                        segments.Add(current);
                        current = 0.0;
                    }

                    current += rowHeight;
                }

                // current не сбрасываем: следующая группа может занять остаток,
                // если целиком помещается.
            }

            if (current > ToleranceFeet)
            {
                segments.Add(current);
            }

            if (segments.Count > MaxSegments)
            {
                result.Warnings.Add(
                    $"Спецификация очень длинная: число сегментов ограничено {MaxSegments}. " +
                    "Часть групп может не поместиться на последнем листе.");
                segments = segments.Take(MaxSegments).ToList();
            }

            if (oversizedRows > 0)
            {
                result.Warnings.Add(
                    $"Строк, которые выше полезной высоты листа: {oversizedRows}. " +
                    "Они размещены отдельными сегментами и могут выйти за нижнюю границу.");
            }

            result.SplitGroupCount = splitGroups;

            double fitMargin = SegmentFitMarginMm * MillimetersToFeet;
            List<double> limits = new List<double>();
            for (int i = 0; i < segments.Count - 1; i++)
            {
                limits.Add(Math.Min(segments[i] + fitMargin, realBodyLimit));
            }

            Logger.Info(
                $"Group packing: {segments.Count} page(s), fit margin " +
                $"{SegmentFitMarginMm:F1} mm, real body " +
                $"{realBodyLimit / MillimetersToFeet:F1} mm.");

            int loggedPages = Math.Min(segments.Count, 80);
            for (int i = 0; i < loggedPages; i++)
            {
                string limitText = i < limits.Count
                    ? $"{limits[i] / MillimetersToFeet:F1} mm"
                    : "последний";
                double free = Math.Max(0.0, bodyLimit - segments[i]);

                Logger.Info(
                    $"  Page {i + 1}: content=" +
                    $"{segments[i] / MillimetersToFeet:F1} mm, " +
                    $"limit={limitText}, free=" +
                    $"{free / MillimetersToFeet:F1} mm.");
            }

            if (segments.Count > loggedPages)
            {
                Logger.Info(
                    $"  ... and {segments.Count - loggedPages} more page(s).");
            }

            return limits;
        }

        private static List<double> BuildSegmentLimits(
            ScheduleHeights heights,
            double bodyLimit,
            ScheduleSplitResult result)
        {
            if (heights.RowHeights.Count > 0)
            {
                return PackRows(heights.RowHeights, bodyLimit, result);
            }

            double rowsHeight = Math.Max(0.0, heights.Rows);
            if (rowsHeight <= bodyLimit + ToleranceFeet)
            {
                return new List<double>();
            }

            int rawSegments = (int)Math.Ceiling(rowsHeight / bodyLimit);
            if (rawSegments > MaxSegments)
            {
                result.Warnings.Add(
                    $"Спецификация очень длинная: число сегментов ограничено {MaxSegments}. " +
                    "Часть строк может не поместиться на последнем листе.");
            }

            int segmentCount = Math.Max(2, Math.Min(rawSegments, MaxSegments));
            List<double> limits = new List<double>(segmentCount - 1);
            for (int i = 0; i < segmentCount - 1; i++)
            {
                limits.Add(bodyLimit);
            }

            return limits;
        }

        /// <summary>
        /// Раскладывает строки по страницам «пакетами» по фактическим высотам.
        /// Гарантирует, что последний сегмент получит непустой остаток.
        /// </summary>
        private static List<double> PackRows(
            IList<double> rowHeights,
            double bodyLimit,
            ScheduleSplitResult result)
        {
            List<List<double>> groups = new List<List<double>>();
            List<double> currentGroup = new List<double>();
            double currentHeight = 0.0;
            int oversizedRows = 0;

            foreach (double rowHeight in rowHeights)
            {
                if (rowHeight <= 0.0)
                {
                    continue;
                }

                bool oversized = rowHeight > bodyLimit + ToleranceFeet;

                if (oversized)
                {
                    if (currentGroup.Count > 0)
                    {
                        groups.Add(currentGroup);
                        currentGroup = new List<double>();
                        currentHeight = 0.0;
                    }

                    groups.Add(new List<double> { rowHeight });
                    oversizedRows++;
                    continue;
                }

                if (currentGroup.Count > 0 && currentHeight + rowHeight > bodyLimit + ToleranceFeet)
                {
                    groups.Add(currentGroup);
                    currentGroup = new List<double>();
                    currentHeight = 0.0;
                }

                currentGroup.Add(rowHeight);
                currentHeight += rowHeight;
            }

            if (currentGroup.Count > 0)
            {
                groups.Add(currentGroup);
            }

            if (oversizedRows > 0)
            {
                result.Warnings.Add(
                    $"Строк, которые выше полезной высоты листа: {oversizedRows}. " +
                    "Они размещены отдельными сегментами и могут выйти за нижнюю границу.");
            }

            if (groups.Count > MaxSegments)
            {
                result.Warnings.Add(
                    $"Спецификация очень длинная: число сегментов ограничено {MaxSegments}. " +
                    "Часть строк может не поместиться на последнем листе.");
                groups = groups.Take(MaxSegments).ToList();
            }

            List<double> limits = new List<double>();
            for (int i = 0; i < groups.Count - 1; i++)
            {
                limits.Add(groups[i].Sum());
            }

            return limits;
        }

        private static void AddOverflowWarnings(
            Document doc,
            ViewSchedule schedule,
            int segmentCount,
            XYZ anchorPoint,
            double bottomOffset,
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
                BoundingBoxXYZ box = sheet != null ? instance.get_BoundingBox(sheet) : null;
                if (box == null)
                {
                    continue;
                }

                SheetFrame frame = GetSheetFrame(doc, sheet);
                double bottomBoundary = frame.Bottom + bottomOffset;
                double availableTotal = anchorPoint.Y - bottomBoundary;
                double height = box.Max.Y - box.Min.Y;
                bool tooTall = height > availableTotal + BoundingBoxToleranceFeet;
                bool tooLow = box.Min.Y < bottomBoundary - BoundingBoxToleranceFeet;
                bool tooHigh = box.Max.Y > anchorPoint.Y + BoundingBoxToleranceFeet;

                if (!tooTall && !tooLow && !tooHigh)
                {
                    continue;
                }

                string sheetNumber = sheet != null ? sheet.SheetNumber : "?";
                result.Warnings.Add(
                    $"Сегмент {i + 1} на листе {sheetNumber} выходит за полезную область " +
                    $"({height / MillimetersToFeet:F0} мм против {availableTotal / MillimetersToFeet:F0} мм). " +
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
            ScheduleSplitResult result)
        {
            double maxOverflow = 0.0;
            string worstSheet = null;

            for (int i = 0; i < segmentCount; i++)
            {
                ScheduleSheetInstance instance = GetFirstInstance(doc, schedule, i);
                if (instance == null)
                {
                    continue;
                }

                ViewSheet sheet = doc.GetElement(instance.OwnerViewId) as ViewSheet;
                BoundingBoxXYZ box = sheet != null ? instance.get_BoundingBox(sheet) : null;
                if (box == null || sheet == null)
                {
                    continue;
                }

                SheetFrame frame = GetSheetFrame(doc, sheet);
                double overflow = box.Max.X - frame.Right;
                if (overflow > maxOverflow)
                {
                    maxOverflow = overflow;
                    worstSheet = sheet.SheetNumber;
                }
            }

            if (maxOverflow > BoundingBoxToleranceFeet)
            {
                result.Warnings.Add(
                    $"Ширина спецификации выходит за правый край рамки листа {worstSheet} на " +
                    $"{maxOverflow / MillimetersToFeet:F0} мм. Уменьшите ширину столбцов " +
                    "или выберите лист большего формата.");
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

        /// <summary>
        /// Рамка листа по титульному блоку. ViewSheet.Outline для этого не подходит:
        /// он включает все элементы листа, в том числе длинную спецификацию,
        /// которая может уходить далеко за край.
        /// </summary>
        private static SheetFrame GetSheetFrame(Document doc, ViewSheet sheet)
        {
            if (doc != null && sheet != null)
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
                            Top = box.Max.Y,
                            HasTitleBlock = true
                        };
                    }
                }
            }

            BoundingBoxUV outline = sheet.Outline;
            return new SheetFrame
            {
                Left = outline.Min.U,
                Right = outline.Max.U,
                Bottom = outline.Min.V,
                Top = outline.Max.V,
                HasTitleBlock = false
            };
        }

        private static string FormatLimits(IList<double> limits)
        {
            if (limits == null || limits.Count == 0)
            {
                return "нет";
            }

            string text = string.Join(
                ", ",
                limits.Take(10).Select(value => (value / MillimetersToFeet).ToString("F1")));

            if (limits.Count > 10)
            {
                text += $", … (всего {limits.Count})";
            }

            return text + " мм";
        }

        private static void LogSegmentBoxes(Document doc, ViewSchedule schedule, int segmentCount)
        {
            const int maxLines = 50;

            for (int i = 0; i < Math.Min(segmentCount, maxLines); i++)
            {
                ScheduleSheetInstance instance = GetFirstInstance(doc, schedule, i);
                if (instance == null)
                {
                    Logger.Info($"  Segment {i}: instance not found.");
                    continue;
                }

                ViewSheet sheet = doc.GetElement(instance.OwnerViewId) as ViewSheet;
                BoundingBoxXYZ box = sheet != null ? instance.get_BoundingBox(sheet) : null;
                if (box == null || sheet == null)
                {
                    Logger.Info($"  Segment {i}: bbox not available.");
                    continue;
                }

                Logger.Info(
                    $"  Segment {i} on sheet '{sheet.SheetNumber}': " +
                    $"bbox height={(box.Max.Y - box.Min.Y) / MillimetersToFeet:F1} mm, " +
                    $"bottom={box.Min.Y / MillimetersToFeet:F1} mm, " +
                    $"point=({instance.Point.X / MillimetersToFeet:F1}, " +
                    $"{instance.Point.Y / MillimetersToFeet:F1}) mm.");
            }

            if (segmentCount > maxLines)
            {
                Logger.Info($"  ... and {segmentCount - maxLines} more segment(s).");
            }
        }

        private static int GetElementIdValue(ElementId id)
        {
            if (id == null)
            {
                return -1;
            }

#pragma warning disable CS0618
            return id.IntegerValue;
#pragma warning restore CS0618
        }

        private sealed class ScheduleHeights
        {
            public double Title { get; set; }
            public double Header { get; set; }
            public double Rows { get; set; }
            public double Total { get; set; }
            public bool BodyRowsAligned { get; set; }
            public bool HasGroupHeaders { get; set; }
            public List<double> RowHeights { get; } = new List<double>();
            public List<BodyRowInfo> BodyRows { get; } = new List<BodyRowInfo>();
        }

        private sealed class BodyRowInfo
        {
            public int Index;
            public double Height;
            public int NonEmptyCells;
            public CellType FirstCellType;
            public string FirstText;
            public bool IsGroupHeader;
        }

        private sealed class ScheduleGroup
        {
            public int StartRow;
            public int EndRow;
            public double Height;
            public string Title;
            public bool IsLong;
            public List<double> RowHeights { get; } = new List<double>();
        }

        private struct SheetFrame
        {
            public double Left;
            public double Right;
            public double Bottom;
            public double Top;
            public bool HasTitleBlock;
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

            public SheetNumberSequence(
                Document doc,
                ViewSheet masterSheet,
                ElementId targetCollectionId)
            {
                List<ViewSheet> sheets = new FilteredElementCollector(doc)
                    .OfClass(typeof(ViewSheet))
                    .Cast<ViewSheet>()
                    .ToList();

                string collectionLabel = "все листы проекта";

#if REVIT2025_OR_GREATER
                ElementId collectionId =
                    targetCollectionId ?? ElementId.InvalidElementId;

                sheets = sheets
                    .Where(sheet => sheet.SheetCollectionId == collectionId)
                    .ToList();

                if (collectionId == ElementId.InvalidElementId)
                {
                    collectionLabel = "листы вне коллекций";
                }
                else
                {
                    SheetCollection collection =
                        doc.GetElement(collectionId) as SheetCollection;
                    collectionLabel = collection != null
                        ? $"коллекция '{collection.Name}'"
                        : $"коллекция id {GetElementIdValue(collectionId)}";
                }
#endif

                _used = new HashSet<string>(
                    sheets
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

                // Нумерация начинается сразу после номера листа-образца.
                // Занятые номера пропускаются в Next().

                string nextPreview = _width > 0
                    ? _prefix + _next.ToString("D" + _width)
                    : _prefix + _next;

                Logger.Info(
                    $"Sheet numbering for '{masterSheet.SheetNumber}': " +
                    $"{collectionLabel}; occupied numbers: {_used.Count}; " +
                    $"next candidate: '{nextPreview}'.");
            }

            public string Next()
            {
                string skippedFirst = null;
                string skippedLast = null;

                while (true)
                {
                    string candidate = _width > 0
                        ? _prefix + _next.ToString("D" + _width)
                        : _prefix + _next;

                    _next++;

                    if (_used.Add(candidate))
                    {
                        if (skippedFirst != null)
                        {
                            string range = skippedFirst == skippedLast
                                ? skippedFirst
                                : skippedFirst + ".." + skippedLast;

                            Logger.Info(
                                $"Skipped occupied sheet number(s) {range}; " +
                                $"next free: '{candidate}'.");
                        }

                        return candidate;
                    }

                    if (skippedFirst == null)
                    {
                        skippedFirst = candidate;
                    }

                    skippedLast = candidate;
                }
            }
        }
    }
}
#endif
