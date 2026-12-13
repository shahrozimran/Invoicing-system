using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FbrInvoicing.Api.Migrations
{
    /// <inheritdoc />
    public partial class HostedPilotCredentials : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "HostedLockedUntil",
                table: "Accounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HostedPasswordFailures",
                table: "Accounts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "HostedPasswordHash",
                table: "Accounts",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HostedLockedUntil",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "HostedPasswordFailures",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "HostedPasswordHash",
                table: "Accounts");
        }
    }
}
