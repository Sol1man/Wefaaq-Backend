using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Wefaaq.Dal.Migrations
{
    /// <summary>
    /// Smoke test for automatic migrations on deploy. Changes nothing the app uses: it
    /// creates a throwaway table and drops it again, which proves the database login may
    /// change the schema, and leaves only its row in __EFMigrationsHistory as evidence
    /// that the deploy migrated the database by itself.
    /// </summary>
    /// <inheritdoc />
    public partial class TestDummyMigration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "CREATE TABLE [__MigrationSmokeTest] ([Id] INT NOT NULL); " +
                "DROP TABLE [__MigrationSmokeTest];");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing to undo — Up leaves no schema behind.
        }
    }
}
