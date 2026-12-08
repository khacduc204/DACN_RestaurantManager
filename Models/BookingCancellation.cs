namespace KD_Restaurant.Models;

public sealed class BookingCancellation
{
    public int BookingId { get; set; }
    public int CancelledByUserId { get; set; }
    public DateTime CancelledAtUtc { get; set; }
    public string? Reason { get; set; }
    public tblUser CancelledByUser { get; set; } = null!;
}
