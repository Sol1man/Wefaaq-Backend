using Microsoft.EntityFrameworkCore;
using Wefaaq.Dal;
using Wefaaq.Dal.Entities;

namespace Wefaaq.Tests.Balances;

/// <summary>
/// The save path of <see cref="WefaaqContext"/> against a real SQL Server (LocalDB): balances
/// follow the client operations whatever is saved, and parallel saves don't lose updates.
/// Needs SQL Server LocalDB (installed with Visual Studio); each run uses a throwaway database.
/// </summary>
public class ClientBalanceSyncTests : IAsyncLifetime
{
    private readonly string _connectionString =
        $@"Server=(localdb)\MSSQLLocalDB;Database=WefaaqBalanceTests_{Guid.NewGuid():N};" +
        "Trusted_Connection=True;TrustServerCertificate=True;";

    private int _userId;

    private WefaaqContext NewContext() =>
        new(new DbContextOptionsBuilder<WefaaqContext>()
            // Same retrying strategy as the API, so the transaction path is the production one.
            .UseSqlServer(_connectionString, sql => sql.EnableRetryOnFailure())
            .Options);

    public async Task InitializeAsync()
    {
        await using var db = NewContext();
        await db.Database.EnsureCreatedAsync();

        var user = new User { FirebaseUid = "balance-tests", Email = "balance-tests@example.com", RoleId = 2 };
        db.Users.Add(user);
        await db.SaveChangesAsync();
        _userId = user.Id;
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        await db.Database.EnsureDeletedAsync();
    }

    private ClientOperation Operation(OperationKind kind, decimal price, OperationTargetType target,
        Guid? client = null, Guid? branch = null, Guid? org = null) => new()
    {
        Id = Guid.NewGuid(),
        Kind = kind,
        Type = kind == OperationKind.Service ? OperationType.Other : null,
        TargetType = target,
        Price = price,
        ClientId = client,
        ClientBranchId = branch,
        OrganizationId = org,
        ExternalPersonName = target == OperationTargetType.ExternalPerson ? "Walk-in" : null,
        PerformedByUserId = _userId,
    };

    private async Task<(decimal Client, decimal Branch)> StoredBalances(Guid clientId, Guid branchId)
    {
        await using var db = NewContext();
        var client = await db.Clients.AsNoTracking().SingleAsync(c => c.Id == clientId);
        var branch = await db.ClientBranches.AsNoTracking().SingleAsync(b => b.Id == branchId);
        return (client.Balance, branch.Balance);
    }

    [Fact]
    public async Task EverySave_KeepsBalancesEqualToTheOperations()
    {
        await using var db = NewContext();

        // Balances typed into the form are not kept.
        var client = new Client { Id = Guid.NewGuid(), Name = "Client", Email = "client@example.com", Balance = 999 };
        var branch = new ClientBranch { Id = Guid.NewGuid(), Name = "Branch", ParentClientId = client.Id, Balance = 777 };
        var clientOrg = new Organization { Id = Guid.NewGuid(), Name = "Client org", ClientId = client.Id };
        var branchOrg = new Organization { Id = Guid.NewGuid(), Name = "Branch org", ClientBranchId = branch.Id };
        db.AddRange(client, branch, clientOrg, branchOrg);
        await db.SaveChangesAsync();

        Assert.Equal(0m, client.Balance);
        Assert.Equal((0m, 0m), await StoredBalances(client.Id, branch.Id));

        var service = Operation(OperationKind.Service, 100, OperationTargetType.Client, client: client.Id);
        var branchPayment = Operation(OperationKind.Payment, 30, OperationTargetType.ClientBranch, branch: branch.Id);
        db.ClientOperations.AddRange(
            service,
            branchPayment,
            Operation(OperationKind.Service, 50, OperationTargetType.Organization, org: branchOrg.Id),
            Operation(OperationKind.Service, 20, OperationTargetType.Organization, org: clientOrg.Id),
            Operation(OperationKind.Service, 1000, OperationTargetType.ExternalPerson));
        await db.SaveChangesAsync();

        // Client: -100 + 30 - 50 - 20. Branch: +30 - 50. The tracked entities show it too.
        Assert.Equal((-140m, -20m), await StoredBalances(client.Id, branch.Id));
        Assert.Equal(-140m, client.Balance);
        Assert.Equal(-20m, branch.Balance);

        // Price edit.
        service.Price = 60;
        await db.SaveChangesAsync();
        Assert.Equal((-100m, -20m), await StoredBalances(client.Id, branch.Id));

        // A deleted organization's records leave the list on the operations page, and the balance.
        branchOrg.IsDeleted = true;
        await db.SaveChangesAsync();
        Assert.Equal((-50m, 30m), await StoredBalances(client.Id, branch.Id));

        // Writing a balance by hand doesn't stick.
        client.Balance = 12345;
        await db.SaveChangesAsync();
        Assert.Equal((-50m, 30m), await StoredBalances(client.Id, branch.Id));
        Assert.Equal(-50m, client.Balance);

        // Deleting a record.
        branchPayment.IsDeleted = true;
        await db.SaveChangesAsync();
        Assert.Equal((-80m, 0m), await StoredBalances(client.Id, branch.Id));
    }

    [Fact]
    public async Task SyncClientBalances_RepairsBalancesWrittenOutsideTheApi()
    {
        var clientId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        await using (var db = NewContext())
        {
            db.Add(new Client { Id = clientId, Name = "Client", Email = "stale@example.com" });
            db.Add(new ClientBranch { Id = branchId, Name = "Branch", ParentClientId = clientId });
            db.Add(Operation(OperationKind.Service, 70, OperationTargetType.Client, client: clientId));
            await db.SaveChangesAsync();

            // Like the balances written before they were derived: bypasses SaveChanges.
            await db.Clients.Where(c => c.Id == clientId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Balance, 500m));
        }

        await using (var db = NewContext())
        {
            var changes = await db.SyncClientBalancesAsync();

            var change = Assert.Single(changes);
            Assert.Equal(("Client", clientId, 500m, -70m), (change.Target, change.Id, change.OldBalance, change.NewBalance));
            Assert.Empty(await db.SyncClientBalancesAsync());
        }

        Assert.Equal((-70m, 0m), await StoredBalances(clientId, branchId));
    }

    [Fact]
    public async Task ParallelDeletes_LoseNoUpdates()
    {
        var clientId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        List<Guid> operationIds;
        await using (var db = NewContext())
        {
            db.Add(new Client { Id = clientId, Name = "Client", Email = "parallel@example.com" });
            db.Add(new ClientBranch { Id = branchId, Name = "Branch", ParentClientId = clientId });
            var operations = Enumerable.Range(0, 20)
                .Select(_ => Operation(OperationKind.Service, 10, OperationTargetType.Client, client: clientId))
                .ToList();
            db.ClientOperations.AddRange(operations);
            await db.SaveChangesAsync();
            operationIds = operations.Select(o => o.Id).ToList();
        }

        Assert.Equal((-200m, 0m), await StoredBalances(clientId, branchId));

        // Like the bulk delete on the operations page: one request per record, all at once.
        await Task.WhenAll(operationIds.Select(async id =>
        {
            await using var db = NewContext();
            var op = await db.ClientOperations.SingleAsync(o => o.Id == id);
            op.IsDeleted = true;
            op.DeletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }));

        Assert.Equal((0m, 0m), await StoredBalances(clientId, branchId));
    }
}
