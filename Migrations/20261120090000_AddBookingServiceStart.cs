using System;
using Microsoft.EntityFrameworkCore.Migrations;

namespace KD_Restaurant.Migrations;

public partial class AddBookingServiceStart : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<DateTime>("ServiceStartedAtUtc", "tblBooking", "datetime2", nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn("ServiceStartedAtUtc", "tblBooking");
}
