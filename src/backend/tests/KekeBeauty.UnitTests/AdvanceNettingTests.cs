using FluentAssertions;
using KekeBeauty.Infrastructure.Billing;
using KekeBeauty.Modules.Billing.Domain;

namespace KekeBeauty.UnitTests;

public sealed class AdvanceNettingTests
{
    private static readonly DateTimeOffset Day = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private sealed record Advance(string Name, decimal Amount, DateTimeOffset CreatedAt, PayoutStatus Status, Guid? SettledAgainstPayoutId);

    private sealed record Credit(string Name, decimal Amount, Guid? ConsumedByPayoutId);

    private static readonly Guid FirstTransfer = Guid.NewGuid();
    private static readonly Guid SecondTransfer = Guid.NewGuid();

    /// <summary>Three advances, all confirmed (Succeeded) and not yet netted.</summary>
    private static List<Advance> Confirmed() =>
    [
        new("A1", 1000, Day, PayoutStatus.Succeeded, null),
        new("A2", 2000, Day.AddDays(1), PayoutStatus.Succeeded, null),
        new("A3", 3000, Day.AddDays(2), PayoutStatus.Succeeded, null),
    ];

    private static Settlement<Advance, Credit> Plan(List<Advance> advances, decimal gross, List<Credit> credits) =>
        AdvanceNetting.Settle(gross, advances.OrderBy(a => a.CreatedAt), a => a.Status, a => a.Amount, a => a.SettledAgainstPayoutId,
            credits, c => c.Amount, c => c.ConsumedByPayoutId);

    /// <summary>Links the advances one transfer nets from the gross, as the establishment payout does (oldest first, confirmed and open ones only).</summary>
    private static List<Advance> Net(List<Advance> advances, decimal gross, Guid transferId)
    {
        var netted = Plan(advances, gross, []).Netted.Select(a => a.Name).ToHashSet();
        return advances.Select(a => netted.Contains(a.Name) ? a with { SettledAgainstPayoutId = transferId } : a).ToList();
    }

    /// <summary>What a refused establishment transfer does to its advances: only the ones linked to it are released.</summary>
    private static List<Advance> Refuse(List<Advance> advances, Guid transferId)
    {
        var released = AdvanceNetting.ToRelease(advances, a => a.SettledAgainstPayoutId, transferId).Select(a => a.Name).ToHashSet();
        return advances.Select(a => released.Contains(a.Name) ? a with { SettledAgainstPayoutId = null } : a).ToList();
    }

    [Fact]
    public void A_failed_transfer_releases_exactly_the_advances_it_netted()
    {
        // Arrange: a gross of 3 500 nets A1 (1 000) and A2 (2 000); A3 (3 000) does not fit in what remains.
        var advances = Net(Confirmed(), 3500, FirstTransfer);

        // Act
        var afterRefusal = Refuse(advances, FirstTransfer);

        // Assert: the refused transfer's advances are open again, and A3 was never linked.
        afterRefusal.Single(a => a.Name == "A1").SettledAgainstPayoutId.Should().BeNull();
        afterRefusal.Single(a => a.Name == "A2").SettledAgainstPayoutId.Should().BeNull();
        afterRefusal.Single(a => a.Name == "A3").SettledAgainstPayoutId.Should().BeNull();

        // Assert: a refusal of another transfer releases nothing of this one.
        var unrelated = Refuse(advances, SecondTransfer);
        unrelated.Single(a => a.Name == "A1").SettledAgainstPayoutId.Should().Be(FirstTransfer);
        unrelated.Single(a => a.Name == "A2").SettledAgainstPayoutId.Should().Be(FirstTransfer);
    }

    [Fact]
    public void A_succeeded_transfer_keeps_its_advances_consumed()
    {
        // Arrange: the first transfer nets A1 and A2 and succeeds, so nothing is refused.
        var advances = Net(Confirmed(), 3500, FirstTransfer);

        // Act: a later transfer with a large gross can only net what is still open.
        var later = Net(advances, 100_000, SecondTransfer);

        // Assert: A1 and A2 stay linked to the transfer that consumed them.
        later.Single(a => a.Name == "A1").SettledAgainstPayoutId.Should().Be(FirstTransfer);
        later.Single(a => a.Name == "A2").SettledAgainstPayoutId.Should().Be(FirstTransfer);
        later.Single(a => a.Name == "A3").SettledAgainstPayoutId.Should().Be(SecondTransfer);
    }

    [Fact]
    public void An_advance_is_never_netted_twice()
    {
        // Arrange: A1 and A2 are already consumed by the first transfer.
        var advances = Net(Confirmed(), 3500, FirstTransfer);

        // Act: even with a gross that could absorb everything, the consumed advances are not candidates again.
        var candidates = AdvanceNetting.ToNet(100_000, advances, a => a.Status, a => a.Amount, a => a.SettledAgainstPayoutId).Select(a => a.Name).ToList();

        // Assert
        candidates.Should().Equal("A3");
    }

