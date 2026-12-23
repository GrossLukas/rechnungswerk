using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RechnungsWerk.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAccountHolder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AccountHolder",
                table: "CompanyProfiles",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AccountHolder",
                table: "CompanyProfiles");
        }
    }
}
