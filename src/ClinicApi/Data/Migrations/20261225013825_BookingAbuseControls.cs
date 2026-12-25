using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ClinicApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class BookingAbuseControls : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Bookings_PatientId",
                table: "Bookings");

            migrationBuilder.AddColumn<DateTime>(
                name: "ReleasedAtUtc",
                table: "Slots",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BookingEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PatientId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    SlotId = table.Column<Guid>(type: "uuid", nullable: true),
                    OccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BookingEvents", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Bookings_PatientId_SlotStartsAtUtc",
                table: "Bookings",
                columns: new[] { "PatientId", "SlotStartsAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_BookingEvents_PatientId_Kind_OccurredAtUtc",
                table: "BookingEvents",
                columns: new[] { "PatientId", "Kind", "OccurredAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BookingEvents");

            migrationBuilder.DropIndex(
                name: "IX_Bookings_PatientId_SlotStartsAtUtc",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "ReleasedAtUtc",
                table: "Slots");

            migrationBuilder.CreateIndex(
                name: "IX_Bookings_PatientId",
                table: "Bookings",
                column: "PatientId");
        }
    }
}
