using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Infrastructure.Scheduling;
using KekeBeauty.Modules.Identity.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KekeBeauty.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class TeamPortalTests(ApiFixture api)
{
    [Fact]
    public async Task The_owner_invites_a_collaborator_without_linking_her()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, autoConfirm: true);
        using var stranger = await TestAccounts.PartnerAsync(api);
        using var invitee = await TestAccounts.ClientAsync(api);

        try
        {
            var team = $"/api/v1/pro/establishments/{salon.Id}/team";
            var resource = (await salon.Owner.Client.GetFromJsonAsync<List<TeamMemberDto>>(team))!.Should().ContainSingle().Subject;
            resource.UserId.Should().BeNull();

            // Not the owner's establishment, bad rate, owner as collaborator: refused before anything is sent.
            (await stranger.Client.GetAsync(team)).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await salon.Owner.Client.PutAsJsonAsync($"{team}/{resource.ResourceId}", new TeamAssignmentInput(invitee.Email, 120))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await salon.Owner.Client.PutAsJsonAsync($"{team}/{resource.ResourceId}", new TeamAssignmentInput(salon.Owner.Email, 30))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

            // The invitation is sent, but the account is not linked and gets no role yet.
            var invited = await salon.Owner.Client.PutAsJsonAsync($"{team}/{resource.ResourceId}", new TeamAssignmentInput(invitee.Email.ToUpperInvariant(), 35));
            invited.StatusCode.Should().Be(HttpStatusCode.OK);
            var member = (await invited.Content.ReadFromJsonAsync<TeamMemberDto>())!;
            member.UserId.Should().BeNull();
            member.CommissionPercent.Should().Be(35);
            (await RolesOfAsync(invitee.UserId)).Should().Equal("Client");
            (await TestTeam.MailAsync(api, invitee.Email)).TextBody.Should().Contain("/team/invitation?token=");

            var pending = (await salon.Owner.Client.GetFromJsonAsync<List<TeamInvitationDto>>($"{team}/invitations"))!;
            pending.Should().ContainSingle(i => i.Email == invitee.Email && i.ResourceId == resource.ResourceId);
            (await stranger.Client.GetAsync($"{team}/invitations")).StatusCode.Should().Be(HttpStatusCode.NotFound);

            // Inviting somebody else replaces the pending invitation of the resource.
            var other = $"other{Guid.NewGuid():N}@example.com";
            (await salon.Owner.Client.PutAsJsonAsync($"{team}/{resource.ResourceId}", new TeamAssignmentInput(other, 35))).StatusCode.Should().Be(HttpStatusCode.OK);
            (await salon.Owner.Client.GetFromJsonAsync<List<TeamInvitationDto>>($"{team}/invitations"))!.Should().ContainSingle(i => i.Email == other);

            // A mail that cannot be sent leaves nothing behind.
            api.Emails.Refuse = true;
            try
            {
                (await salon.Owner.Client.PutAsJsonAsync($"{team}/{resource.ResourceId}", new TeamAssignmentInput("refused@example.com", 35))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            }
            finally
            {
                api.Emails.Refuse = false;
            }

            (await salon.Owner.Client.GetFromJsonAsync<List<TeamInvitationDto>>($"{team}/invitations"))!.Should().ContainSingle(i => i.Email == other);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task The_invitee_accepts_and_then_sees_her_own_portal_only()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, autoConfirm: true);
        using var invitee = await TestAccounts.ClientAsync(api);
        using var stranger = await TestAccounts.PartnerAsync(api);
        using var client = await TestAccounts.ClientAsync(api);

        try
        {
            var team = $"/api/v1/pro/establishments/{salon.Id}/team";
            var resource = (await salon.Owner.Client.GetFromJsonAsync<List<TeamMemberDto>>(team))!.Single();

            // The portal is closed to everybody else, including the owner and plain clients.
            (await client.Client.GetAsync("/api/v1/team/me")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await salon.Owner.Client.GetAsync("/api/v1/team/me")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            (await salon.Owner.Client.PutAsJsonAsync($"{team}/{resource.ResourceId}", new TeamAssignmentInput(invitee.Email, 35))).StatusCode.Should().Be(HttpStatusCode.OK);
            var token = await TestTeam.TokenAsync(api, invitee.Email);

            // Somebody else's account cannot use the link.
            (await stranger.Client.PostAsJsonAsync(TestTeam.AcceptUrl, new TeamInvitationAcceptInput(token))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await salon.Owner.Client.GetFromJsonAsync<List<TeamMemberDto>>(team))!.Single().UserId.Should().BeNull();

            var accepted = await invitee.Client.PostAsJsonAsync(TestTeam.AcceptUrl, new TeamInvitationAcceptInput(token));
            accepted.StatusCode.Should().Be(HttpStatusCode.OK);
            (await accepted.Content.ReadFromJsonAsync<TeamInvitationAcceptedDto>())!.ResourceId.Should().Be(resource.ResourceId);
            (await RolesOfAsync(invitee.UserId)).Should().Contain(["Client", "PartnerStaff"]);
            (await salon.Owner.Client.GetFromJsonAsync<List<TeamMemberDto>>(team))!.Single().UserId.Should().Be(invitee.UserId);
            (await salon.Owner.Client.GetFromJsonAsync<List<TeamInvitationDto>>($"{team}/invitations"))!.Should().BeEmpty();

            // The role is read at sign-in: the session is refreshed to carry it.
            await TestTeam.RefreshAsync(invitee);
            var memberships = (await invitee.Client.GetFromJsonAsync<List<TeamMembershipDto>>("/api/v1/team/me"))!;
            memberships.Should().ContainSingle(m => m.EstablishmentId == salon.Id && m.CommissionPercent == 35);

            var planning = await invitee.Client.GetAsync("/api/v1/team/planning");
            planning.StatusCode.Should().Be(HttpStatusCode.OK);
            (await planning.Content.ReadFromJsonAsync<TeamPlanningDto>())!.Appointments.Should().BeEmpty();

            var commissions = (await invitee.Client.GetFromJsonAsync<List<CommissionSummaryDto>>("/api/v1/team/commissions"))!;
            commissions.Should().ContainSingle(c => c.Services == 0 && c.Total == 0);
            (await invitee.Client.GetAsync("/api/v1/team/commissions?from=2026-10-10&to=2026-01-01")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

            // The owner follows the same figures; another owner cannot.
            (await salon.Owner.Client.GetAsync($"/api/v1/pro/establishments/{salon.Id}/commissions")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await stranger.Client.GetAsync($"/api/v1/pro/establishments/{salon.Id}/commissions")).StatusCode.Should().Be(HttpStatusCode.NotFound);

            // Starting an appointment that is not hers is a 404, never a leak.
            (await invitee.Client.PostAsync($"/api/v1/team/appointments/{Guid.NewGuid()}/start", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

            // A used link cannot be accepted twice.
            (await invitee.Client.PostAsJsonAsync(TestTeam.AcceptUrl, new TeamInvitationAcceptInput(token))).StatusCode.Should().Be(HttpStatusCode.Conflict);

            (await salon.Owner.Client.DeleteAsync($"{team}/{resource.ResourceId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
            (await invitee.Client.GetFromJsonAsync<List<TeamMembershipDto>>("/api/v1/team/me"))!.Should().BeEmpty();
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task An_invitation_to_an_address_without_account_waits_for_the_e_mail_sign_up()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, autoConfirm: true);
        using var stranger = await TestAccounts.PartnerAsync(api);
        var address = $"newcomer{Guid.NewGuid():N}@example.com";

        try
        {
            var team = $"/api/v1/pro/establishments/{salon.Id}/team";
            var resource = (await salon.Owner.Client.GetFromJsonAsync<List<TeamMemberDto>>(team))!.Single();

            (await salon.Owner.Client.PutAsJsonAsync($"{team}/{resource.ResourceId}", new TeamAssignmentInput(address, 20))).StatusCode.Should().Be(HttpStatusCode.OK);
            var token = await TestTeam.TokenAsync(api, address);

            // Nobody holds that address yet: any other account is refused.
            (await stranger.Client.PostAsJsonAsync(TestTeam.AcceptUrl, new TeamInvitationAcceptInput(token))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

            // The invitee signs up by e-mail, then accepts the same link.
            using var newcomer = await TestAccounts.ClientWithEmailAsync(api, address);
            (await newcomer.Client.PostAsJsonAsync(TestTeam.AcceptUrl, new TeamInvitationAcceptInput(token))).StatusCode.Should().Be(HttpStatusCode.OK);
            (await salon.Owner.Client.GetFromJsonAsync<List<TeamMemberDto>>(team))!.Single().UserId.Should().Be(newcomer.UserId);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task An_expired_invitation_is_refused()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, autoConfirm: true);
        var address = $"late{Guid.NewGuid():N}@example.com";

        try
        {
            var team = $"/api/v1/pro/establishments/{salon.Id}/team";
            var resource = (await salon.Owner.Client.GetFromJsonAsync<List<TeamMemberDto>>(team))!.Single();
            (await salon.Owner.Client.PutAsJsonAsync($"{team}/{resource.ResourceId}", new TeamAssignmentInput(address, 20))).StatusCode.Should().Be(HttpStatusCode.OK);
            var token = await TestTeam.TokenAsync(api, address);

            // The clock only moves forward in the suite: the invitation is aged in the database instead.
            await using (var scope = api.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>();
                await db.TeamInvitations.Where(i => i.Email == address)
                    .ExecuteUpdateAsync(set => set.SetProperty(i => i.ExpiresAt, api.Clock.GetUtcNow().AddMinutes(-1)));
            }

            using var invitee = await TestAccounts.ClientWithEmailAsync(api, address);
            var refused = await invitee.Client.PostAsJsonAsync(TestTeam.AcceptUrl, new TeamInvitationAcceptInput(token));
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await TestTeam.ErrorCodeAsync(refused)).Should().Be("team.invitation.expired");
            (await salon.Owner.Client.GetFromJsonAsync<List<TeamMemberDto>>(team))!.Single().UserId.Should().BeNull();
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task The_owner_cancels_a_pending_invitation()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, autoConfirm: true);
        using var stranger = await TestAccounts.PartnerAsync(api);
        var address = $"cancelled{Guid.NewGuid():N}@example.com";

        try
        {
            var team = $"/api/v1/pro/establishments/{salon.Id}/team";
            var resource = (await salon.Owner.Client.GetFromJsonAsync<List<TeamMemberDto>>(team))!.Single();
            (await salon.Owner.Client.PutAsJsonAsync($"{team}/{resource.ResourceId}", new TeamAssignmentInput(address, 20))).StatusCode.Should().Be(HttpStatusCode.OK);
            var token = await TestTeam.TokenAsync(api, address);
            var invitation = (await salon.Owner.Client.GetFromJsonAsync<List<TeamInvitationDto>>($"{team}/invitations"))!.Single();

            (await stranger.Client.DeleteAsync($"{team}/invitations/{invitation.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await salon.Owner.Client.DeleteAsync($"{team}/invitations/{invitation.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
            (await salon.Owner.Client.GetFromJsonAsync<List<TeamInvitationDto>>($"{team}/invitations"))!.Should().BeEmpty();
            (await salon.Owner.Client.DeleteAsync($"{team}/invitations/{invitation.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

            using var newcomer = await TestAccounts.ClientWithEmailAsync(api, address);
            var refused = await newcomer.Client.PostAsJsonAsync(TestTeam.AcceptUrl, new TeamInvitationAcceptInput(token));
            refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await salon.Owner.Client.GetFromJsonAsync<List<TeamMemberDto>>(team))!.Single().UserId.Should().BeNull();
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task Accepting_gives_the_staff_role_and_a_new_collaborator_takes_it_from_the_previous_one()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, autoConfirm: true);
        using var first = await TestAccounts.ClientAsync(api);
        using var second = await TestAccounts.ClientAsync(api);

        try
        {
            var team = $"/api/v1/pro/establishments/{salon.Id}/team";
            var resource = (await salon.Owner.Client.GetFromJsonAsync<List<TeamMemberDto>>(team))!.Single();

            await TestTeam.LinkAsync(api, salon, resource.ResourceId, first, 20);
            (await RolesOfAsync(first.UserId)).Should().Contain(["Client", "PartnerStaff"]);

            await TestTeam.LinkAsync(api, salon, resource.ResourceId, second, 25);
            (await RolesOfAsync(first.UserId)).Should().Equal("Client");
            (await RolesOfAsync(second.UserId)).Should().Contain(["Client", "PartnerStaff"]);
            (await salon.Owner.Client.GetFromJsonAsync<List<TeamMemberDto>>(team))!.Single().UserId.Should().Be(second.UserId);

            (await salon.Owner.Client.DeleteAsync($"{team}/{resource.ResourceId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
            (await RolesOfAsync(second.UserId)).Should().Equal("Client");
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task A_tip_is_refused_before_the_treatment_is_finished()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, autoConfirm: true);
        using var client = await TestAccounts.ClientAsync(api);

        try
        {
            var booked = await client.Client.PostAsJsonAsync("/api/v1/appointments",
                new BookingRequest(salon.Id, [salon.ServiceHour], null, TestSalons.NextOpenDay(api), "07 00 00 12 34", null));
            var appointment = (await booked.Content.ReadFromJsonAsync<AppointmentDto>())!;
            appointment.CanTip.Should().BeFalse();

            var tip = $"/api/v1/appointments/{appointment.Id}/tip";
            (await client.Client.PostAsJsonAsync(tip, new TipInput(50))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await client.Client.PostAsJsonAsync(tip, new TipInput(500))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task A_treatment_that_runs_over_is_still_finished_after_the_maintenance_completed_it()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, autoConfirm: true);
        using var staff = await TestAccounts.ClientAsync(api);
        using var client = await TestAccounts.ClientAsync(api);

        try
        {
            var team = $"/api/v1/pro/establishments/{salon.Id}/team";
            var resource = (await salon.Owner.Client.GetFromJsonAsync<List<TeamMemberDto>>(team))!.Single();
            await TestTeam.LinkAsync(api, salon, resource.ResourceId, staff, 30);
            var booked = await client.Client.PostAsJsonAsync("/api/v1/appointments",
                new BookingRequest(salon.Id, [salon.ServiceHour], null, TestSalons.NextOpenDay(api), "07 00 00 12 34", null));
            var appointment = (await booked.Content.ReadFromJsonAsync<AppointmentDto>())!;

            // Started 30 minutes ago, then completed by the maintenance at its end time while the treatment went on.
            await SetAsync(appointment.Id, Modules.Scheduling.Domain.AppointmentStatus.Completed);
            var finish = $"/api/v1/team/appointments/{appointment.Id}/finish";
            (await staff.Client.PostAsync(finish, null)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await staff.Client.PostAsync(finish, null)).StatusCode.Should().Be(HttpStatusCode.Conflict);

            // A cancelled visit is never finished.
            await SetAsync(appointment.Id, Modules.Scheduling.Domain.AppointmentStatus.CancelledByClient);
            (await staff.Client.PostAsync(finish, null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task A_collaborator_reads_the_treatment_note_only_of_a_client_she_served_recently()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, autoConfirm: true);
        using var staff = await TestAccounts.ClientAsync(api);
        using var client = await TestAccounts.ClientAsync(api);

        try
        {
            var team = $"/api/v1/pro/establishments/{salon.Id}/team";
            var resource = (await salon.Owner.Client.GetFromJsonAsync<List<TeamMemberDto>>(team))!.Single();
            await TestTeam.LinkAsync(api, salon, resource.ResourceId, staff, 30);
            var booked = await client.Client.PostAsJsonAsync("/api/v1/appointments",
                new BookingRequest(salon.Id, [salon.ServiceHour], null, TestSalons.NextOpenDay(api), "07 00 00 12 34", null));
            var appointment = (await booked.Content.ReadFromJsonAsync<AppointmentDto>())!;
            var note = $"/api/v1/team/establishments/{salon.Id}/clients/{client.UserId}/note";

            (await staff.Client.GetAsync(note)).StatusCode.Should().Be(HttpStatusCode.OK, "she serves this client soon");

            // The only visit is more than a year old: the collaborator no longer sees the note.
            var old = api.Clock.GetUtcNow() - TeamService.NoteAccessWindow - TimeSpan.FromDays(1);
            await using (var scope = api.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>().Appointments.Where(a => a.Id == appointment.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(a => a.StartsAt, old.AddHours(-1)).SetProperty(a => a.EndsAt, old));
            }

            (await staff.Client.GetAsync(note)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    private async Task SetAsync(Guid appointmentId, Modules.Scheduling.Domain.AppointmentStatus status)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>();
        var started = api.Clock.GetUtcNow().AddMinutes(-30);
        await db.Appointments.Where(a => a.Id == appointmentId).ExecuteUpdateAsync(set => set
            .SetProperty(a => a.Status, status)
            .SetProperty(a => a.StartedAt, started)
            .SetProperty(a => a.FinishedAt, (DateTimeOffset?)null));
    }

    private async Task<List<string>> RolesOfAsync(Guid userId)
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>();
        return await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.Roles).SingleAsync();
    }
}

/// <summary>Invitation helpers: the owner invites an address, the link is read from the captured e-mail, the invitee accepts it.</summary>
internal static class TestTeam
{
    public const string AcceptUrl = "/api/v1/team/invitations/accept";

    public static async Task<EmailMessage> MailAsync(ApiFixture api, string address) =>
        await api.Emails.WaitForAsync(address, "Invitation");

    /// <summary>The raw link token, taken from the last invitation e-mail sent to the address.</summary>
    public static async Task<string> TokenAsync(ApiFixture api, string address)
    {
        var mail = await MailAsync(api, address);
        return Regex.Match(mail.TextBody, @"token=([A-Za-z0-9_\-]+)").Groups[1].Value;
    }

    /// <summary>Owner invites the account, the account accepts the link it received.</summary>
    public static async Task LinkAsync(ApiFixture api, Salon salon, Guid resourceId, UserSession invitee, decimal commission)
    {
        var team = $"/api/v1/pro/establishments/{salon.Id}/team";
        (await salon.Owner.Client.PutAsJsonAsync($"{team}/{resourceId}", new TeamAssignmentInput(invitee.Email, commission)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var token = await TokenAsync(api, invitee.Email);
        (await invitee.Client.PostAsJsonAsync(AcceptUrl, new TeamInvitationAcceptInput(token))).StatusCode.Should().Be(HttpStatusCode.OK);
        await RefreshAsync(invitee);
    }

    /// <summary>The role claim is read at sign-in: refreshing the session picks up the staff role just granted.</summary>
    public static async Task RefreshAsync(UserSession session)
    {
        var refreshed = await session.Client.PostAsync("/api/v1/auth/refresh", null);
        refreshed.StatusCode.Should().Be(HttpStatusCode.OK);
        var auth = (await refreshed.Content.ReadFromJsonAsync<AuthResponse>())!;
        session.Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
    }

    public static async Task<string?> ErrorCodeAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<Dictionary<string, System.Text.Json.JsonElement>>())!["code"].GetString();
}
