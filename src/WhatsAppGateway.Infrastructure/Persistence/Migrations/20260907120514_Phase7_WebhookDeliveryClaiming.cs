using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhatsAppGateway.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase7_WebhookDeliveryClaiming : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LockedAt",
                table: "WebhookDeliveries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LockedBy",
                table: "WebhookDeliveries",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_WebhookDeliveries_Success_NextAttemptAt_LockedAt",
                table: "WebhookDeliveries",
                columns: new[] { "Success", "NextAttemptAt", "LockedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WebhookDeliveries_Success_NextAttemptAt_LockedAt",
                table: "WebhookDeliveries");

            migrationBuilder.DropColumn(
                name: "LockedAt",
                table: "WebhookDeliveries");

            migrationBuilder.DropColumn(
                name: "LockedBy",
                table: "WebhookDeliveries");
        }
    }
}
