using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KD_Restaurant.Migrations;

public partial class AddBookingServiceFinish : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>("ServiceEndedAtUtc", "tblBooking", "datetime2", nullable: true);
        migrationBuilder.AddColumn<int>("FinishedByUserId", "tblBooking", "int", nullable: true);
        migrationBuilder.CreateIndex("IX_tblBooking_FinishedByUserId", "tblBooking", "FinishedByUserId");
        migrationBuilder.AddForeignKey("FK_tblBooking_tblUser_FinishedByUserId", "tblBooking", "FinishedByUserId",
            "tblUser", principalColumn: "IdUser", onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey("FK_tblBooking_tblUser_FinishedByUserId", "tblBooking");
        migrationBuilder.DropIndex("IX_tblBooking_FinishedByUserId", "tblBooking");
        migrationBuilder.DropColumn("FinishedByUserId", "tblBooking");
        migrationBuilder.DropColumn("ServiceEndedAtUtc", "tblBooking");
    }
}
