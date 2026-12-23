using System.Text.Json;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RechnungsWerk.Core.Archive;

namespace RechnungsWerk.Web.Data;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<AppUser>(options)
{
    private static readonly JsonSerializerOptions SnapshotJson = new(JsonSerializerDefaults.General);

    public DbSet<CompanyProfile> CompanyProfiles => Set<CompanyProfile>();
    public DbSet<CompanyLogo> CompanyLogos => Set<CompanyLogo>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Article> Articles => Set<Article>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();
    public DbSet<InvoiceFile> InvoiceFiles => Set<InvoiceFile>();
    public DbSet<SmtpSettings> SmtpSettings => Set<SmtpSettings>();
    public DbSet<ArchiveDocument> ArchiveDocuments => Set<ArchiveDocument>();
    public DbSet<ArchiveJournalEntry> ArchiveJournal => Set<ArchiveJournalEntry>();
    public DbSet<ArchiveSettings> ArchiveSettings => Set<ArchiveSettings>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
        optionsBuilder.AddInterceptors(ConnectionSetup.Instance);

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        SearchFunctions.Map(builder);

        builder.Entity<AppUser>(entity =>
        {
            entity.Property(u => u.DisplayName).HasMaxLength(200);
            entity.Property(u => u.Role).HasConversion<string>().HasMaxLength(32);
        });

        builder.Entity<CompanyProfile>(entity =>
        {
            entity.Property(p => p.Id).ValueGeneratedNever();
            entity.Property(p => p.DefaultFormat).HasConversion<string>().HasMaxLength(32);
        });

        builder.Entity<CompanyLogo>(entity => entity.Property(l => l.Id).ValueGeneratedNever());

        builder.Entity<Customer>(entity =>
        {
            entity.HasIndex(c => c.Name);
            entity.Property(c => c.PreferredFormat).HasConversion<string>().HasMaxLength(32);
        });

        builder.Entity<Article>(entity =>
        {
            entity.HasIndex(a => a.Name);
            entity.Property(a => a.VatCategory).HasConversion<string>().HasMaxLength(32);
        });

