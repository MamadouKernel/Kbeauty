using FluentAssertions;
using KekeBeauty.Infrastructure.Scheduling;
using KekeBeauty.Modules.Scheduling.Domain;

namespace KekeBeauty.UnitTests;

public sealed class TeamInvitationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    private static TeamInvitation Pending() =>
        TeamInvitation.Create(Guid.NewGuid(), Guid.NewGuid(), "awa@example.com", "hash", Now, TeamInvitationService.Validity);

    [Fact]
    public void An_invitation_is_valid_for_seven_days_only()
    {
        var invitation = Pending();

        invitation.ExpiresAt.Should().Be(Now.AddDays(7));
        invitation.IsPending(Now.AddDays(6).AddHours(23)).Should().BeTrue();
        invitation.IsPending(Now.AddDays(7)).Should().BeFalse();
    }

    [Fact]
    public void A_cancelled_invitation_is_no_longer_pending()
    {
        var invitation = Pending();
        invitation.Cancel(Now.AddHours(1));

        invitation.IsPending(Now.AddHours(2)).Should().BeFalse();
    }
}
