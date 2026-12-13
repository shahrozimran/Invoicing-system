using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FbrInvoicing.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddContacts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "BuyerContactId",
                table: "InvoiceDrafts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Contacts",
                columns: table => new
                {
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CreationFingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Revision = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    SearchText = table.Column<string>(type: "text", nullable: false),
                    FieldsJson = table.Column<string>(type: "jsonb", nullable: false),
                    Photo = table.Column<byte[]>(type: "bytea", nullable: true),
                    Archived = table.Column<bool>(type: "boolean", nullable: false),
                    FbrStatlStatus = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    FbrStatlStatusCode = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_contact", x => new { x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_Contacts_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InvoiceDrafts_CompanyId_BuyerContactId",
                table: "InvoiceDrafts",
                columns: new[] { "CompanyId", "BuyerContactId" });

            migrationBuilder.CreateIndex(
                name: "IX_Contacts_CompanyId_Archived_Name_Id",
                table: "Contacts",
                columns: new[] { "CompanyId", "Archived", "Name", "Id" });

            migrationBuilder.AddForeignKey(
                name: "FK_InvoiceDrafts_Contacts_CompanyId_BuyerContactId",
                table: "InvoiceDrafts",
                columns: new[] { "CompanyId", "BuyerContactId" },
                principalTable: "Contacts",
                principalColumns: new[] { "CompanyId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_InvoiceDrafts_Contacts_CompanyId_BuyerContactId",
                table: "InvoiceDrafts");

            migrationBuilder.DropTable(
                name: "Contacts");

            migrationBuilder.DropIndex(
                name: "IX_InvoiceDrafts_CompanyId_BuyerContactId",
                table: "InvoiceDrafts");

            migrationBuilder.DropColumn(
                name: "BuyerContactId",
                table: "InvoiceDrafts");
        }
    }
}
