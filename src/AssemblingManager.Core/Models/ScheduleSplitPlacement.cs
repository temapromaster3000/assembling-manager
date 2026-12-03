namespace AssemblingManager.Core.Models
{
    /// <summary>
    /// Размещение спецификации на листе. Используется как точка привязки
    /// для разбиения: пользователь сам ставит спецификацию на первый лист.
    /// </summary>
    public class ScheduleSplitPlacement
    {
        public int InstanceId { get; set; }
        public int SheetId { get; set; }
        public string SheetNumber { get; set; }
        public string SheetName { get; set; }
        public int SegmentIndex { get; set; }
        public bool IsRotated { get; set; }

        public string DisplayName
        {
            get
            {
                string number = string.IsNullOrWhiteSpace(SheetNumber)
                    ? "—"
                    : SheetNumber.Trim();
                string name = string.IsNullOrWhiteSpace(SheetName)
                    ? "Без имени"
                    : SheetName.Trim();

                string suffix = SegmentIndex > 0
                    ? $" (сегмент {SegmentIndex + 1})"
                    : string.Empty;

                string rotation = IsRotated ? " — повёрнут" : string.Empty;

                return number + " — " + name + suffix + rotation;
            }
        }
    }
}
