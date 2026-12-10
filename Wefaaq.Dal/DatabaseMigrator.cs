using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Wefaaq.Dal;

/// <summary>
/// Brings the database schema up to date when the API starts — in every environment,
/// production included. Deploying is all it takes: new EF migrations apply themselves,
/// with no hand-run SQL scripts.
///
/// Before migrating it repairs production's migration history once (see
/// <see cref="LegacyMigrationHistory"/>); on every other database that step is a no-op.
/// </summary>
public static class DatabaseMigrator
{
    public static void Migrate(WefaaqContext db, ILogger logger)
    {
        // Server and database name only — never the credentials.
        var connection = db.Database.GetDbConnection();
        logger.LogInformation(
            "[Migrations] Target database: {DataSource} / {Database}", connection.DataSource, connection.Database);

        LegacyMigrationHistory.Repair(db, logger);

        var pending = db.Database.GetPendingMigrations().ToList();
        if (pending.Count == 0)
        {
            logger.LogInformation("[Migrations] Database is up to date — nothing to apply");
            return;
        }

        logger.LogInformation(
            "[Migrations] Applying {Count} pending migration(s): {Migrations}",
            pending.Count, string.Join(", ", pending));

        // Each migration runs in its own transaction: if one fails, it rolls back and the
        // exception propagates (the caller decides whether the app may still start).
        db.Database.Migrate();

        logger.LogInformation("[Migrations] Applied {Count} migration(s) — database is up to date", pending.Count);
    }
}

/// <summary>
/// One-time repair of production's <c>__EFMigrationsHistory</c>.
///
/// Production predates migration tracking and was then migrated with hand-written SQL
/// scripts, which left its history out of step with the code even though its schema is
/// complete:
/// <list type="bullet">
/// <item>the first three migrations were never recorded, and</item>
/// <item><c>AddNameToRecordsAndLicenses</c> was recorded under a different id
/// (<see cref="MisnamedNamesMigrationId"/>).</item>
/// </list>
/// Left alone, EF would re-run those migrations and fail ("There is already an object
/// named 'Clients'"). This records them as applied and drops the misnamed row.
///
/// It only acts on a database that has already recorded <see cref="AnchorMigrationId"/>
/// (so it was built past these migrations) and whose tables/columns exist. A fresh database
/// (no history yet) and a database with a complete history (every dev database) are left
/// untouched, so running it on every startup is safe.
/// </summary>
public static class LegacyMigrationHistory
{
    /// <summary>Recorded in production, and only possible once the early schema exists.</summary>
    public const string AnchorMigrationId = "20260114130941_AddExternalWorkersUsernamesAndBranches";

    /// <summary>Applied in production before the history was tracked — never recorded.</summary>
    public static readonly string[] UnrecordedEarlyMigrationIds =
    {
        "20251006161258_InitialCreate",
        "20251010192544_UpdateClientOrganizationRelationship",
        "20251123225029_add-user",
    };

    /// <summary>Applied in production by a hand-written script, recorded under the wrong id.</summary>
    public const string NamesMigrationId = "20260325210815_AddNameToRecordsAndLicenses";

    /// <summary>The wrong id that script recorded. Matches no migration in the code.</summary>
    public const string MisnamedNamesMigrationId = "20260401000000_AddNameFieldsToRecordsAndLicenses";

    private const string ProductVersion = "8.0.0";

    public static void Repair(WefaaqContext db, ILogger logger)
    {
        var applied = db.Database.GetAppliedMigrations().ToHashSet();

        if (!applied.Contains(AnchorMigrationId))
        {
            return; // fresh database, or one this repair doesn't apply to
        }

        var needsRepair =
            UnrecordedEarlyMigrationIds.Any(id => !applied.Contains(id))
            || !applied.Contains(NamesMigrationId)
            || applied.Contains(MisnamedNamesMigrationId);

        if (!needsRepair)
        {
            return; // history already complete — every database after the first repair
        }

        logger.LogWarning("[Migrations] Repairing migration history recorded by the old SQL scripts");

        // One batch, one transaction. Every insert re-checks that the schema really exists
        // and that the row is still missing, so the batch is safe to run more than once.
        // (Constant ids only — no user input reaches this SQL.)
        var earlyValues = string.Join(", ", UnrecordedEarlyMigrationIds.Select(id => $"(N'{id}')"));
        var sql = $@"
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID(N'[Clients]') IS NOT NULL
   AND OBJECT_ID(N'[Organizations]') IS NOT NULL
   AND OBJECT_ID(N'[Users]') IS NOT NULL
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    SELECT v.[MigrationId], N'{ProductVersion}'
    FROM (VALUES {earlyValues}) AS v([MigrationId])
    WHERE NOT EXISTS (SELECT 1 FROM [__EFMigrationsHistory] h WHERE h.[MigrationId] = v.[MigrationId]);
END;

IF COL_LENGTH(N'OrganizationRecords', N'Name') IS NOT NULL
   AND COL_LENGTH(N'OrganizationLicenses', N'Name') IS NOT NULL
   AND NOT EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'{NamesMigrationId}')
BEGIN
    INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'{NamesMigrationId}', N'{ProductVersion}');
END;

DELETE FROM [__EFMigrationsHistory] WHERE [MigrationId] = N'{MisnamedNamesMigrationId}';

COMMIT TRANSACTION;";

        db.Database.ExecuteSqlRaw(sql);

        var after = db.Database.GetAppliedMigrations().ToHashSet();
        var added = after.Except(applied).OrderBy(id => id).ToList();
        var removed = applied.Except(after).OrderBy(id => id).ToList();

        logger.LogWarning(
            "[Migrations] Migration history repaired. Recorded as applied: {Added}. Removed: {Removed}",
            added.Count > 0 ? string.Join(", ", added) : "(none)",
            removed.Count > 0 ? string.Join(", ", removed) : "(none)");
    }
}
