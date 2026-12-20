using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using AssemblingManager.Core.Common;

namespace AssemblingManager.Revit.Services
{
    public class ParameterTransferService
    {
        private const string BuiltInKindDisplay = "Системный";
        private const string ProjectKindDisplay = "Проект";
        private const string SharedKindDisplay = "Общий";
        private const string FamilyKindDisplay = "Семейства";

        private readonly Dictionary<string, ParameterScanResult> _modelScanCache =
            new Dictionary<string, ParameterScanResult>(StringComparer.Ordinal);

        public ModelParameterCatalog BuildModelParameterCatalog(Document doc)
        {
            if (doc == null)
            {
                throw new ArgumentNullException(nameof(doc));
            }

            HashSet<ElementId> boundDefinitionIds = GetBoundDefinitionIds(doc);
            List<Element> sampleElements = CollectCategorySampleElements(doc);
            List<ParameterOption> sorted = CollectParameterOptions(sampleElements, boundDefinitionIds, false, false);

            return new ModelParameterCatalog
            {
                Parameters = sorted
            };
        }

        public ParameterScanResult GetOrScanModelParameter(
            Document doc,
            ModelParameterCatalog catalog,
            ParameterOption source)
        {
            if (doc == null)
            {
                throw new ArgumentNullException(nameof(doc));
            }

            if (catalog == null)
            {
                throw new ArgumentNullException(nameof(catalog));
            }

            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            string cacheKey = source.Key ?? string.Empty;
            ParameterScanResult cached;
            if (_modelScanCache.TryGetValue(cacheKey, out cached))
            {
                return cached;
            }

            EnsureModelElementIds(doc, catalog);

            ParameterScanResult result = new ParameterScanResult();

            foreach (ElementId elementId in catalog.ElementIds)
            {
                Element element = doc.GetElement(elementId);
                if (element == null)
                {
                    continue;
                }

                Parameter parameter = FindParameterFast(element, source);
                if (parameter == null)
                {
                    continue;
                }

                result.ElementsWithParameter++;

                ParameterValue value;
                if (TryReadParameterValue(parameter, doc, out value))
                {
                    result.FilledCount++;
                    result.FilledValues[elementId] = value;
                }
            }

            _modelScanCache[cacheKey] = result;
            return result;
        }

        public List<ParameterOption> GetCompatibleDestinationParameters(Document doc, ParameterOption source)
        {
            List<ParameterOption> result = new List<ParameterOption>();

            if (doc == null)
            {
                throw new ArgumentNullException(nameof(doc));
            }

            if (source == null)
            {
                return result;
            }

            HashSet<string> seenKeys = new HashSet<string>(StringComparer.Ordinal);
            DefinitionBindingMapIterator iterator = doc.ParameterBindings.ForwardIterator();

            while (iterator.MoveNext())
            {
                if (!(iterator.Current is InstanceBinding))
                {
                    continue;
                }

                Definition definition = iterator.Key as Definition;
                if (definition == null)
                {
                    continue;
                }

                InternalDefinition internalDefinition = definition as InternalDefinition;
                ElementId definitionId = internalDefinition != null ? internalDefinition.Id : null;

                if ((source.Kind == ParameterKind.Project || source.Kind == ParameterKind.Shared)
                    && definitionId != null
                    && source.DefinitionId != null
                    && definitionId == source.DefinitionId)
                {
                    continue;
                }

                string dataTypeKey = GetDataTypeKey(definition);
                bool sameDataType = string.Equals(dataTypeKey, source.DataTypeKey, StringComparison.Ordinal);
                bool textFallback = !sameDataType
                    && source.StorageType == StorageType.ElementId
                    && IsTextDataType(definition);

                if (!sameDataType && !textFallback)
                {
                    continue;
                }

                SharedParameterElement sharedParameter = null;
                if (definitionId != null && definitionId != ElementId.InvalidElementId)
                {
                    sharedParameter = doc.GetElement(definitionId) as SharedParameterElement;
                }

                ParameterKind kind = sharedParameter != null ? ParameterKind.Shared : ParameterKind.Project;
                Guid sharedGuid = sharedParameter != null ? sharedParameter.GuidValue : Guid.Empty;

                if (source.Kind == ParameterKind.Shared
                    && source.SharedGuid != Guid.Empty
                    && sharedGuid == source.SharedGuid)
                {
                    continue;
                }

                string key = "D:" + (kind == ParameterKind.Shared
                    ? "S:" + sharedGuid.ToString("D")
                    : "P:" + GetElementIdKey(definitionId));

                if (!seenKeys.Add(key))
                {
                    continue;
                }

                StorageType destinationStorageType = textFallback ? StorageType.String : source.StorageType;

                result.Add(new ParameterOption
                {
                    Key = key,
                    Name = definition.Name ?? string.Empty,
                    Kind = kind,
                    KindDisplay = GetKindDisplay(kind),
                    StorageType = destinationStorageType,
                    DataTypeKey = dataTypeKey,
                    DefinitionId = definitionId,
                    SharedGuid = sharedGuid,
                    BuiltInParameter = BuiltInParameter.INVALID,
                    TypeDisplay = GetTypeDisplay(definition, destinationStorageType)
                });
            }

            return result
                .OrderBy(o => o.Name, new NaturalStringComparer())
                .ThenBy(o => o.KindDisplay, StringComparer.Ordinal)
                .ToList();
        }

