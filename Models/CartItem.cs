namespace KD_Restaurant.Models
{
    public class CartItem
    {
        public int IdMenuItem { get; set; }
        public int? IdCombo { get; set; }
        public int ProductKey => IdCombo.HasValue ? -IdCombo.Value : IdMenuItem;
        public string? ComponentSummary { get; set; }
        public string? Title { get; set; }
        public string? Image { get; set; }
        public int Price { get; set; }
        public int? OriginalPrice { get; set; }
        public int Quantity { get; set; }
    }
}
