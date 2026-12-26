using HandoverLog.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace HandoverLog.Data;

/// <summary>
/// The application's database. Each provider has its own subclass with its own migrations
/// (<see cref="SqliteHandoverDbContext"/>, <see cref="PostgresHandoverDbContext"/>), because migrations are
/// provider-specific; the model is the same.
/// </summary>
public class HandoverDbContext(DbContextOptions options) : DbContext(options)
{
    /// <summary>The error of the database triggers that refuse a change to an acknowledged handover.</summary>
    public const string LockedError = "handover_locked";

    /// <summary>The error of the database triggers that refuse a change to an audit entry or an amendment.</summary>
    public const string AppendOnlyError = "append_only";

    public DbSet<User> Users => Set<User>();

    public DbSet<Team> Teams => Set<Team>();

    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();

    public DbSet<WorkArea> WorkAreas => Set<WorkArea>();

    public DbSet<HandoverTemplate> Templates => Set<HandoverTemplate>();

    public DbSet<TemplateSection> TemplateSections => Set<TemplateSection>();

    public DbSet<Handover> Handovers => Set<Handover>();

    public DbSet<HandoverSection> HandoverSections => Set<HandoverSection>();

    public DbSet<HandoverActivity> Activities => Set<HandoverActivity>();

    public DbSet<FollowUp> FollowUps => Set<FollowUp>();

    public DbSet<Amendment> Amendments => Set<Amendment>();

    public DbSet<EquipmentProblem> EquipmentProblems => Set<EquipmentProblem>();

    public DbSet<FollowUpTask> FollowUpTasks => Set<FollowUpTask>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<Settings> Settings => Set<Settings>();

    public DbSet<EndedSession> EndedSessions => Set<EndedSession>();

    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    public DbSet<WebhookEndpoint> WebhookEndpoints => Set<WebhookEndpoint>();

    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();

    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Every DateTime in the model is UTC. SQLite does not store the kind, so it is restored on reading.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(user =>
        {
            user.Property(u => u.Name).HasMaxLength(100);
            user.Property(u => u.Email).HasMaxLength(255);
            user.Property(u => u.PasswordHash).HasMaxLength(200);
            user.Property(u => u.Locale).HasMaxLength(5);
            user.Property(u => u.SecurityStamp).HasMaxLength(64);
            user.Property(u => u.OidcSubject).HasMaxLength(255);
            user.HasIndex(u => u.Email).IsUnique();
            user.HasIndex(u => u.OidcSubject).IsUnique();
            user.Ignore(u => u.IsAdmin);
            user.Ignore(u => u.SeesAllTeams);
            user.Ignore(u => u.HasPassword);
        });

        modelBuilder.Entity<Team>(team =>
        {
            team.Property(t => t.Name).HasMaxLength(100);
            team.Property(t => t.Description).HasMaxLength(500);
            team.Property(t => t.TimeZoneId).HasMaxLength(64);
            team.HasIndex(t => t.Name).IsUnique();
            team.HasIndex(t => t.Uid).IsUnique();
        });

