using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KD_Restaurant.Migrations;

public partial class AddBookingCancellation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "BookingCancellation",
            columns: table => new
            {
                BookingId = table.Column<int>(type: "int", nullable: false),
                CancelledByUserId = table.Column<int>(type: "int", nullable: false),
                CancelledAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                Reason = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BookingCancellation", x => x.BookingId);
                table.ForeignKey("FK_BookingCancellation_tblBooking_BookingId", x => x.BookingId,
                    "tblBooking", "IdBooking", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_BookingCancellation_tblUser_CancelledByUserId", x => x.CancelledByUserId,
                    "tblUser", "IdUser", onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex("IX_BookingCancellation_CancelledByUserId", "BookingCancellation", "CancelledByUserId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("BookingCancellation");
    }
}
