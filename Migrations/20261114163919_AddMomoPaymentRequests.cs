using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KD_Restaurant.Migrations
{
    /// <inheritdoc />
    public partial class AddMomoPaymentRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tblMomoPayment",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    IdOrder = table.Column<int>(type: "int", nullable: false),
                    PartnerCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    RequestId = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    MomoOrderId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    OrderInfo = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                    ExtraData = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    PaymentMethod = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Amount = table.Column<long>(type: "bigint", nullable: false),
                    OrderTotal = table.Column<int>(type: "int", nullable: false),
                    RedeemPoints = table.Column<int>(type: "int", nullable: false),
                    RedeemAmount = table.Column<int>(type: "int", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    TransId = table.Column<long>(type: "bigint", nullable: true),
                    ResultCode = table.Column<int>(type: "int", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CompletedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    PayUrl = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tblMomoPayment", x => x.Id);
                    table.ForeignKey(
                        name: "FK_tblMomoPayment_tblOrder_IdOrder",
                        column: x => x.IdOrder,
                        principalTable: "tblOrder",
                        principalColumn: "IdOrder",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_tblMomoPayment_IdOrder",
                table: "tblMomoPayment",
                column: "IdOrder",
                unique: true,
                filter: "[State] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_tblMomoPayment_MomoOrderId",
                table: "tblMomoPayment",
                column: "MomoOrderId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_tblMomoPayment_PartnerCode_TransId",
                table: "tblMomoPayment",
                columns: new[] { "PartnerCode", "TransId" },
                unique: true,
                filter: "[TransId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_tblMomoPayment_RequestId",
                table: "tblMomoPayment",
                column: "RequestId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tblMomoPayment");
        }
    }
}
