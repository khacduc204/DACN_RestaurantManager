namespace KD_Restaurant.ViewModels;

public sealed class UserBranchEmployeeRow
{
    public int IdUser { get; set; }
    public string UserName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string RoleName { get; set; } = "";
    public bool IsActive { get; set; }
    public bool IsSuperAdmin { get; set; }
    public List<string> BranchNames { get; set; } = new();
}
public sealed class UserBranchEditModel
{
    public int IdUser { get; set; }
    public string UserName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string RoleName { get; set; } = "";
    public bool IsActive { get; set; }
    public List<int> BranchIds { get; set; } = new();
    public List<KD_Restaurant.Models.tblBranch> Options { get; set; } = new();
    public bool ConfirmChanges { get; set; }
    public bool ConfirmRevokeAll { get; set; }
    public string AssignmentVersion { get; set; } = "";
}
