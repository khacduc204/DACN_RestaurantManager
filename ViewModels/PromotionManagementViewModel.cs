using System.ComponentModel.DataAnnotations;
using KD_Restaurant.Models;

namespace KD_Restaurant.ViewModels;

public sealed class PromotionFormModel : IValidatableObject
{
    public int Id { get; set; }
    [Range(1,3)] public byte ProductScope { get; set; } = 1;
    [Range(1,3)] public byte OrderTypeScope { get; set; } = 1;
    [Required, StringLength(50)] public string Code { get; set; } = "";
    [Required, StringLength(200)] public string Name { get; set; } = "";
    [StringLength(1000)] public string? Description { get; set; }
    public PromotionDiscountType DiscountType { get; set; } = PromotionDiscountType.Percentage;
    public decimal? PercentValue { get; set; }
    public int? FixedAmount { get; set; }
    [Range(0, int.MaxValue)] public int MinOrderAmount { get; set; }
    public int? MaxDiscountAmount { get; set; }
    [Range(1, int.MaxValue, ErrorMessage = "Số lần sử dụng phải là số nguyên dương hoặc để trống.")]
    public int? MaxUsesPerCustomer { get; set; }
    [Range(1, int.MaxValue)] public int? MaxTotalUses { get; set; }
    public bool ApplyToAllBranches { get; set; } = true;
    public List<int> BranchIds { get; set; } = new();
    public bool IsActive { get; set; } = true;
    public DateTime StartLocal { get; set; } = DateTime.UtcNow.AddHours(7);
    public DateTime EndLocal { get; set; } = DateTime.UtcNow.AddHours(7).AddDays(7);
    public string? RowVersion { get; set; }
    public bool HasUsage { get; set; }
    public List<tblBranch> BranchOptions { get; set; } = new();
    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (string.IsNullOrWhiteSpace(Code) || string.IsNullOrWhiteSpace(Name))
            yield return new ValidationResult("Mã và tên không được để trống.");
        if (StartLocal == default || EndLocal <= StartLocal)
            yield return new ValidationResult("Thời gian kết thúc phải sau thời gian bắt đầu.", new[] { nameof(EndLocal) });
        if (!ApplyToAllBranches && BranchIds.Count == 0)
            yield return new ValidationResult("Chọn ít nhất một chi nhánh.", new[] { nameof(BranchIds) });
        if (DiscountType == PromotionDiscountType.Percentage)
        {
            if (PercentValue is null or <= 0 or > 100 || decimal.Round(PercentValue.Value, 2) != PercentValue || FixedAmount != null || MaxDiscountAmount is <= 0)
                yield return new ValidationResult("Giảm phần trăm: nhập 0–100%, tối đa 2 chữ số thập phân; để trống số tiền cố định và nhập trần dương nếu có.");
        }
        else if (DiscountType != PromotionDiscountType.FixedAmount || FixedAmount is null or <= 0 || PercentValue != null || MaxDiscountAmount != null)
            yield return new ValidationResult("Giảm cố định: nhập số tiền dương, để trống phần trăm và trần giảm.");
    }
}

public sealed class PromotionListViewModel
{
    public List<tblPromotion> Items { get; set; } = new();
    public string? Search { get; set; }
    public string Status { get; set; } = "all";
    public int Page { get; set; }
    public int TotalPages { get; set; }
    public int TotalCount { get; set; }
}

public sealed record PromotionOffer(string Code, string Name, int DiscountAmount, int MinOrderAmount, DateTime EndAtUtc);

public sealed class OrderPromotionPickerViewModel
{
    // Persisted customer/Admin Orders use ApplyPromotion without a draft-session key.
    // Only the customer session-draft controller opts into these fields.
    public bool IsDraft { get; set; } = false;
    public Guid? DraftRequestKey { get; set; } = null;
    public bool SchemaReady { get; set; } = true;
    public string? SchemaMessage { get; set; }
    public int OrderId { get; set; }
    public int? BookingId { get; set; }
    public bool IsAdmin { get; set; }
    public bool CanEdit { get; set; }
    public string? AppliedCode { get; set; }
    public string? AppliedName { get; set; }
    public DateTime? ExpiresAtUtc { get; set; }
    public bool IsExpired { get; set; }
    public List<PromotionOffer> Offers { get; set; } = new();
}
