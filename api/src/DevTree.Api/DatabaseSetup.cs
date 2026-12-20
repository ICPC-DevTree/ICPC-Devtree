using DevTree.Infrastructure;
using DevTree.Infrastructure.Persistence;
using DevTree.Infrastructure.Seed;
using Microsoft.EntityFrameworkCore;

namespace DevTree.Api;

public static class DatabaseSetup
{
    // Runs with the "Migrator" login (DDL rights) when there is one; shared hosting has a single login, so it
    // falls back to "Default". The API itself uses the "Default" login.
    public static async Task MigrateAsync(IConfiguration config, bool seed, bool production = false)
    {
        var name = string.IsNullOrWhiteSpace(config.GetConnectionString("Migrator")) ? "Default" : "Migrator";
        var options = new DbContextOptionsBuilder<DevTreeDbContext>();
        options.UseDevTreeSqlServer(DependencyInjection.Require(config, name), production);
        await using var db = new DevTreeDbContext(options.Options);

        if (db.Database.GetMigrations().Any())
            await db.Database.MigrateAsync();
        else
            // No migration files in the repo yet: build the schema straight from the model. This only creates the
            // tables when the database is empty (it never touches existing tables).
            await db.Database.EnsureCreatedAsync();

        await EnsureLibraryIndexesAsync(db);
        await EnsureCoachSchemaAsync(db);
        await EnsureUsageLimitsAsync(db);
        await EnsureTeamInvitesAsync(db);
        await EnsureHandleVerificationAsync(db);
        if (seed) await DevSeeder.SeedAsync(db);
    }

    // Databases created before handle verification existed never get the new column from EnsureCreated, so add it here
    // (safe to repeat). Existing handles stay as they are but count as unverified until their owner proves them.
    private static async Task EnsureHandleVerificationAsync(DevTreeDbContext db)
    {
        if (!db.Database.IsSqlServer()) return;
        try
        {
            await db.Database.ExecuteSqlRawAsync("""
                IF COL_LENGTH('dbo.AspNetUsers', 'CodeforcesVerified') IS NULL
                    ALTER TABLE dbo.AspNetUsers ADD [CodeforcesVerified] bit NOT NULL CONSTRAINT DF_AspNetUsers_CodeforcesVerified DEFAULT 0;
                """);
            // One verified owner per handle.
            await db.Database.ExecuteSqlRawAsync("""
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_AspNetUsers_VerifiedHandle' AND object_id = OBJECT_ID('dbo.AspNetUsers'))
                    EXEC('CREATE UNIQUE INDEX UX_AspNetUsers_VerifiedHandle ON dbo.AspNetUsers ([CodeforcesHandle]) WHERE [CodeforcesVerified] = 1 AND [CodeforcesHandle] IS NOT NULL');
                """);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Could not add the handle verification column (run the Migrator login once): " + ex.Message);
        }
    }

    // One-time team invitations. Databases created before this table existed are never altered by EnsureCreated, so
    // add it here (safe to repeat). Without it nobody can create or use an invite, so say so loudly.
    private static async Task EnsureTeamInvitesAsync(DevTreeDbContext db)
    {
        if (!db.Database.IsSqlServer()) return;
        try
        {
            await db.Database.ExecuteSqlRawAsync("""
                IF OBJECT_ID('dbo.TeamInvites', 'U') IS NULL
                    CREATE TABLE dbo.TeamInvites (
                        [Id] uniqueidentifier NOT NULL CONSTRAINT PK_TeamInvites PRIMARY KEY,
                        [TokenHash] binary(32) NOT NULL,
                        [TeamId] int NOT NULL CONSTRAINT FK_TeamInvites_Teams_TeamId FOREIGN KEY REFERENCES dbo.Teams ([Id]) ON DELETE CASCADE,
                        [CreatedById] uniqueidentifier NOT NULL,
                        [CreatedAt] datetime2(3) NOT NULL,
                        [ExpiresAt] datetime2(3) NOT NULL,
                        [UsedAt] datetime2(3) NULL,
                        [UsedById] uniqueidentifier NULL);
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_TeamInvites_TokenHash' AND object_id = OBJECT_ID('dbo.TeamInvites'))
                    CREATE UNIQUE INDEX IX_TeamInvites_TokenHash ON dbo.TeamInvites ([TokenHash]);
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_TeamInvites_TeamId_ExpiresAt' AND object_id = OBJECT_ID('dbo.TeamInvites'))
                    CREATE INDEX IX_TeamInvites_TeamId_ExpiresAt ON dbo.TeamInvites ([TeamId], [ExpiresAt]);
                """);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Could not create the TeamInvites table (run the Migrator login once): " + ex.Message);
        }
    }