        public SelectedFamilyCatalog BuildSelectedFamilyCatalog(Document doc, IList<ElementId> selectedFamilyIds)
        {
            if (doc == null)
            {
                throw new ArgumentNullException(nameof(doc));
            }

            SelectedFamilyCatalog catalog = new SelectedFamilyCatalog();
            HashSet<ElementId> selectedIds = new HashSet<ElementId>();
            List<ElementId> orderedIds = new List<ElementId>();

            if (selectedFamilyIds != null)
            {
                foreach (ElementId id in selectedFamilyIds)
                {
                    if (id == null || id == ElementId.InvalidElementId || !selectedIds.Add(id))
                    {
                        continue;
                    }

                    Element element = doc.GetElement(id);
                    if (element is FamilyInstance)
                    {
                        orderedIds.Add(id);
                    }
                }
            }

            catalog.SelectedFamilyCount = orderedIds.Count;
            catalog.NestedSharedCount = CountNestedSharedFamilies(doc, orderedIds);

            HashSet<ElementId> boundDefinitionIds = GetBoundDefinitionIds(doc);
            List<Element> elements = new List<Element>();

            foreach (ElementId id in orderedIds)
            {
                Element element = doc.GetElement(id);
                if (element != null)
                {
                    elements.Add(element);
                }
            }

            catalog.Parameters = CollectParameterOptions(elements, boundDefinitionIds, true, true);

            return catalog;
        }

        public ParameterTransferPreview PrepareModelTransfer(
            Document doc,
            ModelParameterCatalog catalog,
            ParameterOption source,
            ParameterOption destination)
        {
            if (doc == null)
            {
                throw new ArgumentNullException(nameof(doc));
            }

            if (catalog == null)
            {
                throw new ArgumentNullException(nameof(catalog));
            }

            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (destination == null)
            {
                throw new ArgumentNullException(nameof(destination));
            }

            ParameterTransferPreview preview = new ParameterTransferPreview
            {
                IsNestedTransfer = false,
                SourceParameterName = source.Name,
                DestinationParameterName = destination.Name
            };

            ParameterScanResult scan = GetOrScanModelParameter(doc, catalog, source);
            Dictionary<ElementId, ParameterValue> sourceValues = scan.FilledValues;
            preview.SourceFilledCount = scan.FilledCount;

            EnsureModelElementIds(doc, catalog);

            List<ElementId> roots = new List<ElementId>();
            foreach (ElementId elementId in catalog.ElementIds)
            {
                if (!sourceValues.ContainsKey(elementId))
                {
                    continue;
                }

                Element element = doc.GetElement(elementId);
                if (element == null)
                {
                    continue;
                }

                if (HasFilledAncestor(element, sourceValues))
                {
                    continue;
                }

                roots.Add(elementId);
            }

            preview.SourceRootCount = roots.Count;

            HashSet<ElementId> visited = new HashSet<ElementId>();
            foreach (ElementId rootId in roots)
            {
                Element root = doc.GetElement(rootId);
                if (root == null)
                {
                    continue;
                }

                ParameterValue value = sourceValues[rootId];
                TraverseModelTargets(doc, root, value, false, destination, visited, preview);
            }

            return preview;
        }

        public ParameterTransferPreview PrepareNestedTransfer(
            Document doc,
            IList<ElementId> selectedFamilyIds,
            ParameterOption source)
        {
            if (doc == null)
            {
                throw new ArgumentNullException(nameof(doc));
            }

            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            ParameterTransferPreview preview = new ParameterTransferPreview
            {
                IsNestedTransfer = true,
                SourceParameterName = source.Name,
                DestinationParameterName = source.Name
            };

            List<ElementId> distinctIds = new List<ElementId>();
            HashSet<ElementId> seenIds = new HashSet<ElementId>();

            if (selectedFamilyIds != null)
            {
                foreach (ElementId id in selectedFamilyIds)
                {
                    if (id == null || id == ElementId.InvalidElementId || !seenIds.Add(id))
                    {
                        continue;
                    }

                    distinctIds.Add(id);
                }
            }

            Dictionary<ElementId, ParameterValue> sourceValues = new Dictionary<ElementId, ParameterValue>();
            int validFamilyCount = 0;

            foreach (ElementId id in distinctIds)
            {
                Element element = doc.GetElement(id);
                if (!(element is FamilyInstance))
                {
                    preview.SkippedSourceMissingCount++;
                    continue;
                }

                validFamilyCount++;

                Parameter sourceParameter = FindParameter(element, source);
                if (sourceParameter == null)
                {
                    preview.SkippedSourceMissingCount++;
                    continue;
                }

                ParameterValue value;
                if (!TryReadParameterValue(sourceParameter, doc, out value))
                {
                    preview.SkippedSourceEmptyCount++;
                    continue;
                }

                sourceValues[id] = value;
            }

            preview.SelectedFamilyCount = validFamilyCount;
            preview.SourceFilledCount = sourceValues.Count;

            List<ElementId> roots = new List<ElementId>();
            foreach (ElementId id in distinctIds)
            {
                if (!sourceValues.ContainsKey(id))
                {
                    continue;
                }

                Element element = doc.GetElement(id);
                if (element == null)
                {
                    continue;
                }

                if (HasFilledAncestor(element, sourceValues))
                {
                    continue;
                }

                roots.Add(id);
            }

            preview.SourceRootCount = roots.Count;

            HashSet<ElementId> visited = new HashSet<ElementId>();
            foreach (ElementId rootId in roots)
            {
                Element rootElement = doc.GetElement(rootId);
                FamilyInstance root = rootElement as FamilyInstance;
                if (root == null)
                {
                    continue;
                }

                TraverseNestedTargets(doc, root, sourceValues[rootId], source, visited, preview);
            }

            return preview;
        }

