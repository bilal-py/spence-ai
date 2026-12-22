using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SpenceAI.Infrastructure.Data.Migrations;

/// <inheritdoc />
public partial class _20261121151523_AiSetupDone : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "AiSetupDone",
            table: "Settings",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        // People upgrading who already use Spence have made their choice: don't show them the first-run setup.
        migrationBuilder.Sql(
            "UPDATE Settings SET AiSetupDone = 1 WHERE ProtectedApiKey IS NOT NULL OR EXISTS (SELECT 1 FROM Transactions);");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AiSetupDone",
            table: "Settings");
    }
}
