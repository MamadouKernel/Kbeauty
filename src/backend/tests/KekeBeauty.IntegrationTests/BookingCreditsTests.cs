using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using KekeBeauty.Infrastructure.Admin;
using KekeBeauty.Infrastructure.Billing;
using KekeBeauty.Infrastructure.Growth;
using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Infrastructure.Scheduling;
using KekeBeauty.Modules.Scheduling.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KekeBeauty.IntegrationTests;

/// <summary>Loyalty rewards and gift cards used while booking online: price, balance, and what comes back when the visit does not happen.</summary>
[Collection(ApiCollection.Name)]
public sealed class BookingCreditsTests(ApiFixture api)
{
    private const string Phone = "07 00 00 12 34";
    private const decimal Price = 10000; // the one-hour service of TestSalons

    private async Task<T> WithDbAsync<T>(Func<KekeBeautyDbContext, Task<T>> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>());
    }

    private static Task<HttpResponseMessage> TryBookAsync(UserSession client, Salon salon, DateTimeOffset start, bool reward = false, string? code = null) =>
        client.Client.PostAsJsonAsync("/api/v1/appointments", new BookingRequest(salon.Id, [salon.ServiceHour], null, start, Phone, null, reward, code));

    private static async Task<AppointmentDto> BookAsync(UserSession client, Salon salon, DateTimeOffset start, bool reward = false, string? code = null)
    {
        var response = await TryBookAsync(client, salon, start, reward, code);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<AppointmentDto>())!;
    }

    private static Task<HttpResponseMessage> TryQuoteAsync(UserSession client, Salon salon, bool reward, string? code) =>
        client.Client.PostAsJsonAsync("/api/v1/appointments/quote", new BookingQuoteRequest(salon.Id, [salon.ServiceHour], reward, code));

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, body);
        body.Should().Contain(code);
    }

    private static async Task<GiftCardDto> IssueAsync(Salon salon, decimal amount)
    {
        var response = await salon.Owner.Client.PostAsJsonAsync($"/api/v1/pro/establishments/{salon.Id}/gift-cards", new CreateGiftCardInput(amount, "Aya", null, null));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<GiftCardDto>())!;
    }

    private Task<decimal> BalanceAsync(Guid cardId) => WithDbAsync(db => db.GiftCards.Where(g => g.Id == cardId).Select(g => g.Balance).SingleAsync());

    private Task<int> PointsAsync(Salon salon, UserSession client) =>
        WithDbAsync(db => db.LoyaltyTransactions.Where(t => t.EstablishmentId == salon.Id && t.ClientUserId == client.UserId).SumAsync(t => t.Points));

    private static async Task SaveProgramAsync(Salon salon, decimal? rewardAmount) =>
        (await salon.Owner.Client.PutAsJsonAsync($"/api/v1/pro/establishments/{salon.Id}/loyalty",
            new LoyaltyProgramInput(true, 1, 100, "Une remise sur votre visite", rewardAmount))).EnsureSuccessStatusCode();

    private Task<int> GivePointsAsync(Salon salon, UserSession client, int points) => WithDbAsync(db =>
    {
        db.LoyaltyTransactions.Add(new LoyaltyTransaction
        {
            EstablishmentId = salon.Id,
            ClientUserId = client.UserId,
            Kind = LoyaltyTransactionKind.Earn,
            Points = points,
        });
        return db.SaveChangesAsync();
    });

    private Task SweepAsync() => api.Services.GetRequiredService<AppointmentMaintenance>().RunOnceAsync(CancellationToken.None);

    [Fact]
    public async Task A_gift_card_pays_part_of_a_booking_and_comes_back_once_when_it_is_cancelled()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, autoConfirm: true);
        using var client = await TestAccounts.ClientAsync(api);
        try
        {
            var card = await IssueAsync(salon, 4000);
            var quote = await TryQuoteAsync(client, salon, false, card.Code);
            quote.StatusCode.Should().Be(HttpStatusCode.OK, await quote.Content.ReadAsStringAsync());
            var quoted = (await quote.Content.ReadFromJsonAsync<BookingQuote>())!;
            quoted.Should().BeEquivalentTo(new { Total = Price, LoyaltyDiscount = 0m, GiftCardAmount = 4000m, AmountDue = 6000m });
            (await BalanceAsync(card.Id)).Should().Be(4000, "a quote spends nothing");

            // Typed in lower case without dashes, like at the counter.
            var booked = await BookAsync(client, salon, TestSalons.NextOpenDay(api), code: card.Code.Replace("-", " ").ToLowerInvariant());
            booked.TotalPrice.Should().Be(Price, "the card is a way to pay, not a discount");
            booked.GiftCardAmount.Should().Be(4000);
            booked.AmountDue.Should().Be(6000);
            (await BalanceAsync(card.Id)).Should().Be(0);

            // The establishment knows what is left to collect, and the card is now followed from the client's account.
            var agenda = (await salon.Owner.Client.GetFromJsonAsync<List<PartnerAppointmentDto>>($"/api/v1/pro/establishments/{salon.Id}/appointments?status=Confirmed"))!;
            agenda.Single(a => a.Id == booked.Id).AmountDue.Should().Be(6000);
            (await client.Client.GetFromJsonAsync<List<GiftCardDto>>("/api/v1/me/gift-cards"))!.Should().ContainSingle(g => g.Id == card.Id);

            (await client.Client.PostAsJsonAsync($"/api/v1/appointments/{booked.Id}/cancel", new { })).EnsureSuccessStatusCode();
            (await BalanceAsync(card.Id)).Should().Be(4000);
            await SweepAsync();
            (await BalanceAsync(card.Id)).Should().Be(4000, "the money comes back once");
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task A_loyalty_reward_lowers_the_price_and_the_points_come_back_when_the_request_is_refused()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin);
        using var client = await TestAccounts.ClientAsync(api);
        try
        {
            var start = TestSalons.NextOpenDay(api);

            // Without a value in francs the reward stays a matter for the counter.
            await SaveProgramAsync(salon, null);
            await GivePointsAsync(salon, client, 150);
            await RefusedAsync(await TryBookAsync(client, salon, start, reward: true), HttpStatusCode.Conflict, "loyalty.not_usable");

            await SaveProgramAsync(salon, 3000);
            var booked = await BookAsync(client, salon, start, reward: true);
            booked.TotalPrice.Should().Be(7000);
            booked.LoyaltyDiscount.Should().Be(3000);
            booked.AmountDue.Should().Be(7000);
            (await PointsAsync(salon, client)).Should().Be(50);

            // 50 points left: no second reward, and the refused booking holds no slot.
            await RefusedAsync(await TryBookAsync(client, salon, start.AddHours(2), reward: true), HttpStatusCode.Conflict, "loyalty.not_enough_points");
            (await WithDbAsync(db => db.Appointments.CountAsync(a => a.ClientUserId == client.UserId))).Should().Be(1);

            (await salon.Owner.Client.PostAsJsonAsync($"/api/v1/pro/appointments/{booked.Id}/reject", new RejectInput("Complet"))).EnsureSuccessStatusCode();
            (await PointsAsync(salon, client)).Should().Be(150);
            await SweepAsync();
            (await PointsAsync(salon, client)).Should().Be(150);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task Both_are_taken_off_before_the_online_payment_and_returned_when_the_hold_expires()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, autoConfirm: true);
        using var client = await TestAccounts.ClientAsync(api);
        using var superAdmin = await TestAccounts.SuperAdminAsync(api); // the payment switch and the platform fee are SuperAdmin only (S4)
        var settings = (await superAdmin.Client.GetFromJsonAsync<AppSettingsDto>("/api/v1/admin/settings"))!;
        try
        {
            (await superAdmin.Client.PutAsJsonAsync("/api/v1/admin/settings", settings with { AppointmentPaymentsEnabled = true, PlatformFeePercent = 0 })).EnsureSuccessStatusCode();
            (await salon.Owner.Client.PutAsJsonAsync($"/api/v1/pro/establishments/{salon.Id}/payment-settings",
                new PaymentSettingsDto("Full", 30, "wave-cote-divoire", "0700000001", "Awa Koné", true))).EnsureSuccessStatusCode();
            await SaveProgramAsync(salon, 3000);
            await GivePointsAsync(salon, client, 100);
            var card = await IssueAsync(salon, 2000);

            var held = await BookAsync(client, salon, TestSalons.NextOpenDay(api), reward: true, code: card.Code);
            held.Payment!.Amount.Should().Be(5000, "10 000 less the 3 000 reward and the 2 000 of the card");
            (await BalanceAsync(card.Id)).Should().Be(0);

            var past = api.Clock.GetUtcNow().AddMinutes(-1);
            await WithDbAsync(db => db.Appointments.Where(a => a.Id == held.Id).ExecuteUpdateAsync(set => set.SetProperty(a => a.ExpiresAt, past)));
            await SweepAsync();
            (await BalanceAsync(card.Id)).Should().Be(2000);
            (await PointsAsync(salon, client)).Should().Be(100);

            // A card that covers everything leaves nothing to pay online: confirmed at once.
            var big = await IssueAsync(salon, 20000);
            var covered = await BookAsync(client, salon, TestSalons.NextOpenDay(api), code: big.Code);
            covered.Payment.Should().BeNull();
            covered.Status.Should().Be("Confirmed");
            covered.AmountDue.Should().Be(0);
            (await BalanceAsync(big.Id)).Should().Be(10000);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
            await WithDbAsync(db => db.AppSettings.ExecuteDeleteAsync());
        }
    }

    [Fact]
    public async Task A_card_cannot_be_overspent_nor_used_elsewhere_or_by_someone_else()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, autoConfirm: true);
        var other = await TestSalons.PublishAsync(api, admin, autoConfirm: true);
        using var client = await TestAccounts.ClientAsync(api);
        using var thief = await TestAccounts.ClientAsync(api);
        try
        {
            var start = TestSalons.NextOpenDay(api);
            var card = await IssueAsync(salon, 10000);
            await RefusedAsync(await TryQuoteAsync(client, other, false, card.Code), HttpStatusCode.NotFound, "gift_card.not_found");
            await RefusedAsync(await TryBookAsync(client, other, start, code: card.Code), HttpStatusCode.NotFound, "gift_card.not_found");

            // Three slots booked at the same moment with the same card: it only pays once.
            var racing = await Task.WhenAll(Enumerable.Range(0, 3).Select(i => TryBookAsync(client, salon, start.AddHours(i), code: card.Code)));
            racing.Count(r => r.StatusCode == HttpStatusCode.Created).Should().Be(1);
            (await BalanceAsync(card.Id)).Should().Be(0);
            (await WithDbAsync(db => db.Appointments.CountAsync(a => a.EstablishmentId == salon.Id))).Should().Be(1, "a booking whose card was refused is not created");

            var second = await IssueAsync(salon, 5000);
            (await client.Client.PostAsJsonAsync("/api/v1/me/gift-cards", new ClaimGiftCardInput(second.Code))).EnsureSuccessStatusCode();
            await RefusedAsync(await TryBookAsync(thief, salon, start.AddHours(4), code: second.Code), HttpStatusCode.Conflict, "gift_card.already_claimed");

            var expired = api.Clock.GetUtcNow().AddDays(-1);
            await WithDbAsync(db => db.GiftCards.Where(g => g.Id == second.Id).ExecuteUpdateAsync(set => set.SetProperty(g => g.ExpiresAt, expired)));
            await RefusedAsync(await TryBookAsync(client, salon, start.AddHours(4), code: second.Code), HttpStatusCode.Conflict, "gift_card.not_usable");
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
            await TestCleanup.DeleteEstablishmentsAsync(api, other.Owner.UserId);
        }
    }

    [Fact]
    public async Task The_finances_do_not_count_the_gift_card_as_cash_collected_on_the_day()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, autoConfirm: true);
        using var client = await TestAccounts.ClientAsync(api);
        try
        {
            var card = await IssueAsync(salon, 4000);
            var booked = await BookAsync(client, salon, TestSalons.NextOpenDay(api), code: card.Code);
            var end = api.Clock.GetUtcNow().AddHours(-1);
            await WithDbAsync(db => db.Appointments.Where(a => a.Id == booked.Id).ExecuteUpdateAsync(set => set
                .SetProperty(a => a.Status, AppointmentStatus.Completed)
                .SetProperty(a => a.StartsAt, end.AddHours(-1)).SetProperty(a => a.EndsAt, end)
                .SetProperty(a => a.ServicePaidAt, end).SetProperty(a => a.ServicePaidMethod, "Cash")));

            var finances = (await salon.Owner.Client.GetFromJsonAsync<PartnerFinanceSummary>($"/api/v1/pro/establishments/{salon.Id}/finances"))!;
            finances.GrossRevenue.Should().Be(10000);
            finances.OnSiteCash.Should().Be(6000);
            finances.ByMethod.Should().Contain(m => m.Method == "Carte cadeau" && m.TotalAmount == 4000);
            finances.ByMethod.Sum(m => m.TotalAmount).Should().Be(10000);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }
}
