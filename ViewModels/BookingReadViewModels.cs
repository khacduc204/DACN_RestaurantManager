using KD_Restaurant.Services;

namespace KD_Restaurant.ViewModels;

public sealed class BookingConfirmationViewModel
{
    public int Id { get; set; }
    public string? Branch { get; set; }
    public DateTime Date { get; set; }
    public string? Time { get; set; }
    public int? Guests { get; set; }
}
public sealed class BookingOrderReadViewModel
{
    public int Id { get; set; }
    public int BookingId { get; set; }
    public DateTime CreatedAt { get; set; }
    public int? Goods { get; set; }
    public int? Original { get; set; }
    public int Promotion { get; set; }
    public int Redeem { get; set; }
    public int? Payable { get; set; }
    public string? Method { get; set; }
    public string? Code { get; set; }
    public string? Warning { get; set; }
    public OrderReadiness Readiness { get; set; }
    public List<BookingOrderItemViewModel> Items { get; set; } = new();
    public List<OrderCancellationHistoryViewModel> Cancellations { get; set; } = new();
    public List<BookingPaymentAttemptViewModel> Payments { get; set; } = new();
    public string StateLabel => Readiness switch { OrderReadiness.Paid => "Đã thanh toán", OrderReadiness.Open => "Chưa thanh toán",
        OrderReadiness.Pending => "Đang chờ / chưa thu đủ", OrderReadiness.PaymentReceived => "Đã nhận tiền, đang xử lý", OrderReadiness.NeedsReview => "Cần đối soát",
        OrderReadiness.Voided => "Đã Void", _ => "Chưa xác minh thanh toán" };
}
public sealed class BookingPaymentAttemptViewModel
{
    public long Id { get; set; }
    public int OrderId { get; set; }
    public KD_Restaurant.Models.MomoPaymentState State { get; set; }
    public int? ResultCode { get; set; }
    public long Amount { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}
public sealed class CustomerBookingHistoryViewModel
{
    public List<CustomerBookingReadViewModel> Bookings { get; set; } = new();
    public string Filter { get; set; } = "all";
    public string? Search { get; set; }
    public int Page { get; set; } = 1;
    public int TotalPages { get; set; }
}
public sealed class CustomerBookingEditInput
{
    public string? Date { get; set; }
    public string? Slot { get; set; }
    public int? Guests { get; set; }
    public string? Note { get; set; }
    public string? Version { get; set; }
}
public sealed class CustomerBookingReadViewModel
{
    public bool CanEdit { get; set; }
    public string? BookingNote { get; set; }
    public bool CanSelfCancel { get; set; }
    public string SelfCancelCode { get; set; } = "CONFIGURATION_UNVERIFIED";
    public string? SelfCancelMessage { get; set; }
    public string ConfirmationLabel { get; set; } = "Chưa đủ bằng chứng xác nhận";
    public string RefundLabel { get; set; } = "Chưa cần hoàn tiền";
    public string PaymentLabel { get; set; } = "Chưa có thanh toán được xác minh";
    public int Id { get; set; }
    public string? Branch { get; set; }
    public string? Table { get; set; }
    public DateTime Date { get; set; }
    public string? Time { get; set; }
    public int? Guests { get; set; }
    public string Status { get; set; } = "";
    public int OrderCount { get; set; }
    public List<BookingOrderReadViewModel> Orders { get; set; } = new();
    public bool HasInconsistentOrders { get; set; }
}