        public ParameterTransferResult ApplyTransfer(
            Document doc,
            ParameterTransferPreview preview,
            ParameterOption source,
            ParameterOption destination)
        {
            if (doc == null)
            {
                throw new ArgumentNullException(nameof(doc));
            }

            if (preview == null)
            {
                throw new ArgumentNullException(nameof(preview));
            }

            ParameterTransferResult result = new ParameterTransferResult
            {
                IsNestedTransfer = preview.IsNestedTransfer,
                SourceParameterName = preview.SourceParameterName,
                DestinationParameterName = preview.DestinationParameterName,
                SelectedFamilyCount = preview.SelectedFamilyCount,
                SourceFilledCount = preview.SourceFilledCount,
                SourceRootCount = preview.SourceRootCount,
                TargetCount = preview.TargetCount,
                OverwriteCount = preview.OverwriteCount,
                AlreadySameCount = preview.AlreadySameCount,
                SkippedMissingParameterCount = preview.SkippedMissingParameterCount,
                SkippedReadOnlyCount = preview.SkippedReadOnlyCount,
                SkippedIncompatibleCount = preview.SkippedIncompatibleCount,
                SkippedSourceMissingCount = preview.SkippedSourceMissingCount,
                SkippedSourceEmptyCount = preview.SkippedSourceEmptyCount,
                MissingParameterCategories = preview.MissingParameterCategories
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                PlannedWriteCount = preview.Writes.Count
            };

            if (preview.Writes.Count == 0)
            {
                return result;
            }

            string transactionName = preview.IsNestedTransfer ? "Записать значение вложенным" : "Перенести значения параметра";

            using (Transaction transaction = new Transaction(doc, transactionName))
            {
                FailureHandlingOptions failureOptions = transaction.GetFailureHandlingOptions();
                failureOptions.SetFailuresPreprocessor(new FailurePreprocessor());
                transaction.SetFailureHandlingOptions(failureOptions);

                transaction.Start();

                try
                {
                    foreach (ParameterTransferWrite write in preview.Writes)
                    {
                        Element target = doc.GetElement(write.TargetElementId);
                        if (target == null)
                        {
                            result.FailedCount++;
                            Logger.Warn($"Target element {write.TargetElementId} not found; write skipped.");
                            continue;
                        }

                        Parameter targetParameter = preview.IsNestedTransfer
                            ? FindNestedDestinationParameter(target, source)
                            : FindParameter(target, destination);

                        if (targetParameter == null)
                        {
                            result.FailedCount++;
                            Logger.Warn($"Destination parameter not found on element {target.Id}; write skipped.");
                            continue;
                        }

                        if (targetParameter.IsReadOnly)
                        {
                            result.FailedCount++;
                            Logger.Warn($"Destination parameter on element {target.Id} is read-only; write skipped.");
                            continue;
                        }

                        if (!write.Value.CanWriteTo(targetParameter))
                        {
                            result.FailedCount++;
                            Logger.Warn($"Destination parameter type is incompatible on element {target.Id}; write skipped.");
                            continue;
                        }

                        try
                        {
                            if (!write.Value.SetTo(targetParameter))
                            {
                                result.FailedCount++;
                                Logger.Warn($"Could not set destination parameter on element {target.Id}.");
                                continue;
                            }

                            result.WrittenCount++;
                            if (write.IsNested)
                            {
                                result.WrittenNestedCount++;
                            }
                            else
                            {
                                result.WrittenOwnCount++;
                            }
                        }
                        catch (Exception ex)
                        {
                            result.FailedCount++;
                            Logger.Warn($"Could not set destination parameter on element {target.Id}: {ex.Message}");
                        }
                    }

                    transaction.Commit();
                }
                catch (Exception ex)
                {
                    transaction.RollBack();
                    Logger.Error("Parameter transfer transaction failed: " + ex);
                    throw;
                }
            }

            return result;
        }

        private void TraverseModelTargets(
            Document doc,
            Element target,
            ParameterValue value,
            bool isNested,
            ParameterOption destination,
            HashSet<ElementId> visited,
            ParameterTransferPreview preview)
        {
            if (target == null || !visited.Add(target.Id))
            {
                return;
            }

            AddModelTarget(target, value, isNested, destination, preview);

            FamilyInstance familyInstance = target as FamilyInstance;
            if (familyInstance == null)
            {
                return;
            }

            ICollection<ElementId> subComponentIds;
            try
            {
                subComponentIds = familyInstance.GetSubComponentIds();
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not read nested shared families of element {target.Id}: {ex.Message}");
                return;
            }

            if (subComponentIds == null)
            {
                return;
            }

            foreach (ElementId subId in subComponentIds)
            {
                if (subId == null)
                {
                    continue;
                }

                Element subElement = doc.GetElement(subId);
                if (subElement == null)
                {
                    continue;
                }

                TraverseModelTargets(doc, subElement, value, true, destination, visited, preview);
            }
        }

