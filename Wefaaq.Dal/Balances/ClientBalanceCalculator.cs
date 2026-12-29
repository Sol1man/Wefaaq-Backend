using Wefaaq.Dal.Entities;

namespace Wefaaq.Dal.Balances;

/// <summary>
/// Derives client and branch balances (الرصيد) from client operations — the operations are the
/// source of truth, the stored Balance columns are only a copy of this result.
///
/// A balance is exactly the net of the records the Client Operations page lists for that target
/// (ClientOperationService.GetByClientAsync / GetByBranchAsync): client payments minus services.
/// <list type="bullet">
/// <item>Client: its own records, its branches' records, and the records of every organization
///   owned by the client or by one of its branches.</item>
/// <item>Branch: its own records and the records of the organizations it owns.</item>
/// </list>
/// Only live (not soft-deleted) rows may be passed in: a record whose branch or organization was
/// deleted drops out of the client's list on that page, so it drops out of the balance too.
/// </summary>
public static class ClientBalanceCalculator
{
    public readonly record struct OperationRow(
        OperationKind Kind, decimal? Price, Guid? ClientId, Guid? ClientBranchId, Guid? OrganizationId);

    public readonly record struct BranchRow(Guid Id, Guid ParentClientId);

    public readonly record struct OrganizationRow(Guid Id, Guid? ClientId, Guid? ClientBranchId);

    public sealed record Result(
        IReadOnlyDictionary<Guid, decimal> ClientBalances,
        IReadOnlyDictionary<Guid, decimal> BranchBalances);

    /// <summary>Signed effect of one record: a payment credits (+), a service debits (−).</summary>
    public static decimal Effect(OperationKind kind, decimal? price)
    {
        var amount = price ?? 0m;
        return kind == OperationKind.Payment ? amount : -amount;
    }

    /// <param name="clientIds">Live clients — every one gets a balance, 0 when it has no records.</param>
    /// <param name="branches">Live branches.</param>
    /// <param name="organizations">Live organizations.</param>
    /// <param name="operations">Live client operations.</param>
    public static Result Compute(
        IEnumerable<Guid> clientIds,
        IReadOnlyCollection<BranchRow> branches,
        IReadOnlyCollection<OrganizationRow> organizations,
        IEnumerable<OperationRow> operations)
    {
        var clientBalances = clientIds.Distinct().ToDictionary(id => id, _ => 0m);
        var branchBalances = branches.ToDictionary(b => b.Id, _ => 0m);
        var branchParent = branches.ToDictionary(b => b.Id, b => b.ParentClientId);
        var organizationsById = organizations.ToDictionary(o => o.Id);

        var clientTargets = new HashSet<Guid>();
        var branchTargets = new HashSet<Guid>();

        foreach (var op in operations)
        {
            var effect = Effect(op.Kind, op.Price);
            if (effect == 0m) continue;

            // A record is listed once per client / branch even when several links lead to it.
            clientTargets.Clear();
            branchTargets.Clear();

            if (op.ClientId is { } clientId)
            {
                clientTargets.Add(clientId);
            }

            if (op.ClientBranchId is { } branchId && branchParent.TryGetValue(branchId, out var branchOwner))
            {
                branchTargets.Add(branchId);
                clientTargets.Add(branchOwner);
            }

            if (op.OrganizationId is { } organizationId &&
                organizationsById.TryGetValue(organizationId, out var organization))
            {
                if (organization.ClientId is { } organizationClient)
                {
                    clientTargets.Add(organizationClient);
                }

                if (organization.ClientBranchId is { } organizationBranch &&
                    branchParent.TryGetValue(organizationBranch, out var organizationBranchOwner))
                {
                    branchTargets.Add(organizationBranch);
                    clientTargets.Add(organizationBranchOwner);
                }
            }

            foreach (var id in clientTargets)
            {
                if (clientBalances.ContainsKey(id)) clientBalances[id] += effect;
            }

            foreach (var id in branchTargets)
            {
                branchBalances[id] += effect;
            }
        }

        return new Result(clientBalances, branchBalances);
    }
}
