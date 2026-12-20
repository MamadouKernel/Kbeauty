using FluentAssertions;
using KekeBeauty.Infrastructure.Billing;
using KekeBeauty.Infrastructure.Scheduling;
using KekeBeauty.Modules.Billing.Domain;

namespace KekeBeauty.UnitTests;

public sealed class PayoutRulesTests
{
    private static readonly DateTimeOffset Failure = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Retention = TimeSpan.FromHours(48);
    private static readonly TimeZoneInfo Abidjan = AppointmentWorkflow.ZoneOf(PayoutRules.TimeZoneId);

    private static PayoutAttempt Failed(DateTimeOffset at) => new(PayoutStatus.Failed, at);

    private static PayoutAttempt Succeeded(DateTimeOffset at) => new(PayoutStatus.Succeeded, at);

    [Fact]
    public void Options_carry_the_agreed_defaults()
    {
        var options = new PayoutOptions();

        options.RunHour.Should().Be(9);
        options.MinimumAmount.Should().Be(5000);
        options.RetentionHours.Should().Be(168, "the default must cover the 7-day dispute window (AD-E1)");
        options.OperationsEmail.Should().BeEmpty("no production address is set in code");
    }

    [Fact]
    public void A_payment_is_payable_only_48_hours_after_the_appointment_ended()
    {
        PayoutRules.IsPayableAt(Failure, Failure.AddHours(47).AddMinutes(59), Retention).Should().BeFalse();
        PayoutRules.IsPayableAt(Failure, Failure.AddHours(48), Retention).Should().BeTrue();
    }

    [Fact]
    public void Automatic_policy_takes_the_retention_and_minimum_it_is_given()
    {
        var policy = PayoutRules.Automatic(minimum: 5000, retentionHours: 48, Failure);

        policy.EndedBefore.Should().Be(Failure.AddHours(-48));
        policy.Minimum.Should().Be(5000);
    }

    [Theory]
    [InlineData(4999.99, false)]
    [InlineData(5000, true)]
    [InlineData(12000, true)]
    public void Below_the_minimum_nothing_is_transferred(decimal amount, bool expected)
    {
        PayoutRules.MeetsMinimum(amount, 5000).Should().Be(expected);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 4)]
    [InlineData(3, 24)]
    public void Back_off_is_one_then_four_then_twenty_four_hours(int failures, int hours)
    {
        PayoutRules.DelayAfter(failures).Should().Be(TimeSpan.FromHours(hours));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(5)]
    public void There_is_no_wait_once_the_attempts_are_used_up(int failures)
    {
        PayoutRules.DelayAfter(failures).Should().BeNull();
    }

    [Fact]
    public void A_first_failure_is_retried_after_one_hour_and_not_before()
    {
        var history = new[] { Failed(Failure) };

        PayoutRules.IsDue(history, Failure.AddMinutes(59)).Should().BeFalse();
        PayoutRules.IsDue(history, Failure.AddHours(1)).Should().BeTrue();
    }

    [Fact]
    public void Each_retry_waits_for_its_own_back_off_from_the_latest_failure()
    {
        var history = new[] { Failed(Failure.AddHours(5)), Failed(Failure.AddHours(1)), Failed(Failure) };

        PayoutRules.TrailingFailures(history).Should().Be(3);
        PayoutRules.IsDue(history, Failure.AddHours(5).AddHours(23)).Should().BeFalse("the third failure waits 24 hours");
        PayoutRules.IsDue(history, Failure.AddHours(5).AddHours(24)).Should().BeTrue();
    }

    [Fact]
    public void After_the_fourth_failed_attempt_nothing_is_retried_automatically()
    {
        var history = new[] { Failed(Failure.AddDays(3)), Failed(Failure.AddDays(2)), Failed(Failure.AddDays(1)), Failed(Failure) };

        PayoutRules.TrailingFailures(history).Should().Be(PayoutRules.MaxAttempts);
        PayoutRules.IsDue(history, Failure.AddYears(1)).Should().BeFalse("the attempt limit is reached: operations take over");
    }

    [Fact]
    public void A_success_ends_the_failure_chain_so_the_next_run_is_not_held_back()
    {
        var history = new[] { Succeeded(Failure.AddHours(2)), Failed(Failure.AddHours(1)), Failed(Failure) };

        PayoutRules.TrailingFailures(history).Should().Be(0);
        PayoutRules.IsDue(history, Failure.AddHours(2)).Should().BeTrue();
    }

    [Fact]
    public void A_transfer_still_pending_at_the_operator_blocks_a_new_attempt()
    {
        var history = new[] { new PayoutAttempt(PayoutStatus.Pending, Failure) };

        PayoutRules.IsDue(history, Failure.AddDays(1)).Should().BeFalse();
    }

    [Fact]
    public void A_refund_goes_straight_back_when_operator_and_phone_are_known_and_waits_when_only_the_phone_is_missing()
    {
        PayoutRules.RefundRouteFor(hasOperator: true, hasPhone: true).Should().Be(RefundRoute.Transfer);
        PayoutRules.RefundRouteFor(hasOperator: true, hasPhone: false).Should().Be(RefundRoute.RetryLater);
        PayoutRules.RefundRouteFor(hasOperator: false, hasPhone: true).Should().Be(RefundRoute.ManualOnly, "a card is refunded by an admin");
    }

    [Fact]
    public void The_daily_run_fires_once_a_day_from_nine_in_abidjan_time()
    {
        // Abidjan is UTC all year round.
        PayoutRules.ShouldRunDaily(new DateTimeOffset(2026, 12, 20, 8, 59, 0, TimeSpan.Zero), 9, null, Abidjan).Should().BeFalse();
        PayoutRules.ShouldRunDaily(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero), 9, null, Abidjan).Should().BeTrue();
    }

    [Fact]
    public void A_second_tick_on_the_same_day_does_not_run_the_payouts_again()
    {
        var sameDay = new DateOnly(2026, 12, 20);

        PayoutRules.ShouldRunDaily(new DateTimeOffset(2026, 12, 20, 9, 10, 0, TimeSpan.Zero), 9, sameDay, Abidjan).Should().BeFalse();
        PayoutRules.ShouldRunDaily(new DateTimeOffset(2026, 12, 20, 23, 50, 0, TimeSpan.Zero), 9, sameDay, Abidjan).Should().BeFalse();
        PayoutRules.ShouldRunDaily(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero), 9, sameDay, Abidjan).Should().BeTrue();
    }
}
