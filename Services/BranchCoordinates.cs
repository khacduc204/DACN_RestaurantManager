using KD_Restaurant.Options;
namespace KD_Restaurant.Services;

public sealed record BranchCoordinate(double Latitude,double Longitude);
public static class BranchCoordinates
{
    public static bool Valid(double? latitude,double? longitude)=>latitude is double lat&&longitude is double lon&&
        double.IsFinite(lat)&&double.IsFinite(lon)&&lat is >=-90 and <=90&&lon is >=-180 and <=180;
    public static BranchCoordinate? Resolve(int branchId,double? latitude,double? longitude,HomeWeatherOptions fallback)
    {
        if(branchId<=0)return null;
        if(Valid(latitude,longitude))return new(latitude!.Value,longitude!.Value);
        return fallback.Branches.TryGetValue(branchId,out var config)&&Valid(config.Latitude,config.Longitude)
            ?new(config.Latitude!.Value,config.Longitude!.Value):null;
    }
}
