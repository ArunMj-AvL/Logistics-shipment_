using Logistics.Core.Domain;
using Microsoft.EntityFrameworkCore;

namespace Logistics.Core.Data;

public class LogisticsDbContext : DbContext
{
    public LogisticsDbContext(DbContextOptions<LogisticsDbContext> options) : base(options)
    {
    }

    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<Site> Sites => Set<Site>();
    public DbSet<UserAccount> UserAccounts => Set<UserAccount>();
    public DbSet<Membership> Memberships => Set<Membership>();
    public DbSet<MembershipSite> MembershipSites => Set<MembershipSite>();
    public DbSet<Vehicle> Vehicles => Set<Vehicle>();
    public DbSet<Driver> Drivers => Set<Driver>();
    public DbSet<OperatingCalendar> OperatingCalendars => Set<OperatingCalendar>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    // P02
    public DbSet<SourceConnection> SourceConnections => Set<SourceConnection>();
    public DbSet<UnitMapping> UnitMappings => Set<UnitMapping>();
    public DbSet<Shipment> Shipments => Set<Shipment>();
    public DbSet<ShipmentLine> ShipmentLines => Set<ShipmentLine>();
    public DbSet<ShipmentRevision> ShipmentRevisions => Set<ShipmentRevision>();
    public DbSet<ShipmentImport> ShipmentImports => Set<ShipmentImport>();
    public DbSet<ShipmentImportItem> ShipmentImportItems => Set<ShipmentImportItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Organization>(e =>
        {
            e.ToTable("organizations");
            e.HasKey(x => x.Id);
            e.Property(x => x.Code).HasMaxLength(50).IsRequired();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.HasIndex(x => x.Code).IsUnique();
        });

