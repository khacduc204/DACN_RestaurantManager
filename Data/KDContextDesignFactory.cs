using KD_Restaurant.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace KD_Restaurant.Data;

// EF tooling builds the model without starting Program/DbSeeder or reading runtime credentials.
public sealed class KDContextDesignFactory : IDesignTimeDbContextFactory<KDContext>
{
    public KDContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<KDContext>()
        .UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=KD_DesignOnly;Integrated Security=True")
        .Options);
}
