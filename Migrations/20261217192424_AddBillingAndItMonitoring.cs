using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TheGrassIsGreener.Migrations
{
    /// <inheritdoc />
    public partial class AddBillingAndItMonitoring : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PaymentRecords_InvoiceId",
                table: "PaymentRecords");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceLineItems_ServiceAppointmentId",
                table: "InvoiceLineItems");

            migrationBuilder.AddColumn<string>(
                name: "IdempotencyKey",
                table: "PaymentRecords",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReceiptNumber",
                table: "PaymentRecords",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BuyerEmail",
                table: "Invoices",
                type: "nvarchar(254)",
                maxLength: 254,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "BuyerName",
                table: "Invoices",
                type: "nvarchar(150)",
                maxLength: 150,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "BuyerPhone",
                table: "Invoices",
                type: "nvarchar(25)",
                maxLength: 25,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "PaymentTerms",
                table: "Invoices",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SellerAddress",
                table: "Invoices",
                type: "nvarchar(250)",
                maxLength: 250,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SellerContact",
                table: "Invoices",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SellerName",
                table: "Invoices",
                type: "nvarchar(150)",
                maxLength: 150,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "BackupRuns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Succeeded = table.Column<bool>(type: "bit", nullable: false),
                    Details = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BackupRuns", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SecurityAlerts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    AlertType = table.Column<int>(type: "int", nullable: false),
                    Subject = table.Column<string>(type: "nvarchar(254)", maxLength: 254, nullable: false),
                    Message = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    AcknowledgedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    AcknowledgedByEmployeeId = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SecurityAlerts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SecurityAlerts_EmployeeAccounts_AcknowledgedByEmployeeId",
                        column: x => x.AcknowledgedByEmployeeId,
                        principalTable: "EmployeeAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TechnicalTickets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Title = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CreatedByEmployeeId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TechnicalTickets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TechnicalTickets_EmployeeAccounts_CreatedByEmployeeId",
                        column: x => x.CreatedByEmployeeId,
                        principalTable: "EmployeeAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PaymentRecords_IdempotencyKey",
                table: "PaymentRecords",
                column: "IdempotencyKey",
                unique: true,
                filter: "[IdempotencyKey] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_PaymentRecords_OnePendingPerInvoice",
                table: "PaymentRecords",
                column: "InvoiceId",
                unique: true,
                filter: "[GatewayConfirmationStatus] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceLineItems_ServiceAppointmentId",
                table: "InvoiceLineItems",
                column: "ServiceAppointmentId",
                unique: true,
                filter: "[ServiceAppointmentId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_BackupRuns_CompletedAt",
                table: "BackupRuns",
                column: "CompletedAt");

            migrationBuilder.CreateIndex(
                name: "IX_SecurityAlerts_AcknowledgedAt_CreatedAt",
                table: "SecurityAlerts",
                columns: new[] { "AcknowledgedAt", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_SecurityAlerts_AcknowledgedByEmployeeId",
                table: "SecurityAlerts",
                column: "AcknowledgedByEmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_TechnicalTickets_CreatedByEmployeeId",
                table: "TechnicalTickets",
                column: "CreatedByEmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_TechnicalTickets_Status_CreatedAt",
                table: "TechnicalTickets",
                columns: new[] { "Status", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BackupRuns");

            migrationBuilder.DropTable(
                name: "SecurityAlerts");

            migrationBuilder.DropTable(
                name: "TechnicalTickets");

            migrationBuilder.DropIndex(
                name: "IX_PaymentRecords_IdempotencyKey",
                table: "PaymentRecords");

            migrationBuilder.DropIndex(
                name: "UX_PaymentRecords_OnePendingPerInvoice",
                table: "PaymentRecords");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceLineItems_ServiceAppointmentId",
                table: "InvoiceLineItems");

            migrationBuilder.DropColumn(
                name: "IdempotencyKey",
                table: "PaymentRecords");

            migrationBuilder.DropColumn(
                name: "ReceiptNumber",
                table: "PaymentRecords");

            migrationBuilder.DropColumn(
                name: "BuyerEmail",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "BuyerName",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "BuyerPhone",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "PaymentTerms",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "SellerAddress",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "SellerContact",
                table: "Invoices");

            migrationBuilder.DropColumn(
                name: "SellerName",
                table: "Invoices");

            migrationBuilder.CreateIndex(
                name: "IX_PaymentRecords_InvoiceId",
                table: "PaymentRecords",
                column: "InvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceLineItems_ServiceAppointmentId",
                table: "InvoiceLineItems",
                column: "ServiceAppointmentId");
        }
    }
}
