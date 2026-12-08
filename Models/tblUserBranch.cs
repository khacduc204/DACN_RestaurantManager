namespace KD_Restaurant.Models;

public sealed class tblUserBranch
{
    public int IdUser { get; set; }
    public int IdBranch { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime AssignedAtUtc { get; set; }
    public tblUser User { get; set; } = null!;
    public tblBranch Branch { get; set; } = null!;
}
