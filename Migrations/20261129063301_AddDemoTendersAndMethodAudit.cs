using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KD_Restaurant.Migrations
{
    /// <inheritdoc />
    public partial class AddDemoTendersAndMethodAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tblPaymentTender",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IdOrder = table.Column<int>(type: "int", nullable: false),
                    RequestKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Reference = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Method = table.Column<byte>(type: "tinyint", nullable: false),
                    State = table.Column<byte>(type: "tinyint", nullable: false),
                    IsTest = table.Column<bool>(type: "bit", nullable: false),
                    Amount = table.Column<int>(type: "int", nullable: false),
                    GoodsSnapshot = table.Column<int>(type: "int", nullable: false),
                    PromotionSnapshot = table.Column<int>(type: "int", nullable: false),
                    RedeemSnapshot = table.Column<int>(type: "int", nullable: false),
                    PointsSnapshot = table.Column<int>(type: "int", nullable: false),
                    PayableSnapshot = table.Column<int>(type: "int", nullable: false),
                    CreatedByUserId = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    SucceededAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RefundedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsDisputed = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tblPaymentTender", x => x.Id);
                    table.CheckConstraint("CK_tblPaymentTender_Money", "[Amount] > 0 AND [GoodsSnapshot] >= 0 AND [PromotionSnapshot] >= 0 AND [RedeemSnapshot] >= 0 AND [PointsSnapshot] >= 0 AND [PayableSnapshot] = CAST([GoodsSnapshot] AS bigint) - [PromotionSnapshot] - [RedeemSnapshot] AND [PayableSnapshot] >= [Amount]");
                    table.CheckConstraint("CK_tblPaymentTender_State", "[State] IN (0,1,2,3,4) AND [Method] IN (0,1) AND [IsTest] = 1");
                    table.CheckConstraint("CK_tblPaymentTender_Time", "([State] = 1 AND [SucceededAtUtc] IS NOT NULL AND [SucceededAtUtc] >= [CreatedAtUtc]) OR ([State] <> 1 AND [SucceededAtUtc] IS NULL)");
                    table.ForeignKey(
                        name: "FK_tblPaymentTender_tblOrder_IdOrder",
                        column: x => x.IdOrder,
                        principalTable: "tblOrder",
                        principalColumn: "IdOrder",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_tblPaymentTender_tblUser_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "tblUser",
                        principalColumn: "IdUser",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "tblPaymentMethodAdjustment",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PaymentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IdOrder = table.Column<int>(type: "int", nullable: false),
                    RequestKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Revision = table.Column<int>(type: "int", nullable: false),
                    BeforeMethod = table.Column<byte>(type: "tinyint", nullable: false),
                    AfterMethod = table.Column<byte>(type: "tinyint", nullable: false),
                    Amount = table.Column<int>(type: "int", nullable: false),
                    ActorId = table.Column<int>(type: "int", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    EvidenceReference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    BeforeState = table.Column<byte>(type: "tinyint", nullable: false),
                    AfterState = table.Column<byte>(type: "tinyint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tblPaymentMethodAdjustment", x => x.Id);
                    table.CheckConstraint("CK_tblPaymentMethodAdjustment_Values", "[Amount] > 0 AND [Revision] > 0 AND [BeforeMethod] IN (0,1) AND [AfterMethod] IN (0,1) AND [BeforeMethod] <> [AfterMethod] AND [BeforeState] = 1 AND [AfterState] = 1 AND LEN(LTRIM(RTRIM([Reason]))) > 0");
                    table.ForeignKey(
                        name: "FK_tblPaymentMethodAdjustment_tblOrder_IdOrder",
                        column: x => x.IdOrder,
                        principalTable: "tblOrder",
                        principalColumn: "IdOrder",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_tblPaymentMethodAdjustment_tblPaymentTender_PaymentId",
                        column: x => x.PaymentId,
                        principalTable: "tblPaymentTender",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_tblPaymentMethodAdjustment_tblUser_ActorId",
                        column: x => x.ActorId,
                        principalTable: "tblUser",
                        principalColumn: "IdUser",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_tblPaymentMethodAdjustment_ActorId",
                table: "tblPaymentMethodAdjustment",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_tblPaymentMethodAdjustment_IdOrder",
                table: "tblPaymentMethodAdjustment",
                column: "IdOrder");

            migrationBuilder.CreateIndex(
                name: "IX_tblPaymentMethodAdjustment_PaymentId_Revision",
                table: "tblPaymentMethodAdjustment",
                columns: new[] { "PaymentId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_tblPaymentMethodAdjustment_RequestKey",
                table: "tblPaymentMethodAdjustment",
                column: "RequestKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_tblPaymentTender_CreatedByUserId",
                table: "tblPaymentTender",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_tblPaymentTender_IdOrder_State",
                table: "tblPaymentTender",
                columns: new[] { "IdOrder", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_tblPaymentTender_Reference",
                table: "tblPaymentTender",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_tblPaymentTender_RequestKey_Method",
                table: "tblPaymentTender",
                columns: new[] { "RequestKey", "Method" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new InvalidOperationException("Automatic rollback is disabled: preserve tender receipts and adjustment audits; review a data-preserving recovery separately.");
        }
    }
}
