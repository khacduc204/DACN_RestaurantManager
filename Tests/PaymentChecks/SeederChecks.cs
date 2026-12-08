using KD_Restaurant.Data;
using KD_Restaurant.Models;
using KD_Restaurant.Utilities;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

internal static class SeederChecks
{
    public static async Task RunAsync(DbContextOptions<KDContext> options)
    {
        using var services = new ServiceCollection()
            .AddScoped(_ => new KDContext(options))
            .AddScoped<IPasswordHasher<tblUser>, PasswordHasher<tblUser>>()
            .BuildServiceProvider();
        Task Seed() => DbSeeder.SeedAsync(services); // Full production entry point, including SQL bootstrap.
        await using var db = new KDContext(options);
        void Assert(bool condition, string name)
        {
            if (!condition) throw new Exception($"Seeder assertion failed: {name}");
        }
        bool Default(string role, string key) => role switch
        {
            RoleNames.Admin => true,
            RoleNames.Manager => new[] { PermissionKeys.Dashboard, PermissionKeys.MenuStructure, PermissionKeys.MenuCatalog,
                PermissionKeys.MenuReviewManagement, PermissionKeys.BookingManagement, PermissionKeys.OrderManagement,
                PermissionKeys.TableManagement, PermissionKeys.SliderManagement, PermissionKeys.CustomerManagement,
                PermissionKeys.BranchManagement, PermissionKeys.RestaurantSettings }.Contains(key),
            RoleNames.Staff => new[] { PermissionKeys.Dashboard, PermissionKeys.BookingManagement, PermissionKeys.OrderManagement,
                PermissionKeys.MenuReviewManagement, PermissionKeys.ContactManagement, PermissionKeys.TableManagement }.Contains(key),
            _ => false
        };
        async Task<Dictionary<(int, string), bool>> Permissions() => (await db.tblRolePermission.AsNoTracking().ToListAsync())
            .ToDictionary(p => (p.IdRole, p.PermissionKey), p => p.IsAllowed);
        async Task AssertPreserved(Dictionary<(int, string), bool> before)
        {
            var after = await Permissions();
            Assert(before.All(p => after.TryGetValue(p.Key, out var value) && value == p.Value), "all existing permissions preserved");
        }

        await Seed();
        var roles = await db.tblRole.AsNoTracking().ToListAsync();
        Assert(roles.Select(r => r.RoleName).Order().SequenceEqual(new[] { "Admin", "Customer", "Manager", "Staff" }), "four default roles");
        var initial = await Permissions();
        Assert(initial.Count == 4 * PermissionKeys.All.Count, "full role-permission matrix");
        foreach (var role in roles)
            foreach (var key in PermissionKeys.All)
                Assert(initial.TryGetValue((role.IdRole, key), out var allowed) && allowed == Default(role.RoleName, key), "default policy unchanged");
        Console.WriteLine("SEEDER PASS 1: fresh database has all roles, permission keys and exact default assignments");

        // Invert every default: checks preservation of both grants and denials, including Admin/Customer.
        foreach (var permission in await db.tblRolePermission.ToListAsync()) permission.IsAllowed = !permission.IsAllowed;
        db.tblRole.Add(new tblRole { IdRole = 100, RoleName = "TestCustomRole", Description = "Preserve custom role" });
        db.tblRolePermission.Add(new tblRolePermission { IdRole = 100, PermissionKey = "test.custom.permission", IsAllowed = true });
        (await db.tblRole.SingleAsync(r => r.RoleName == RoleNames.Manager)).Description = "Customized description";
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var custom = await Permissions();
        await Seed(); await AssertPreserved(custom);
        Assert(await db.tblRolePermission.CountAsync(p => p.IdRole == 100) == PermissionKeys.All.Count + 1, "custom role gets only missing defaults");
        Assert(await db.tblRolePermission.Where(p => p.IdRole == 100 && p.PermissionKey != "test.custom.permission").AllAsync(p => !p.IsAllowed), "unknown role defaults stay denied");
        Console.WriteLine("SEEDER PASS 2: customized true/false values and custom permission remain unchanged");

        custom = await Permissions();
        var roleCount = await db.tblRole.CountAsync(); var userCount = await db.tblUser.CountAsync();
        for (var i = 0; i < 3; i++) await Seed();
        await AssertPreserved(custom);
        Assert((await Permissions()).Count == custom.Count && await db.tblRole.CountAsync() == roleCount && await db.tblUser.CountAsync() == userCount,
            "three repeated seeds create no new rows");
        Console.WriteLine("SEEDER PASS 3: three consecutive calls preserve values and counts");

        // Only disposable test rows are removed to simulate a catalog key introduced after deployment.
        await db.tblRolePermission.Where(p => p.PermissionKey == PermissionKeys.Dashboard).ExecuteDeleteAsync();
        custom = await Permissions(); await Seed(); await AssertPreserved(custom);
        foreach (var role in await db.tblRole.AsNoTracking().ToListAsync())
        {
            var expected = Default(role.RoleName, PermissionKeys.Dashboard);
            Assert(await db.tblRolePermission.AnyAsync(p => p.IdRole == role.IdRole && p.PermissionKey == PermissionKeys.Dashboard &&
                p.IsAllowed == expected), "new key assignments match existing policy");
        }
        // Simulate a missing relationship without removing that key for the other roles.
        var managerId = roles.Single(r => r.RoleName == RoleNames.Manager).IdRole;
        await db.tblRolePermission.Where(p => p.IdRole == managerId && p.PermissionKey == PermissionKeys.ContactManagement).ExecuteDeleteAsync();
        custom = await Permissions(); await Seed(); await AssertPreserved(custom);
        Assert(await db.tblRolePermission.AnyAsync(p => p.IdRole == managerId && p.PermissionKey == PermissionKeys.ContactManagement && !p.IsAllowed), "single missing relationship restored");
        Console.WriteLine("SEEDER PASS 4: absent catalog key and single missing relationship are added without resetting old values");

        var staffId = roles.Single(r => r.RoleName == RoleNames.Staff).IdRole;
        await db.tblRole.Where(r => r.IdRole == staffId).ExecuteDeleteAsync();
        var oldRoles = await db.tblRole.AsNoTracking().ToDictionaryAsync(r => r.IdRole, r => (r.RoleName + "|" + r.Description));
        custom = await Permissions(); await Seed(); await AssertPreserved(custom);
        foreach (var old in oldRoles)
            Assert(await db.tblRole.AnyAsync(r => r.IdRole == old.Key && r.RoleName + "|" + r.Description == old.Value), "old role name/description preserved");
        var staff = await db.tblRole.AsNoTracking().SingleAsync(r => r.RoleName == RoleNames.Staff);
        Assert(await db.tblRolePermission.CountAsync(p => p.IdRole == staff.IdRole) == PermissionKeys.All.Count, "new role full matrix");
        foreach (var key in PermissionKeys.All)
        {
            var expected = Default(RoleNames.Staff, key);
            Assert(await db.tblRolePermission.AnyAsync(p => p.IdRole == staff.IdRole && p.PermissionKey == key && p.IsAllowed == expected), "new role policy");
        }
        Console.WriteLine("SEEDER PASS 5: missing default role is restored; existing roles and assignments are preserved");

        custom = await Permissions(); await Seed(); await Seed(); await AssertPreserved(custom);
        Assert((await Permissions()).Count == custom.Count, "stable final permission count");
        Assert(!await db.tblRole.GroupBy(r => r.RoleName).AnyAsync(g => g.Count() > 1), "no duplicate role names after repeated calls");
        await using (var connection = new SqlConnection(db.Database.GetConnectionString()))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO dbo.tblRolePermission (IdRole, PermissionKey, IsAllowed) VALUES (@role, @key, @allowed)";
            var sample = custom.First();
            command.Parameters.AddWithValue("@role", sample.Key.Item1);
            command.Parameters.AddWithValue("@key", sample.Key.Item2);
            command.Parameters.AddWithValue("@allowed", sample.Value);
            var rejected = false;
            try { await command.ExecuteNonQueryAsync(); }
            catch (SqlException ex) when (ex.Number is 2601 or 2627) { rejected = true; }
            Assert(rejected, "SQL Server rejects duplicate composite key");
        }
        await AssertPreserved(custom);
        Assert((await Permissions()).Count == custom.Count, "duplicate attempt added no row");
        Console.WriteLine("SEEDER PASS 6: repeated calls keep counts; actual SQL primary key rejects duplicate role-permission insert");
        Console.WriteLine("Completed 6 production Seeder checks on isolated SQL Server.");
    }
}