        private void AddModelTarget(
            Element target,
            ParameterValue value,
            bool isNested,
            ParameterOption destination,
            ParameterTransferPreview preview)
        {
            preview.TargetCount++;

            Parameter destinationParameter = FindParameter(target, destination);
            if (destinationParameter == null)
            {
                preview.SkippedMissingParameterCount++;
                AddMissingCategory(target, preview.MissingParameterCategories);
                return;
            }

            if (destinationParameter.IsReadOnly)
            {
                preview.SkippedReadOnlyCount++;
                return;
            }

            if (!value.CanWriteTo(destinationParameter)
                || !IsParameterTypeCompatible(destination, destinationParameter))
            {
                preview.SkippedIncompatibleCount++;
                return;
            }

            if (value.SameAs(destinationParameter))
            {
                preview.AlreadySameCount++;
                return;
            }

            if (HasUsableValue(destinationParameter))
            {
                preview.OverwriteCount++;
            }

            preview.Writes.Add(new ParameterTransferWrite
            {
                TargetElementId = target.Id,
                Value = value,
                IsNested = isNested
            });
        }

        private void TraverseNestedTargets(
            Document doc,
            FamilyInstance parent,
            ParameterValue value,
            ParameterOption source,
            HashSet<ElementId> visited,
            ParameterTransferPreview preview)
        {
            ICollection<ElementId> subComponentIds;
            try
            {
                subComponentIds = parent.GetSubComponentIds();
            }
            catch (Exception ex)
            {
                Logger.Warn($"Could not read nested shared families of element {parent.Id}: {ex.Message}");
                return;
            }

            if (subComponentIds == null)
            {
                return;
            }

            foreach (ElementId subId in subComponentIds)
            {
                if (subId == null)
                {
                    continue;
                }

                Element subElement = doc.GetElement(subId);
                if (subElement == null)
                {
                    continue;
                }

                if (visited.Add(subId))
                {
                    AddNestedTarget(subElement, value, source, preview);
                }

                FamilyInstance subFamilyInstance = subElement as FamilyInstance;
                if (subFamilyInstance != null)
                {
                    TraverseNestedTargets(doc, subFamilyInstance, value, source, visited, preview);
                }
            }
        }

        private void AddNestedTarget(
            Element target,
            ParameterValue value,
            ParameterOption source,
            ParameterTransferPreview preview)
        {
            preview.TargetCount++;

            Parameter destinationParameter = FindNestedDestinationParameter(target, source);
            if (destinationParameter == null)
            {
                preview.SkippedMissingParameterCount++;
                AddMissingCategory(target, preview.MissingParameterCategories);
                return;
            }

            if (destinationParameter.IsReadOnly)
            {
                preview.SkippedReadOnlyCount++;
                return;
            }

            if (!value.CanWriteTo(destinationParameter)
                || !IsParameterTypeCompatible(source, destinationParameter))
            {
                preview.SkippedIncompatibleCount++;
                return;
            }

            if (value.SameAs(destinationParameter))
            {
                preview.AlreadySameCount++;
                return;
            }

            if (HasUsableValue(destinationParameter))
            {
                preview.OverwriteCount++;
            }

            preview.Writes.Add(new ParameterTransferWrite
            {
                TargetElementId = target.Id,
                Value = value,
                IsNested = true
            });
        }

        private static bool HasFilledAncestor(Element element, IDictionary<ElementId, ParameterValue> filledElements)
        {
            FamilyInstance familyInstance = element as FamilyInstance;
            if (familyInstance == null)
            {
                return false;
            }

            Element current = familyInstance;
            HashSet<ElementId> guard = new HashSet<ElementId>();

            while (current is FamilyInstance)
            {
                FamilyInstance currentInstance = (FamilyInstance)current;
                Element parent = TryGetSuperComponent(currentInstance);
                if (parent == null)
                {
                    break;
                }

                if (!guard.Add(parent.Id))
                {
                    break;
                }

                if (filledElements.ContainsKey(parent.Id))
                {
                    return true;
                }

                current = parent;
            }

            return false;
        }

        private static Element TryGetSuperComponent(FamilyInstance familyInstance)
        {
            try
            {
                return familyInstance.SuperComponent;
            }
            catch
            {
                return null;
            }
        }

        private static int CountNestedSharedFamilies(Document doc, IList<ElementId> selectedIds)
        {
            if (doc == null || selectedIds == null || selectedIds.Count == 0)
            {
                return 0;
            }

            HashSet<ElementId> nestedIds = new HashSet<ElementId>();

            foreach (ElementId id in selectedIds)
            {
                Element element = doc.GetElement(id);
                FamilyInstance familyInstance = element as FamilyInstance;
                if (familyInstance == null)
                {
                    continue;
                }

                CollectNestedSharedFamilies(doc, familyInstance, nestedIds);
            }

            return nestedIds.Count;
        }

        private static void CollectNestedSharedFamilies(
            Document doc,
            FamilyInstance parent,
            HashSet<ElementId> nestedIds)
        {
            ICollection<ElementId> subComponentIds;
            try
            {
                subComponentIds = parent.GetSubComponentIds();
            }
            catch
            {
                return;
            }

            if (subComponentIds == null)
            {
                return;
            }

            foreach (ElementId subId in subComponentIds)
            {
                if (subId == null || !nestedIds.Add(subId))
                {
                    continue;
                }

                Element subElement = doc.GetElement(subId);
                FamilyInstance subFamilyInstance = subElement as FamilyInstance;
                if (subFamilyInstance != null)
                {
                    CollectNestedSharedFamilies(doc, subFamilyInstance, nestedIds);
                }
            }
        }

