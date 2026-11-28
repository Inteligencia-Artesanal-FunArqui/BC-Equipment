using System;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.EntityFrameworkCore.Metadata;

#nullable disable

namespace OsitoPolar.EquipmentService.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "equipment",
                columns: table => new
                {
                    equipment_id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    equipment_identifier = table.Column<Guid>(type: "char(36)", nullable: false),
                    name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    type = table.Column<string>(type: "longtext", nullable: false),
                    model = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    manufacturer = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    serial_number = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false),
                    code = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false),
                    cost = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    technical_details = table.Column<string>(type: "varchar(2000)", maxLength: 2000, nullable: false),
                    status = table.Column<string>(type: "longtext", nullable: false),
                    is_powered_on = table.Column<bool>(type: "tinyint(1)", nullable: false),
                    installation_date = table.Column<DateTimeOffset>(type: "datetime", nullable: false),
                    current_temperature = table.Column<decimal>(type: "decimal(5,2)", nullable: false),
                    set_temperature = table.Column<decimal>(type: "decimal(5,2)", nullable: false),
                    optimal_temperature_min = table.Column<decimal>(type: "decimal(5,2)", nullable: false),
                    optimal_temperature_max = table.Column<decimal>(type: "decimal(5,2)", nullable: false),
                    location_name = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: false),
                    location_address = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false),
                    location_latitude = table.Column<decimal>(type: "decimal(10,8)", nullable: false),
                    location_longitude = table.Column<decimal>(type: "decimal(11,8)", nullable: false),
                    energy_consumption_current = table.Column<decimal>(type: "decimal(10,2)", nullable: false),
                    energy_consumption_unit = table.Column<string>(type: "varchar(20)", maxLength: 20, nullable: false),
                    energy_consumption_average = table.Column<decimal>(type: "decimal(10,2)", nullable: false),
                    owner_id = table.Column<int>(type: "int", nullable: false),
                    owner_type = table.Column<string>(type: "varchar(50)", maxLength: 50, nullable: false),
                    ownership_type = table.Column<string>(type: "longtext", nullable: false),
                    rental_start_date = table.Column<DateTimeOffset>(type: "datetime", nullable: true),
                    rental_end_date = table.Column<DateTimeOffset>(type: "datetime", nullable: true),
                    rental_monthly_fee = table.Column<decimal>(type: "decimal(10,2)", nullable: true),
                    rental_provider_id = table.Column<int>(type: "int", nullable: true),
                    notes = table.Column<string>(type: "varchar(1000)", maxLength: 1000, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "datetime", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "datetime", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("p_k_equipment", x => x.equipment_id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "idempotency_records",
                columns: table => new
                {
                    id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySQL:ValueGenerationStrategy", MySQLValueGenerationStrategy.IdentityColumn),
                    idem_key = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false),
                    user_id = table.Column<int>(type: "int", nullable: false),
                    route = table.Column<string>(type: "varchar(200)", maxLength: 200, nullable: false),
                    request_hash = table.Column<string>(type: "varchar(64)", maxLength: 64, nullable: false),
                    status_code = table.Column<int>(type: "int", nullable: false),
                    response_body = table.Column<string>(type: "longtext", nullable: true),
                    content_type = table.Column<string>(type: "varchar(100)", maxLength: 100, nullable: true),
                    created_at = table.Column<DateTime>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("p_k_idempotency_records", x => x.id);
                })
                .Annotation("MySQL:Charset", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "i_x_equipment_code",
                table: "equipment",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "i_x_equipment_serial_number",
                table: "equipment",
                column: "serial_number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_idempotency_key_user_route",
                table: "idempotency_records",
                columns: new[] { "idem_key", "user_id", "route" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "equipment");

            migrationBuilder.DropTable(
                name: "idempotency_records");
        }
    }
}
