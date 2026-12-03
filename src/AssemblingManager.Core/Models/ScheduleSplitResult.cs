using System;
using System.Collections.Generic;

namespace AssemblingManager.Core.Models
{
    public class ScheduleSplitResult
    {
        public int CreatedSheetsCount { get; set; }
        public int SegmentCount { get; set; }
        public int GroupCount { get; set; }
        public int SplitGroupCount { get; set; }
        public bool WasMerged { get; set; }
        public List<ScheduleSplitSheet> Sheets { get; }
        public List<string> Warnings { get; }
        public TimeSpan Elapsed { get; set; }

        public ScheduleSplitResult()
        {
            Sheets = new List<ScheduleSplitSheet>();
            Warnings = new List<string>();
        }
    }
}
