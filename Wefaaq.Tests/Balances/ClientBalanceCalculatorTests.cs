using Wefaaq.Dal.Balances;
using Wefaaq.Dal.Entities;
using static Wefaaq.Dal.Balances.ClientBalanceCalculator;

namespace Wefaaq.Tests.Balances;

/// <summary>
/// A balance must equal the net the Client Operations page shows for that client / branch.
/// </summary>
public class ClientBalanceCalculatorTests
{
    private static readonly Guid Client = Guid.NewGuid();
    private static readonly Guid OtherClient = Guid.NewGuid();
    private static readonly Guid Branch = Guid.NewGuid();
    private static readonly Guid ClientOrg = Guid.NewGuid();
    private static readonly Guid BranchOrg = Guid.NewGuid();

    private static readonly BranchRow[] Branches = [new(Branch, Client)];
    private static readonly OrganizationRow[] Organizations =
    [
        new(ClientOrg, Client, null),
        new(BranchOrg, null, Branch),
    ];

    private static OperationRow Service(decimal? price, Guid? client = null, Guid? branch = null, Guid? org = null) =>
        new(OperationKind.Service, price, client, branch, org);

    private static OperationRow Payment(decimal price, Guid? client = null, Guid? branch = null, Guid? org = null) =>
        new(OperationKind.Payment, price, client, branch, org);

    private static Result Compute(params OperationRow[] operations) =>
        ClientBalanceCalculator.Compute([Client, OtherClient], Branches, Organizations, operations);

    [Fact]
    public void ClientRecords_ArePaymentsMinusServices()
    {
        var result = Compute(Service(100, client: Client), Payment(30, client: Client), Service(null, client: Client));

        Assert.Equal(-70m, result.ClientBalances[Client]);
        Assert.Equal(0m, result.ClientBalances[OtherClient]);
    }

    [Fact]
    public void BranchRecords_CountForTheBranchAndItsClient()
    {
        var result = Compute(Service(50, branch: Branch));

        Assert.Equal(-50m, result.BranchBalances[Branch]);
        Assert.Equal(-50m, result.ClientBalances[Client]);
    }

    [Fact]
    public void OrganizationRecords_CountForTheOrganizationsOwner()
    {
        var result = Compute(Service(20, org: ClientOrg), Payment(5, org: BranchOrg));

        Assert.Equal(-15m, result.ClientBalances[Client]);
        Assert.Equal(5m, result.BranchBalances[Branch]);
    }

    [Fact]
    public void RecordsOfDeletedBranchesAndOrganizations_DropOut()
    {
        var deletedBranch = Guid.NewGuid();
        var deletedOrg = Guid.NewGuid();
        var orgOfDeletedBranch = Guid.NewGuid();

        var result = ClientBalanceCalculator.Compute(
            [Client],
            Branches,
            [.. Organizations, new OrganizationRow(orgOfDeletedBranch, null, deletedBranch)],
            [Service(10, branch: deletedBranch), Service(20, org: deletedOrg), Service(40, org: orgOfDeletedBranch)]);

        Assert.Equal(0m, result.ClientBalances[Client]);
        Assert.Equal(0m, result.BranchBalances[Branch]);
    }

    [Fact]
    public void ExternalPersonRecords_TouchNoBalance()
    {
        var result = Compute(Service(1000));

        Assert.All(result.ClientBalances.Values, b => Assert.Equal(0m, b));
        Assert.All(result.BranchBalances.Values, b => Assert.Equal(0m, b));
    }

    [Fact]
    public void ARecordLinkedTwiceToTheSameClient_CountsOnce()
    {
        var result = Compute(Service(25, client: Client, org: ClientOrg));

        Assert.Equal(-25m, result.ClientBalances[Client]);
    }
}
