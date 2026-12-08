using System.ComponentModel.DataAnnotations;
using KD_Restaurant.Models;
namespace KD_Restaurant.ViewModels;
public sealed class ComboForm
{
    public int Id { get; set; }
    [Required,StringLength(200)] public string Name { get; set; }="";
    [StringLength(1000)] public string? Description { get; set; }
    [Range(1,int.MaxValue)] public int Price { get; set; }
    [Range(1,3,ErrorMessage="Chọn phạm vi phục vụ hợp lệ.")] public byte OrderTypeScope { get; set; }=3;
    public bool IsActive { get; set; }=true;
    public bool ApplyToAllBranches { get; set; }=true;
    public List<int> BranchIds { get; set; }=new();
    public List<ComboComponentForm> Items { get; set; }=new();
    public string? RowVersion { get; set; }
    public string? Image { get; set; }
    public List<tblMenuItem> Menu { get; set; }=new();
    public List<tblBranch> Branches { get; set; }=new();
}
public sealed class ComboComponentForm
{
    public int IdMenuItem { get; set; }
    public int Quantity { get; set; }
}
