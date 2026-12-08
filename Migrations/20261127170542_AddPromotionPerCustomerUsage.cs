using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KD_Restaurant.Migrations
{
    /// <inheritdoc />
    public partial class AddPromotionPerCustomerUsage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MaxUsesPerCustomer",
                table: "tblPromotion",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "tblPromotionUsage",
                columns: table => new
                {
                    IdOrder = table.Column<int>(type: "int", nullable: false),
                    IdPromotion = table.Column<int>(type: "int", nullable: false),
                    IdCustomer = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<byte>(type: "tinyint", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tblPromotionUsage", x => new { x.IdOrder, x.IdPromotion });
                    table.CheckConstraint("CK_tblPromotionUsage_State", "[State] IN (0, 1, 2)");
                    table.CheckConstraint("CK_tblPromotionUsage_Time", "[UpdatedAtUtc] >= [CreatedAtUtc]");
                    table.ForeignKey(
                        name: "FK_tblPromotionUsage_tblCustomer_IdCustomer",
                        column: x => x.IdCustomer,
                        principalTable: "tblCustomer",
                        principalColumn: "IdCustomer",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_tblPromotionUsage_tblOrder_IdOrder",
                        column: x => x.IdOrder,
                        principalTable: "tblOrder",
                        principalColumn: "IdOrder",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_tblPromotionUsage_tblPromotion_IdPromotion",
                        column: x => x.IdPromotion,
                        principalTable: "tblPromotion",
                        principalColumn: "IdPromotion",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_tblPromotion_MaxUsesPerCustomer",
                table: "tblPromotion",
                sql: "[MaxUsesPerCustomer] IS NULL OR [MaxUsesPerCustomer] > 0");

            migrationBuilder.CreateIndex(
                name: "IX_tblPromotionUsage_IdCustomer",
                table: "tblPromotionUsage",
                column: "IdCustomer");

            migrationBuilder.CreateIndex(
                name: "IX_tblPromotionUsage_IdOrder",
                table: "tblPromotionUsage",
                column: "IdOrder",
                unique: true,
                filter: "[State] < 2");

            migrationBuilder.CreateIndex(
                name: "IX_tblPromotionUsage_IdPromotion_IdCustomer_State",
                table: "tblPromotionUsage",
                columns: new[] { "IdPromotion", "IdCustomer", "State" });

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new InvalidOperationException("Automatic rollback is disabled to preserve promotion usage history. Review a data-preserving rollback separately.");
        }
    }
}
