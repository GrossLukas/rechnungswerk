using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RechnungsWerk.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBackupSequence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "LastBackupAttemptSequence",
                table: "ArchiveSettings",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "LastBackupSequence",
                table: "ArchiveSettings",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastBackupAttemptSequence",
                table: "ArchiveSettings");

            migrationBuilder.DropColumn(
                name: "LastBackupSequence",
                table: "ArchiveSettings");
        }
    }
}
