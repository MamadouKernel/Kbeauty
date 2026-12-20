using FluentAssertions;
using KekeBeauty.Infrastructure.Admin;
using KekeBeauty.Infrastructure.Billing;
using KekeBeauty.Modules.Billing.Domain;

namespace KekeBeauty.UnitTests;

public sealed class PayoutApprovalTests
{
    [Theory]
    [InlineData(499999, false)]
    [InlineData(500000, true)]
    [InlineData(500001, true)]
    public void A_payout_at_or_above_the_threshold_requires_approval(decimal amount, bool required)
    {
        PayoutApprovalRules.RequiresApproval(amount, 500000).Should().Be(required);
    }

    [Fact]
    public void A_zero_threshold_makes_every_payout_need_approval_but_an_empty_payout_never_does()
    {
        PayoutApprovalRules.RequiresApproval(1, 0).Should().BeTrue();
        PayoutApprovalRules.RequiresApproval(0, 0).Should().BeFalse();
    }

    [Fact]
    public void The_requester_can_never_approve_their_own_request()
    {
        var admin = Guid.NewGuid();

        PayoutApprovalRules.CanApprove(PayoutApprovalStatus.Pending, admin, admin).Should().Be(PayoutApprovalErrors.SelfApproval);
    }

    [Fact]
    public void Another_admin_can_approve_only_a_pending_request()
    {
        PayoutApprovalRules.CanApprove(PayoutApprovalStatus.Pending, Guid.NewGuid(), Guid.NewGuid()).Should().BeNull();
        PayoutApprovalRules.CanApprove(PayoutApprovalStatus.Approved, Guid.NewGuid(), Guid.NewGuid()).Should().Be(AdminErrors.InvalidTransition);
        PayoutApprovalRules.CanApprove(PayoutApprovalStatus.Rejected, Guid.NewGuid(), Guid.NewGuid()).Should().Be(AdminErrors.InvalidTransition);
    }

    [Fact]
    public void The_default_threshold_is_500000_XOF_when_nothing_is_configured()
    {
        new PayoutOptions().ApprovalThreshold.Should().Be(500000);
    }
}
