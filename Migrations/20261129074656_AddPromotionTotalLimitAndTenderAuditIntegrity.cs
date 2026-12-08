using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KD_Restaurant.Migrations
{
    /// <inheritdoc />
    public partial class AddPromotionTotalLimitAndTenderAuditIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_tblPaymentMethodAdjustment_tblPaymentTender_PaymentId",
                table: "tblPaymentMethodAdjustment");

            migrationBuilder.AddColumn<int>(
                name: "MaxTotalUses",
                table: "tblPromotion",
                type: "int",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "AK_tblPaymentTender_Id_IdOrder",
                table: "tblPaymentTender",
                columns: new[] { "Id", "IdOrder" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_tblPromotion_MaxTotalUses",
                table: "tblPromotion",
                sql: "[MaxTotalUses] IS NULL OR [MaxTotalUses] > 0");

            migrationBuilder.CreateIndex(
                name: "IX_tblPaymentMethodAdjustment_PaymentId_IdOrder",
                table: "tblPaymentMethodAdjustment",
                columns: new[] { "PaymentId", "IdOrder" });

            migrationBuilder.AddForeignKey(
                name: "FK_tblPaymentMethodAdjustment_tblPaymentTender_PaymentId_IdOrder",
                table: "tblPaymentMethodAdjustment",
                columns: new[] { "PaymentId", "IdOrder" },
                principalTable: "tblPaymentTender",
                principalColumns: new[] { "Id", "IdOrder" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new System.InvalidOperationException("Automatic rollback disabled: preserve total usage limits and payment audit integrity; review a data-preserving rollback separately.");
        }
    }
}