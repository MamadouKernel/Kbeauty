using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using KekeBeauty.Infrastructure.Admin;
using KekeBeauty.Infrastructure.Billing;
using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Infrastructure.Scheduling;
using KekeBeauty.Modules.Billing.Domain;
using KekeBeauty.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KekeBeauty.IntegrationTests;

/// <summary>The automatic money flows: the daily payout run (retention, minimum, back-off, idempotence) and the automatic refund retry.</summary>
[Collection(ApiCollection.Name)]
public sealed class ScheduledPayoutTests(ApiFixture api)
{
    private const string ClientPhone = "07 00 00 12 34";

    private FakePayoutGateway Payouts => api.Services.GetRequiredService<FakePayoutGateway>();

    private PayoutRunMaintenance DailyRun => api.Services.GetRequiredService<PayoutRunMaintenance>();

    private async Task ResetSettingsAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>().AppSettings.ExecuteDeleteAsync();
    }

    private static async Task ConfigureAsync(Salon salon, string mode, int percent)
    {
        var response = await salon.Owner.Client.PutAsJsonAsync(
            $"/api/v1/pro/establishments/{salon.Id}/payment-settings",
            new PaymentSettingsDto(mode, percent, "wave-cote-divoire", "0700000001", "Awa Koné", true));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static async Task<AppointmentDto> BookAsync(UserSession client, Salon salon, DateTimeOffset start)
    {
        var response = await client.Client.PostAsJsonAsync("/api/v1/appointments", new BookingRequest(salon.Id, [salon.ServiceHour], null, start, ClientPhone, null));
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<AppointmentDto>())!;
    }

    private static string TransactionOf(AppointmentDto appointment)
    {
        var url = new Uri(appointment.Payment!.PaymentUrl!);
        return System.Web.HttpUtility.ParseQueryString(url.Query)["tx"]!;
    }

    private async Task PayAsync(string transaction)
    {
        using var anonymous = api.CreateClient();
        (await anonymous.PostAsJsonAsync($"/api/v1/dev/payments/{transaction}/simulate", new { status = "accepted" })).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private async Task<T> WithDbAsync<T>(Func<KekeBeautyDbContext, Task<T>> read)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>());
    }

    private async Task<(UserSession Admin, Salon Salon, UserSession Client)> ArrangeAsync(string mode = "Full", int percent = 30)
    {
        await ResetSettingsAsync();
        var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, autoConfirm: true);
        var client = await TestAccounts.ClientAsync(api);
        using var superAdmin = await TestAccounts.SuperAdminAsync(api); // the payment switch and the platform fee are SuperAdmin only (S4)
        var current = (await superAdmin.Client.GetFromJsonAsync<AppSettingsDto>("/api/v1/admin/settings"))!;
        (await superAdmin.Client.PutAsJsonAsync("/api/v1/admin/settings", current with { AppointmentPaymentsEnabled = true, PlatformFeePercent = 0 })).StatusCode.Should().Be(HttpStatusCode.OK);
        await ConfigureAsync(salon, mode, percent);
        return (admin, salon, client);
    }

    /// <summary>Moves the appointment into the past without moving the clock (access tokens last only fifteen minutes).</summary>
    private async Task EndedAgoAsync(Guid appointmentId, TimeSpan endedAgo)
    {
        var end = api.Clock.GetUtcNow() - endedAgo;
        var start = end.AddHours(-1);
        await using var scope = api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE scheduling.appointments SET starts_at = {start}, ends_at = {end}, expires_at = NULL WHERE id = {appointmentId}");
    }

    private async Task CleanupAsync(UserSession admin, UserSession client, Salon salon)
    {
        Payouts.Refuse = false;
        Payouts.NextState = PayoutState.Succeeded;
        admin.Dispose();
        client.Dispose();
        await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        await ResetSettingsAsync();
    }

    [Fact]
    public async Task The_daily_run_pays_an_establishment_once_and_a_second_run_pays_nothing()
    {
        var (admin, salon, client) = await ArrangeAsync();
        try
        {
            var booked = await BookAsync(client, salon, TestSalons.NextOpenDay(api));
            await PayAsync(TransactionOf(booked));
            await EndedAgoAsync(booked.Id, TimeSpan.FromHours(170));
            await api.Services.GetRequiredService<AppointmentMaintenance>().RunOnceAsync(CancellationToken.None);
            var before = Payouts.Sent.Count;

            var first = await DailyRun.RunOnceAsync(CancellationToken.None);
            var second = await DailyRun.RunOnceAsync(CancellationToken.None);

            first.Establishments.Payouts.Should().BeGreaterThanOrEqualTo(1);
            second.Establishments.Payouts.Should().Be(0, "the appointment was claimed by the first run");
            Payouts.Sent.Skip(before).Count(r => r.Amount == 10000).Should().Be(1);
            (await WithDbAsync(db => db.Payouts.CountAsync(p => p.EstablishmentId == salon.Id))).Should().Be(1);
        }
        finally
        {
            await CleanupAsync(admin, client, salon);
        }
    }

    [Fact]
    public async Task The_daily_run_holds_a_balance_above_the_threshold_and_opens_one_request_for_a_second_admin()
    {
        var (admin, salon, client) = await ArrangeAsync();
        try
        {
            using var superAdmin = await TestAccounts.SuperAdminAsync(api);
            (await superAdmin.Client.PutAsJsonAsync("/api/v1/admin/settings/payouts", new
            {
                runHour = 9,
                minimumAmount = 0,
                retentionHours = 168,
                operationsEmail = "",
                enabled = true,
                reason = "Test du seuil automatique",
                approvalThreshold = 5000,
            })).StatusCode.Should().Be(HttpStatusCode.OK);

            var booked = await BookAsync(client, salon, TestSalons.NextOpenDay(api));
            await PayAsync(TransactionOf(booked));
            await EndedAgoAsync(booked.Id, TimeSpan.FromHours(170));
            await api.Services.GetRequiredService<AppointmentMaintenance>().RunOnceAsync(CancellationToken.None);
            var before = Payouts.Sent.Count;

            await DailyRun.RunOnceAsync(CancellationToken.None);
            await DailyRun.RunOnceAsync(CancellationToken.None);

            Payouts.Sent.Skip(before).Count(r => r.Amount == 10000).Should().Be(0, "a balance at or above the threshold waits for a second admin");
            (await WithDbAsync(db => db.PayoutApprovalRequests.CountAsync(r => r.EstablishmentId == salon.Id && r.Status == PayoutApprovalStatus.Pending)))
                .Should().Be(1, "two daily runs open one request, not two");
        }
        finally
        {
            await CleanupAsync(admin, client, salon);
        }
    }

    [Fact]
    public async Task Money_inside_the_48_hour_window_waits_for_the_daily_run_that_follows_it()
    {
        var (admin, salon, client) = await ArrangeAsync();
        try
        {
            var booked = await BookAsync(client, salon, TestSalons.NextOpenDay(api));
            await PayAsync(TransactionOf(booked));
            await EndedAgoAsync(booked.Id, TimeSpan.FromHours(10));
            await api.Services.GetRequiredService<AppointmentMaintenance>().RunOnceAsync(CancellationToken.None);

            await DailyRun.RunOnceAsync(CancellationToken.None);
            (await WithDbAsync(db => db.Payouts.CountAsync(p => p.EstablishmentId == salon.Id))).Should().Be(0, "ended only 10 hours ago");

            await EndedAgoAsync(booked.Id, TimeSpan.FromHours(170));
            await DailyRun.RunOnceAsync(CancellationToken.None);
            (await WithDbAsync(db => db.Payouts.CountAsync(p => p.EstablishmentId == salon.Id && p.Status == PayoutStatus.Succeeded))).Should().Be(1);
        }
        finally
        {
            await CleanupAsync(admin, client, salon);
        }
    }

    [Fact]
    public async Task Below_the_minimum_the_balance_carries_over_untouched()
    {
        var (admin, salon, client) = await ArrangeAsync(mode: "Deposit", percent: 30);
        try
        {
            var booked = await BookAsync(client, salon, TestSalons.NextOpenDay(api));
            await PayAsync(TransactionOf(booked));
            await EndedAgoAsync(booked.Id, TimeSpan.FromHours(170));
            await api.Services.GetRequiredService<AppointmentMaintenance>().RunOnceAsync(CancellationToken.None);

            // The deposit of 3 000 XOF is under the 5 000 XOF minimum: nothing is transferred and nothing is claimed.
            await DailyRun.RunOnceAsync(CancellationToken.None);
            (await WithDbAsync(db => db.Payouts.CountAsync(p => p.EstablishmentId == salon.Id))).Should().Be(0);
            (await salon.Owner.Client.GetFromJsonAsync<PartnerPaymentsView>($"/api/v1/pro/establishments/{salon.Id}/payments"))!
                .Balance.Payable.Should().Be(3000, "the balance carries over to the next run");
        }
        finally
        {
            await CleanupAsync(admin, client, salon);
        }
    }

    [Fact]
    public async Task A_refused_daily_transfer_is_not_repeated_straight_away()
    {
        var (admin, salon, client) = await ArrangeAsync();
        try
        {
            var booked = await BookAsync(client, salon, TestSalons.NextOpenDay(api));
            await PayAsync(TransactionOf(booked));
            await EndedAgoAsync(booked.Id, TimeSpan.FromHours(170));
            await api.Services.GetRequiredService<AppointmentMaintenance>().RunOnceAsync(CancellationToken.None);

            Payouts.Refuse = true;
            await DailyRun.RunOnceAsync(CancellationToken.None);
            await DailyRun.RunOnceAsync(CancellationToken.None);

            // One failed attempt, then the one-hour back-off holds the second run back: no second transfer is even tried.
            (await WithDbAsync(db => db.Payouts.Where(p => p.EstablishmentId == salon.Id).Select(p => p.Status).ToListAsync())).Should().Equal(PayoutStatus.Failed);
            (await salon.Owner.Client.GetFromJsonAsync<PartnerPaymentsView>($"/api/v1/pro/establishments/{salon.Id}/payments"))!
                .Balance.Payable.Should().Be(10000, "the failed appointments were given back");
        }
        finally
        {
            await CleanupAsync(admin, client, salon);
        }
    }

    [Fact]
    public async Task A_refund_with_no_phone_is_retried_automatically_once_the_phone_is_found()
    {
        var (admin, salon, client) = await ArrangeAsync(mode: "Full");
        try
        {
            var booked = await BookAsync(client, salon, TestSalons.NextOpenDay(api));
            await PayAsync(TransactionOf(booked));
            await using (var scope = api.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>();
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE scheduling.appointments SET client_phone = NULL WHERE id = {booked.Id}");
            }

            (await client.Client.PostAsync($"/api/v1/appointments/{booked.Id}/cancel", null)).StatusCode.Should().Be(HttpStatusCode.OK);
            var failed = await WithDbAsync(db => db.AppointmentPayments.AsNoTracking().SingleAsync(p => p.AppointmentId == booked.Id));
            failed.Status.Should().Be(AppointmentPaymentStatus.RefundFailed);
            failed.RefundAttempts.Should().Be(1);
            failed.RefundRetryAt.Should().NotBeNull("an automatic retry is scheduled");

            // The phone is found later, and the retry falls due.
            await using (var scope = api.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>();
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE scheduling.appointments SET client_phone = {ClientPhone} WHERE id = {booked.Id}");
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE billing.appointment_payments SET refund_retry_at = {api.Clock.GetUtcNow().AddMinutes(-1)} WHERE id = {failed.Id}");
            }

            var before = Payouts.Sent.Count;
            await api.Services.GetRequiredService<PaymentSettlementMaintenance>().RunOnceAsync(CancellationToken.None);

            Payouts.Sent.Skip(before).Should().ContainSingle().Which.Should().Match<PayoutRequest>(r => r.Amount == 10000 && r.Account == "2250700001234");
            (await WithDbAsync(db => db.AppointmentPayments.AsNoTracking().SingleAsync(p => p.Id == failed.Id))).Status.Should().Be(AppointmentPaymentStatus.Refunded);
        }
        finally
        {
            await CleanupAsync(admin, client, salon);
        }
    }
}
