using KD_Restaurant.Models;
namespace KD_Restaurant.ViewModels;

public sealed class CustomerChromeViewModel
{
    public tblRestaurantInfo? Restaurant { get; init; }
    public List<tblBranch> Branches { get; init; } = [];
    public int? SelectedBranchId { get; init; }
    public tblBranch? SelectedBranch => Branches.FirstOrDefault(b => b.IdBranch == SelectedBranchId) ?? Branches.FirstOrDefault();
    public string? Hotline => SelectedBranch?.PhoneNumber ?? Restaurant?.Hotline1;
    public string? Email => Restaurant?.Email ?? Branches.FirstOrDefault()?.Email;
    public string Hours => Restaurant?.OpenTime is TimeSpan open && Restaurant.CloseTime is TimeSpan close
        ? $"{open:hh\\:mm} – {close:hh\\:mm}" : "Giờ hoạt động đang cập nhật";
}

public sealed class HomePresentationViewModel
{
    public CustomerChromeViewModel Chrome { get; init; } = new();
    public Dictionary<int, KD_Restaurant.Services.MenuRating> Ratings { get; init; } = [];
    public List<tblMenuItem> Featured { get; init; } = [];
    public List<tblCombo> Combos { get; init; } = [];
    public List<tblPromotion> Promotions { get; init; } = [];
}
