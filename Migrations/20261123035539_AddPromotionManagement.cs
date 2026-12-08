using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KD_Restaurant.Migrations
{
    /// <inheritdoc />
    public partial class AddPromotionManagement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "tblPromotion",
                columns: table => new
                {
                    IdPromotion = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Code = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, collation: "Latin1_General_100_CI_AS"),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    DiscountType = table.Column<byte>(type: "tinyint", nullable: false),
                    PercentValue = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: true),
                    FixedAmount = table.Column<int>(type: "int", nullable: true),
                    MinOrderAmount = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    MaxDiscountAmount = table.Column<int>(type: "int", nullable: true),
                    ApplyToAllBranches = table.Column<bool>(type: "bit", nullable: false),
                    StartAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    EndAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tblPromotion", x => x.IdPromotion);
                    table.CheckConstraint("CK_tblPromotion_Code", "LEN(LTRIM(RTRIM([Code]))) > 0");
                    table.CheckConstraint("CK_tblPromotion_Discount", "([DiscountType] = 1 AND [PercentValue] IS NOT NULL AND [PercentValue] > 0 AND [PercentValue] <= 100 AND [FixedAmount] IS NULL) OR ([DiscountType] = 2 AND [FixedAmount] IS NOT NULL AND [FixedAmount] > 0 AND [PercentValue] IS NULL AND [MaxDiscountAmount] IS NULL)");
                    table.CheckConstraint("CK_tblPromotion_MaxDiscountAmount", "[MaxDiscountAmount] IS NULL OR [MaxDiscountAmount] > 0");
                    table.CheckConstraint("CK_tblPromotion_MinOrderAmount", "[MinOrderAmount] >= 0");
                    table.CheckConstraint("CK_tblPromotion_Name", "LEN(LTRIM(RTRIM([Name]))) > 0");
                    table.CheckConstraint("CK_tblPromotion_Period", "[StartAtUtc] < [EndAtUtc]");
                });

            migrationBuilder.CreateTable(
                name: "tblOrderPromotion",
                columns: table => new
                {
                    IdOrder = table.Column<int>(type: "int", nullable: false),
                    IdPromotion = table.Column<int>(type: "int", nullable: false),
                    IdBranchSnapshot = table.Column<int>(type: "int", nullable: false),
                    PromotionCodeSnapshot = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    PromotionNameSnapshot = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    DiscountTypeSnapshot = table.Column<byte>(type: "tinyint", nullable: false),
                    PercentValueSnapshot = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: true),
                    FixedAmountSnapshot = table.Column<int>(type: "int", nullable: true),
                    MinOrderAmountSnapshot = table.Column<int>(type: "int", nullable: false),
                    MaxDiscountAmountSnapshot = table.Column<int>(type: "int", nullable: true),
                    EligibleAmount = table.Column<int>(type: "int", nullable: false),
                    DiscountAmount = table.Column<int>(type: "int", nullable: false),
                    AppliedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    QuoteExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ConfirmedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tblOrderPromotion", x => x.IdOrder);
                    table.CheckConstraint("CK_tblOrderPromotion_Code", "LEN(LTRIM(RTRIM([PromotionCodeSnapshot]))) > 0");
                    table.CheckConstraint("CK_tblOrderPromotion_ConfirmedAt", "[ConfirmedAtUtc] IS NULL OR [ConfirmedAtUtc] >= [AppliedAtUtc]");
                    table.CheckConstraint("CK_tblOrderPromotion_Discount", "([DiscountTypeSnapshot] = 1 AND [PercentValueSnapshot] IS NOT NULL AND [PercentValueSnapshot] > 0 AND [PercentValueSnapshot] <= 100 AND [FixedAmountSnapshot] IS NULL) OR ([DiscountTypeSnapshot] = 2 AND [FixedAmountSnapshot] IS NOT NULL AND [FixedAmountSnapshot] > 0 AND [PercentValueSnapshot] IS NULL AND [MaxDiscountAmountSnapshot] IS NULL)");
                    table.CheckConstraint("CK_tblOrderPromotion_DiscountAmount", "[DiscountAmount] > 0 AND [DiscountAmount] <= [EligibleAmount]");
                    table.CheckConstraint("CK_tblOrderPromotion_EligibleAmount", "[EligibleAmount] > 0 AND [MinOrderAmountSnapshot] >= 0 AND [EligibleAmount] >= [MinOrderAmountSnapshot]");
                    table.CheckConstraint("CK_tblOrderPromotion_MaxDiscountAmount", "[MaxDiscountAmountSnapshot] IS NULL OR ([MaxDiscountAmountSnapshot] > 0 AND [DiscountAmount] <= [MaxDiscountAmountSnapshot])");
                    table.CheckConstraint("CK_tblOrderPromotion_Name", "LEN(LTRIM(RTRIM([PromotionNameSnapshot]))) > 0");
                    table.CheckConstraint("CK_tblOrderPromotion_QuotePeriod", "[QuoteExpiresAtUtc] > [AppliedAtUtc]");
                    table.ForeignKey(
                        name: "FK_tblOrderPromotion_tblBranch_IdBranchSnapshot",
                        column: x => x.IdBranchSnapshot,
                        principalTable: "tblBranch",
                        principalColumn: "IdBranch",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_tblOrderPromotion_tblOrder_IdOrder",
                        column: x => x.IdOrder,
                        principalTable: "tblOrder",
                        principalColumn: "IdOrder",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_tblOrderPromotion_tblPromotion_IdPromotion",
                        column: x => x.IdPromotion,
                        principalTable: "tblPromotion",
                        principalColumn: "IdPromotion",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "tblPromotionBranch",
                columns: table => new
                {
                    IdPromotion = table.Column<int>(type: "int", nullable: false),
                    IdBranch = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tblPromotionBranch", x => new { x.IdPromotion, x.IdBranch });
                    table.ForeignKey(
                        name: "FK_tblPromotionBranch_tblBranch_IdBranch",
                        column: x => x.IdBranch,
                        principalTable: "tblBranch",
                        principalColumn: "IdBranch",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_tblPromotionBranch_tblPromotion_IdPromotion",
                        column: x => x.IdPromotion,
                        principalTable: "tblPromotion",
                        principalColumn: "IdPromotion",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_tblOrderPromotion_IdBranchSnapshot",
                table: "tblOrderPromotion",
                column: "IdBranchSnapshot");

            migrationBuilder.CreateIndex(
                name: "IX_tblOrderPromotion_IdPromotion",
                table: "tblOrderPromotion",
                column: "IdPromotion");

            migrationBuilder.CreateIndex(
                name: "IX_tblPromotion_Code",
                table: "tblPromotion",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_tblPromotionBranch_IdBranch_IdPromotion",
                table: "tblPromotionBranch",
                columns: new[] { "IdBranch", "IdPromotion" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "tblOrderPromotion");

            migrationBuilder.DropTable(
                name: "tblPromotionBranch");

            migrationBuilder.DropTable(
                name: "tblPromotion");
        }
    }
}
