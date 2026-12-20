using DevTree.Domain;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DevTree.Infrastructure.Persistence;

public class DevTreeDbContext(DbContextOptions<DevTreeDbContext> options) : IdentityDbContext<User, Role, Guid>(options)
{
    public DbSet<Problem> Problems => Set<Problem>();
    public DbSet<Tag> Tags => Set<Tag>();
    public DbSet<Editorial> Editorials => Set<Editorial>();
    public DbSet<Submission> Submissions => Set<Submission>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();
    public DbSet<VirtualCoach> VirtualCoaches => Set<VirtualCoach>();
    public DbSet<TeamInvite> TeamInvites => Set<TeamInvite>();
    public DbSet<Contest> Contests => Set<Contest>();
    public DbSet<ContestProblem> ContestProblems => Set<ContestProblem>();
    public DbSet<ContestTestCase> ContestTestCases => Set<ContestTestCase>();
    public DbSet<Standing> Standings => Set<Standing>();
    public DbSet<TelegramLink> TelegramLinks => Set<TelegramLink>();
    public DbSet<TrainingSession> TrainingSessions => Set<TrainingSession>();
    public DbSet<Attendance> Attendances => Set<Attendance>();

    // All timestamps are stored as UTC datetime2(3) and read back with Kind=Utc.
    private sealed class UtcConverter() : ValueConverter<DateTime, DateTime>(
        v => v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        b.Properties<DateTime>().HaveColumnType("datetime2(3)").HaveConversion<UtcConverter>();
        b.Properties<decimal>().HavePrecision(9, 3);
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);
        ConfigureTelegram(b);
        ConfigureCoach(b);

        b.Entity<Role>().HasData(
            SeedRole("8f1c2a10-0000-4000-8000-000000000001", Role.Student),
            SeedRole("8f1c2a10-0000-4000-8000-000000000002", Role.Coach),
            SeedRole("8f1c2a10-0000-4000-8000-000000000003", Role.Admin));

        b.Entity<User>(e =>
        {
            e.Property(x => x.DisplayName).HasMaxLength(100);
            e.Property(x => x.CodeforcesHandle).HasMaxLength(24);
            e.HasIndex(x => x.CoachId);
            e.HasIndex(x => x.NormalizedEmail).HasDatabaseName("EmailIndex").IsUnique().HasFilter("[NormalizedEmail] IS NOT NULL");
        });

        b.Entity<Problem>(e =>
        {
            e.Property(x => x.Source).HasMaxLength(40);
            e.Property(x => x.ExternalId).HasMaxLength(40);
            e.Property(x => x.Title).HasMaxLength(200);
            e.Property(x => x.StatementUrl).HasMaxLength(500);
            e.HasIndex(x => new { x.Source, x.ExternalId }).IsUnique();
            e.HasIndex(x => x.Rating);
            // Serves the default library order (newest year first) straight from the index; see also DatabaseSetup.
            e.HasIndex(x => new { x.Year, x.Id }).IsDescending(true, true).IncludeProperties(x => new { x.Source, x.Rating }).HasDatabaseName("IX_Problems_Year_Id");
            e.HasMany(x => x.Tags).WithMany(x => x.Problems).UsingEntity<Dictionary<string, object>>(
                "ProblemTag",
                r => r.HasOne<Tag>().WithMany().HasForeignKey("TagId").OnDelete(DeleteBehavior.Cascade),
                l => l.HasOne<Problem>().WithMany().HasForeignKey("ProblemId").OnDelete(DeleteBehavior.Cascade),
                j =>
                {
                    j.HasKey("ProblemId", "TagId");
                    j.HasIndex("TagId", "ProblemId");
                });
        });

