using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ClinicApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddBookingVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "Version",
                table: "Bookings",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Version",
                table: "Bookings");
        }
    }
}
