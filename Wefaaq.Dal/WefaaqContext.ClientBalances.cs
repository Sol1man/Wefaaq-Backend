using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Wefaaq.Dal.Balances;
using Wefaaq.Dal.Entities;

namespace Wefaaq.Dal;

/// <summary>
/// Client and branch balances (Client.Balance, ClientBranch.Balance) are derived data: they always
/// equal the net of the client operations, worked out by <see cref="ClientBalanceCalculator"/>.
/// Nothing sets them by hand — whenever a save touches a client, branch, organization or client
/// operation, every balance is recomputed from the operations inside the same transaction, and the
/// API re-syncs them on startup (<see cref="SyncClientBalancesAsync"/>).
///
/// Saves that touch balances are serialized with one SQL Server application lock, so parallel
/// requests (e.g. the bulk delete on the operations page) can't overwrite each other's result.
/// </summary>
public partial class WefaaqContext
{
    private const string BalanceLockSql = """
        DECLARE @result int;
        EXEC @result = sp_getapplock @Resource = N'Wefaaq.ClientBalances', @LockMode = N'Exclusive',
                                     @LockOwner = N'Transaction', @LockTimeout = 30000;
        IF @result < 0 THROW 50001, N'Timed out waiting for the client-balance lock.', 1;
        """;

    /// <summary>A stored balance the sync corrected.</summary>
    public sealed record BalanceChange(string Target, Guid Id, decimal OldBalance, decimal NewBalance);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        UpdateTimestamps();
        return TouchesClientBalances()
            ? SaveAndSyncBalancesAsync(acceptAllChangesOnSuccess, CancellationToken.None).GetAwaiter().GetResult()
            : base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        UpdateTimestamps();
        return TouchesClientBalances()
            ? SaveAndSyncBalancesAsync(acceptAllChangesOnSuccess, cancellationToken)
            : base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// Rewrites every stored balance that differs from the operations. Run on startup: it repairs
    /// balances written before they were derived, and anything changed outside the API.
    /// </summary>
    public Task<IReadOnlyList<BalanceChange>> SyncClientBalancesAsync(CancellationToken cancellationToken = default) =>
        InBalanceLockAsync(async () =>
        {
            var (_, changes) = await WriteDerivedBalancesAsync(cancellationToken);
            return changes;
        }, cancellationToken);

    private bool TouchesClientBalances() =>
        ChangeTracker.Entries().Any(e =>
            (e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted) &&
            (e.Entity is Client or ClientBranch or Organization or ClientOperation));

    private async Task<int> SaveAndSyncBalancesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken)
    {
        ClientBalanceCalculator.Result? balances = null;

        var saved = await InBalanceLockAsync(async () =>
        {
            // Keep the tracked changes pending until the transaction commits, so a retry after a
            // transient failure saves them again.
            var count = await base.SaveChangesAsync(false, cancellationToken);
            (balances, _) = await WriteDerivedBalancesAsync(cancellationToken);
            return count;
        }, cancellationToken);

        if (acceptAllChangesOnSuccess)
        {
            ChangeTracker.AcceptAllChanges();
            RefreshTrackedBalances(balances!);
        }

        return saved;
    }

    /// <summary>Runs <paramref name="work"/> in a transaction that holds the client-balance lock.</summary>
    private async Task<T> InBalanceLockAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        if (Database.CurrentTransaction != null)
        {
            // The caller owns the transaction; the lock is released when it ends.
            await LockClientBalancesAsync(cancellationToken);
            return await work();
        }

        var strategy = Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await Database.BeginTransactionAsync(cancellationToken);
            await LockClientBalancesAsync(cancellationToken);
            var result = await work();
            await transaction.CommitAsync(cancellationToken);
            return result;
        });
    }

    private Task LockClientBalancesAsync(CancellationToken cancellationToken) =>
        Database.IsSqlServer()
            ? Database.ExecuteSqlRawAsync(BalanceLockSql, cancellationToken)
            : Task.CompletedTask;

    /// <summary>Computes every balance from the operations and writes the ones that differ.</summary>
    private async Task<(ClientBalanceCalculator.Result Balances, IReadOnlyList<BalanceChange> Changes)>
        WriteDerivedBalancesAsync(CancellationToken cancellationToken)
    {
        // Global query filters keep these to live rows, matching what the operations page lists.
        var clients = await Clients.AsNoTracking()
            .Select(c => new { c.Id, c.Balance })
            .ToListAsync(cancellationToken);
        var branches = await ClientBranches.AsNoTracking()
            .Select(b => new { b.Id, b.ParentClientId, b.Balance })
            .ToListAsync(cancellationToken);
        var organizations = await Organizations.AsNoTracking()
            .Select(o => new ClientBalanceCalculator.OrganizationRow(o.Id, o.ClientId, o.ClientBranchId))
            .ToListAsync(cancellationToken);
        var operations = await ClientOperations.AsNoTracking()
            .Select(o => new ClientBalanceCalculator.OperationRow(o.Kind, o.Price, o.ClientId, o.ClientBranchId, o.OrganizationId))
            .ToListAsync(cancellationToken);

        var result = ClientBalanceCalculator.Compute(
            clients.Select(c => c.Id),
            branches.Select(b => new ClientBalanceCalculator.BranchRow(b.Id, b.ParentClientId)).ToList(),
            organizations,
            operations);

        var changes = new List<BalanceChange>();

        foreach (var client in clients)
        {
            var balance = result.ClientBalances[client.Id];
            if (balance == client.Balance) continue;

            await Clients.Where(c => c.Id == client.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Balance, balance), cancellationToken);
            changes.Add(new BalanceChange("Client", client.Id, client.Balance, balance));
        }

        foreach (var branch in branches)
        {
            var balance = result.BranchBalances[branch.Id];
            if (balance == branch.Balance) continue;

            await ClientBranches.Where(b => b.Id == branch.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(b => b.Balance, balance), cancellationToken);
            changes.Add(new BalanceChange("Branch", branch.Id, branch.Balance, balance));
        }

        return (result, changes);
    }

    /// <summary>
    /// The balances were written behind the change tracker; copy them onto the tracked entities so
    /// the response a service builds from them shows the derived balance, without marking them dirty.
    /// </summary>
    private void RefreshTrackedBalances(ClientBalanceCalculator.Result balances)
    {
        // Snapshot the entries first: setting a value updates the tracker's internal lists.
        foreach (var entry in ChangeTracker.Entries<Client>().ToList())
        {
            if (balances.ClientBalances.TryGetValue(entry.Entity.Id, out var balance))
                SetWithoutTracking(entry.Property(nameof(Client.Balance)), balance);
        }

        foreach (var entry in ChangeTracker.Entries<ClientBranch>().ToList())
        {
            if (balances.BranchBalances.TryGetValue(entry.Entity.Id, out var balance))
                SetWithoutTracking(entry.Property(nameof(ClientBranch.Balance)), balance);
        }
    }

    private static void SetWithoutTracking(PropertyEntry property, decimal value)
    {
        property.OriginalValue = value;
        property.CurrentValue = value;
        property.IsModified = false;
    }
}
