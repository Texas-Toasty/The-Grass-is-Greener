using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TheGrassIsGreener.Migrations
{
    /// <inheritdoc />
    public partial class AddQuoteReviewTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CommercialApprovedAt",
                table: "QuoteRequests",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CustomerAcceptedAt",
                table: "QuoteRequests",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "QuotedPrice",
                table: "QuoteRequests",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReviewNotes",
                table: "QuoteRequests",
                type: "nvarchar(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "QuoteContactLogs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    QuoteRequestId = table.Column<int>(type: "int", nullable: false),
                    ContactedByEmployeeId = table.Column<int>(type: "int", nullable: false),
                    ContactedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Method = table.Column<int>(type: "int", nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuoteContactLogs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuoteContactLogs_EmployeeAccounts_ContactedByEmployeeId",
                        column: x => x.ContactedByEmployeeId,
                        principalTable: "EmployeeAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QuoteContactLogs_QuoteRequests_QuoteRequestId",
                        column: x => x.QuoteRequestId,
                        principalTable: "QuoteRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_QuoteContactLogs_ContactedByEmployeeId",
                table: "QuoteContactLogs",
                column: "ContactedByEmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_QuoteContactLogs_QuoteRequestId_ContactedAt",
                table: "QuoteContactLogs",
                columns: new[] { "QuoteRequestId", "ContactedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "QuoteContactLogs");

            migrationBuilder.DropColumn(
                name: "CommercialApprovedAt",
                table: "QuoteRequests");

            migrationBuilder.DropColumn(
                name: "CustomerAcceptedAt",
                table: "QuoteRequests");

            migrationBuilder.DropColumn(
                name: "QuotedPrice",
                table: "QuoteRequests");

            migrationBuilder.DropColumn(
                name: "ReviewNotes",
                table: "QuoteRequests");
        }
    }
}
