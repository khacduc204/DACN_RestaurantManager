using KD_Restaurant.Models;

namespace KD_Restaurant.ViewModels
{
    public class MenuPageViewModel
    {
        public Dictionary<int, KD_Restaurant.Services.MenuRating> Ratings { get; init; } = [];
        public List<tblMenuItem> Items { get; set; } = new();
        public List<tblCombo> Combos { get; set; } = new();
        public string? Search { get; init; }
        public string? Sort { get; init; }
        public int? SelectedCategoryId { get; set; }
        public bool CombosOnly { get; set; }
        public int CurrentPage { get; set; }
        public int TotalPages { get; set; }
        public int PageSize { get; set; }
        public int TotalItems { get; set; }
        public bool HasPreviousPage => CurrentPage > 1;
        public bool HasNextPage => CurrentPage < TotalPages;
    }
}