        private static HashSet<ElementId> GetBoundDefinitionIds(Document doc)
        {
            HashSet<ElementId> ids = new HashSet<ElementId>();
            DefinitionBindingMapIterator iterator = doc.ParameterBindings.ForwardIterator();

            while (iterator.MoveNext())
            {
                Definition definition = iterator.Key as Definition;
                InternalDefinition internalDefinition = definition as InternalDefinition;
                if (internalDefinition != null && internalDefinition.Id != null && internalDefinition.Id != ElementId.InvalidElementId)
                {
                    ids.Add(internalDefinition.Id);
                }
            }

            return ids;
        }

        private static void EnsureModelElementIds(Document doc, ModelParameterCatalog catalog)
        {
            if (catalog == null)
            {
                return;
            }

            if (catalog.ElementIds != null)
            {
                return;
            }

            catalog.ElementIds = CollectModelElementIds(doc);
        }

        private static List<Element> CollectCategorySampleElements(Document doc)
        {
            List<Element> samples = new List<Element>();
            HashSet<ElementId> seenCategoryIds = new HashSet<ElementId>();

            foreach (Element element in new FilteredElementCollector(doc).WhereElementIsNotElementType())
            {
                if (element == null || element.Category == null)
                {
                    continue;
                }

                CategoryType categoryType = element.Category.CategoryType;
                if (categoryType != CategoryType.Model && categoryType != CategoryType.AnalyticalModel)
                {
                    continue;
                }

                if (seenCategoryIds.Add(element.Category.Id))
                {
                    samples.Add(element);
                }
            }

            return samples;
        }

        private static List<ElementId> CollectModelElementIds(Document doc)
        {
            List<ElementId> ids = new List<ElementId>();

            foreach (Element element in new FilteredElementCollector(doc).WhereElementIsNotElementType())
            {
                if (element == null || element.Category == null)
                {
                    continue;
                }

                CategoryType categoryType = element.Category.CategoryType;
                if (categoryType != CategoryType.Model && categoryType != CategoryType.AnalyticalModel)
                {
                    continue;
                }

                ids.Add(element.Id);
            }

            return ids;
        }

        private static List<ParameterOption> CollectParameterOptions(
            IEnumerable<Element> elements,
            HashSet<ElementId> boundDefinitionIds,
            bool includeFamilyParameters,
            bool countValues)
        {
            Dictionary<string, ParameterOption> byLookupKey = new Dictionary<string, ParameterOption>(StringComparer.Ordinal);

            foreach (Element element in elements)
            {
                if (element == null)
                {
                    continue;
                }

                foreach (Parameter parameter in element.Parameters)
                {
                    if (parameter == null || parameter.Definition == null)
                    {
                        continue;
                    }

                    ParameterIdentity identity = GetParameterIdentity(parameter, boundDefinitionIds);
                    if (identity == null)
                    {
                        continue;
                    }

                    if (!includeFamilyParameters && identity.Kind == ParameterKind.Family)
                    {
                        continue;
                    }

                    ParameterOption option;
                    if (!byLookupKey.TryGetValue(identity.LookupKey, out option))
                    {
                        option = DescribeParameter(parameter, identity);
                        if (option == null)
                        {
                            continue;
                        }

                        byLookupKey.Add(identity.LookupKey, option);
                    }

                    if (countValues)
                    {
                        option.ElementsWithParameter++;
                        if (HasUsableValue(parameter))
                        {
                            option.FilledCount++;
                        }
                    }
                }
            }

            Dictionary<string, ParameterOption> merged = new Dictionary<string, ParameterOption>(StringComparer.Ordinal);

            foreach (ParameterOption option in byLookupKey.Values)
            {
                ParameterOption existing;
                if (!merged.TryGetValue(option.Key, out existing))
                {
                    merged.Add(option.Key, option);
                }
                else
                {
                    existing.ElementsWithParameter += option.ElementsWithParameter;
                    existing.FilledCount += option.FilledCount;
                }
            }

            return merged.Values
                .OrderBy(o => o.Name, new NaturalStringComparer())
                .ThenBy(o => o.KindDisplay, StringComparer.Ordinal)
                .ToList();
        }

        private sealed class ParameterIdentity
        {
            public ParameterKind Kind { get; set; }

            public BuiltInParameter BuiltInParameter { get; set; } = BuiltInParameter.INVALID;

            public ElementId DefinitionId { get; set; }

            public Guid SharedGuid { get; set; } = Guid.Empty;

            public string LookupKey { get; set; }
        }