    [Fact]
    public void A_refused_transfer_releases_advances_that_can_then_be_netted_again()
    {
        // Arrange: the first transfer is refused, so its advances come back.
        var advances = Refuse(Net(Confirmed(), 3500, FirstTransfer), FirstTransfer);

        // Act
        var again = Net(advances, 10_000, SecondTransfer);

        // Assert: all three advances are netted by the second transfer, once each.
        again.Should().OnlyContain(a => a.SettledAgainstPayoutId == SecondTransfer);
    }

    [Fact]
    public void A_pending_advance_is_not_netted()
    {
        // Arrange: A1 is confirmed; P1 is still in flight at the operator.
        var advances = new List<Advance>
        {
            new("A1", 1000, Day, PayoutStatus.Succeeded, null),
            new("P1", 2000, Day.AddDays(1), PayoutStatus.Pending, null),
        };

        // Act
        var plan = Plan(advances, 100_000, []);

        // Assert: only the confirmed one is netted, and the pending one does not reduce the amount transferred.
        plan.Netted.Select(a => a.Name).Should().Equal("A1");
        plan.Amount.Should().Be(99_000);
    }

    [Fact]
    public void A_succeeded_advance_is_netted_once()
    {
        // Arrange: a confirmed advance of 1 000 on a gross of 5 000.
        var advances = new List<Advance> { new("A1", 1000, Day, PayoutStatus.Succeeded, null) };
        var first = Plan(advances, 5000, []);
        first.Netted.Select(a => a.Name).Should().Equal("A1");
        first.Amount.Should().Be(4000);

        // Act: the payout links it; the next payout on the same gross finds nothing left to net.
        var linked = Net(advances, 5000, FirstTransfer);
        var second = Plan(linked, 5000, []);

        // Assert
        second.Netted.Should().BeEmpty();
        second.Amount.Should().Be(5000);
    }

    [Fact]
    public void The_balance_equals_the_transfer_amount()
    {
        // Arrange: a gross of 10 000, one confirmed advance (2 000), one pending (3 000), one unconsumed credit (500).
        var advances = new List<Advance>
        {
            new("A1", 2000, Day, PayoutStatus.Succeeded, null),
            new("P1", 3000, Day.AddDays(1), PayoutStatus.Pending, null),
        };
        var credits = new List<Credit> { new("C1", 500, null) };

        // Act: the balance shown and the transfer both come from the same settlement of the same state.
        var balance = Plan(advances, 10_000, credits).Amount;
        var transfer = Plan(advances, 10_000, credits).Amount;

        // Assert
        balance.Should().Be(transfer);
        transfer.Should().Be(8500, "10 000 minus the confirmed 2 000, plus the 500 credit; the pending 3 000 is not deducted");
    }

    [Fact]
    public void A_refused_netted_advance_owes_exactly_one_credit()
    {
        // The debit stuck: the advance was netted by a succeeded payout, then the operator refused the advance.
        AdvanceNetting.CreditOwed(PayoutStatus.Failed, FirstTransfer, PayoutStatus.Succeeded, alreadyCredited: false).Should().BeTrue();

        // Once recorded, the same refusal owes nothing more.
        AdvanceNetting.CreditOwed(PayoutStatus.Failed, FirstTransfer, PayoutStatus.Succeeded, alreadyCredited: true).Should().BeFalse();

        // No debit stuck (the payout is still in flight, or failed, or never netted it): nothing is owed.
        AdvanceNetting.CreditOwed(PayoutStatus.Failed, FirstTransfer, PayoutStatus.Pending, alreadyCredited: false).Should().BeFalse();
        AdvanceNetting.CreditOwed(PayoutStatus.Failed, FirstTransfer, PayoutStatus.Failed, alreadyCredited: false).Should().BeFalse();
        AdvanceNetting.CreditOwed(PayoutStatus.Failed, null, null, alreadyCredited: false).Should().BeFalse();

        // An advance that is not refused owes nothing.
        AdvanceNetting.CreditOwed(PayoutStatus.Succeeded, FirstTransfer, PayoutStatus.Succeeded, alreadyCredited: false).Should().BeFalse();
    }

    [Fact]
    public void A_credit_is_applied_once_on_the_next_payout_then_consumed()
    {
        // Arrange: one unconsumed credit of 3 000 owed to the establishment.
        var credits = new List<Credit> { new("C1", 3000, null) };

        // Act 1: the next payout pays it (on a gross of 5 000, that is 8 000).
        var first = Plan([], 5000, credits);

        // Assert 1: applied, and the amount includes it.
        first.Applied.Should().ContainSingle(c => c.Name == "C1");
        first.Amount.Should().Be(8000);

        // The payout marks it consumed, as PayCoreAsync does in the same transaction.
        var consumed = credits.Select(c => c with { ConsumedByPayoutId = FirstTransfer }).ToList();

        // Act 2: a second run on the same gross.
        var second = Plan([], 5000, consumed);

        // Assert 2: not applied again.
        second.Applied.Should().BeEmpty();
        second.Amount.Should().Be(5000);

        // A refused payout gives it back (ReleaseAsync un-consumes it), so the next payout pays it once more.
        var released = consumed.Select(c => c with { ConsumedByPayoutId = null }).ToList();
        Plan([], 5000, released).Applied.Should().ContainSingle();
    }
}
