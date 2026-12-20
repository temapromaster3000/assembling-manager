using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace AssemblingManager.Revit.Services
{
    public enum ParameterKind
    {
        BuiltIn,
        Project,
        Shared,
        Family
    }

    public sealed class ParameterOption
    {
        public string Key { get; set; }

        public string Name { get; set; }

        public string KindDisplay { get; set; }

        public string TypeDisplay { get; set; }

        public ParameterKind Kind { get; set; }

        public StorageType StorageType { get; set; }

        public string DataTypeKey { get; set; } = string.Empty;

        public BuiltInParameter BuiltInParameter { get; set; } = BuiltInParameter.INVALID;

        public ElementId DefinitionId { get; set; }

        public Guid SharedGuid { get; set; } = Guid.Empty;

        public int ElementsWithParameter { get; set; }

        public int FilledCount { get; set; }

        public string TypeKey
        {
            get { return ((int)StorageType).ToString() + "|" + (DataTypeKey ?? string.Empty); }
        }

        public override string ToString()
        {
            return Name ?? string.Empty;
        }
    }

    public sealed class ParameterValue
    {
        private ParameterValue()
        {
        }

        public StorageType StorageType { get; private set; }

        public string StringValue { get; private set; }

        public int IntegerValue { get; private set; }

        public double DoubleValue { get; private set; }

        public ElementId ElementIdValue { get; private set; }

        public string DisplayString { get; private set; }

        public static ParameterValue FromString(string value)
        {
            return new ParameterValue
            {
                StorageType = StorageType.String,
                StringValue = value
            };
        }

        public static ParameterValue FromInteger(int value)
        {
            return new ParameterValue
            {
                StorageType = StorageType.Integer,
                IntegerValue = value
            };
        }

        public static ParameterValue FromDouble(double value)
        {
            return new ParameterValue
            {
                StorageType = StorageType.Double,
                DoubleValue = value
            };
        }

        public static ParameterValue FromElementId(ElementId value, string displayString)
        {
            return new ParameterValue
            {
                StorageType = StorageType.ElementId,
                ElementIdValue = value,
                DisplayString = displayString ?? string.Empty
            };
        }

        public bool CanWriteTo(Parameter target)
        {
            if (target == null)
            {
                return false;
            }

            if (target.StorageType == StorageType)
            {
                return true;
            }

            return StorageType == StorageType.ElementId
                && target.StorageType == StorageType.String
                && !string.IsNullOrWhiteSpace(DisplayString);
        }

        public bool SetTo(Parameter target)
        {
            if (target == null)
            {
                return false;
            }

            if (target.StorageType != StorageType)
            {
                if (StorageType == StorageType.ElementId && target.StorageType == StorageType.String)
                {
                    target.Set(DisplayString ?? string.Empty);
                    return true;
                }

                return false;
            }

            switch (StorageType)
            {
                case StorageType.String:
                    target.Set(StringValue ?? string.Empty);
                    return true;
                case StorageType.Integer:
                    target.Set(IntegerValue);
                    return true;
                case StorageType.Double:
                    target.Set(DoubleValue);
                    return true;
                case StorageType.ElementId:
                    if (ElementIdValue == null || ElementIdValue == ElementId.InvalidElementId)
                    {
                        return false;
                    }

                    target.Set(ElementIdValue);
                    return true;
                default:
                    return false;
            }
        }

        public bool SameAs(Parameter existing)
        {
            if (existing == null)
            {
                return false;
            }

            if (existing.StorageType != StorageType)
            {
                if (StorageType == StorageType.ElementId && existing.StorageType == StorageType.String)
                {
                    if (!existing.HasValue)
                    {
                        return false;
                    }

                    return string.Equals(existing.AsString() ?? string.Empty, DisplayString ?? string.Empty, StringComparison.Ordinal);
                }

                return false;
            }

            if (!existing.HasValue)
            {
                return false;
            }

            switch (StorageType)
            {
                case StorageType.String:
                    string existingText = existing.AsString();
                    return string.Equals(existingText ?? string.Empty, StringValue ?? string.Empty, StringComparison.Ordinal);
                case StorageType.Integer:
                    return existing.AsInteger() == IntegerValue;
                case StorageType.Double:
                    double existingNumber = existing.AsDouble();
                    double scale = Math.Max(1.0, Math.Max(Math.Abs(existingNumber), Math.Abs(DoubleValue)));
                    return Math.Abs(existingNumber - DoubleValue) <= 1e-9 * scale;
                case StorageType.ElementId:
                    ElementId existingId = existing.AsElementId();
                    return existingId != null && existingId.Equals(ElementIdValue);
                default:
                    return false;
            }
        }

        public override string ToString()
        {
            switch (StorageType)
            {
                case StorageType.String:
                    return StringValue ?? string.Empty;
                case StorageType.Integer:
                    return IntegerValue.ToString();
                case StorageType.Double:
                    return DoubleValue.ToString("G", System.Globalization.CultureInfo.InvariantCulture);
                case StorageType.ElementId:
                    return ElementIdValue != null ? ElementIdValue.ToString() : string.Empty;
                default:
                    return string.Empty;
            }
        }
    }

    public sealed class ModelParameterCatalog
    {
        public List<ParameterOption> Parameters { get; set; } = new List<ParameterOption>();

        public List<ElementId> ElementIds { get; set; }
    }

    public sealed class ParameterScanResult
    {
        public int ElementsWithParameter { get; set; }

        public int FilledCount { get; set; }

        public Dictionary<ElementId, ParameterValue> FilledValues { get; set; } =
            new Dictionary<ElementId, ParameterValue>();
    }

    public sealed class SelectedFamilyCatalog
    {
        public List<ParameterOption> Parameters { get; set; } = new List<ParameterOption>();

        public int SelectedFamilyCount { get; set; }

        public int NestedSharedCount { get; set; }
    }

    public sealed class ParameterTransferWrite
    {
        public ElementId TargetElementId { get; set; }

        public ParameterValue Value { get; set; }

        public bool IsNested { get; set; }
    }

    public sealed class ParameterTransferPreview
    {
        public bool IsNestedTransfer { get; set; }

        public string SourceParameterName { get; set; }

        public string DestinationParameterName { get; set; }

        public int SelectedFamilyCount { get; set; }

        public int SourceFilledCount { get; set; }

        public int SourceRootCount { get; set; }

        public int TargetCount { get; set; }

        public int OverwriteCount { get; set; }

        public int AlreadySameCount { get; set; }

        public int SkippedMissingParameterCount { get; set; }

        public int SkippedReadOnlyCount { get; set; }

        public int SkippedIncompatibleCount { get; set; }

        public int SkippedSourceMissingCount { get; set; }

        public int SkippedSourceEmptyCount { get; set; }

        public HashSet<string> MissingParameterCategories { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public List<ParameterTransferWrite> Writes { get; set; } = new List<ParameterTransferWrite>();
    }

    public sealed class ParameterTransferResult
    {
        public bool IsNestedTransfer { get; set; }

        public string SourceParameterName { get; set; }

        public string DestinationParameterName { get; set; }

        public int SelectedFamilyCount { get; set; }

        public int SourceFilledCount { get; set; }

        public int SourceRootCount { get; set; }

        public int TargetCount { get; set; }

        public int OverwriteCount { get; set; }

        public int AlreadySameCount { get; set; }

        public int SkippedMissingParameterCount { get; set; }

        public int SkippedReadOnlyCount { get; set; }

        public int SkippedIncompatibleCount { get; set; }

        public int SkippedSourceMissingCount { get; set; }

        public int SkippedSourceEmptyCount { get; set; }

        public List<string> MissingParameterCategories { get; set; } = new List<string>();

        public int PlannedWriteCount { get; set; }

        public int WrittenCount { get; set; }

        public int WrittenNestedCount { get; set; }

        public int WrittenOwnCount { get; set; }

        public int FailedCount { get; set; }
    }
}
