using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ticket.Shared.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBookingHiddenByUserAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "HiddenByUserAt",
                table: "Bookings",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Bookings_UserId_HiddenByUserAt",
                table: "Bookings",
                columns: new[] { "UserId", "HiddenByUserAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Bookings_UserId_HiddenByUserAt",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "HiddenByUserAt",
                table: "Bookings");
        }
    }
}
