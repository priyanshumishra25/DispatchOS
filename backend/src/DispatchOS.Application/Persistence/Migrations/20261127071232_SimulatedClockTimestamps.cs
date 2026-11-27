using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DispatchOS.Application.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SimulatedClockTimestamps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "simulated_created_at",
                table: "orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "simulated_delivered_at",
                table: "orders",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "simulated_created_at",
                table: "orders");

            migrationBuilder.DropColumn(
                name: "simulated_delivered_at",
                table: "orders");
        }
    }
}