        modelBuilder.Entity<TeamMember>(member =>
        {
            member.HasKey(m => new { m.TeamId, m.UserId });
            member.HasOne(m => m.Team).WithMany(t => t.Members).OnDelete(DeleteBehavior.Cascade);
            member.HasOne(m => m.User).WithMany(u => u.Memberships).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WorkArea>(area =>
        {
            area.Property(a => a.Name).HasMaxLength(100);
            area.Property(a => a.Description).HasMaxLength(500);
            area.HasIndex(a => new { a.TeamId, a.Name }).IsUnique();
            area.HasIndex(a => a.Uid).IsUnique();
            area.HasOne(a => a.Team).WithMany(t => t.WorkAreas).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<HandoverTemplate>(template =>
        {
            template.Property(t => t.Name).HasMaxLength(100);
            template.Property(t => t.Description).HasMaxLength(500);
            template.HasIndex(t => t.Name).IsUnique();
            template.HasIndex(t => t.Uid).IsUnique();
            template.HasOne(t => t.Team).WithMany().OnDelete(DeleteBehavior.SetNull);
            template.HasMany(t => t.Sections).WithOne().HasForeignKey(s => s.TemplateId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TemplateSection>(section =>
        {
            section.Property(s => s.Title).HasMaxLength(100);
            section.Property(s => s.Guidance).HasMaxLength(300);
            section.Property(s => s.Items).HasMaxLength(4000);
            section.Ignore(s => s.ItemList);
        });

        modelBuilder.Entity<Handover>(handover =>
        {
            handover.Property(h => h.Title).HasMaxLength(Handover.TitleMaxLength);
            handover.Property(h => h.ShiftLabel).HasMaxLength(Handover.ShiftLabelMaxLength);
            handover.Property(h => h.Summary).HasMaxLength(Handover.SummaryMaxLength);
            handover.Property(h => h.SourceName).HasMaxLength(100);
            handover.Property(h => h.SourceApp).HasMaxLength(40);
            handover.Property(h => h.SourceUrl).HasMaxLength(500);
            handover.Property(h => h.AcknowledgementNote).HasMaxLength(Handover.NoteMaxLength);
            handover.Property(h => h.Version).IsConcurrencyToken();
            handover.HasIndex(h => h.Uid).IsUnique();
            handover.HasIndex(h => new { h.TeamId, h.ShiftEndUtc });
            handover.HasIndex(h => new { h.Status, h.ShiftEndUtc });
            handover.HasOne(h => h.Team).WithMany().OnDelete(DeleteBehavior.Restrict);
            handover.HasOne(h => h.WorkArea).WithMany().OnDelete(DeleteBehavior.Restrict);
            handover.HasOne(h => h.Template).WithMany().OnDelete(DeleteBehavior.SetNull);
            // People who appear in handovers are deactivated, not deleted, while the handovers are kept.
            handover.HasOne(h => h.Author).WithMany().HasForeignKey(h => h.AuthorId).OnDelete(DeleteBehavior.Restrict);
            handover.HasOne(h => h.Recipient).WithMany().HasForeignKey(h => h.RecipientId).OnDelete(DeleteBehavior.Restrict);
            handover.HasOne(h => h.AcknowledgedBy).WithMany().HasForeignKey(h => h.AcknowledgedById).OnDelete(DeleteBehavior.Restrict);
            handover.HasMany(h => h.Sections).WithOne().HasForeignKey(s => s.HandoverId).OnDelete(DeleteBehavior.Cascade);
            handover.HasMany(h => h.Activities).WithOne().HasForeignKey(a => a.HandoverId).OnDelete(DeleteBehavior.Cascade);
            handover.Ignore(h => h.IsLocked);
            handover.ToTable(t => t.HasCheckConstraint("CK_Handovers_Shift", "\"ShiftEndUtc\" > \"ShiftStartUtc\""));
        });

        modelBuilder.Entity<HandoverSection>(section =>
        {
            section.Property(s => s.Title).HasMaxLength(100);
            section.Property(s => s.Guidance).HasMaxLength(300);
            section.Property(s => s.Text).HasMaxLength(4000);
            section.Property(s => s.Checklist).HasMaxLength(4000);
        });

        modelBuilder.Entity<HandoverActivity>(activity =>
        {
            activity.Property(a => a.Text).HasMaxLength(300);
            activity.Property(a => a.Note).HasMaxLength(Handover.NoteMaxLength);
        });

        modelBuilder.Entity<FollowUp>(followUp =>
        {
            followUp.Property(f => f.Title).HasMaxLength(FollowUp.TitleMaxLength);
            followUp.Property(f => f.Detail).HasMaxLength(FollowUp.DetailMaxLength);
            followUp.Property(f => f.CompletionNote).HasMaxLength(Handover.NoteMaxLength);
            followUp.Property(f => f.Version).IsConcurrencyToken();
            followUp.HasIndex(f => f.Uid).IsUnique();
            followUp.HasIndex(f => new { f.AssigneeId, f.Status });
            followUp.HasOne(f => f.Handover).WithMany(h => h.FollowUps).OnDelete(DeleteBehavior.Cascade);
            followUp.HasOne(f => f.Assignee).WithMany().HasForeignKey(f => f.AssigneeId).OnDelete(DeleteBehavior.Restrict);
            followUp.HasOne(f => f.CompletedBy).WithMany().HasForeignKey(f => f.CompletedById).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Amendment>(amendment =>
        {
            amendment.Property(a => a.Reason).HasMaxLength(Amendment.ReasonMaxLength);
            amendment.Property(a => a.Text).HasMaxLength(Amendment.TextMaxLength);
            amendment.HasIndex(a => a.Uid).IsUnique();
            amendment.HasOne(a => a.Handover).WithMany(h => h.Amendments).OnDelete(DeleteBehavior.Cascade);
            amendment.HasOne(a => a.Author).WithMany().HasForeignKey(a => a.AuthorId).OnDelete(DeleteBehavior.Restrict);
            amendment.HasOne(a => a.AcknowledgedBy).WithMany().HasForeignKey(a => a.AcknowledgedById).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<EquipmentProblem>(problem =>
        {
            problem.Property(p => p.Note).HasMaxLength(EquipmentProblem.NoteMaxLength);
            problem.Property(p => p.ItemId).HasMaxLength(EquipmentProblem.RefMaxLength);
            problem.Property(p => p.ItemTag).HasMaxLength(EquipmentProblem.TagMaxLength);
            problem.Property(p => p.ItemName).HasMaxLength(EquipmentProblem.NameMaxLength);
            problem.Property(p => p.ItemUrl).HasMaxLength(EquipmentProblem.UrlMaxLength);
            problem.Property(p => p.SourceTitle).HasMaxLength(EquipmentProblem.SourceTitleMaxLength);
            problem.Property(p => p.ProblemRef).HasMaxLength(EquipmentProblem.RefMaxLength);
            problem.Property(p => p.ProblemUrl).HasMaxLength(EquipmentProblem.UrlMaxLength);
            problem.Property(p => p.ItemStatus).HasMaxLength(20);
            problem.Property(p => p.SendError).HasMaxLength(40);
            problem.Property(p => p.SendErrorDetail).HasMaxLength(EquipmentProblem.ErrorDetailMaxLength);
            problem.HasIndex(p => p.Uid).IsUnique();
            problem.HasIndex(p => new { p.HandoverId, p.CreatedUtc });
            problem.HasOne(p => p.Handover).WithMany().HasForeignKey(p => p.HandoverId).OnDelete(DeleteBehavior.Cascade);
            // The person who reported it may be deleted later; the problem stays with the handover.
            problem.HasOne(p => p.ReportedBy).WithMany().HasForeignKey(p => p.ReportedById).OnDelete(DeleteBehavior.SetNull);
            problem.Ignore(p => p.IsLinked);
        });

        modelBuilder.Entity<FollowUpTask>(task =>
        {
            task.Property(t => t.App).HasMaxLength(FollowUpTask.AppMaxLength);
            task.Property(t => t.AppName).HasMaxLength(FollowUpTask.AppNameMaxLength);
            task.Property(t => t.TaskId).HasMaxLength(FollowUpTask.TaskIdMaxLength);
            task.Property(t => t.TaskUrl).HasMaxLength(FollowUpTask.UrlMaxLength);
            task.Property(t => t.Title).HasMaxLength(FollowUpTask.TitleMaxLength);
            task.Property(t => t.Status).HasMaxLength(FollowUpTask.StatusMaxLength);
            task.HasIndex(t => new { t.FollowUpId, t.App }).IsUnique();
            task.HasOne(t => t.FollowUp).WithMany(f => f.Tasks).HasForeignKey(t => t.FollowUpId).OnDelete(DeleteBehavior.Cascade);
            // The person who sent it may be deleted later; the link stays with the follow-up.
            task.HasOne(t => t.SentBy).WithMany().HasForeignKey(t => t.SentById).OnDelete(DeleteBehavior.SetNull);
            task.Ignore(t => t.IsPending);
        });

        modelBuilder.Entity<AuditEntry>(entry =>
        {
            entry.Property(e => e.ActorName).HasMaxLength(120);
            entry.Property(e => e.Action).HasMaxLength(40);
            entry.Property(e => e.Target).HasMaxLength(60);
            entry.Property(e => e.Detail).HasMaxLength(AuditEntry.DetailMaxLength);
            entry.HasIndex(e => e.Utc);
            entry.HasIndex(e => new { e.HandoverId, e.Utc });
            entry.HasOne<User>().WithMany().HasForeignKey(e => e.ActorId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<EndedSession>(ended =>
        {
            ended.Property(e => e.SessionId).HasMaxLength(255);
            ended.Property(e => e.Subject).HasMaxLength(255);
            ended.HasIndex(e => e.SessionId);
            ended.HasIndex(e => e.Subject);
        });

        modelBuilder.Entity<Settings>(settings =>
        {
            settings.Property(s => s.Id).ValueGeneratedNever();
            settings.Property(s => s.OrganizationName).HasMaxLength(150);
            settings.Property(s => s.TimeZoneId).HasMaxLength(64);
            settings.Property(s => s.InstallationId).HasMaxLength(64);
            settings.Property(s => s.LastImportId).HasMaxLength(100);
            settings.HasData(new Settings { Id = 1 });
        });

        modelBuilder.Entity<ApiKey>(key =>
        {
            key.Property(k => k.Name).HasMaxLength(100);
            key.Property(k => k.Prefix).HasMaxLength(20);
            key.Property(k => k.Hash).HasMaxLength(64);
            key.HasIndex(k => k.Hash).IsUnique();
            key.Ignore(k => k.IsActive);
        });

        modelBuilder.Entity<WebhookEndpoint>(endpoint =>
        {
            endpoint.Property(e => e.Url).HasMaxLength(500);
            endpoint.Property(e => e.Description).HasMaxLength(200);
            endpoint.Property(e => e.ProtectedSecret).HasMaxLength(1000);
            endpoint.Property(e => e.EventTypes).HasMaxLength(1000);
            endpoint.HasIndex(e => e.Uid).IsUnique();
            endpoint.HasMany(e => e.Deliveries).WithOne(d => d.Endpoint).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WebhookDelivery>(delivery =>
        {
            delivery.Property(d => d.EventType).HasMaxLength(100);
            delivery.Property(d => d.LastError).HasMaxLength(300);
            delivery.HasIndex(d => new { d.Status, d.NextAttemptUtc });
            delivery.HasIndex(d => new { d.EndpointId, d.CreatedUtc });
        });

        modelBuilder.Entity<IdempotencyRecord>(record =>
        {
            record.Property(r => r.Client).HasMaxLength(40);
            record.Property(r => r.Key).HasMaxLength(80);
            record.Property(r => r.RequestHash).HasMaxLength(64);
            record.HasIndex(r => new { r.Client, r.Key }).IsUnique();
            record.HasIndex(r => r.CreatedUtc);
        });
    }

    private sealed class UtcConverter() : ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private sealed class NullableUtcConverter() : ValueConverter<DateTime?, DateTime?>(
        v => v == null ? null : v.Value.Kind == DateTimeKind.Utc ? v : v.Value.ToUniversalTime(),
        v => v == null ? null : DateTime.SpecifyKind(v.Value, DateTimeKind.Utc));
}

public sealed class SqliteHandoverDbContext(DbContextOptions<SqliteHandoverDbContext> options) : HandoverDbContext(options);

public sealed class PostgresHandoverDbContext(DbContextOptions<PostgresHandoverDbContext> options) : HandoverDbContext(options);
