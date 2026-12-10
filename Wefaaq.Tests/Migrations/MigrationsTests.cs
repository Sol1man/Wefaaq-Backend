using Microsoft.EntityFrameworkCore;
using Wefaaq.Dal;

namespace Wefaaq.Tests.Migrations;

/// <summary>
/// Production now applies migrations by itself on deploy, so a migration that doesn't match
/// the model would ship straight to the live database. These checks need no database.
/// </summary>
public class MigrationsTests
{
    private static WefaaqContext CreateContext() =>
        new(new DbContextOptionsBuilder<WefaaqContext>()
            // Never opened — the checks below only read the model and the migrations assembly.
            .UseSqlServer("Server=unused;Database=unused;")
            .Options);

    [Fact]
    public void Migrations_MatchTheModel()
    {
        using var db = CreateContext();

        Assert.False(
            db.Database.HasPendingModelChanges(),
            "The model has changes no migration covers. Add a migration (and update " +
            "WefaaqContextModelSnapshot.cs) before shipping — production migrates itself on deploy.");
    }

    [Fact]
    public void LegacyHistoryRepair_OnlyNamesRealMigrations()
    {
        using var db = CreateContext();
        var migrations = db.Database.GetMigrations().ToHashSet();

        Assert.Contains(LegacyMigrationHistory.AnchorMigrationId, migrations);
        Assert.Contains(LegacyMigrationHistory.NamesMigrationId, migrations);
        foreach (var id in LegacyMigrationHistory.UnrecordedEarlyMigrationIds)
        {
            Assert.Contains(id, migrations);
        }

        // The misnamed id must stay unknown to EF, or deleting it would un-apply a migration.
        Assert.DoesNotContain(LegacyMigrationHistory.MisnamedNamesMigrationId, migrations);
    }

    [Fact]
    public void MigrationIds_AreUnique()
    {
        using var db = CreateContext();
        var ids = db.Database.GetMigrations().ToList();

        Assert.Equal(ids.Count, ids.Distinct().Count());
    }
}
