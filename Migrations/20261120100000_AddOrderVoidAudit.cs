using System;
using Microsoft.EntityFrameworkCore.Migrations;

namespace KD_Restaurant.Migrations;

public partial class AddOrderVoidAudit : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>("IsPristineDraft", "tblOrder", "bit", nullable: true);
        migrationBuilder.AddColumn<DateTime>("VoidedAtUtc", "tblOrder", "datetime2", nullable: true);
        migrationBuilder.AddColumn<int>("VoidedByUserId", "tblOrder", "int", nullable: true);
        migrationBuilder.AddColumn<string>("VoidReason", "tblOrder", "nvarchar(500)", maxLength: 500, nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("IsPristineDraft", "tblOrder");
        migrationBuilder.DropColumn("VoidedAtUtc", "tblOrder");
        migrationBuilder.DropColumn("VoidedByUserId", "tblOrder");
        migrationBuilder.DropColumn("VoidReason", "tblOrder");
    }
}
