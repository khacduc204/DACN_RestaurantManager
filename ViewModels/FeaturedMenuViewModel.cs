using KD_Restaurant.Models;

namespace KD_Restaurant.ViewModels;

public sealed record FeaturedMenuViewModel(IReadOnlyList<tblMenuItem> Items)
{
    public int?[] Slots => Enumerable.Range(1, 6)
        .Select(position => Items.SingleOrDefault(m => m.IsFeatured && m.FeaturedOrder == position)?.IdMenuItem)
        .ToArray();
    public string Revision => string.Join(",", Slots.Select(id => id ?? 0));
}
