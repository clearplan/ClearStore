namespace ClearStore.Models
{
    public static class OrderStatus
    {
        public const int Complete = 1;   // was "Processed"
        public const int Submitted = 2;  // was "Pending"
        public const int Approved = 3;
        public const int Rejected = 4;
        public const int Cancelled = 5;

        public static string Name(int? id) => id switch
        {
            Complete => "Complete",
            Submitted => "Submitted",
            Approved => "Approved",
            Rejected => "Rejected",
            Cancelled => "Cancelled",
            _ => "Submitted"
        };

        public static readonly (int Id, string Name)[] All =
        {
            (Submitted, "Submitted"), (Approved, "Approved"), (Complete, "Complete"), (Rejected, "Rejected"), (Cancelled, "Cancelled")
        };
    }
}
