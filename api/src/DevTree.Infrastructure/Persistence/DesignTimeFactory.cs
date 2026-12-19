using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DevTree.Infrastructure.Persistence;

// Used only by `dotnet ef`; generating a migration never opens this connection.
public class DesignTimeFactory : IDesignTimeDbContextFactory<DevTreeDbContext>
{
    public DevTreeDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<DevTreeDbContext>()
            .UseSqlServer("Server=localhost;Database=DevTree;Integrated Security=true")
            .Options);
}
