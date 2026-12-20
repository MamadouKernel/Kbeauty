using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using KekeBeauty.Infrastructure.Admin;
using KekeBeauty.Infrastructure.Billing;
using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Infrastructure.Scheduling;
using KekeBeauty.Modules.Billing.Domain;
using KekeBeauty.Modules.Identity.Application;
using KekeBeauty.Modules.Onboarding.Domain;
using KekeBeauty.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OtpNet;

namespace KekeBeauty.IntegrationTests;

/// <summary>
/// Characterization tests for five suspected business-rule defects (S3, S4, S5, S10, S16). Each test states the EXPECTED (correct)
/// behaviour; a failing test reproduces the suspicion. Throw-away file: safe to delete.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class VerificationTests(ApiFixture api)
{
    private const string ClientPhone = "07 00 00 12 34";
    private const string SalonAccount = "0700000001";

    private FakePayoutGateway Payouts => api.Services.GetRequiredService<FakePayoutGateway>();

    private PayoutRunMaintenance DailyRun => api.Services.GetRequiredService<PayoutRunMaintenance>();

    private async Task ResetSettingsAsync()
    {
        await using var scope = api.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>().AppSettings.ExecuteDeleteAsync();
    }

    private static async Task ConfigureAsync(TestSalonOwner salon, string mode, int percent)
    {
        var response = await salon.Owner.Client.PutAsJsonAsync(
            $"/api/v1/pro/establishments/{salon.Id}/payment-settings",
            new PaymentSettingsDto(mode, percent, "wave-cote-divoire", SalonAccount, "Awa Koné", true));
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

    /// <summary>One paid, ended appointment (Full mode, 10 000 XOF net) on a published salon with online payments on.</summary>
    private async Task<(UserSession Admin, Salon Salon, UserSession Client, Guid AppointmentId)> ArrangePaidAppointmentAsync(string mode = "Full", int percent = 30)
    {
        await ResetSettingsAsync();
        var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, autoConfirm: true);
        var client = await TestAccounts.ClientAsync(api);
        // The online payment switch and the platform fee are SuperAdmin only (S4): the arrangement uses a SuperAdmin, the run still uses the Admin.
        using var superAdmin = await TestAccounts.SuperAdminAsync(api);
        var current = (await superAdmin.Client.GetFromJsonAsync<AppSettingsDto>("/api/v1/admin/settings"))!;
        (await superAdmin.Client.PutAsJsonAsync("/api/v1/admin/settings", current with { AppointmentPaymentsEnabled = true, PlatformFeePercent = 0 })).StatusCode.Should().Be(HttpStatusCode.OK);
        await ConfigureAsync(new TestSalonOwner(salon.Id, salon.Owner), mode, percent);
        var booked = await BookAsync(client, salon, TestSalons.NextOpenDay(api));
        await PayAsync(TransactionOf(booked));
        await EndedAgoAsync(booked.Id, TimeSpan.FromHours(170));
        await api.Services.GetRequiredService<AppointmentMaintenance>().RunOnceAsync(CancellationToken.None);
        return (admin, salon, client, booked.Id);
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
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>();
            await db.CollaboratorPayouts.Where(c => c.EstablishmentId == salon.Id).ExecuteDeleteAsync();
        }

        await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        await ResetSettingsAsync();
    }

    /// <summary>A signed-in user with a staff role (admin roles go through 2FA enrolment, as in TestAccounts).</summary>
    private async Task<UserSession> StaffSessionAsync(string role)
    {
        var http = api.CreateClient();
        var email = $"verif{role.ToLowerInvariant()}{Guid.NewGuid():N}@example.com";
        (await http.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, TestAccounts.Password, "Verif", "Test", "Client", true))).EnsureSuccessStatusCode();
        await using (var scope = api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>();
            await db.Users.Where(u => u.Email == email).ExecuteUpdateAsync(set => set.SetProperty(u => u.Roles, new List<string> { role }));
        }

        var login = await http.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, TestAccounts.Password));
        login.EnsureSuccessStatusCode();
        var challenge = (await login.Content.ReadFromJsonAsync<ChallengeResponse>())!;
        var setup = await http.PostAsJsonAsync("/api/v1/auth/2fa/setup", new ChallengeRequest(challenge.ChallengeToken));
        setup.EnsureSuccessStatusCode();
        var secret = (await setup.Content.ReadFromJsonAsync<TwoFactorSetupResponse>())!.Secret;
        var code = new Totp(Base32Encoding.ToBytes(secret)).ComputeTotp(api.Clock.GetUtcNow().UtcDateTime);
        var enable = await http.PostAsJsonAsync("/api/v1/auth/2fa/enable", new ChallengeCodeRequest(challenge.ChallengeToken, code));
        enable.EnsureSuccessStatusCode();
        var auth = (await enable.Content.ReadFromJsonAsync<AuthResponse>())!;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return new UserSession(http, auth.User.Id, email);
    }

    // ───────── S3: balance shown vs amount transferred, with a Pending collaborator advance ─────────

    [Fact]
    public async Task S3_balance_shown_equals_the_amount_a_run_transfers_when_an_advance_is_pending()
    {
        var (admin, salon, client, _) = await ArrangePaidAppointmentAsync();
        try
        {
            await using (var scope = api.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>();
                db.CollaboratorPayouts.Add(new CollaboratorPayout
                {
                    UserId = salon.Owner.UserId,
                    EstablishmentId = salon.Id,
                    CommissionAmount = 3000,
                    TipAmount = 0,
                    Amount = 3000,
                    Operator = "wave-cote-divoire",
                    Account = SalonAccount,
                    AccountName = "Awa Koné",
                    Provider = "fake",
                    TransactionId = "KCVERIFS3" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(),
                    Status = PayoutStatus.Pending,
                    CreatedAt = api.Clock.GetUtcNow(),
                });
                await db.SaveChangesAsync();
            }

            var shown = (await salon.Owner.Client.GetFromJsonAsync<PartnerPaymentsView>($"/api/v1/pro/establishments/{salon.Id}/payments"))!.Balance.Payable;

            await DailyRun.RunOnceAsync(CancellationToken.None);
            var transferred = await WithDbAsync(db => db.Payouts.Where(p => p.EstablishmentId == salon.Id && p.Status == PayoutStatus.Succeeded)
                .SumAsync(p => (decimal?)p.Amount)) ?? 0;

            transferred.Should().BePositive("the paid appointment must be transferred by the run");
            shown.Should().Be(transferred, "the balance shown must be what a run transfers (Pending advance: shown=" + shown + ", transferred=" + transferred + ")");
        }
        finally
        {
            await CleanupAsync(admin, client, salon);
        }
    }

    // ───────── S4: Admin (not SuperAdmin) writes platform settings ─────────

    [Fact]
    public async Task S4_an_admin_is_refused_when_changing_the_platform_fee()
    {
        await ResetSettingsAsync();
        using var admin = await TestAccounts.AdminAsync(api);
        using var superAdmin = await TestAccounts.SuperAdminAsync(api);
        var current = (await superAdmin.Client.GetFromJsonAsync<AppSettingsDto>("/api/v1/admin/settings"))!;
        try
        {
            var response = await admin.Client.PutAsJsonAsync("/api/v1/admin/settings", current with { PlatformFeePercent = 7 });

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "only a SuperAdmin may change platform settings");
        }
        finally
        {
            await superAdmin.Client.PutAsJsonAsync("/api/v1/admin/settings", current);
            await ResetSettingsAsync();
        }
    }

    [Fact]
    public async Task S4_an_admin_is_refused_when_switching_online_payments()
    {
        await ResetSettingsAsync();
        using var admin = await TestAccounts.AdminAsync(api);
        using var superAdmin = await TestAccounts.SuperAdminAsync(api);
        var current = (await superAdmin.Client.GetFromJsonAsync<AppSettingsDto>("/api/v1/admin/settings"))!;
        try
        {
            var response = await admin.Client.PutAsJsonAsync("/api/v1/admin/settings", current with { AppointmentPaymentsEnabled = !current.AppointmentPaymentsEnabled });

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "only a SuperAdmin may switch online payments");
        }
        finally
        {
            await superAdmin.Client.PutAsJsonAsync("/api/v1/admin/settings", current);
            await ResetSettingsAsync();
        }
    }

    // ───────── S5: AdminAccountant edits plans and creates promo codes ─────────

    [Fact]
    public async Task S5_an_accountant_is_refused_when_updating_a_plan()
    {
        using var accountant = await StaffSessionAsync("AdminAccountant");
        var plans = (await accountant.Client.GetFromJsonAsync<JsonArray>("/api/v1/admin/plans"))!;
        (await accountant.Client.GetAsync("/api/v1/admin/plans")).StatusCode.Should().Be(HttpStatusCode.OK, "sanity: the accountant can read plans");
        var plan = plans.First()!.AsObject();
        var id = plan["id"]!.GetValue<Guid>();

        // The same values sent back: nothing changes if the request is accepted.
        var response = await accountant.Client.PutAsJsonAsync($"/api/v1/admin/plans/{id}", plan);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "plans are SuperAdmin/Admin territory, not accountant");
    }

    [Fact]
    public async Task S5_an_accountant_is_refused_when_creating_a_promo_code()
    {
        using var accountant = await StaffSessionAsync("AdminAccountant");
        var code = "VERIF" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

        var response = await accountant.Client.PostAsJsonAsync("/api/v1/admin/promo-codes", new { code, percent = 5, periods = 1, isActive = true });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "promo codes change prices: not accountant territory");
    }

    // ───────── S10: manual run ignores payouts.enabled ─────────

    [Fact]
    public async Task S10_a_manual_run_transfers_nothing_when_payouts_are_disabled()
    {
        var (admin, salon, client, _) = await ArrangePaidAppointmentAsync();
        using var superAdmin = await TestAccounts.SuperAdminAsync(api);
        try
        {
            var disabled = await superAdmin.Client.PutAsJsonAsync("/api/v1/admin/settings/payouts",
                new { runHour = 9, minimumAmount = 5000, retentionHours = 168, operationsEmail = "", enabled = false, reason = "Verification S10" });
            disabled.StatusCode.Should().Be(HttpStatusCode.OK, await disabled.Content.ReadAsStringAsync());
            (await superAdmin.Client.GetFromJsonAsync<PayoutSettingsDto>("/api/v1/admin/settings/payouts"))!.Enabled.Should().BeFalse();

            var before = Payouts.Sent.Count;
            var run = await admin.Client.PostAsync("/api/v1/admin/payouts/run", null);
            var sentToSalon = Payouts.Sent.Skip(before).Count(r => r.Amount == 10000);
            var recorded = await WithDbAsync(db => db.Payouts.CountAsync(p => p.EstablishmentId == salon.Id));

            (run.StatusCode == HttpStatusCode.OK).Should().BeTrue("the manual run answered " + (int)run.StatusCode);
            sentToSalon.Should().Be(0, "payouts.enabled=false must stop every transfer, the manual run included (run answered " + (int)run.StatusCode + ", payout rows=" + recorded + ")");
            recorded.Should().Be(0);
        }
        finally
        {
            await CleanupAsync(admin, client, salon);
        }
    }

    // ───────── S16: KYC approval without the back side ─────────

    private sealed record Geo(Guid Id, string Name);

    private sealed record Country(Guid Id, string Name);

    private sealed record Category(Guid Id, string Name, string Slug, string Icon);

    [Fact]
    public async Task S16_approving_a_dossier_without_back_side_is_refused()
    {
        using var partner = await TestAccounts.PartnerAsync(api);
        using var admin = await TestAccounts.AdminAsync(api);
        using var anonymous = api.CreateClient();
        var country = (await anonymous.GetFromJsonAsync<List<Country>>("/api/v1/geo/countries"))!.Single();
        var region = (await anonymous.GetFromJsonAsync<List<Geo>>($"/api/v1/geo/countries/{country.Id}/regions"))!.Single(r => r.Name.Contains("Abidjan", StringComparison.Ordinal));
        var city = (await anonymous.GetFromJsonAsync<List<Geo>>($"/api/v1/geo/regions/{region.Id}/cities"))!.Single();
        var commune = (await anonymous.GetFromJsonAsync<List<Geo>>($"/api/v1/geo/cities/{city.Id}/communes"))!.Single(c => c.Name == "Cocody");
        var category = (await anonymous.GetFromJsonAsync<List<Category>>("/api/v1/categories"))!.Single(c => c.Slug == "salon-de-coiffure");
        var name = $"Verif S16 {Guid.NewGuid():N}";

        var create = await partner.Client.PostAsJsonAsync("/api/v1/pro/establishments", new
        {
            name,
            description = "Salon de test S16.",
            customerServicePhone = "+22507000011",
            email = (string?)null,
            categoryIds = new[] { category.Id },
            communeId = commune.Id,
            addressLine = "Rue des Tests",
            latitude = 5.36,
            longitude = -3.99,
        });
        create.EnsureSuccessStatusCode();
        var id = (await create.Content.ReadFromJsonAsync<KekeBeauty.Api.Endpoints.CreatedId>())!.Id;
        var baseUrl = $"/api/v1/pro/establishments/{id}";
        try
        {
            var hours = Enumerable.Range(1, 6).Select(day => new { dayOfWeek = day, opensAt = "09:00", closesAt = "18:00" });
            (await partner.Client.PutAsJsonAsync($"{baseUrl}/opening-hours", hours)).EnsureSuccessStatusCode();
            using (var photo = TestAccounts.FileForm(TestAccounts.Png()))
            {
                (await partner.Client.PostAsync($"{baseUrl}/media", photo)).EnsureSuccessStatusCode();
            }

            (await partner.Client.PutAsJsonAsync("/api/v1/pro/kyc", new { holderName = "Awa Koné", documentType = "NationalId", documentNumber = $"CI{Random.Shared.NextInt64(10_000_000, 99_999_999)}", documentExpiry = "2032-05-01" })).EnsureSuccessStatusCode();
            foreach (var side in new[] { "front", "back" })
            {
                using var document = TestAccounts.FileForm(TestAccounts.Png(900, 600));
                (await partner.Client.PutAsync($"/api/v1/pro/kyc/documents/{side}", document)).EnsureSuccessStatusCode();
            }

            (await partner.Client.PostAsync($"{baseUrl}/submit", null)).EnsureSuccessStatusCode();

            // The dossier reaches review with its identity but without the back image.
            await using (var scope = api.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>();
                var identity = await db.KycIdentities.SingleAsync(k => k.UserId == partner.UserId);
                identity.BackKey = null;
                await db.SaveChangesAsync();
            }

            var queue = (await admin.Client.GetFromJsonAsync<KekeBeauty.Infrastructure.Partner.QueuePage>("/api/v1/admin/kyc/queue?pageSize=50"))!;
            var review = queue.Items.Single(i => i.EstablishmentName == name);

            var approve = await admin.Client.PostAsJsonAsync($"/api/v1/admin/kyc/{review.ReviewId}/decision", new { decision = "Approve", comment = (string?)null });

            approve.StatusCode.Should().NotBe(HttpStatusCode.OK, "a dossier without the back image must not be approved (rule: recto and verso required)");
            approve.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, partner.UserId);
        }
    }
}

internal sealed record TestSalonOwner(Guid Id, UserSession Owner);
