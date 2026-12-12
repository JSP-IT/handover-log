using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HandoverLog.Migrations.Sqlite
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
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Uid = table.Column<Guid>(type: "TEXT", nullable: false),
                    HandoverId = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    TakeOutOfUse = table.Column<bool>(type: "INTEGER", nullable: false),
                    ItemId = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    ItemTag = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    ItemName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ItemUrl = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    SourceTitle = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ProblemRef = table.Column<string>(type: "TEXT", maxLength: 80, nullable: true),
                    ProblemUrl = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    ItemStatus = table.Column<string>(type: "TEXT", maxLength: 20, nullable: true),
                    ReportedById = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LinkedUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    SendError = table.Column<string>(type: "TEXT", maxLength: 40, nullable: true),
                    SendErrorDetail = table.Column<string>(type: "TEXT", maxLength: 500, nullable: true),
                    IsDemo = table.Column<bool>(type: "INTEGER", nullable: false)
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