        private static ParameterIdentity GetParameterIdentity(Parameter parameter, HashSet<ElementId> boundDefinitionIds)
        {
            if (parameter == null || parameter.Definition == null)
            {
                return null;
            }

            InternalDefinition internalDefinition = parameter.Definition as InternalDefinition;
            BuiltInParameter builtInParameter = internalDefinition != null
                ? internalDefinition.BuiltInParameter
                : BuiltInParameter.INVALID;

            if (builtInParameter != BuiltInParameter.INVALID)
            {
                return new ParameterIdentity
                {
                    Kind = ParameterKind.BuiltIn,
                    BuiltInParameter = builtInParameter,
                    LookupKey = "B:" + ((int)builtInParameter).ToString(CultureInfo.InvariantCulture)
                };
            }

            bool isShared = false;
            Guid sharedGuid = Guid.Empty;

            try
            {
                if (parameter.IsShared)
                {
                    sharedGuid = parameter.GUID;
                    isShared = sharedGuid != Guid.Empty;
                }
            }
            catch
            {
                isShared = false;
                sharedGuid = Guid.Empty;
            }

            ElementId definitionId = internalDefinition != null
                && internalDefinition.Id != null
                && internalDefinition.Id != ElementId.InvalidElementId
                ? internalDefinition.Id
                : parameter.Id;

            if (isShared)
            {
                return new ParameterIdentity
                {
                    Kind = ParameterKind.Shared,
                    DefinitionId = definitionId,
                    SharedGuid = sharedGuid,
                    LookupKey = "S:" + sharedGuid.ToString("D")
                };
            }

            bool isProject = definitionId != null
                && definitionId != ElementId.InvalidElementId
                && boundDefinitionIds != null
                && boundDefinitionIds.Contains(definitionId);

            if (isProject)
            {
                return new ParameterIdentity
                {
                    Kind = ParameterKind.Project,
                    DefinitionId = definitionId,
                    LookupKey = "P:" + GetElementIdKey(definitionId)
                };
            }

            string lookupKey = "F:"
                + (parameter.Definition.Name ?? string.Empty)
                + "|" + ((int)parameter.StorageType).ToString(CultureInfo.InvariantCulture)
                + "|" + GetElementIdKey(parameter.Id)
                + "|" + GetDataTypeKey(parameter.Definition);

            return new ParameterIdentity
            {
                Kind = ParameterKind.Family,
                DefinitionId = definitionId,
                LookupKey = lookupKey
            };
        }

        private static ParameterOption DescribeParameter(Parameter parameter, ParameterIdentity identity)
        {
            if (parameter == null || parameter.Definition == null || identity == null)
            {
                return null;
            }

            Definition definition = parameter.Definition;
            string dataTypeKey = GetDataTypeKey(definition);
            string key;

            switch (identity.Kind)
            {
                case ParameterKind.BuiltIn:
                case ParameterKind.Shared:
                case ParameterKind.Project:
                    key = identity.LookupKey;
                    break;
                default:
                    key = "F:"
                        + (definition.Name ?? string.Empty)
                        + "|" + ((int)parameter.StorageType).ToString(CultureInfo.InvariantCulture)
                        + "|" + dataTypeKey;
                    break;
            }

            return new ParameterOption
            {
                Key = key,
                Name = definition.Name ?? string.Empty,
                Kind = identity.Kind,
                KindDisplay = GetKindDisplay(identity.Kind),
                StorageType = parameter.StorageType,
                DataTypeKey = dataTypeKey,
                BuiltInParameter = identity.Kind == ParameterKind.BuiltIn
                    ? identity.BuiltInParameter
                    : BuiltInParameter.INVALID,
                DefinitionId = (identity.Kind == ParameterKind.Project || identity.Kind == ParameterKind.Shared)
                    ? identity.DefinitionId
                    : null,
                SharedGuid = identity.SharedGuid,
                TypeDisplay = GetTypeDisplay(definition, parameter.StorageType)
            };
        }

        private static Parameter FindParameter(Element element, ParameterOption option)
        {
            if (element == null || option == null)
            {
                return null;
            }

            if (option.Kind == ParameterKind.BuiltIn)
            {
                if (option.BuiltInParameter != BuiltInParameter.INVALID)
                {
                    return element.get_Parameter(option.BuiltInParameter);
                }

                return null;
            }

            Parameter matched = null;

            if (option.DefinitionId != null && option.DefinitionId != ElementId.InvalidElementId)
            {
                foreach (Parameter parameter in element.Parameters)
                {
                    if (parameter != null && parameter.Id != null && parameter.Id == option.DefinitionId)
                    {
                        matched = parameter;
                        break;
                    }
                }
            }

            if (matched == null && option.Kind == ParameterKind.Shared && option.SharedGuid != Guid.Empty)
            {
                foreach (Parameter parameter in element.Parameters)
                {
                    if (parameter == null)
                    {
                        continue;
                    }

                    try
                    {
                        if (parameter.IsShared && parameter.GUID == option.SharedGuid)
                        {
                            matched = parameter;
                            break;
                        }
                    }
                    catch
                    {
                    }
                }
            }

            if (matched != null)
            {
                return matched;
            }

            return FindParameterByNameAndType(element, option);
        }

        private static Parameter FindParameterFast(Element element, ParameterOption option)
        {
            if (element == null || option == null)
            {
                return null;
            }

            if (option.Kind == ParameterKind.BuiltIn)
            {
                return option.BuiltInParameter != BuiltInParameter.INVALID
                    ? element.get_Parameter(option.BuiltInParameter)
                    : null;
            }

            Parameter candidate = null;

            try
            {
                candidate = element.LookupParameter(option.Name);
            }
            catch
            {
            }

            if (candidate != null && MatchesOption(candidate, option))
            {
                return candidate;
            }

            try
            {
                IList<Parameter> matches = element.GetParameters(option.Name);
                if (matches != null)
                {
                    foreach (Parameter parameter in matches)
                    {
                        if (MatchesOption(parameter, option))
                        {
                            return parameter;
                        }
                    }
                }
            }
            catch
            {
            }

            return FindParameter(element, option);
        }

