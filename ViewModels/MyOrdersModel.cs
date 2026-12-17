namespace ClearStore.ViewModels
{
    public record MyOrderLine(string ProductName, string? Size, string? Color, int Quantity);

    public record MyOrderRow(int OrderId, DateTime? Created, string Status, string Recipient, string ShipTo, List<MyOrderLine> Lines, bool CanCancel, string? RejectionNote);
}
