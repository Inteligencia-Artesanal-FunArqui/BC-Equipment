using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OsitoPolar.EquipmentService.Migrations
{
    /// <inheritdoc />
    public partial class AddLastReadingAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "last_reading_at",
                table: "equipment",
                type: "datetime(6)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "last_reading_at",
                table: "equipment");
        }
    }
}
