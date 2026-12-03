using System;
using System.Collections.Generic;

namespace AssemblingManager.Core.Models
{
    /// <summary>
    /// Настройки пакетного экспорта листов в DWG. Хранятся между запусками.
    /// </summary>
    public class DwgExportSettings
    {
        public DwgExportSettings()
        {
            FileNamePrefix = string.Empty;
            OpenFolderAfterExport = true;
        }

        public string Folder { get; set; }

        public string SetupName { get; set; }

        public string FileNamePrefix { get; set; }

        public bool OpenFolderAfterExport { get; set; }
    }

    public enum DwgExportEntryKind
    {
        Exported = 0,
        Skipped = 1,
        Failed = 2
    }

    public class DwgExportLogEntry
    {
        public DwgExportEntryKind Kind { get; set; }

        public string SheetNumber { get; set; }

        public string SheetName { get; set; }

        public string FileName { get; set; }

        public string Message { get; set; }
    }

    public class DwgExportResult
    {
        public DwgExportResult()
        {
            Entries = new List<DwgExportLogEntry>();
        }

        public string Folder { get; set; }

        public int TotalCount { get; set; }

        public int ExportedCount { get; set; }

        public int SkippedCount { get; set; }

        public int FailedCount { get; set; }

        public int OverwrittenCount { get; set; }

        public bool Canceled { get; set; }

        public TimeSpan Elapsed { get; set; }

        public List<DwgExportLogEntry> Entries { get; private set; }
    }
}
