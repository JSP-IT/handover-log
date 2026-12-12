using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace HandoverLog.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class EquipmentProblems : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EquipmentProblems",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Uid = table.Column<Guid>(type: "uuid", nullable: false),
                    HandoverId = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    TakeOutOfUse = table.Column<bool>(type: "boolean", nullable: false),
                    ItemId = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    ItemTag = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ItemName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ItemUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    SourceTitle = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ProblemRef = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    ProblemUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ItemStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ReportedById = table.Column<int>(type: "integer", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LinkedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SendError = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    SendErrorDetail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    IsDemo = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EquipmentProblems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EquipmentProblems_Handovers_HandoverId",
                        column: x => x.HandoverId,
                        principalTable: "Handovers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_EquipmentProblems_Users_ReportedById",
                        column: x => x.ReportedById,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentProblems_HandoverId_CreatedUtc",
                table: "EquipmentProblems",
                columns: new[] { "HandoverId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentProblems_ReportedById",
                table: "EquipmentProblems",
                column: "ReportedById");

            migrationBuilder.CreateIndex(
                name: "IX_EquipmentProblems_Uid",
                table: "EquipmentProblems",
                column: "Uid",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EquipmentProblems");
        }
    }
}
