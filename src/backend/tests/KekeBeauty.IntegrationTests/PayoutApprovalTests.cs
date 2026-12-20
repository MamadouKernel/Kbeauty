using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using KekeBeauty.Infrastructure.Admin;
using KekeBeauty.Infrastructure.Billing;
using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Infrastructure.Scheduling;
using KekeBeauty.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KekeBeauty.IntegrationTests;

/// <summary>Two-person approval (AD-E3): a payout at or above the threshold is requested, then approved by another admin before money moves.</summary>
[Collection(ApiCollection.Name)]
public sealed class PayoutApprovalTests(ApiFixture api)
{
    private const string ClientPhone = "07 00 00 12 34";
    private const string SettingsRoute = "/api/v1/admin/settings/payouts";
    private const string PayRoute = "/api/v1/admin/payouts/establishments";
    private const string RunRoute = "/api/v1/admin/payouts/run";
    private const string ApprovalsRoute = "/api/v1/admin/payouts/approvals";

    /// <summary>The price of the appointment used below: a full-price payment of 10 000 XOF with no platform fee, so the payout is 10 000.</summary>
    private const decimal Price = 10000;

    private FakePayoutGateway Payouts => api.Services.GetRequiredService<FakePayoutGateway>();

    private async Task ResetAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>();
        await db.AppSettings.ExecuteDeleteAsync();
        await db.PayoutApprovalRequests.ExecuteDeleteAsync();
    }

    private async Task<T> WithDbAsync<T>(Func<KekeBeautyDbContext, Task<T>> read)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>());
    }

    private static object SettingsBody(decimal? threshold, string reason = "Seuil de test") =>
        new { runHour = 9, minimumAmount = 5000, retentionHours = 168, operationsEmail = "", enabled = true, reason, approvalThreshold = threshold };

    private static async Task SetThresholdAsync(UserSession superAdmin, decimal threshold)
    {
        (await superAdmin.Client.PutAsJsonAsync(SettingsRoute, SettingsBody(threshold))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>A salon whose 10 000 XOF appointment has ended past the retention window: the payout is due, and only the threshold decides how it goes.</summary>
    private async Task<(UserSession Admin, Salon Salon, UserSession Client)> ArrangeAsync(decimal threshold)
    {
        await ResetAsync();
        var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, autoConfirm: true);
        var client = await TestAccounts.ClientAsync(api);
        using var superAdmin = await TestAccounts.SuperAdminAsync(api);
        var current = (await superAdmin.Client.GetFromJsonAsync<AppSettingsDto>("/api/v1/admin/settings"))!;
        (await superAdmin.Client.PutAsJsonAsync("/api/v1/admin/settings", current with { AppointmentPaymentsEnabled = true, PlatformFeePercent = 0 })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await salon.Owner.Client.PutAsJsonAsync($"/api/v1/pro/establishments/{salon.Id}/payment-settings",
            new PaymentSettingsDto("Full", 30, "wave-cote-divoire", "0700000001", "Awa Koné", true))).StatusCode.Should().Be(HttpStatusCode.OK);
        await SetThresholdAsync(superAdmin, threshold);

        var start = TestSalons.NextOpenDay(api);
        var booked = await client.Client.PostAsJsonAsync("/api/v1/appointments", new BookingRequest(salon.Id, [salon.ServiceHour], null, start, ClientPhone, null));
        booked.StatusCode.Should().Be(HttpStatusCode.Created, await booked.Content.ReadAsStringAsync());
        var appointment = (await booked.Content.ReadFromJsonAsync<AppointmentDto>())!;
        await PayOnlineAsync(appointment);
        await MakePastAsync(appointment.Id, TimeSpan.FromHours(170));
        await api.Services.GetRequiredService<AppointmentMaintenance>().RunOnceAsync(CancellationToken.None);
        return (admin, salon, client);
    }

    private async Task PayOnlineAsync(AppointmentDto appointment)
    {
        var url = new Uri(appointment.Payment!.PaymentUrl!);
        var transaction = System.Web.HttpUtility.ParseQueryString(url.Query)["tx"]!;
        using var anonymous = api.CreateClient();
        (await anonymous.PostAsJsonAsync($"/api/v1/dev/payments/{transaction}/simulate", new { status = "accepted" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    /// <summary>Moves the appointment into the past (and past its hold) without moving the clock: access tokens last only fifteen minutes.</summary>
    private async Task MakePastAsync(Guid appointmentId, TimeSpan endedAgo)
    {
        var end = api.Clock.GetUtcNow() - endedAgo;
        var start = end.AddHours(-1);
        var expired = api.Clock.GetUtcNow().AddMinutes(-1);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE scheduling.appointments SET starts_at = {start}, ends_at = {end}, expires_at = CASE WHEN expires_at IS NULL THEN NULL ELSE {expired} END WHERE id = {appointmentId}");
    }

    private async Task CleanupAsync(UserSession admin, UserSession client, Salon salon)
    {
        Payouts.Refuse = false;
        Payouts.LoseAnswer = false;
        Payouts.NextState = PayoutState.Succeeded;
        admin.Dispose();
        client.Dispose();
        await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        await ResetAsync();
    }

    private static async Task<PayoutApprovalDto> PendingRequestAsync(UserSession requester, HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var request = (await response.Content.ReadFromJsonAsync<PayoutApprovalDto>())!;
        request.Status.Should().Be("Pending");
        return request;
    }

    private async Task<int> PayoutsOfAsync(Guid establishmentId) =>
        await WithDbAsync(db => db.Payouts.CountAsync(p => p.EstablishmentId == establishmentId));

    [Fact]
    public async Task A_payout_below_the_threshold_is_paid_at_once_as_before()
    {
        var (admin, salon, client) = await ArrangeAsync(threshold: Price + 1);
        try
        {
            var paid = await admin.Client.PostAsync($"{PayRoute}/{salon.Id}", null);

            paid.StatusCode.Should().Be(HttpStatusCode.OK, await paid.Content.ReadAsStringAsync());
            (await paid.Content.ReadFromJsonAsync<PayoutDto>())!.Should().Match<PayoutDto>(p => p.Amount == Price && p.Status == "Succeeded");
            (await PayoutsOfAsync(salon.Id)).Should().Be(1);
        }
        finally
        {
            await CleanupAsync(admin, client, salon);
        }
    }

    [Fact]
    public async Task A_payout_at_the_threshold_becomes_a_pending_request_and_no_money_moves()
    {
        var (admin, salon, client) = await ArrangeAsync(threshold: Price);
        try
        {
            var sentBefore = Payouts.Sent.Count;

            var request = await PendingRequestAsync(admin, await admin.Client.PostAsync($"{PayRoute}/{salon.Id}", null));

            request.Should().Match<PayoutApprovalDto>(r => r.Amount == Price && r.Kind == "Manual" && r.EstablishmentId == salon.Id && r.RequestedBy == admin.UserId);
            Payouts.Sent.Count.Should().Be(sentBefore, "nothing is transferred while the request is pending");
            (await PayoutsOfAsync(salon.Id)).Should().Be(0);
            (await salon.Owner.Client.GetFromJsonAsync<PartnerPaymentsView>($"/api/v1/pro/establishments/{salon.Id}/payments"))!
                .Balance.Payable.Should().Be(Price, "the money is still held for the establishment");
        }
        finally
        {
            await CleanupAsync(admin, client, salon);
        }
    }

    [Fact]
    public async Task A_second_admin_approves_the_request_and_the_payout_runs_exactly_once()
    {
        var (admin, salon, client) = await ArrangeAsync(threshold: Price);
        using var accountant = await TestAccounts.AccountantAsync(api);
        try
        {
            var request = await PendingRequestAsync(admin, await admin.Client.PostAsync($"{PayRoute}/{salon.Id}", null));
            var sentBefore = Payouts.Sent.Count;

            (await admin.Client.PostAsync($"{ApprovalsRoute}/{request.Id}/approve", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden,
                "an admin who is not an accountant or a SuperAdmin cannot approve");

            var approved = await accountant.Client.PostAsync($"{ApprovalsRoute}/{request.Id}/approve", null);
            approved.StatusCode.Should().Be(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
            (await approved.Content.ReadFromJsonAsync<PayoutApprovalDto>())!.Status.Should().Be("Approved");
            Payouts.Sent.Count.Should().Be(sentBefore + 1);
            (await PayoutsOfAsync(salon.Id)).Should().Be(1);

            (await accountant.Client.PostAsync($"{ApprovalsRoute}/{request.Id}/approve", null)).StatusCode.Should().Be(HttpStatusCode.Conflict, "an approved request is never paid twice");
            Payouts.Sent.Count.Should().Be(sentBefore + 1);
            (await PayoutsOfAsync(salon.Id)).Should().Be(1);
        }
        finally
        {
            await CleanupAsync(admin, client, salon);
        }
    }

    [Fact]
    public async Task A_transfer_whose_answer_is_lost_stays_pending_and_is_never_sent_twice()
    {
        var (admin, salon, client) = await ArrangeAsync(threshold: Price + 1);
        try
        {
            Payouts.LoseAnswer = true;
            Payouts.NextState = PayoutState.Pending;
            var sentBefore = Payouts.Sent.Count;

            var first = await admin.Client.PostAsync($"{PayRoute}/{salon.Id}", null);
            first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
            (await first.Content.ReadFromJsonAsync<PayoutDto>())!.Status.Should().Be("Pending", "the transfer may have left: it is not released");

            (await admin.Client.PostAsync($"{PayRoute}/{salon.Id}", null)).StatusCode.Should().NotBe(HttpStatusCode.OK);
            await using (var scope = api.Services.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<PayoutService>().RunDueAsync(CancellationToken.None);
            }
            Payouts.Sent.Count.Should().Be(sentBefore + 1, "the money held by the pending transfer is never sent again");
            (await PayoutsOfAsync(salon.Id)).Should().Be(1);
        }
        finally
        {
            await CleanupAsync(admin, client, salon);
        }
    }

    [Fact]
    public async Task An_approval_never_pays_more_than_the_approved_amount()
    {
        var (admin, salon, client) = await ArrangeAsync(threshold: Price);
        using var accountant = await TestAccounts.AccountantAsync(api);
        try
        {
            var request = await PendingRequestAsync(admin, await admin.Client.PostAsync($"{PayRoute}/{salon.Id}", null));
            // The balance grew after the request: it now exceeds the amount the second admin is shown.
            await WithDbAsync(db => db.PayoutApprovalRequests.Where(r => r.Id == request.Id).ExecuteUpdateAsync(set => set.SetProperty(r => r.Amount, Price - 1)));
            var sentBefore = Payouts.Sent.Count;

            var approved = await accountant.Client.PostAsync($"{ApprovalsRoute}/{request.Id}/approve", null);

            approved.StatusCode.Should().Be(HttpStatusCode.Conflict, await approved.Content.ReadAsStringAsync());
            (await TestTeam.ErrorCodeAsync(approved)).Should().Be("payout.approval.amount_changed");
            Payouts.Sent.Count.Should().Be(sentBefore, "nothing is transferred beyond what was approved");
            (await PayoutsOfAsync(salon.Id)).Should().Be(0);
            (await WithDbAsync(db => db.PayoutApprovalRequests.Where(r => r.Id == request.Id).Select(r => r.Status).SingleAsync()))
                .Should().Be(Modules.Billing.Domain.PayoutApprovalStatus.Pending, "the request stays open, to be rejected and requested again");
        }
        finally
        {
            await CleanupAsync(admin, client, salon);
        }
    }

    [Fact]
    public async Task The_requester_can_never_approve_their_own_request()
    {
        var (admin, salon, client) = await ArrangeAsync(threshold: Price);
        using var superAdmin = await TestAccounts.SuperAdminAsync(api);
        try
        {
            var request = await PendingRequestAsync(superAdmin, await superAdmin.Client.PostAsync($"{PayRoute}/{salon.Id}", null));

            var own = await superAdmin.Client.PostAsync($"{ApprovalsRoute}/{request.Id}/approve", null);

            own.StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await own.Content.ReadFromJsonAsync<Dictionary<string, object>>())!["code"].ToString().Should().Be("payout.approval.self_action");
            (await PayoutsOfAsync(salon.Id)).Should().Be(0);
            (await superAdmin.Client.GetFromJsonAsync<List<PayoutApprovalDto>>(ApprovalsRoute))!.Single(r => r.Id == request.Id).CanDecide.Should().BeFalse();
        }
        finally
        {
            await CleanupAsync(admin, client, salon);
        }
    }

    [Fact]
    public async Task A_rejected_request_ends_with_its_reason_and_pays_nothing()
    {
        var (admin, salon, client) = await ArrangeAsync(threshold: Price);
        using var accountant = await TestAccounts.AccountantAsync(api);
        try
        {
            var request = await PendingRequestAsync(admin, await admin.Client.PostAsync($"{PayRoute}/{salon.Id}", null));

            (await accountant.Client.PostAsJsonAsync($"{ApprovalsRoute}/{request.Id}/reject", new PayoutRejectionInput("x"))).StatusCode.Should().Be(HttpStatusCode.BadRequest,
                "a rejection needs a reason");

            var rejected = await accountant.Client.PostAsJsonAsync($"{ApprovalsRoute}/{request.Id}/reject", new PayoutRejectionInput("Compte à vérifier avant le virement"));
            rejected.StatusCode.Should().Be(HttpStatusCode.OK, await rejected.Content.ReadAsStringAsync());
            (await rejected.Content.ReadFromJsonAsync<PayoutApprovalDto>())!.Should().Match<PayoutApprovalDto>(r => r.Status == "Rejected" && r.Reason == "Compte à vérifier avant le virement");

            (await accountant.Client.PostAsync($"{ApprovalsRoute}/{request.Id}/approve", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
            (await PayoutsOfAsync(salon.Id)).Should().Be(0);
            (await accountant.Client.GetFromJsonAsync<List<PayoutApprovalDto>>(ApprovalsRoute))!.Should().NotContain(r => r.Id == request.Id);
        }
        finally
        {
            await CleanupAsync(admin, client, salon);
        }
    }

    [Fact]
    public async Task The_global_run_is_requested_when_its_total_reaches_the_threshold_and_pays_once_approved()
    {
        var (admin, salon, client) = await ArrangeAsync(threshold: Price);
        using var accountant = await TestAccounts.AccountantAsync(api);
        try
        {
            var request = await PendingRequestAsync(admin, await admin.Client.PostAsync(RunRoute, null));
            request.Should().Match<PayoutApprovalDto>(r => r.Kind == "GlobalRun" && r.EstablishmentId == null && r.Amount >= Price);

            (await admin.Client.PostAsync(RunRoute, null)).StatusCode.Should().Be(HttpStatusCode.Conflict, "one global run is awaiting approval at a time");
            (await PayoutsOfAsync(salon.Id)).Should().Be(0);

            var approved = await accountant.Client.PostAsync($"{ApprovalsRoute}/{request.Id}/approve", null);
            approved.StatusCode.Should().Be(HttpStatusCode.OK, await approved.Content.ReadAsStringAsync());
            (await PayoutsOfAsync(salon.Id)).Should().Be(1);
        }
        finally
        {
            await CleanupAsync(admin, client, salon);
        }
    }

    [Fact]
    public async Task A_changed_threshold_applies_to_the_next_request()
    {
        var (admin, salon, client) = await ArrangeAsync(threshold: Price);
        using var superAdmin = await TestAccounts.SuperAdminAsync(api);
        try
        {
            var request = await PendingRequestAsync(admin, await admin.Client.PostAsync($"{PayRoute}/{salon.Id}", null));
            (await superAdmin.Client.PostAsJsonAsync($"{ApprovalsRoute}/{request.Id}/reject", new PayoutRejectionInput("Test"))).StatusCode.Should().Be(HttpStatusCode.OK);

            await SetThresholdAsync(superAdmin, Price + 1);

            var paid = await admin.Client.PostAsync($"{PayRoute}/{salon.Id}", null);
            paid.StatusCode.Should().Be(HttpStatusCode.OK, await paid.Content.ReadAsStringAsync());
            (await PayoutsOfAsync(salon.Id)).Should().Be(1);
        }
        finally
        {
            await CleanupAsync(admin, client, salon);
        }
    }

    [Fact]
    public async Task Only_a_superadmin_changes_the_threshold_and_its_bounds_are_enforced()
    {
        await ResetAsync();
        using var admin = await TestAccounts.AdminAsync(api);
        using var superAdmin = await TestAccounts.SuperAdminAsync(api);
        try
        {
            (await admin.Client.PutAsJsonAsync(SettingsRoute, SettingsBody(1000))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            (await superAdmin.Client.PutAsJsonAsync(SettingsRoute, SettingsBody(-1))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await superAdmin.Client.PutAsJsonAsync(SettingsRoute, SettingsBody(100000001))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await superAdmin.Client.PutAsJsonAsync(SettingsRoute, SettingsBody(0))).StatusCode.Should().Be(HttpStatusCode.OK, "0 means every payout needs approval");
            (await superAdmin.Client.GetFromJsonAsync<PayoutSettingsDto>(SettingsRoute))!.ApprovalThreshold.Should().Be(0);

            (await superAdmin.Client.PutAsJsonAsync(SettingsRoute, SettingsBody(500000, "Retour au défaut"))).StatusCode.Should().Be(HttpStatusCode.OK);
            (await superAdmin.Client.GetFromJsonAsync<PayoutSettingsDto>(SettingsRoute))!.ApprovalThreshold.Should().Be(500000);
        }
        finally
        {
            await ResetAsync();
        }
    }
}
