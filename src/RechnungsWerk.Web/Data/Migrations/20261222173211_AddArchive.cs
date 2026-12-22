using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RechnungsWerk.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddArchive : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ArchiveDocumentId",
                table: "Invoices",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DisplayName",
                table: "AspNetUsers",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            // Bestehende Konten bleiben aktiv – sonst sperrte das Update alle aus.
            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "AspNetUsers",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "MustChangePassword",
                table: "AspNetUsers",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            // Spaltenstandard ist die Rolle mit den wenigsten Rechten …
            migrationBuilder.AddColumn<string>(
                name: "Role",
                table: "AspNetUsers",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "Reader");

            // … aber wer schon ein Konto hat, war bisher der einzige Nutzer und bleibt Administrator.
            migrationBuilder.Sql("UPDATE \"AspNetUsers\" SET \"Role\" = 'Admin', \"IsActive\" = 1;");

            migrationBuilder.CreateTable(
                name: "ArchiveDocuments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Size = table.Column<long>(type: "INTEGER", nullable: false),
                    Sha256 = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    StoragePath = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ArchivedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ArchivedBy = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    FactsFromFile = table.Column<bool>(type: "INTEGER", nullable: false),
                    FormatLabel = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    OriginalFileName = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    SourceDetail = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    RetainUntil = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Direction = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    DocumentType = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Partner = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    InvoiceNumber = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    InvoiceDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    GrossAmount = table.Column<decimal>(type: "TEXT", nullable: true),
                    Currency = table.Column<string>(type: "TEXT", maxLength: 3, nullable: true),
                    Note = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    BookedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    BookedBy = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    VoidedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    VoidedBy = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    VoidReason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    ValidationState = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    ValidatedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DisposedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    DisposedBy = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArchiveDocuments", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ArchiveJournal",
                columns: table => new
                {
                    Sequence = table.Column<long>(type: "INTEGER", nullable: false),
                    Version = table.Column<int>(type: "INTEGER", nullable: false),
                    At = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Actor = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    Action = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    DocumentId = table.Column<int>(type: "INTEGER", nullable: true),
                    DataJson = table.Column<string>(type: "TEXT", nullable: true),
                    DataHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PreviousHash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Hash = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArchiveJournal", x => x.Sequence);
                });

            migrationBuilder.CreateTable(
                name: "ArchiveSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    RetentionYears = table.Column<int>(type: "INTEGER", nullable: false),
                    BackupFolder = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    BackupMarker = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    WatchFolderEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    WatchFolder = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    SealRecipient = table.Column<string>(type: "TEXT", maxLength: 254, nullable: true),
                    LastMaintenanceAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastIntegrityAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastIntegrityOk = table.Column<bool>(type: "INTEGER", nullable: true),
                    LastIntegritySummary = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    LastBackupAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastBackupSuccessAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastBackupOk = table.Column<bool>(type: "INTEGER", nullable: true),
                    LastBackupSummary = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    LastSealAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastSealError = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArchiveSettings", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ArchiveDocuments_ArchivedAt",
                table: "ArchiveDocuments",
                column: "ArchivedAt");

            migrationBuilder.CreateIndex(
                name: "IX_ArchiveDocuments_InvoiceDate",
                table: "ArchiveDocuments",
                column: "InvoiceDate");

            migrationBuilder.CreateIndex(
                name: "IX_ArchiveDocuments_Partner",
                table: "ArchiveDocuments",
                column: "Partner");

            migrationBuilder.CreateIndex(
                name: "IX_ArchiveDocuments_Sha256",
                table: "ArchiveDocuments",
                column: "Sha256",
                unique: true,
                filter: "\"DisposedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ArchiveJournal_DocumentId",
                table: "ArchiveJournal",
                column: "DocumentId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ArchiveDocuments");

            migrationBuilder.DropTable(
                name: "ArchiveJournal");

            migrationBuilder.DropTable(
                name: "ArchiveSettings");

            migrationBuilder.DropColumn(
                name: "ArchiveDocumentId",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "DisplayName",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "MustChangePassword",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "Role",
                table: "AspNetUsers");
        }
    }
}