        b.Entity<Tag>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(60);
            e.HasIndex(x => x.Name).IsUnique();
        });

        b.Entity<Editorial>(e =>
        {
            e.HasOne(x => x.Problem).WithMany(x => x.Editorials).HasForeignKey(x => x.ProblemId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Author).WithMany().HasForeignKey(x => x.AuthorId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Submission>(e =>
        {
            e.Property(x => x.Language).HasMaxLength(60);
            e.Property(x => x.ExternalId).HasMaxLength(40);
            e.Property(x => x.JudgeDetail).HasMaxLength(2000);
            e.HasIndex(x => new { x.ContestId, x.Verdict });
            e.HasIndex(x => new { x.UserId, x.ProblemId, x.CreatedAt });
            e.HasOne(x => x.User).WithMany(x => x.Submissions).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Problem).WithMany().HasForeignKey(x => x.ProblemId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Contest).WithMany().HasForeignKey(x => x.ContestId).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<Team>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.Institution).HasMaxLength(120);
            e.HasIndex(x => x.CoachId);
            e.HasOne(x => x.CreatedBy).WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<VirtualCoach>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Email).HasMaxLength(256);
            e.Property(x => x.Institution).HasMaxLength(120);
        });

        b.Entity<TeamMember>(e =>
        {
            e.HasKey(x => new { x.TeamId, x.UserId });
            e.HasOne(x => x.Team).WithMany(x => x.Members).HasForeignKey(x => x.TeamId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User).WithMany(x => x.Teams).HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<TeamInvite>(e =>
        {
            e.Property(x => x.TokenHash).HasMaxLength(32).IsFixedLength();
            e.Property(x => x.UsedAt).HasColumnType("datetime2(3)");
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => new { x.TeamId, x.ExpiresAt });
            e.HasOne(x => x.Team).WithMany().HasForeignKey(x => x.TeamId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Contest>(e =>
        {
            e.Property(x => x.Title).HasMaxLength(150);
            e.HasOne(x => x.CreatedBy).WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ContestProblem>(e =>
        {
            e.HasKey(x => new { x.ContestId, x.ProblemId });
            e.Property(x => x.Label).HasMaxLength(4);
            e.HasIndex(x => new { x.ContestId, x.Label }).IsUnique();
            e.HasOne(x => x.Contest).WithMany(x => x.Problems).HasForeignKey(x => x.ContestId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Problem).WithMany().HasForeignKey(x => x.ProblemId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ContestTestCase>(e =>
        {
            e.HasIndex(x => new { x.ContestId, x.ProblemId, x.Ordinal });
            e.HasOne(x => x.ContestProblem).WithMany(x => x.Tests).HasForeignKey(x => new { x.ContestId, x.ProblemId }).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Standing>(e =>
        {
            e.HasIndex(x => new { x.ContestId, x.Rank });
            e.HasIndex(x => new { x.ContestId, x.TeamId }).IsUnique();
            e.HasOne(x => x.Contest).WithMany(x => x.Standings).HasForeignKey(x => x.ContestId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Team).WithMany().HasForeignKey(x => x.TeamId).OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureCoach(ModelBuilder b)
    {
        b.Entity<TrainingSession>(e =>
        {
            e.Property(x => x.Title).HasMaxLength(100);
            e.HasIndex(x => x.Date);
        });
        b.Entity<Attendance>(e =>
        {
            e.HasKey(x => new { x.SessionId, x.UserId });
            e.HasOne(x => x.Session).WithMany(x => x.Attendees).HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureTelegram(ModelBuilder b) => b.Entity<TelegramLink>(e =>
    {
        e.HasKey(x => x.UserId);
        e.HasIndex(x => x.ChatId).IsUnique();
        e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        e.HasOne<Problem>().WithMany().HasForeignKey(x => x.CurrentProblemId).OnDelete(DeleteBehavior.SetNull);
    });

    // Fixed values keep the generated migration stable.
    private static Role SeedRole(string id, string name) => new()
    {
        Id = Guid.Parse(id), Name = name, NormalizedName = name.ToUpperInvariant(), ConcurrencyStamp = id,
    };
}
