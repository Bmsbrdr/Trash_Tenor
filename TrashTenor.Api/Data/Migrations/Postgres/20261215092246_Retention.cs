using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TrashTenor.Api.Data.Migrations.Postgres
{
    /// <inheritdoc />
    public partial class Retention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DoneAt",
                table: "Bins");

            migrationBuilder.DropColumn(
                name: "DoneBy",
                table: "Bins");

            migrationBuilder.AddColumn<int>(
                name: "LastPersonId",
                table: "Settings",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastPersonId",
                table: "Settings");

            migrationBuilder.AddColumn<DateTime>(
                name: "DoneAt",
                table: "Bins",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DoneBy",
                table: "Bins",
                type: "text",
                nullable: true);
        }
    }
}
