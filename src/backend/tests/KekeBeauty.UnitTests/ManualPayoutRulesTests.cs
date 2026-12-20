using FluentAssertions;
using KekeBeauty.Infrastructure.Admin;
using KekeBeauty.Infrastructure.Billing;

namespace KekeBeauty.UnitTests;

public sealed class ManualPayoutRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly AdminContext SuperAdmin = new(Guid.NewGuid(), IsSuperAdmin: true, Ip: null);
    private static readonly AdminContext Admin = new(Guid.NewGuid(), IsSuperAdmin: false, Ip: null);

    [Fact]
    public void A_manual_run_inside_the_retention_window_leaves_the_payment_unpayable()
    {
        // Arrange: the appointment ended 47 h ago, the window is 48 h.
        var endedAt = Now.AddHours(-47);

        // Act
        var payable = PayoutRules.IsPayableAt(endedAt, Now, TimeSpan.FromHours(48));

        // Assert: the run holds it, and the reason says why.
        payable.Should().BeFalse();
        ManualPayoutRules.Code(HoldReason.RetentionWindow).Should().Be("retention_window");
        ManualPayoutRules.Describe(HoldReason.RetentionWindow, 48, 5000).Should().Contain("48 h");
    }

    [Fact]
    public void A_manual_run_below_the_minimum_holds_the_amount_with_its_reason()
    {
        // Arrange: 4 500 XOF owed, minimum 5 000.
        const decimal owed = 4500;

        // Act + Assert
        PayoutRules.MeetsMinimum(owed, 5000).Should().BeFalse();
        ManualPayoutRules.Code(HoldReason.BelowMinimum).Should().Be("below_minimum");
        ManualPayoutRules.Describe(HoldReason.BelowMinimum, 48, 5000).Should().Contain("5 000 XOF");
    }

    [Fact]
    public void Advances_already_paid_to_collaborators_are_netted_oldest_first_and_stop_at_the_first_one_too_big()
    {
        // 6 000 gross: 1 000 and 3 000 fit, the 5 000 does not (2 000 left).
        PayoutRules.NettedCount(6000, [1000, 3000, 5000]).Should().Be(2);
        PayoutRules.NettedCount(0, [1000]).Should().Be(0);
    }

    [Fact]
    public void An_open_dispute_is_never_overridable_even_when_forced()
    {
        ManualPayoutRules.IsOverridable(HoldReason.OpenDispute).Should().BeFalse();
        ManualPayoutRules.IsOverridable(HoldReason.RetentionWindow).Should().BeTrue();
        ManualPayoutRules.IsOverridable(HoldReason.BelowMinimum).Should().BeTrue();
        ManualPayoutRules.Code(HoldReason.OpenDispute).Should().Be("open_dispute");
    }

    [Fact]
    public void A_forced_run_by_a_non_SuperAdmin_is_refused_with_403()
    {
        var error = ManualPayoutRules.ValidateForce(Admin, new ManualRunInput(Force: true, Reason: "Paiement urgent"));

        error.Should().Be(ManualPayoutRules.ForceForbidden);
        error!.Code.Should().Be("admin.forbidden");
    }

    [Fact]
    public void A_forced_run_by_a_SuperAdmin_needs_a_reason_of_at_least_three_characters()
    {
        ManualPayoutRules.ValidateForce(SuperAdmin, new ManualRunInput(Force: true, Reason: null)).Should().Be(AdminErrors.ReasonRequired);
        ManualPayoutRules.ValidateForce(SuperAdmin, new ManualRunInput(Force: true, Reason: "ab")).Should().Be(AdminErrors.ReasonRequired);
        ManualPayoutRules.ValidateForce(SuperAdmin, new ManualRunInput(Force: true, Reason: "abc")).Should().BeNull();
    }

    [Fact]
    public void A_forced_run_by_a_SuperAdmin_with_a_reason_is_allowed()
    {
        var error = ManualPayoutRules.ValidateForce(SuperAdmin, new ManualRunInput(Force: true, Reason: "Virement attendu par le client"));

        error.Should().BeNull();
    }

    [Fact]
    public void A_normal_run_needs_no_reason_and_no_SuperAdmin()
    {
        ManualPayoutRules.ValidateForce(Admin, new ManualRunInput(Force: false, Reason: null)).Should().BeNull();
    }

    [Fact]
    public void The_system_actor_can_never_force()
    {
        ManualPayoutRules.ValidateForce(AdminContext.System, new ManualRunInput(Force: true, Reason: "auto")).Should().Be(ManualPayoutRules.ForceForbidden);
    }
}
