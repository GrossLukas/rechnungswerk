using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RechnungsWerk.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddMicrosoft365 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ClientId",
                table: "SmtpSettings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Mailbox",
                table: "SmtpSettings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProtectedClientSecret",
                table: "SmtpSettings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TenantId",
                table: "SmtpSettings",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Transport",
                table: "SmtpSettings",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "Smtp");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ClientId",
                table: "SmtpSettings");

            migrationBuilder.DropColumn(
                name: "Mailbox",
                table: "SmtpSettings");

            migrationBuilder.DropColumn(
                name: "ProtectedClientSecret",
                table: "SmtpSettings");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "SmtpSettings");

            migrationBuilder.DropColumn(
                name: "Transport",
                table: "SmtpSettings");
        }
    }
}
