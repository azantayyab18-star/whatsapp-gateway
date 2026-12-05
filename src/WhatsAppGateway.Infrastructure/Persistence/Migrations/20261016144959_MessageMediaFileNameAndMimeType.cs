using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhatsAppGateway.Infrastructure.Persistence.Migrations
{
    // Persists an outbound media message's caller-supplied FileName/MimeType
    // so a worker retry resends exactly what the original request asked for.
    //
    // (The model snapshot regenerated alongside this migration also catches
    // up with Phase 8's columns/indexes, which that migration added but never
    // recorded in the snapshot. Those are deliberately NOT repeated here.)
    public partial class MessageMediaFileNameAndMimeType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FileName",
                table: "Messages",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MimeType",
                table: "Messages",
                type: "character varying(255)",
                maxLength: 255,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FileName",
                table: "Messages");

            migrationBuilder.DropColumn(
                name: "MimeType",
                table: "Messages");
        }
    }
}