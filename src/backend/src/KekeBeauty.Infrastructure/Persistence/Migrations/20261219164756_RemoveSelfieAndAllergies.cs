using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KekeBeauty.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemoveSelfieAndAllergies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "selfie_key",
                schema: "onboarding",
                table: "kyc_identities");

            migrationBuilder.DropColumn(
                name: "allergies",
                schema: "scheduling",
                table: "client_technical_notes");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "selfie_key",
                schema: "onboarding",
                table: "kyc_identities",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "allergies",
                schema: "scheduling",
                table: "client_technical_notes",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);
        }
    }
}
