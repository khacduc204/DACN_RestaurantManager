using System.Security.Claims;
using KD_Restaurant.Models;
using KD_Restaurant.Security;
using KD_Restaurant.Services;
using KD_Restaurant.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;

internal static class UserBranchCoreChecks
{
    public static async Task RunAsync()
    {
        var count=0;
        void Check(bool condition,string name) {if(!condition) throw new Exception("UserBranch: "+name);count++;}
        async Task Reject(Func<Task> action,string name) {try {await action();}catch(Exception e) when(e is OrderValueException or UnauthorizedAccessException){count++;return;}throw new Exception("Expected UserBranch denial: "+name);}
        var options=new DbContextOptionsBuilder<KDContext>().UseInMemoryDatabase("Assignments-"+Guid.NewGuid()).ReplaceService<IDbContextTransactionManager,MemoryTransactions>().Options;
        await using var db=new MemoryDb(options);
        db.AddRange(new tblRole{IdRole=1,RoleName="Admin"},new tblRole{IdRole=2,RoleName="Customer"},new tblRole{IdRole=4,RoleName="Staff"},
            new tblUser{IdUser=11,IdRole=1,UserName="fixture-admin"},new tblUser{IdUser=15,IdRole=4,UserName="fixture-staff"},
            new tblUser{IdUser=17,IdRole=4,UserName="fixture-inactive",IsActive=false},new tblUser{IdUser=22,IdRole=2,UserName="fixture-customer"},
            new tblBranch{IdBranch=1,BranchName="A",IsActive=true},new tblBranch{IdBranch=2,BranchName="B",IsActive=true},new tblBranch{IdBranch=3,BranchName="Closed",IsActive=false});
        await db.SaveChangesAsync();
        var config=new ConfigurationManager();config["Security:SuperAdminUserIds:0"]="11";
        var access=new AccessControl(db,config);var service=new UserBranchService(db,access);
        ClaimsPrincipal Caller(int id,string role)=>new(new ClaimsIdentity(new[]{new Claim(ClaimTypes.NameIdentifier,id.ToString()),new Claim(ClaimTypes.Role,role)},"fixture"));
        var admin=Caller(11,"Admin");var staff=Caller(15,"Staff");
        async Task<string> Version(int id)=>UserBranchService.Version(await db.tblUserBranch.AsNoTracking().Where(a=>a.IdUser==id).ToListAsync());
        await Reject(()=>service.SaveAsync(admin,15,new[]{1},false,false,""),"confirmation required");
        await service.SaveAsync(admin,15,new[]{1,2},true,false,await Version(15));
        Check(await db.tblUserBranch.CountAsync(a=>a.IdUser==15 && a.IsActive)==2,"new multi-branch assignment");
        var stale=await Version(15);
        await service.SaveAsync(admin,15,new[]{2},true,false,stale);
        Check(await db.tblUserBranch.CountAsync(a=>a.IdUser==15)==2 && !await db.tblUserBranch.AnyAsync(a=>a.IdUser==15 && a.IdBranch==1 && a.IsActive),"revoke keeps physical row");
        await Reject(()=>service.SaveAsync(admin,15,new[]{1,2},true,false,stale),"stale roster version");
        await Reject(async()=>await service.SaveAsync(admin,15,new[]{2,2},true,false,await Version(15)),"duplicate pair");
        await Reject(async()=>await service.SaveAsync(admin,15,new[]{3},true,false,await Version(15)),"inactive branch");
        await Reject(async()=>await service.SaveAsync(admin,15,new[]{999},true,false,await Version(15)),"missing branch");
        await Reject(async()=>await service.SaveAsync(admin,22,new[]{1},true,false,await Version(22)),"Customer assignment");
        await Reject(async()=>await service.SaveAsync(admin,17,new[]{1},true,false,await Version(17)),"inactive account");
        await Reject(async()=>await service.SaveAsync(admin,999,new[]{1},true,false,await Version(999)),"missing account");
        await Reject(async()=>await service.SaveAsync(admin,11,new[]{1},true,false,await Version(11)),"Super Admin assignment");
        await Reject(async()=>await service.SaveAsync(staff,15,new[]{1},true,false,await Version(15)),"Staff self assignment");
        await Reject(async()=>await service.SaveAsync(admin,15,Array.Empty<int>(),true,false,await Version(15)),"explicit revoke-all acknowledgement");
        await service.SaveAsync(admin,15,Array.Empty<int>(),true,true,await Version(15));
        Check(await db.tblUserBranch.CountAsync(a=>a.IdUser==15)==2 && !await db.tblUserBranch.AnyAsync(a=>a.IdUser==15 && a.IsActive),"revoke all soft deletes");
        await service.SaveAsync(admin,15,new[]{1},true,false,await Version(15));
        Check(await db.tblUserBranch.CountAsync(a=>a.IdUser==15)==2 && (await db.tblUserBranch.FindAsync(15,1))!.IsActive,"reactivation reuses composite pair");
        Check(!await db.tblUserBranch.AnyAsync(a=>a.IdUser==11 || a.IdUser==22),"no Super Admin or Customer row created");
        Console.WriteLine($"PASS: {count} UserBranch service validation/soft-revocation assertions, isolated InMemory.");
    }
}
