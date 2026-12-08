using KD_Restaurant.Models;

namespace KD_Restaurant.ViewModels;

// Server-side session draft. No Booking, Order, confirmation or email exists yet.
public sealed class BookingCheckoutDraft
{
    public Guid RequestKey { get; set; } = Guid.NewGuid();
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string? UserId { get; set; }
    public int IdBranch { get; set; }
    public string? BranchName { get; set; }
    public DateTime BookingDate { get; set; }
    public string TimeSlot { get; set; } = "";
    public int NumberGuests { get; set; }
    public string Note { get; set; } = "";
    public string FullName { get; set; } = "";
    public string PhoneNumber { get; set; } = "";
    public string Email { get; set; } = "";
    public bool ReservationOnly { get; set; }
    public string? PromotionCode { get; set; }
    public int? PromotionPreviewDiscount { get; set; }
    public int RequestedRedeemPoints { get; set; }
    public List<CartItem> Cart { get; set; } = [];
}
