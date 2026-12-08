using KD_Restaurant.Models;
using KD_Restaurant.Options;
namespace KD_Restaurant.ViewModels;

public sealed class StoreLocatorViewModel
{
    public IList<StoreBranchViewModel> Branches { get; init; } = [];
    public static StoreLocatorViewModel Create(IEnumerable<StoreBranchViewModel> branches,HomeWeatherOptions locations,tblRestaurantInfo? info)
    {
        var result=branches.ToList();
        foreach(var branch in result)
        {
            var coordinates=KD_Restaurant.Services.BranchCoordinates.Resolve(branch.Id,branch.Latitude,branch.Longitude,locations);
            branch.Latitude=coordinates?.Latitude;branch.Longitude=coordinates?.Longitude;
            if(info?.OpenTime is TimeSpan open&&info.CloseTime is TimeSpan close)branch.Hours=$"{open:hh\\:mm} – {close:hh\\:mm}";
        }
        return new(){Branches=result};
    }
}
public sealed class StoreBranchViewModel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string? Phone { get; set; }
    public string? Description { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? Hours { get; set; }
}