        builder.Entity<Invoice>(entity =>
        {
            entity.HasIndex(i => i.Number).IsUnique();
            entity.HasIndex(i => i.IssueDate);
            entity.HasIndex(i => i.CorrectedInvoiceId);
            entity.HasOne(i => i.Customer).WithMany().HasForeignKey(i => i.CustomerId).OnDelete(DeleteBehavior.SetNull);
            entity.HasMany(i => i.Lines).WithOne().HasForeignKey(l => l.InvoiceId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(i => i.Files).WithOne().HasForeignKey(f => f.InvoiceId).OnDelete(DeleteBehavior.Cascade);
            entity.Property(i => i.Kind).HasConversion<string>().HasMaxLength(32);
            entity.Property(i => i.PaymentMethod).HasConversion<string>().HasMaxLength(32);
            entity.Property(i => i.PreferredFormat).HasConversion<string>().HasMaxLength(32);
            entity.Property(i => i.IssuedFormat).HasConversion<string>().HasMaxLength(32);
            entity.Ignore(i => i.IsLocked);
            entity.Ignore(i => i.ExpectsPayment);
            entity.Ignore(i => i.IsPaid);
            MapSnapshot(entity.Property(i => i.Seller), "SellerJson");
            MapSnapshot(entity.Property(i => i.Buyer), "BuyerJson");
            MapSnapshot(entity.Property(i => i.DeliverTo), "DeliverToJson");
            MapSnapshot(entity.Property(i => i.CorrectedInvoice), "CorrectedInvoiceJson");
            MapSnapshot(entity.Property(i => i.CashDiscounts), "CashDiscountsJson");
            MapSnapshot(entity.Property(i => i.Prepayments), "PrepaymentsJson");
        });

        builder.Entity<InvoiceLine>(entity => entity.Property(l => l.VatCategory).HasConversion<string>().HasMaxLength(32));

        builder.Entity<InvoiceFile>(entity => entity.ToTable("InvoiceFiles"));

        builder.Entity<SmtpSettings>(entity =>
        {
            entity.Property(s => s.Id).ValueGeneratedNever();
            entity.Property(s => s.Security).HasConversion<string>().HasMaxLength(32);
            entity.Property(s => s.Transport).HasConversion<string>().HasMaxLength(32);
        });

        // Die Namen der Aufzählungswerte stehen als Text in der Datenbank und gehen in die Prüfsummen des Protokolls ein –
        // sie dürfen sich nie mehr ändern.
        builder.Entity<ArchiveDocument>(entity =>
        {
            entity.ToTable("ArchiveDocuments");
            // Eindeutig nur unter den vorhandenen Belegen: Was nach Fristende gelöscht ist, darf später erneut archiviert werden.
            entity.HasIndex(d => d.Sha256).IsUnique().HasFilter("\"DisposedAt\" IS NULL");
            entity.HasIndex(d => d.ArchivedAt);
            entity.HasIndex(d => d.InvoiceDate);
            entity.HasIndex(d => d.Partner);
            entity.Property(d => d.Kind).HasConversion<string>().HasMaxLength(32);
            entity.Property(d => d.Source).HasConversion<string>().HasMaxLength(32);
            entity.Property(d => d.Direction).HasConversion<string>().HasMaxLength(32);
            entity.Property(d => d.DocumentType).HasConversion<string>().HasMaxLength(32);
            entity.Property(d => d.ValidationState).HasConversion<string>().HasMaxLength(32);
            entity.Property(d => d.Sha256).HasMaxLength(64);
            entity.Property(d => d.StoragePath).HasMaxLength(100);
            entity.Property(d => d.OriginalFileName).HasMaxLength(ArchiveFileNames.MaxLength);
            entity.Property(d => d.ArchivedBy).HasMaxLength(256);
            entity.Property(d => d.SourceDetail).HasMaxLength(500);
            entity.Property(d => d.FormatLabel).HasMaxLength(100);
            entity.Property(d => d.Partner).HasMaxLength(InvoiceFacts.PartnerLength);
            entity.Property(d => d.InvoiceNumber).HasMaxLength(InvoiceFacts.InvoiceNumberLength);
            entity.Property(d => d.Currency).HasMaxLength(3);
            entity.Property(d => d.Note).HasMaxLength(2000);
            entity.Property(d => d.BookedBy).HasMaxLength(256);
            entity.Property(d => d.VoidedBy).HasMaxLength(256);
            entity.Property(d => d.VoidReason).HasMaxLength(500);
            entity.Property(d => d.DisposedBy).HasMaxLength(256);
            entity.Ignore(d => d.IsBooked);
            entity.Ignore(d => d.IsVoided);
            entity.Ignore(d => d.IsDisposed);
            entity.Ignore(d => d.IsStock);
            entity.Ignore(d => d.LacksDetails);
            entity.Ignore(d => d.HasUsableInvoiceDate);
            entity.Ignore(d => d.FiledUnder);
            entity.Ignore(d => d.Title);
        });

        builder.Entity<ArchiveJournalEntry>(entity =>
        {
            entity.ToTable("ArchiveJournal");
            entity.HasKey(e => e.Sequence);
            entity.Property(e => e.Sequence).ValueGeneratedNever();
            entity.HasIndex(e => e.DocumentId);
            entity.Property(e => e.Action).HasConversion<string>().HasMaxLength(40);
            entity.Property(e => e.Actor).HasMaxLength(256);
            entity.Property(e => e.DataHash).HasMaxLength(64);
            entity.Property(e => e.PreviousHash).HasMaxLength(64);
            entity.Property(e => e.Hash).HasMaxLength(64);
        });

        builder.Entity<ArchiveSettings>(entity =>
        {
            entity.Property(s => s.Id).ValueGeneratedNever();
            entity.Property(s => s.BackupFolder).HasMaxLength(500);
            entity.Property(s => s.BackupMarker).HasMaxLength(64);
            entity.Property(s => s.WatchFolder).HasMaxLength(500);
            entity.Property(s => s.SealRecipient).HasMaxLength(254);
            entity.Property(s => s.LastIntegritySummary).HasMaxLength(2000);
            entity.Property(s => s.LastBackupSummary).HasMaxLength(2000);
            entity.Property(s => s.LastSealError).HasMaxLength(500);
        });
    }

    /// <summary>
    /// Speichert zusammengehörige Angaben (Verkäufer, Käufer, Skonto …) als JSON. Es sind unveränderliche Records und
    /// Listen: Wer etwas ändert, setzt den Wert neu.
    /// </summary>
    private static void MapSnapshot<T>(PropertyBuilder<T> property, string column)
        where T : class?
    {
        property
            .HasColumnName(column)
            .HasConversion(
                value => JsonSerializer.Serialize(value, SnapshotJson),
                json => JsonSerializer.Deserialize<T>(json, SnapshotJson)!,
                new ValueComparer<T>((a, b) => Equals(a, b), value => value == null ? 0 : value.GetHashCode(), value => value));
    }
}

/// <summary>Für „dotnet ef migrations“: erzeugt den Kontext ohne die ganze Anwendung zu starten.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=design-time.db").Options);
}
