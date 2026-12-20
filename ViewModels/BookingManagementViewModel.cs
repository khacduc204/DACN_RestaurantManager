using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace KD_Restaurant.ViewModels
{
    public class BookingManagementViewModel
    {
        public string View { get; set; } = "work";
        public string? Search { get; set; }
        public int Page { get; set; } = 1;
        public int TotalPages { get; set; }
        public int TotalCount { get; set; }
        public bool HasDateFilter { get; set; }
        public Dictionary<string, int> Kpis { get; set; } = new();
        public DateTime SelectedDate { get; set; }
        public int? SelectedBranchId { get; set; }
        public int? SelectedStatusId { get; set; }

        public List<BookingCardViewModel> Bookings { get; set; } = new();
        public List<SelectOption> Branches { get; set; } = new();
        public List<BookingStatusOption> Statuses { get; set; } = new();
        public List<SelectOption> Customers { get; set; } = new();
        public List<SelectOption> MenuItems { get; set; } = new();
        public Dictionary<int, int> StatusCounters { get; set; } = new();
    }

    public class BookingCardViewModel
    {
        public bool HasDataIssue { get; set; }
        public bool IsOverdue { get; set; }
        public List<BookingOrderReadViewModel> Orders { get; set; } = new();
        public int? OrderId { get; set; }
        public bool HasAmbiguousOrders { get; set; }
        public bool CanCancel { get; set; }
        public bool CanReviewNoShow { get; set; }
        public IReadOnlyList<int> AvailableOrderIds { get; set; } = Array.Empty<int>();
        public int Id { get; set; }
        public string CustomerName { get; set; } = string.Empty;
        public string CustomerPhone { get; set; } = string.Empty;
        public int? BranchId { get; set; }
        public string? BranchName { get; set; }
        public string? TableName { get; set; }
        public int? TableId { get; set; }
        public DateTime BookingDate { get; set; }
        public string TimeSlot { get; set; } = string.Empty;
        public int? Guests { get; set; }
        public string? Note { get; set; }
        public int? StatusId { get; set; }
        public string StatusName { get; set; } = string.Empty;
        public string StatusBadgeClass { get; set; } = "bg-secondary";
        public string StatusKey { get; set; } = "pending";
        public bool HasOrder { get; set; }
        public List<BookingOrderItemViewModel> OrderItems { get; set; } = new();
        public DateTime? CancelledAt { get; set; }
        public string? CancellationReason { get; set; }
        public string? CancelledByName { get; set; }
        public BookingCancellationAuditViewModel? BookingCancellationAudit { get; set; }
        public List<OrderCancellationHistoryViewModel> OrderCancellationHistory { get; set; } = new();
        public string CancellationAuditMessage => BookingCancellationAudit != null ? "Đã ghi nhận audit hủy cấp Booking."
            : StatusKey == "cancelled" ? "Booking đã hủy nhưng chưa có audit hủy cấp Booking." : "Chưa ghi nhận lịch sử hủy";
        public DateTime? LastUpdateTime { get; set; }
    }

    public class BookingOrderItemViewModel
    {
        public string? ImageUrl { get; set; }
        public int Id { get; set; }
        public string ItemName { get; set; } = string.Empty;
        public int Quantity { get; set; }
        public int? Price { get; set; }
        public int? OriginalPrice { get; set; }
        public int Amount { get; set; }
    }

    public class BookingInProgressViewModel
    {
        public bool CanOpenDemoPayments { get; set; }
        public PaymentDeskViewModel? TenderHistory { get; set; }
        public int? OrderId { get; set; }
        public OrderMoneySummaryViewModel Money { get; set; } = new();
        public BookingCardViewModel Booking { get; set; } = new();
        public List<SelectOption> MenuItems { get; set; } = new();
        public string? ReturnUrl { get; set; }
        public DateTime? TimeIn { get; set; }
        public DateTime? TimeOut { get; set; }
        public bool IsClosed { get; set; }
        public bool CanCheckIn { get; set; }
        public bool CanFinishBooking { get; set; }
        public bool CanSettleOrder { get; set; }
        public IReadOnlyDictionary<int, KD_Restaurant.Services.OrderReadiness> OrderStates { get; set; } =
            new Dictionary<int, KD_Restaurant.Services.OrderReadiness>();
        public bool CanEditItems { get; set; }
        public bool IsVoided { get; set; }
        public bool CanVoidOrder { get; set; }
        public string? VoidReason { get; set; }
        public bool CanCreateAdditionalOrder { get; set; }
        public string? ItemEditBlockedReason { get; set; }
    }

    public class BookingStatusOption
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string BadgeClass { get; set; } = "bg-secondary";
    }

    public class BookingCreateRequest
    {
        public List<CounterDish> Items { get; set; } = [];
        [MaxLength(50)] public string? PromotionCode { get; set; }
        public int? CustomerId { get; set; }

        [MaxLength(150)]
        public string? CustomerName { get; set; }

        [MaxLength(20)]
        public string? CustomerPhone { get; set; }

        public int? BranchId { get; set; }
        public int? TableId { get; set; }

        [Required]
        public DateTime BookingDate { get; set; }

        [Required]
        [MaxLength(50)]
        public string TimeSlot { get; set; } = string.Empty;

        [Required, Range(1, 100)]
        public int NumberGuests { get; set; }

        [MaxLength(255)]
        public string? Note { get; set; }
    }

    public sealed class CounterDish
    {
        public int MenuItemId { get; set; }
        [Range(1, 100)] public int Quantity { get; set; } = 1;
    }

    public class BookingAssignRequest
    {
        [Required]
        public int BookingId { get; set; }

        [Required]
        public int TableId { get; set; }
    }

    public class BookingMenuRequest
    {
        [Range(1, int.MaxValue)]
        public int? OrderId { get; set; }
        [Required]
        public int BookingId { get; set; }

        [Required]
        public int MenuItemId { get; set; }

        [Range(1, int.MaxValue)]
        public int Quantity { get; set; } = 1;
    }

    public class BookingCancelRequest
    {
        public bool NoShow { get; set; }
        public string? ReasonKind { get; set; }
        public bool RestaurantCancel { get; set; }
        public string? RefundPreview { get; set; }
        [Required]
        public int BookingId { get; set; }

        public int? StatusId { get; set; }

        [Required, MaxLength(200)]
        public string? Reason { get; set; }
    }

    public class BookingPaymentRequest
    {
        [Range(1, int.MaxValue)]
        public int? OrderId { get; set; }
        [Required]
        public int BookingId { get; set; }

        [Required]
        [MaxLength(50)]
        public string PaymentMethod { get; set; } = string.Empty;

        [Range(0, int.MaxValue)]
        public int AmountGiven { get; set; }

        [MaxLength(255)]
        public string? Notes { get; set; }

        public bool PrintReceipt { get; set; }
    }

    public class WalkInCreateRequest
    {
        [MaxLength(150)]
        public string? CustomerName { get; set; }

        [MaxLength(20)]
        public string? CustomerPhone { get; set; }

        [Required(ErrorMessage = "Vui lòng chọn chi nhánh phục vụ")]
        public int BranchId { get; set; }

        public int? TableId { get; set; }

        [Range(1, 50)]
        public int Guests { get; set; } = 2;

        [MaxLength(255)]
        public string? Note { get; set; }
    }

    public class BookingOrderUpdateRequest
    {
        [Range(1, int.MaxValue)]
        public int? OrderId { get; set; }
        [Range(1, int.MaxValue)]
        public int? BookingId { get; set; }
        [Required]
        public int DetailId { get; set; }

        [Range(1, int.MaxValue)]
        public int Quantity { get; set; }
        public bool Remove { get; set; }
    }

    public class BookingInvoiceViewModel
    {
        public int OrderId { get; set; }
        public KD_Restaurant.Services.OrderReadiness FinancialReadiness { get; set; }
        public OrderMoneySummaryViewModel Money { get; set; } = new();
        public BookingCardViewModel Booking { get; set; } = new();
        public List<BookingOrderItemViewModel> OrderItems { get; set; } = new();
        public int OrderTotal { get; set; }
        public string? PaymentMethod { get; set; }
        public DateTime? PaymentTime { get; set; }
        public DateTime? TimeIn { get; set; }
        public DateTime? TimeOut { get; set; }
    }

    public class CurrentOrderSummaryViewModel
    {
        public int? OrderId { get; set; }
        public bool HasAmbiguousOrders { get; set; }
        public IReadOnlyList<int> AvailableOrderIds { get; set; } = Array.Empty<int>();
        public bool HasKnownTotal { get; set; }
        public int BookingId { get; set; }
        public string CustomerName { get; set; } = string.Empty;
        public string CustomerPhone { get; set; } = string.Empty;
        public string? TableName { get; set; }
        public string? BranchName { get; set; }
        public DateTime BookingDate { get; set; }
        public string TimeSlot { get; set; } = string.Empty;
        public int? Guests { get; set; }
        public int TotalAmount { get; set; }
        public string StatusName { get; set; } = string.Empty;
        public string StatusBadgeClass { get; set; } = "bg-secondary";
        public string StatusKey { get; set; } = "serving";
        public bool CanCheckout { get; set; }
        public DateTime? TimeIn { get; set; }
        public DateTime? TimeOut { get; set; }
        public DateTime? PaymentTime { get; set; }
        public string? PaymentMethod { get; set; }
        public string ReferenceCode { get; set; } = string.Empty;
        public string? CashierName { get; set; }
        public string? CancellationReason { get; set; }
        public DateTime? CancelledAt { get; set; }
        public string? CancelledByName { get; set; }
    }

    public class CurrentOrderListViewModel
    {
        public int Page { get; set; } = 1;
        public int TotalPages { get; set; } = 1;
        public int? SelectedBranchId { get; set; }
        public bool CanOpenBookingPages { get; set; }
        public List<CurrentOrderSummaryViewModel> Orders { get; set; } = new();
        public bool IsHistory { get; set; }
        public string? CustomTitle { get; set; }
        public string? CustomDescription { get; set; }
        public int? HighlightBookingId { get; set; }
        public List<SelectOption> Branches { get; set; } = new();
        public string ActiveTab { get; set; } = "all";
        public Dictionary<string, int> TabCounters { get; set; } = new();
        public string? SearchTerm { get; set; }
        public int PageSize { get; set; } = 10;
        public string Title => CustomTitle ?? (IsHistory ? "Lịch sử hoá đơn" : "Đơn hiện tại");
        public string Description => CustomDescription ?? (IsHistory
            ? "Danh sách các hoá đơn đã hoàn tất."
            : "Theo dõi các đơn đang phục vụ và truy cập nhanh để chỉnh sửa.");
    }

    public class BookingHistoryViewModel
    {
        public int Page { get; set; } = 1;
        public int TotalPages { get; set; } = 1;
        public List<BookingCardViewModel> Bookings { get; set; } = new();
        public string ActiveTab { get; set; } = "all";
        public Dictionary<string, int> TabCounters { get; set; } = new();
        public List<SelectOption> Branches { get; set; } = new();
        public int PageSize { get; set; } = 10;
        public int FilteredBookingCount { get; set; }
        public string? SearchTerm { get; set; }
        public int? SelectedBranchId { get; set; }
        public DateTime? SelectedDate { get; set; }
        public string Title { get; set; } = "Lịch sử đặt bàn";
        public string Description { get; set; } = "Theo dõi các đặt bàn đã hoàn tất hoặc huỷ bỏ.";
    }

    public class BookingDetailViewModel
    {
        public BookingCardViewModel Booking { get; set; } = new();
        public BookingCustomerSnapshot Customer { get; set; } = new();
        public BookingBranchSnapshot Branch { get; set; } = new();
        public BookingTableSnapshot Table { get; set; } = new();
        public List<BookingOrderItemViewModel> OrderItems { get; set; } = new();
        public BookingPaymentSummary Payment { get; set; } = new();
        public List<BookingTimelineEntry> Timeline { get; set; } = new();
        public BookingCancellationAuditViewModel? BookingCancellationAudit => Booking.BookingCancellationAudit;
        public IReadOnlyList<OrderCancellationHistoryViewModel> OrderCancellationHistory => Booking.OrderCancellationHistory;
        public string? ReturnUrl { get; set; }
    }

    public class BookingCustomerSnapshot
    {
        public string Name { get; set; } = "Khách lẻ";
        public string? Phone { get; set; }
        public string? Email { get; set; }
        public string? Address { get; set; }
        public DateTime? LastBookingDate { get; set; }
        public int TotalBookings { get; set; }
    }

    public class BookingBranchSnapshot
    {
        public int? Id { get; set; }
        public string? Name { get; set; }
        public string? Address { get; set; }
        public string? Phone { get; set; }
        public string? Email { get; set; }
    }

    public class BookingTableSnapshot
    {
        public int? Id { get; set; }
        public string? Name { get; set; }
        public string? Area { get; set; }
        public string? Type { get; set; }
        public int? MaxSeats { get; set; }
        public string? StatusName { get; set; }
    }

    public class BookingPaymentSummary
    {
        public OrderMoneySummaryViewModel Money { get; set; } = new();
        public int? OrderId { get; set; }
        public int Subtotal { get; set; }
        public string? PaymentMethod { get; set; }
        public DateTime? PaymentTime { get; set; }
        public DateTime? TimeIn { get; set; }
        public DateTime? TimeOut { get; set; }
        public string? Notes { get; set; }
        public int? AmountPaid { get; set; }
    }

    public class BookingTimelineEntry
    {
        public string Title { get; set; } = string.Empty;
        public string? Description { get; set; }
        public DateTime? Time { get; set; }
        public string Icon { get; set; } = "bi-clock-history";
        public string StatusClass { get; set; } = "text-muted";
        public CancellationEventSource? CancellationSource { get; set; }
        public int? SourceOrderId { get; set; }
    }

    public enum CancellationEventSource { Booking, Order }

    public class BookingCancellationAuditViewModel
    {
        public int BookingId { get; set; }
        public int? ActorId { get; set; }
        public DateTime? CancelledAtUtc { get; set; }
        public DateTime? CancelledAtLocal => CancelledAtUtc.HasValue ? KD_Restaurant.Utilities.BookingSchedule.VietnamTime(CancelledAtUtc.Value) : null;
        public string? Reason { get; set; }
        public string? ActorName { get; set; }
        public string ActorDisplay => ActorId is > 0 && !string.IsNullOrWhiteSpace(ActorName) ? ActorName : "Chưa xác định người hủy";
        public string ReasonDisplay => string.IsNullOrWhiteSpace(Reason) ? "Chưa ghi nhận" : Reason;
        public string TimeDisplay => CancelledAtLocal?.ToString("dd/MM/yyyy HH:mm") ?? "Chưa ghi nhận";
    }

    public class OrderCancellationHistoryViewModel
    {
        public int Id { get; set; }
        public int BookingId { get; set; }
        public int? OrderId { get; set; }
        public int? ActorId { get; set; }
        public string? ActorName { get; set; }
        public DateTime? CancelledAt { get; set; }
        public string? Reason { get; set; }
        public string Label => OrderId is > 0 ? $"Hủy Order #{OrderId}" : "Hủy Order (chưa xác định ID)";
        public string ActorDisplay => ActorId is > 0 && !string.IsNullOrWhiteSpace(ActorName) ? ActorName : "Chưa xác định người hủy";
        public string ReasonDisplay => string.IsNullOrWhiteSpace(Reason) ? "Chưa ghi nhận" : Reason;
        public string TimeDisplay => CancelledAt?.ToString("dd/MM/yyyy HH:mm") ?? "Chưa ghi nhận";
    }
}
