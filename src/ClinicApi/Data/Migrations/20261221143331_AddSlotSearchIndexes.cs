using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ClinicApi.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddSlotSearchIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Slots_DoctorId",
                table: "Slots");

            migrationBuilder.CreateIndex(
                name: "IX_Slots_Available_DoctorId_StartsAtUtc",
                table: "Slots",
                columns: new[] { "DoctorId", "StartsAtUtc" },
                filter: "NOT \"IsBooked\"");

            migrationBuilder.CreateIndex(
                name: "IX_Slots_Available_StartsAtUtc",
                table: "Slots",
                column: "StartsAtUtc",
                filter: "NOT \"IsBooked\"");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Slots_Available_DoctorId_StartsAtUtc",
                table: "Slots");

            migrationBuilder.DropIndex(
                name: "IX_Slots_Available_StartsAtUtc",
                table: "Slots");

            migrationBuilder.CreateIndex(
                name: "IX_Slots_DoctorId",
                table: "Slots",
                column: "DoctorId");
        }
    }
}
