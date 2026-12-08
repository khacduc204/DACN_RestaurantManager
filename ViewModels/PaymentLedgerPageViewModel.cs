using KD_Restaurant.Models;
using KD_Restaurant.Services;

namespace KD_Restaurant.ViewModels;

public sealed class PaymentLedgerPageViewModel
{
    public int OrderId { get; init; }
    public int? BookingId { get; init; }
    public string? BranchName { get; init; }
    public bool Ready { get; init; }
    public bool HasLedger { get; init; }
    public bool ShowAmounts { get; init; }
    public bool CanCollect { get; init; }
    public bool CanPrintInvoice { get; init; }
    public bool CanStartVnpay { get; init; }
    public IReadOnlyDictionary<Guid,Guid> VnpayAttempts { get; init; } = new Dictionary<Guid,Guid>();
    public string? Error { get; init; }
    public string? CollectionNotice { get; init; }
    public string StateLabel { get; init; } = "Chưa xác minh";
    public string StateClass { get; init; } = "secondary";
    public DateTime NowUtc { get; init; }
    public PaymentLedgerSummary? Summary { get; init; }
    public Guid RequestKey { get; init; } = Guid.NewGuid();
    public IReadOnlyList<LedgerReceiptRow> Receipts { get; init; } = [];
    public IReadOnlyDictionary<int,string> Actors { get; init; } = new Dictionary<int,string>();
    public string Actor(int id) => Actors.GetValueOrDefault(id) ?? $"Nhân viên #{id}";
    public static string Method(LedgerMethod method) => method switch
    {
        LedgerMethod.Cash => "Tiền mặt", LedgerMethod.BankTransfer => "Chuyển khoản",
        LedgerMethod.Vnpay => "VNPAY", _ => "Phương thức chưa hỗ trợ"
    };
    public static (string Label,string Color) Status(LedgerStatus status) => status switch
    {
        LedgerStatus.Pending => ("Đang chờ", "warning"),
        LedgerStatus.Confirmed => ("Đã xác nhận", "success"),
        LedgerStatus.Failed => ("Thất bại", "danger"),
        LedgerStatus.Cancelled => ("Đã hủy", "secondary"),
        LedgerStatus.NeedsReview => ("Cần xem xét", "danger"),
        LedgerStatus.ReceivedUnallocated => ("Đã nhận, chưa phân bổ", "warning"),
        _ => ("Chưa xác minh", "danger")
    };
}

// Presentation hints only. The Phase 1 service revalidates all facts under locks on POST.
public sealed record LedgerReceiptRow(OrderPayment Payment, LedgerMethod CurrentMethod, int Revision,
    bool ShowAdjustment, string AdjustmentNotice, DateTime? DeadlineUtc, string? RemainingLabel)
{
    public Guid RequestKey { get; } = Guid.NewGuid();
}