        modelBuilder.Entity<Site>(e =>
        {
            e.ToTable("sites");
            e.HasKey(x => x.Id);
            // Lets other tables prove, in the database itself, that a site belongs to the same organization.
            e.HasAlternateKey(x => new { x.Id, x.OrganizationId });
            e.Property(x => x.Code).HasMaxLength(50).IsRequired();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.TimeZoneId).HasMaxLength(64).IsRequired();
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => new { x.OrganizationId, x.Code }).IsUnique();
            e.HasOne<Organization>().WithMany()
                .HasForeignKey(x => x.OrganizationId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UserAccount>(e =>
        {
            e.ToTable("user_accounts");
            e.HasKey(x => x.Id);
            e.Property(x => x.UserName).HasMaxLength(100).IsRequired();
            e.Property(x => x.DisplayName).HasMaxLength(200).IsRequired();
            e.Property(x => x.PasswordHash).HasMaxLength(500).IsRequired();
            e.HasIndex(x => x.UserName).IsUnique();
        });

        modelBuilder.Entity<Membership>(e =>
        {
            e.ToTable("memberships");
            e.HasKey(x => x.Id);
            e.HasAlternateKey(x => new { x.Id, x.OrganizationId });
            e.Property(x => x.Role).HasMaxLength(50).IsRequired();
            e.Property(x => x.Version).IsConcurrencyToken();
            // One active membership per user per organization.
            e.HasIndex(x => new { x.UserAccountId, x.OrganizationId })
                .IsUnique()
                .HasFilter("\"RevokedAt\" IS NULL");
            e.HasOne<UserAccount>().WithMany()
                .HasForeignKey(x => x.UserAccountId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Organization>().WithMany()
                .HasForeignKey(x => x.OrganizationId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Sites).WithOne()
                .HasForeignKey(x => new { x.MembershipId, x.OrganizationId })
                .HasPrincipalKey(x => new { x.Id, x.OrganizationId })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MembershipSite>(e =>
        {
            e.ToTable("membership_sites");
            e.HasKey(x => new { x.MembershipId, x.SiteId });
            e.HasOne<Site>().WithMany()
                .HasForeignKey(x => new { x.SiteId, x.OrganizationId })
                .HasPrincipalKey(x => new { x.Id, x.OrganizationId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Vehicle>(e =>
        {
            e.ToTable("vehicles");
            e.HasKey(x => x.Id);
            e.Property(x => x.Code).HasMaxLength(50).IsRequired();
            e.Property(x => x.Description).HasMaxLength(300).IsRequired();
            e.Property(x => x.CapacityUnit).HasMaxLength(20).IsRequired();
            e.Property(x => x.CapacityQuantity).HasPrecision(18, 3);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => new { x.OrganizationId, x.Code }).IsUnique();
            e.HasIndex(x => new { x.OrganizationId, x.SiteId });
            e.HasOne<Site>().WithMany()
                .HasForeignKey(x => new { x.SiteId, x.OrganizationId })
                .HasPrincipalKey(x => new { x.Id, x.OrganizationId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Driver>(e =>
        {
            e.ToTable("drivers");
            e.HasKey(x => x.Id);
            e.Property(x => x.Code).HasMaxLength(50).IsRequired();
            e.Property(x => x.FullName).HasMaxLength(200).IsRequired();
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => new { x.OrganizationId, x.Code }).IsUnique();
            e.HasIndex(x => new { x.OrganizationId, x.SiteId });
            e.HasOne<Site>().WithMany()
                .HasForeignKey(x => new { x.SiteId, x.OrganizationId })
                .HasPrincipalKey(x => new { x.Id, x.OrganizationId })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<UserAccount>().WithMany()
                .HasForeignKey(x => x.UserAccountId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OperatingCalendar>(e =>
        {
            e.ToTable("operating_calendars");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.SiteId, x.DayOfWeek }).IsUnique();
            e.HasOne<Site>().WithMany()
                .HasForeignKey(x => new { x.SiteId, x.OrganizationId })
                .HasPrincipalKey(x => new { x.Id, x.OrganizationId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AuditEvent>(e =>
        {
            e.ToTable("audit_events");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedOnAdd();
            e.Property(x => x.ActorUserName).HasMaxLength(100).IsRequired();
            e.Property(x => x.Action).HasMaxLength(100).IsRequired();
            e.Property(x => x.EntityType).HasMaxLength(100).IsRequired();
            e.Property(x => x.Reason).HasMaxLength(500);
            e.Property(x => x.CorrelationId).HasMaxLength(100).IsRequired();
            e.HasIndex(x => new { x.OrganizationId, x.Id });
            e.HasIndex(x => new { x.EntityType, x.EntityId });
        });

        // ------------------------------------------------------------------ P02: shipment intake

        modelBuilder.Entity<SourceConnection>(e =>
        {
            e.ToTable("source_connections");
            e.HasKey(x => x.Id);
            e.HasAlternateKey(x => new { x.Id, x.OrganizationId });
            e.Property(x => x.Code).HasMaxLength(50).IsRequired();
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => new { x.OrganizationId, x.Code }).IsUnique();
            e.HasOne<Organization>().WithMany()
                .HasForeignKey(x => x.OrganizationId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<UnitMapping>(e =>
        {
            e.ToTable("unit_mappings");
            e.HasKey(x => x.Id);
            e.Property(x => x.SourceUnit).HasMaxLength(20).IsRequired();
            e.Property(x => x.BaseUnit).HasMaxLength(20).IsRequired();
            e.HasIndex(x => new { x.ConnectionId, x.SourceUnit }).IsUnique();
            e.HasOne<SourceConnection>().WithMany()
                .HasForeignKey(x => new { x.ConnectionId, x.OrganizationId })
                .HasPrincipalKey(x => new { x.Id, x.OrganizationId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ShipmentImport>(e =>
        {
            e.ToTable("shipment_imports");
            e.HasKey(x => x.Id);
            e.HasAlternateKey(x => new { x.Id, x.OrganizationId });
            e.Property(x => x.Channel).HasMaxLength(20).IsRequired();
            e.Property(x => x.FileName).HasMaxLength(260);
            e.Property(x => x.FileSha256).HasMaxLength(64);
            e.Property(x => x.SubmittedByUserName).HasMaxLength(100).IsRequired();
            e.Property(x => x.Status).HasMaxLength(20).IsRequired();
            e.Property(x => x.RejectReason).HasMaxLength(100);
            e.Property(x => x.RejectDetail).HasMaxLength(500);
            e.Property(x => x.CorrelationId).HasMaxLength(100).IsRequired();
            e.HasIndex(x => new { x.OrganizationId, x.SubmittedAt });
            e.HasOne<SourceConnection>().WithMany()
                .HasForeignKey(x => new { x.ConnectionId, x.OrganizationId })
                .HasPrincipalKey(x => new { x.Id, x.OrganizationId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Shipment>(e =>
        {
            e.ToTable("shipments");
            e.HasKey(x => x.Id);
            e.HasAlternateKey(x => new { x.Id, x.OrganizationId });
            e.Property(x => x.ExternalShipmentId).HasMaxLength(100).IsRequired();
            e.Property(x => x.DestinationRef).HasMaxLength(100).IsRequired();
            e.Property(x => x.Status).HasMaxLength(20).IsRequired();
            e.Property(x => x.CurrentSourceRevision).HasMaxLength(40).IsRequired();
            e.Property(x => x.WindowTimeZone).HasMaxLength(64).IsRequired();
            e.Property(x => x.Version).IsConcurrencyToken();
            // One shipment per tenant + connection + external shipment id. The database enforces it, so a race cannot duplicate demand.
            e.HasIndex(x => new { x.OrganizationId, x.ConnectionId, x.ExternalShipmentId }).IsUnique();
            e.HasIndex(x => new { x.OrganizationId, x.OriginSiteId, x.Status });
            e.HasOne<Site>().WithMany()
                .HasForeignKey(x => new { x.OriginSiteId, x.OrganizationId })
                .HasPrincipalKey(x => new { x.Id, x.OrganizationId })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<SourceConnection>().WithMany()
                .HasForeignKey(x => new { x.ConnectionId, x.OrganizationId })
                .HasPrincipalKey(x => new { x.Id, x.OrganizationId })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Lines).WithOne()
                .HasForeignKey(x => new { x.ShipmentId, x.OrganizationId })
                .HasPrincipalKey(x => new { x.Id, x.OrganizationId })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ShipmentLine>(e =>
        {
            e.ToTable("shipment_lines");
            e.HasKey(x => x.Id);
            e.Property(x => x.ExternalLineId).HasMaxLength(100).IsRequired();
            e.Property(x => x.Quantity).HasPrecision(18, 3);
            e.Property(x => x.OriginalQuantity).HasPrecision(18, 3);
            e.Property(x => x.Unit).HasMaxLength(20).IsRequired();
            e.HasIndex(x => new { x.ShipmentId, x.ExternalLineId }).IsUnique();
        });

        modelBuilder.Entity<ShipmentRevision>(e =>
        {
            e.ToTable("shipment_revisions");
            e.HasKey(x => x.Id);
            e.Property(x => x.ExternalShipmentId).HasMaxLength(100).IsRequired();
            e.Property(x => x.SourceRevision).HasMaxLength(40).IsRequired();
            e.Property(x => x.PayloadFingerprint).HasMaxLength(64).IsRequired();
            e.Property(x => x.SourceMessageId).HasMaxLength(200);
            e.Property(x => x.DestinationRef).HasMaxLength(100).IsRequired();
            e.Property(x => x.WindowTimeZone).HasMaxLength(64).IsRequired();
            e.Property(x => x.LinesJson).HasColumnType("text");
            e.Property(x => x.ChangeReason).HasMaxLength(500);
            e.Property(x => x.ChangeSummaryJson).HasColumnType("text");
            // One applied revision per order number per shipment.
            e.HasIndex(x => new { x.ShipmentId, x.RevisionOrder }).IsUnique();
            e.HasIndex(x => x.ImportId);
            e.HasOne<Shipment>().WithMany()
                .HasForeignKey(x => new { x.ShipmentId, x.OrganizationId })
                .HasPrincipalKey(x => new { x.Id, x.OrganizationId })
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne<ShipmentImport>().WithMany()
                .HasForeignKey(x => new { x.ImportId, x.OrganizationId })
                .HasPrincipalKey(x => new { x.Id, x.OrganizationId })
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ShipmentImportItem>(e =>
        {
            e.ToTable("shipment_import_items");
            e.HasKey(x => x.Id);
            e.Property(x => x.ExternalShipmentId).HasMaxLength(100).IsRequired();
            e.Property(x => x.SourceRevision).HasMaxLength(40).IsRequired();
            e.Property(x => x.Rows).HasMaxLength(200).IsRequired();
            e.Property(x => x.Outcome).HasMaxLength(30).IsRequired();
            e.Property(x => x.ReasonsJson).HasColumnType("text");
            e.Property(x => x.PayloadFingerprint).HasMaxLength(64);
            e.Property(x => x.ReviewState).HasMaxLength(20).IsRequired();
            e.Property(x => x.ReviewNote).HasMaxLength(500);
            e.Property(x => x.ReviewedByUserName).HasMaxLength(100);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => x.ImportId);
            e.HasIndex(x => new { x.OrganizationId, x.Outcome, x.ReviewState });
            e.HasOne<ShipmentImport>().WithMany()
                .HasForeignKey(x => new { x.ImportId, x.OrganizationId })
                .HasPrincipalKey(x => new { x.Id, x.OrganizationId })
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
