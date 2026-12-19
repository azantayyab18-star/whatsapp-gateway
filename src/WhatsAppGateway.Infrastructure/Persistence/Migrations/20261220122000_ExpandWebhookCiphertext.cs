using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace WhatsAppGateway.Infrastructure.Persistence.Migrations;

[DbContext(typeof(GatewayDbContext))]
[Migration("20261220122000_ExpandWebhookCiphertext")]
public sealed class ExpandWebhookCiphertext : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AlterColumn<string>("SecretHash", "Webhooks", "text", nullable: false,
            oldClrType: typeof(string), oldType: "character varying(256)", oldMaxLength: 256);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AlterColumn<string>("SecretHash", "Webhooks", "character varying(256)", maxLength: 256,
            nullable: false, oldClrType: typeof(string), oldType: "text");
}