        private static bool MatchesOption(Parameter parameter, ParameterOption option)
        {
            if (parameter == null || option == null)
            {
                return false;
            }

            if (option.DefinitionId != null
                && option.DefinitionId != ElementId.InvalidElementId
                && parameter.Id != null
                && parameter.Id == option.DefinitionId)
            {
                return true;
            }

            if (option.Kind == ParameterKind.Shared && option.SharedGuid != Guid.Empty)
            {
                try
                {
                    return parameter.IsShared && parameter.GUID == option.SharedGuid;
                }
                catch
                {
                    return false;
                }
            }

            return false;
        }

        private static Parameter FindNestedDestinationParameter(Element nestedElement, ParameterOption source)
        {
            if (nestedElement == null || source == null)
            {
                return null;
            }

            if (source.Kind == ParameterKind.BuiltIn && source.BuiltInParameter != BuiltInParameter.INVALID)
            {
                Parameter builtInParameter = nestedElement.get_Parameter(source.BuiltInParameter);
                if (builtInParameter != null)
                {
                    return builtInParameter;
                }
            }

            if (source.Kind == ParameterKind.Shared && source.SharedGuid != Guid.Empty)
            {
                foreach (Parameter parameter in nestedElement.Parameters)
                {
                    if (parameter == null)
                    {
                        continue;
                    }

                    try
                    {
                        if (parameter.IsShared && parameter.GUID == source.SharedGuid)
                        {
                            return parameter;
                        }
                    }
                    catch
                    {
                    }
                }
            }

            if ((source.Kind == ParameterKind.Project || source.Kind == ParameterKind.Shared)
                && source.DefinitionId != null
                && source.DefinitionId != ElementId.InvalidElementId)
            {
                foreach (Parameter parameter in nestedElement.Parameters)
                {
                    if (parameter != null && parameter.Id != null && parameter.Id == source.DefinitionId)
                    {
                        return parameter;
                    }
                }
            }

            return FindParameterByNameAndType(nestedElement, source);
        }

        private static Parameter FindParameterByNameAndType(Element element, ParameterOption option)
        {
            if (element == null || option == null || string.IsNullOrEmpty(option.Name))
            {
                return null;
            }

            foreach (Parameter parameter in element.Parameters)
            {
                if (parameter == null || parameter.Definition == null)
                {
                    continue;
                }

                if (IsBuiltInParameter(parameter))
                {
                    continue;
                }

                if (!string.Equals(parameter.Definition.Name, option.Name, StringComparison.Ordinal))
                {
                    continue;
                }

                if (IsParameterTypeCompatible(option, parameter))
                {
                    return parameter;
                }
            }

            return null;
        }

        private static bool IsParameterTypeCompatible(ParameterOption option, Parameter parameter)
        {
            if (option == null || parameter == null || parameter.Definition == null)
            {
                return false;
            }

            string parameterDataTypeKey = GetDataTypeKey(parameter.Definition);
            if (parameter.StorageType == option.StorageType
                && string.Equals(parameterDataTypeKey, option.DataTypeKey, StringComparison.Ordinal))
            {
                return true;
            }

            return option.StorageType == StorageType.ElementId
                && parameter.StorageType == StorageType.String
                && IsTextDataType(parameter.Definition);
        }

        private static bool IsBuiltInParameter(Parameter parameter)
        {
            if (parameter == null || parameter.Definition == null)
            {
                return false;
            }

            InternalDefinition internalDefinition = parameter.Definition as InternalDefinition;
            return internalDefinition != null && internalDefinition.BuiltInParameter != BuiltInParameter.INVALID;
        }