    // The shared counters behind every cross-instance limit (see IUsageLimiter). Kept out of the EF model on purpose:
    // it is plain key/count/expiry rows touched only by the limiter's own SQL. If this cannot be created the limiter
    // keeps counting in memory, so a login without DDL rights must not stop the site from starting.
    private static async Task EnsureUsageLimitsAsync(DevTreeDbContext db)
    {
        if (!db.Database.IsSqlServer()) return;
        try
        {
            await db.Database.ExecuteSqlRawAsync("""
                IF OBJECT_ID('dbo.UsageCounters', 'U') IS NULL
                    CREATE TABLE dbo.UsageCounters (
                        [Key] nvarchar(160) NOT NULL CONSTRAINT PK_UsageCounters PRIMARY KEY,
                        [Count] int NOT NULL,
                        [ExpiresAt] datetime2(3) NOT NULL);
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_UsageCounters_ExpiresAt' AND object_id = OBJECT_ID('dbo.UsageCounters'))
                    CREATE INDEX IX_UsageCounters_ExpiresAt ON dbo.UsageCounters ([ExpiresAt]);
                """);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Could not create the usage limits table (limits will count in memory per instance): " + ex.Message);
        }
    }

    // Databases created before the index existed are never altered by EnsureCreated, so add it here (safe to repeat).
    // A missing index only makes the library slower, so a login without DDL rights must not stop the site from starting.
    private static async Task EnsureLibraryIndexesAsync(DevTreeDbContext db)
    {
        if (!db.Database.IsSqlServer()) return;
        try
        {
            await db.Database.ExecuteSqlRawAsync("""
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Problems_Year_Id' AND object_id = OBJECT_ID('dbo.Problems'))
                    CREATE INDEX IX_Problems_Year_Id ON dbo.Problems ([Year] DESC, [Id] DESC) INCLUDE ([Source], [Rating]);
                """);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Could not create the Problem Library index (run deploy/mssql/perf-indexes.sql by hand): " + ex.Message);
        }
    }

    // Databases created before coach-managed teams existed are never altered by EnsureCreated, so add the new
    // columns and table here (safe to repeat). Without them the Teams page would fail, so say so loudly.
    private static async Task EnsureCoachSchemaAsync(DevTreeDbContext db)
    {
        if (!db.Database.IsSqlServer()) return;
        try
        {
            await db.Database.ExecuteSqlRawAsync("""
                IF COL_LENGTH('dbo.AspNetUsers', 'CoachId') IS NULL ALTER TABLE dbo.AspNetUsers ADD [CoachId] uniqueidentifier NULL;
                IF COL_LENGTH('dbo.Teams', 'CoachId') IS NULL ALTER TABLE dbo.Teams ADD [CoachId] uniqueidentifier NULL;
                IF COL_LENGTH('dbo.Teams', 'VirtualCoachId') IS NULL ALTER TABLE dbo.Teams ADD [VirtualCoachId] int NULL;
                IF COL_LENGTH('dbo.Teams', 'Institution') IS NULL ALTER TABLE dbo.Teams ADD [Institution] nvarchar(120) NULL;
                IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Teams_CoachId' AND object_id = OBJECT_ID('dbo.Teams'))
                    CREATE INDEX IX_Teams_CoachId ON dbo.Teams ([CoachId]);
                IF OBJECT_ID('dbo.VirtualCoaches', 'U') IS NULL
                    CREATE TABLE dbo.VirtualCoaches (
                        [Id] int IDENTITY(1,1) NOT NULL CONSTRAINT PK_VirtualCoaches PRIMARY KEY,
                        [Name] nvarchar(100) NOT NULL,
                        [Email] nvarchar(256) NULL,
                        [Institution] nvarchar(120) NULL,
                        [CreatedAt] datetime2 NOT NULL);
                """);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Could not add the coach columns to Teams (run the Migrator login once): " + ex.Message);
        }
    }

    // `dotnet DevTree.Api.dll seed-demo` - fake coach/students for a live demo. Refuses to run unless Demo:Allow=true,
    // and prints the generated passwords once (they are random and never stored anywhere else).
    public static async Task<int> SeedDemoAsync(IConfiguration config, bool production = false)
    {
        if (!config.GetValue<bool>("Demo:Allow"))
        {
            Console.Error.WriteLine("Refusing to seed demo accounts: set Demo__Allow=true for this one command.");
            return 1;
        }
        var options = new DbContextOptionsBuilder<DevTreeDbContext>();
        options.UseDevTreeSqlServer(DependencyInjection.Require(config, "Migrator"), production);
        await using var db = new DevTreeDbContext(options.Options);

        var created = await DemoSeeder.SeedAsync(db, DateTime.UtcNow);
        if (created.Count == 0) { Console.WriteLine("Demo data already exists - nothing changed (passwords are not recoverable; delete the *@" + DemoSeeder.Domain + " users to start over)."); return 0; }
        Console.WriteLine("Demo accounts (shown once):");
        foreach (var a in created) Console.WriteLine($"  {a.Role,-8} {a.Email,-32} {a.Password}");
        return 0;
    }
}
