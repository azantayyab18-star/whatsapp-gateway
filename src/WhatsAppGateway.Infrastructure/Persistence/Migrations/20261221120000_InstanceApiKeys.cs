using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace WhatsAppGateway.Infrastructure.Persistence.Migrations;

[DbContext(typeof(GatewayDbContext))]
[Migration("20261221120000_InstanceApiKeys")]
public sealed class InstanceApiKeys : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>("InstanceId", "ApiKeys", "uuid", nullable: true);
        migrationBuilder.AddColumn<string>("ProtectedKey", "ApiKeys", "text", nullable: true);
        migrationBuilder.CreateIndex("IX_ApiKeys_InstanceId", "ApiKeys", "InstanceId");
        migrationBuilder.AddForeignKey("FK_ApiKeys_Instances_InstanceId", "ApiKeys", "InstanceId",
            "Instances", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
        migrationBuilder.Sql("""
            ALTER TABLE "Users" ALTER COLUMN "MaxInstances" SET DEFAULT 2;
            UPDATE "Users" SET "MaxInstances" = 2
            WHERE "MaxInstances" = 1 AND "Id" <> '00000000-0000-0000-0000-000000000000';
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""ALTER TABLE "Users" ALTER COLUMN "MaxInstances" SET DEFAULT 1""");
        migrationBuilder.DropForeignKey("FK_ApiKeys_Instances_InstanceId", "ApiKeys");
        migrationBuilder.DropIndex("IX_ApiKeys_InstanceId", "ApiKeys");
        migrationBuilder.DropColumn("ProtectedKey", "ApiKeys");
        migrationBuilder.DropColumn("InstanceId", "ApiKeys");
    }
}