        private static bool HasUsableValue(Parameter parameter)
        {
            if (parameter == null)
            {
                return false;
            }

            try
            {
                switch (parameter.StorageType)
                {
                    case StorageType.String:
                        return !string.IsNullOrWhiteSpace(parameter.AsString());
                    case StorageType.Integer:
                        return parameter.HasValue;
                    case StorageType.Double:
                        if (!parameter.HasValue)
                        {
                            return false;
                        }

                        double number = parameter.AsDouble();
                        return !double.IsNaN(number) && !double.IsInfinity(number);
                    case StorageType.ElementId:
                        if (!parameter.HasValue)
                        {
                            return false;
                        }

                        ElementId elementId = parameter.AsElementId();
                        return elementId != null && elementId != ElementId.InvalidElementId;
                    default:
                        return false;
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool TryReadParameterValue(Parameter parameter, Document document, out ParameterValue value)
        {
            value = null;

            if (parameter == null)
            {
                return false;
            }

            try
            {
                switch (parameter.StorageType)
                {
                    case StorageType.String:
                        string text = parameter.AsString();
                        if (string.IsNullOrWhiteSpace(text))
                        {
                            return false;
                        }

                        value = ParameterValue.FromString(text);
                        return true;

                    case StorageType.Integer:
                        if (!parameter.HasValue)
                        {
                            return false;
                        }

                        value = ParameterValue.FromInteger(parameter.AsInteger());
                        return true;

                    case StorageType.Double:
                        if (!parameter.HasValue)
                        {
                            return false;
                        }

                        double number = parameter.AsDouble();
                        if (double.IsNaN(number) || double.IsInfinity(number))
                        {
                            return false;
                        }

                        value = ParameterValue.FromDouble(number);
                        return true;

                    case StorageType.ElementId:
                        if (!parameter.HasValue)
                        {
                            return false;
                        }

                        ElementId elementId = parameter.AsElementId();
                        if (elementId == null || elementId == ElementId.InvalidElementId)
                        {
                            return false;
                        }

                        string displayString = null;

                        try
                        {
                            displayString = parameter.AsValueString();
                        }
                        catch
                        {
                        }

                        if (string.IsNullOrWhiteSpace(displayString) && document != null)
                        {
                            try
                            {
                                Element referencedElement = document.GetElement(elementId);
                                if (referencedElement != null)
                                {
                                    displayString = referencedElement.Name;
                                }
                            }
                            catch
                            {
                            }
                        }

                        if (string.IsNullOrWhiteSpace(displayString))
                        {
                            displayString = elementId.ToString();
                        }

                        value = ParameterValue.FromElementId(elementId, displayString);
                        return true;

                    default:
                        return false;
                }
            }
            catch
            {
                return false;
            }
        }

        private static void AddMissingCategory(Element target, HashSet<string> categories)
        {
            string name = target != null && target.Category != null ? target.Category.Name : null;
            if (string.IsNullOrWhiteSpace(name))
            {
                name = "(без категории)";
            }

            categories.Add(name);
        }

        private static string GetKindDisplay(ParameterKind kind)
        {
            switch (kind)
            {
                case ParameterKind.BuiltIn:
                    return BuiltInKindDisplay;
                case ParameterKind.Project:
                    return ProjectKindDisplay;
                case ParameterKind.Shared:
                    return SharedKindDisplay;
                default:
                    return FamilyKindDisplay;
            }
        }

        private static string GetElementIdKey(ElementId id)
        {
            if (id == null)
            {
                return string.Empty;
            }

#pragma warning disable CS0618
            return id.IntegerValue.ToString(CultureInfo.InvariantCulture);
#pragma warning restore CS0618
        }

        private static bool IsTextDataType(Definition definition)
        {
            if (definition == null)
            {
                return false;
            }

#if REVIT2022_OR_GREATER
            try
            {
                ForgeTypeId dataType = definition.GetDataType();
                return dataType != null && dataType.Equals(SpecTypeId.String.Text);
            }
            catch
            {
                return false;
            }
#else
            try
            {
                return definition.ParameterType == ParameterType.Text;
            }
            catch
            {
                return false;
            }
#endif
        }

        private static string GetDataTypeKey(Definition definition)
        {
            if (definition == null)
            {
                return string.Empty;
            }

#if REVIT2022_OR_GREATER
            try
            {
                ForgeTypeId dataType = definition.GetDataType();
                return dataType != null ? (dataType.TypeId ?? string.Empty) : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
#else
            try
            {
                return definition.ParameterType.ToString();
            }
            catch
            {
                return string.Empty;
            }
#endif
        }

        private static string GetTypeDisplay(Definition definition, StorageType storageType)
        {
#if REVIT2022_OR_GREATER
            try
            {
                if (definition != null)
                {
                    ForgeTypeId dataType = definition.GetDataType();
                    if (dataType != null && !string.IsNullOrEmpty(dataType.TypeId))
                    {
                        string label = LabelUtils.GetLabelForSpec(dataType);
                        if (!string.IsNullOrWhiteSpace(label))
                        {
                            return label;
                        }
                    }
                }
            }
            catch
            {
            }

            return GetStorageDisplay(storageType);
#else
            try
            {
                if (definition != null)
                {
                    string display = GetParameterTypeDisplay(definition.ParameterType);
                    if (!string.IsNullOrWhiteSpace(display) && !string.Equals(display, "Invalid", StringComparison.OrdinalIgnoreCase))
                    {
                        return display;
                    }
                }
            }
            catch
            {
            }

            return GetStorageDisplay(storageType);
#endif
        }

        private static string GetStorageDisplay(StorageType storageType)
        {
            switch (storageType)
            {
                case StorageType.String:
                    return "Текст";
                case StorageType.Integer:
                    return "Целое";
                case StorageType.Double:
                    return "Число";
                case StorageType.ElementId:
                    return "Ссылка";
                default:
                    return "Параметр";
            }
        }

#if !REVIT2022_OR_GREATER
        private static string GetParameterTypeDisplay(ParameterType parameterType)
        {
            switch (parameterType.ToString())
            {
                case "Text":
                    return "Текст";
                case "Integer":
                    return "Целое";
                case "Number":
                    return "Число";
                case "Length":
                    return "Длина";
                case "Area":
                    return "Площадь";
                case "Volume":
                    return "Объём";
                case "Angle":
                    return "Угол";
                case "Slope":
                    return "Уклон";
                case "YesNo":
                    return "Да/Нет";
                case "URL":
                    return "Ссылка";
                case "Material":
                    return "Материал";
                case "FamilyType":
                    return "Тип семейства";
                case "Force":
                    return "Сила";
                case "LinearForce":
                    return "Линейная сила";
                case "AreaForce":
                    return "Площадь силы";
                case "Moment":
                    return "Момент";
                case "Power":
                    return "Мощность";
                case "Mass_Density":
                    return "Плотность";
                case "Currency":
                    return "Валюта";
                default:
                    return parameterType.ToString();
            }
        }
#endif
    }
}
