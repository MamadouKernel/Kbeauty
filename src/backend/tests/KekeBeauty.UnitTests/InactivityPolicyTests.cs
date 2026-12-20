using FluentAssertions;
using KekeBeauty.Modules.Identity.Application;
using KekeBeauty.Modules.Identity.Domain;

namespace KekeBeauty.UnitTests;

public sealed class InactivityPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    private static User Client(int idleDays, bool warned = false)
    {
        var last = Now.AddDays(-idleDays);
        var user = User.Register("client@example.com", "Awa", "Koné", AppRoles.Client, emailConfirmed: true, last);
        user.RecordActivity(last);
        if (warned)
        {
            user.MarkInactivityWarned(Now.AddDays(-1));
        }

        return user;
    }

    [Fact]
    public void Recent_client_is_left_alone()
    {
        InactivityPolicy.Decide(Client(idleDays: 10), Now, hasUpcomingAppointment: false).Should().Be(InactivityAction.None);
    }

    [Fact]
    public void Client_idle_for_80_days_gets_the_warning_once()
    {
        InactivityPolicy.Decide(Client(idleDays: 85), Now, hasUpcomingAppointment: false).Should().Be(InactivityAction.Warn);
        InactivityPolicy.Decide(Client(idleDays: 85, warned: true), Now, hasUpcomingAppointment: false).Should().Be(InactivityAction.None);
    }

    [Fact]
    public void Client_idle_for_90_days_is_deactivated()
    {
        InactivityPolicy.Decide(Client(idleDays: 91), Now, hasUpcomingAppointment: false).Should().Be(InactivityAction.Deactivate);
    }

    [Fact]
    public void Client_with_an_appointment_still_to_come_is_not_deactivated()
    {
        InactivityPolicy.Decide(Client(idleDays: 91), Now, hasUpcomingAppointment: true).Should().Be(InactivityAction.Warn);
        InactivityPolicy.Decide(Client(idleDays: 91, warned: true), Now, hasUpcomingAppointment: true).Should().Be(InactivityAction.None);
    }

    [Fact]
    public void Professionals_are_never_deactivated_for_inactivity()
    {
        var pro = User.Register("pro@example.com", "Koffi", "Yao", AppRoles.PartnerOwner, emailConfirmed: true, Now.AddDays(-400));

        InactivityPolicy.Decide(pro, Now, hasUpcomingAppointment: false).Should().Be(InactivityAction.None);
    }

    [Fact]
    public void Suspended_and_already_dormant_accounts_are_left_alone()
    {
        var suspended = Client(idleDays: 200);
        suspended.Suspend();
        var dormant = Client(idleDays: 200);
        dormant.MarkDormant();

        InactivityPolicy.Decide(suspended, Now, hasUpcomingAppointment: false).Should().Be(InactivityAction.None);
        InactivityPolicy.Decide(dormant, Now, hasUpcomingAppointment: false).Should().Be(InactivityAction.None);
    }

    [Fact]
    public void A_dormant_account_comes_back_on_its_next_activity()
    {
        var user = Client(idleDays: 200);
        user.MarkDormant();

        user.RecordActivity(Now);

        user.Status.Should().Be(UserStatus.Active);
        user.LastActivityAt.Should().Be(Now);
    }

    [Fact]
    public void Activity_is_recorded_at_most_once_a_day()
    {
        var user = Client(idleDays: 5);
        var earlier = user.LastActivityAt;

        user.RecordActivity(Now.AddDays(-5).AddHours(2));

        user.LastActivityAt.Should().Be(earlier);
    }
}
