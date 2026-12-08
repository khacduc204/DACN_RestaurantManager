namespace KD_Restaurant.Options;

public sealed class HomeWeatherOptions
{
    public int? DefaultBranchId { get; set; }
    // Dictionary keys are real tblBranch.IdBranch values. Null coordinates are safe placeholders.
    public Dictionary<int, BranchWeatherLocation> Branches { get; set; } = [];
}

public sealed class BranchWeatherLocation
{
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
}
