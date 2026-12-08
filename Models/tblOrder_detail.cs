using System;
using System.ComponentModel.DataAnnotations.Schema;

namespace KD_Restaurant.Models
{
    public class tblOrder_detail
    {
        public int Id { get; set; }
        public int IdOrder { get; set; }
        public int? IdMenuItem { get; set; }
        public int? IdCombo { get; set; }
        public string? ComboNameSnapshot { get; set; }
        public ICollection<tblOrderComboComponent> ComboComponents { get; set; } = new List<tblOrderComboComponent>();
        [NotMapped] public string DisplayName => IdCombo.HasValue ? (ComboNameSnapshot ?? $"Combo #{IdCombo}") : (MenuItem?.Title ?? $"Món #{IdMenuItem}");
        [NotMapped] public string ComponentSummary => string.Join("; ", ComboComponents.Select(c => $"{c.MenuItemNameSnapshot} x {(long)c.QuantityPerCombo*Quantity.GetValueOrDefault()} ({c.QuantityPerCombo}/Combo)"));
        public int? Quantity { get; set; }
        public int? PriceSale { get; set; }
        public int? OriginalPrice { get; set; }
        public int Amount { get; set; }
        public decimal? UnitCostSnapshot { get; set; }
        public DateTime? CostSnapshotAtUtc { get; set; }

        [ForeignKey("IdOrder")]
        public virtual tblOrder Order { get; set; } = null!;

        [ForeignKey("IdMenuItem")]
        public virtual tblMenuItem MenuItem { get; set; } = null!;

    }
}
