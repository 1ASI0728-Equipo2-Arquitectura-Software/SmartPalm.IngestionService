using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartPalm.IngestionService.Infrastructure.Persistence.EFC.Migrations
{
    public partial class AddAgronomistPlantationProjection : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "agronomist_plantation_projections",
                schema: "ingestion",
                columns: table => new
                {
                    agronomist_id = table.Column<long>(type: "bigint", nullable: false),
                    plantation_id = table.Column<long>(type: "bigint", nullable: false),
                    active = table.Column<bool>(type: "boolean", nullable: false),
                    occurred_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table => table.PrimaryKey("pk_agronomist_plantation_projections", x => new { x.agronomist_id, x.plantation_id }));
            migrationBuilder.CreateIndex(
                name: "ix_agronomist_plantation_projections_plantation_id",
                schema: "ingestion",
                table: "agronomist_plantation_projections",
                column: "plantation_id");
        }

        protected override void Down(MigrationBuilder migrationBuilder) =>
            migrationBuilder.DropTable(name: "agronomist_plantation_projections", schema: "ingestion");
    }
}
