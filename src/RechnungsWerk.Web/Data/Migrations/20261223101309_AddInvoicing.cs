using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RechnungsWerk.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddInvoicing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "SentFormat",
                table: "Invoices",
                newName: "IssuedFormat");

            migrationBuilder.AddColumn<string>(
                name: "CashDiscountsJson",
                table: "Invoices",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "ContractReference",
                table: "Invoices",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CorrectedInvoiceId",
                table: "Invoices",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CorrectedInvoiceJson",
                table: "Invoices",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeliverToJson",
                table: "Invoices",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "DiscountPercent",
                table: "Invoices",
                type: "TEXT",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "DuePayable",
                table: "Invoices",
                type: "TEXT",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<DateTime>(
                name: "IssuedAt",
                table: "Invoices",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "Invoices",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "Invoice");

            migrationBuilder.AddColumn<DateOnly>(
                name: "PaidAt",
                table: "Invoices",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PaymentMethod",
                table: "Invoices",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "Transfer");

            migrationBuilder.AddColumn<string>(
                name: "PrepaymentsJson",
                table: "Invoices",
                type: "TEXT",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<string>(
                name: "ProjectReference",
                table: "Invoices",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RetentionNotice",
                table: "Invoices",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "DiscountPercent",
                table: "InvoiceLines",
                type: "TEXT",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "VatCategory",
                table: "InvoiceLines",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "Standard");

            migrationBuilder.AddColumn<string>(
                name: "AddressSupplement",
                table: "Customers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Iban",
                table: "Customers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MandateReference",
                table: "Customers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PreferredFormat",
                table: "Customers",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RegisterNumber",
                table: "Customers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SupplierNumber",
                table: "Customers",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CreditorId",
                table: "CompanyProfiles",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LegalSeat",
                table: "CompanyProfiles",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Management",
                table: "CompanyProfiles",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RegisterCourt",
                table: "CompanyProfiles",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RegisterNumber",
                table: "CompanyProfiles",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "UsesCashAccounting",
                table: "CompanyProfiles",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "VatCategory",
                table: "Articles",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "Standard");

            migrationBuilder.CreateTable(
                name: "CompanyLogos",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false),
                    Content = table.Column<byte[]>(type: "BLOB", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CompanyLogos", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "InvoiceFiles",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    InvoiceId = table.Column<int>(type: "INTEGER", nullable: false),
                    Position = table.Column<int>(type: "INTEGER", nullable: false),
                    FileName = table.Column<string>(type: "TEXT", nullable: false),
                    MimeType = table.Column<string>(type: "TEXT", nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: true),
                    Size = table.Column<long>(type: "INTEGER", nullable: false),
                    Content = table.Column<byte[]>(type: "BLOB", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoiceFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvoiceFiles_Invoices_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "Invoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Invoices_CorrectedInvoiceId",
                table: "Invoices",
                column: "CorrectedInvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceFiles_InvoiceId",
                table: "InvoiceFiles",
                column: "InvoiceId");

            // Bis 1.1 war eine Rechnung mit dem Versand fest; Abzüge und andere Steuerfälle als 0 % „steuerfrei“ gab es nicht.
            migrationBuilder.Sql("UPDATE \"Invoices\" SET \"DuePayable\" = \"GrandTotal\", \"IssuedAt\" = \"SentAt\"");
            migrationBuilder.Sql("UPDATE \"InvoiceLines\" SET \"VatCategory\" = 'Exempt' WHERE CAST(\"VatRate\" AS REAL) = 0");
            migrationBuilder.Sql("UPDATE \"Articles\" SET \"VatCategory\" = 'Exempt' WHERE CAST(\"VatRate\" AS REAL) = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CompanyLogos");

            migrationBuilder.DropTable(
                name: "InvoiceFiles");

            migrationBuilder.DropIndex(
                name: "IX_Invoices_CorrectedInvoiceId",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "CashDiscountsJson",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "ContractReference",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "CorrectedInvoiceId",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "CorrectedInvoiceJson",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "DeliverToJson",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "DiscountPercent",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "DuePayable",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "IssuedAt",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "PaidAt",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "PaymentMethod",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "PrepaymentsJson",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "ProjectReference",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "RetentionNotice",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "DiscountPercent",
                table: "InvoiceLines");

            migrationBuilder.DropColumn(
                name: "VatCategory",
                table: "InvoiceLines");

            migrationBuilder.DropColumn(
                name: "AddressSupplement",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "Iban",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "MandateReference",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "PreferredFormat",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "RegisterNumber",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "SupplierNumber",
                table: "Customers");

            migrationBuilder.DropColumn(
                name: "CreditorId",
                table: "CompanyProfiles");

            migrationBuilder.DropColumn(
                name: "LegalSeat",
                table: "CompanyProfiles");

            migrationBuilder.DropColumn(
                name: "Management",
                table: "CompanyProfiles");

            migrationBuilder.DropColumn(
                name: "RegisterCourt",
                table: "CompanyProfiles");

            migrationBuilder.DropColumn(
                name: "RegisterNumber",
                table: "CompanyProfiles");

            migrationBuilder.DropColumn(
                name: "UsesCashAccounting",
                table: "CompanyProfiles");

            migrationBuilder.DropColumn(
                name: "VatCategory",
                table: "Articles");

            migrationBuilder.RenameColumn(
                name: "IssuedFormat",
                table: "Invoices",
                newName: "SentFormat");
        }
    }
}
