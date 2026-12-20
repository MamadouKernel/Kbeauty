using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using KekeBeauty.Infrastructure.Billing;
using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Infrastructure.Scheduling;
using KekeBeauty.Modules.Billing.Domain;
using KekeBeauty.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace KekeBeauty.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class BillingTests(ApiFixture api)
{
    private static string Sub(Salon salon) => $"/api/v1/pro/establishments/{salon.Id}/subscription";

    private static Task<SubscriptionOverview> OverviewAsync(Salon salon) =>
        salon.Owner.Client.GetFromJsonAsync<SubscriptionOverview>(Sub(salon))!;

    private static Task<HttpResponseMessage> EnableBookingAsync(Salon salon) =>
        salon.Owner.Client.PutAsJsonAsync($"/api/v1/pro/establishments/{salon.Id}/booking-settings", new BookingSettingsDto(true, false, 0, 60, 120, 30));

    private async Task<Salon> FreeSalonAsync()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        return await TestSalons.PublishAsync(api, admin, subscribe: false);
    }

    private async Task WithDbAsync(Func<KekeBeautyDbContext, Task> action)
    {
        await using var scope = api.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>());
    }

    private async Task RunMaintenanceAsync() => await api.Services.GetRequiredService<BillingMaintenance>().RunOnceAsync(CancellationToken.None);

    [Fact]
    public async Task Plans_are_public_and_the_free_plan_locks_premium_features()
    {
        using var anonymous = api.CreateClient();
        var plans = (await anonymous.GetFromJsonAsync<List<PlanDto>>("/api/v1/plans"))!;
        plans.Select(p => p.Code).Should().Equal("free", "premium");
        var premium = plans.Single(p => p.Code == "premium").Features;
        premium.Should().BeEquivalentTo(new PlanFeaturesDto(true, true, 30, true, true), options => options.Excluding(f => f.Perks));
        premium.Perks.Should().BeNullOrEmpty();

        var salon = await FreeSalonAsync();
        try
        {
            var overview = await OverviewAsync(salon);
            overview.EffectivePlanCode.Should().Be("free");
            overview.Subscription.Should().BeNull();

            var enable = await EnableBookingAsync(salon);
            enable.StatusCode.Should().Be(HttpStatusCode.PaymentRequired);
            (await enable.Content.ReadAsStringAsync()).Should().Contain("plan.feature_required");
            (await salon.Owner.Client.GetAsync($"/api/v1/pro/establishments/{salon.Id}/stats")).StatusCode.Should().Be(HttpStatusCode.PaymentRequired);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task Paying_activates_the_plan_unlocks_booking_and_issues_a_numbered_invoice()
    {
        var salon = await FreeSalonAsync();
        try
        {
            var checkout = await TestSalons.SubscribePremiumAsync(salon.Owner, salon.Id, pay: false);
            checkout.PaymentUrl.Should().Contain("/paiement/simulation?tx=");

            // Not paid yet: nothing is unlocked.
            (await OverviewAsync(salon)).Subscription!.Status.Should().Be("PendingPayment");
            (await EnableBookingAsync(salon)).StatusCode.Should().Be(HttpStatusCode.PaymentRequired);

            (await salon.Owner.Client.PostAsJsonAsync($"/api/v1/dev/payments/{checkout.TransactionId}/simulate", new { status = "accepted" }))
                .StatusCode.Should().Be(HttpStatusCode.NoContent);

            var overview = await OverviewAsync(salon);
            overview.EffectivePlanCode.Should().Be("premium");
            overview.Subscription!.Status.Should().Be("Active");
            overview.Subscription.CommitmentEndDate.Should().BeAfter(overview.Subscription.StartDate!.Value.AddMonths(11));
            (await EnableBookingAsync(salon)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await salon.Owner.Client.GetAsync($"/api/v1/pro/establishments/{salon.Id}/stats")).StatusCode.Should().Be(HttpStatusCode.OK);

            var invoices = (await salon.Owner.Client.GetFromJsonAsync<List<InvoiceDto>>("/api/v1/pro/invoices"))!;
            var invoice = invoices.Should().ContainSingle().Subject;
            invoice.Status.Should().Be("Paid");
            invoice.Number.Should().MatchRegex(@"^KB-\d{4}-\d{6}$");
            invoice.Amount.Should().Be(15000);

            var pdf = await salon.Owner.Client.GetAsync($"/api/v1/pro/invoices/{invoice.Id}/pdf");
            pdf.StatusCode.Should().Be(HttpStatusCode.OK);
            pdf.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
            (await pdf.Content.ReadAsByteArrayAsync()).Take(5).Should().Equal("%PDF-"u8.ToArray());

            // A second subscription while one is running is refused.
            var again = await salon.Owner.Client.PostAsJsonAsync(Sub(salon), new SubscribeInput("premium", "Annual"));
            again.StatusCode.Should().Be(HttpStatusCode.Conflict);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task Notifications_are_idempotent_and_refused_or_mismatched_payments_do_not_activate()
    {
        var salon = await FreeSalonAsync();
        try
        {
            var refused = await TestSalons.SubscribePremiumAsync(salon.Owner, salon.Id, pay: false);
            (await salon.Owner.Client.PostAsJsonAsync($"/api/v1/dev/payments/{refused.TransactionId}/simulate", new { status = "refused" })).EnsureSuccessStatusCode();
            (await OverviewAsync(salon)).Subscription!.Status.Should().Be("PendingPayment");

            // Retrying from the invoice starts a fresh transaction; a different amount reported by the provider is refused.
            var retry = (await (await salon.Owner.Client.PostAsync($"/api/v1/pro/invoices/{refused.InvoiceId}/pay", null)).Content.ReadFromJsonAsync<CheckoutDto>())!;
            retry.TransactionId.Should().NotBe(refused.TransactionId);
            api.Services.GetRequiredService<FakePaymentGateway>().OverrideAmount(retry.TransactionId, 1);
            (await salon.Owner.Client.PostAsJsonAsync($"/api/v1/dev/payments/{retry.TransactionId}/simulate", new { status = "accepted" })).EnsureSuccessStatusCode();
            (await OverviewAsync(salon)).Subscription!.Status.Should().Be("PendingPayment");

            var good = (await (await salon.Owner.Client.PostAsync($"/api/v1/pro/invoices/{refused.InvoiceId}/pay", null)).Content.ReadFromJsonAsync<CheckoutDto>())!;
            for (var i = 0; i < 3; i++)
            {
                (await salon.Owner.Client.PostAsJsonAsync($"/api/v1/dev/payments/{good.TransactionId}/simulate", new { status = "accepted" })).EnsureSuccessStatusCode();
            }

            (await OverviewAsync(salon)).Subscription!.Status.Should().Be("Active");
            await WithDbAsync(async db =>
            {
                var payments = await db.Payments.Where(p => p.InvoiceId == refused.InvoiceId).ToListAsync();
                payments.Count(p => p.Status == PaymentStatus.Succeeded).Should().Be(1);
                payments.Count(p => p.Status == PaymentStatus.Failed).Should().Be(2);
                (await db.PaymentWebhookEvents.CountAsync(e => e.EventId == good.TransactionId)).Should().Be(1);
            });
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task An_invoice_paid_twice_activates_once_and_alerts_operations_to_refund_the_second_payment()
    {
        const string Ops = "ops-double-payment@example.com";
        var salon = await FreeSalonAsync();
        await WithDbAsync(async db =>
        {
            db.AppSettings.Add(new Modules.Administration.Domain.AppSetting { Key = Infrastructure.Admin.PayoutSettingsService.OperationsEmailKey, Value = Ops, UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        });
        try
        {
            // Two payment pages opened for the same invoice, both paid.
            var first = await TestSalons.SubscribePremiumAsync(salon.Owner, salon.Id, pay: false);
            var second = (await (await salon.Owner.Client.PostAsync($"/api/v1/pro/invoices/{first.InvoiceId}/pay", null)).Content.ReadFromJsonAsync<CheckoutDto>())!;
            foreach (var tx in new[] { first.TransactionId, second.TransactionId })
            {
                (await salon.Owner.Client.PostAsJsonAsync($"/api/v1/dev/payments/{tx}/simulate", new { status = "accepted" })).EnsureSuccessStatusCode();
            }

            (await OverviewAsync(salon)).Subscription!.Status.Should().Be("Active");
            (await api.Emails.WaitForAsync(Ops, "Paiement en trop")).TextBody.Should().Contain(second.TransactionId);
        }
        finally
        {
            await WithDbAsync(db => db.AppSettings.Where(a => a.Key == Infrastructure.Admin.PayoutSettingsService.OperationsEmailKey).ExecuteDeleteAsync());
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task Webhook_rejects_unsigned_calls_and_unknown_providers()
    {
        using var anonymous = api.CreateClient();
        var body = new FormUrlEncodedContent(new Dictionary<string, string> { ["cpm_trans_id"] = "KBFAKE" });

        (await anonymous.PostAsync("/api/v1/webhooks/payments/fake", body)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.PostAsync("/api/v1/webhooks/payments/nobody", body)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        using var signed = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/payments/fake") { Content = body };
        signed.Headers.Add("x-token", api.Services.GetRequiredService<IOptions<PaymentsOptions>>().Value.FakeSecret);
        (await anonymous.SendAsync(signed)).StatusCode.Should().Be(HttpStatusCode.OK, "an unknown transaction is acknowledged and ignored");
    }

    [Fact]
    public async Task A_notification_for_a_payment_that_is_already_final_is_acknowledged_so_the_provider_stops_retrying()
    {
        var salon = await FreeSalonAsync();
        try
        {
            var checkout = await TestSalons.SubscribePremiumAsync(salon.Owner, salon.Id, pay: false);
            (await salon.Owner.Client.PostAsJsonAsync($"/api/v1/dev/payments/{checkout.TransactionId}/simulate", new { status = "refused" })).EnsureSuccessStatusCode();

            // The payment is final. The provider now only says "pending" (an invoice it never had, a late retry...): answering 503 would make it
            // retry for ever a notification that can no longer change anything.
            await WithDbAsync(async db => await db.PaymentWebhookEvents.ExecuteDeleteAsync()); // the earlier notification must not make this one a duplicate
            api.Services.GetRequiredService<FakePaymentGateway>().Settle(checkout.TransactionId, GatewayStatus.Pending);
            using var anonymous = api.CreateClient();
            using var signed = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/payments/fake")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["cpm_trans_id"] = checkout.TransactionId }),
            };
            signed.Headers.Add("x-token", api.Services.GetRequiredService<IOptions<PaymentsOptions>>().Value.FakeSecret);

            (await anonymous.SendAsync(signed)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await OverviewAsync(salon)).Subscription!.Status.Should().Be("PendingPayment");
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task An_unpaid_invoice_closes_booking_after_the_grace_period_and_paying_reopens_it()
    {
        var salon = await FreeSalonAsync();
        try
        {
            await TestSalons.SubscribePremiumAsync(salon.Owner, salon.Id);
            (await EnableBookingAsync(salon)).EnsureSuccessStatusCode();
            using var client = api.CreateClient();
            (await client.GetAsync($"/api/v1/establishments/{salon.Slug}/booking")).StatusCode.Should().Be(HttpStatusCode.OK);

            // The paid period ended ten days ago and the next invoice was never settled.
            await WithDbAsync(db => db.Subscriptions.Where(s => s.EstablishmentId == salon.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.CurrentPeriodEnd, api.Clock.GetUtcNow().AddDays(-10))));
            await RunMaintenanceAsync();
            await RunMaintenanceAsync();

            var overview = await OverviewAsync(salon);
            overview.Subscription!.Status.Should().Be("PastDue");
            overview.EffectivePlanCode.Should().Be("free");
            (await client.GetAsync($"/api/v1/establishments/{salon.Slug}/booking")).StatusCode.Should().Be(HttpStatusCode.Conflict, "booking is closed while unpaid");

            var invoices = (await salon.Owner.Client.GetFromJsonAsync<List<InvoiceDto>>("/api/v1/pro/invoices"))!;
            invoices.Should().HaveCount(2, "the maintenance is idempotent");
            var overdue = invoices.Single(i => i.Status == "Overdue");
            (await salon.Owner.Client.GetFromJsonAsync<NotificationList>("/api/v1/me/notifications"))!
                .Items.Should().Contain(n => n.TemplateCode == "billing.past_due");

            var checkout = (await (await salon.Owner.Client.PostAsync($"/api/v1/pro/invoices/{overdue.Id}/pay", null)).Content.ReadFromJsonAsync<CheckoutDto>())!;
            (await salon.Owner.Client.PostAsJsonAsync($"/api/v1/dev/payments/{checkout.TransactionId}/simulate", new { status = "accepted" })).EnsureSuccessStatusCode();

            (await OverviewAsync(salon)).Subscription!.Status.Should().Be("Active");
            (await client.GetAsync($"/api/v1/establishments/{salon.Slug}/booking")).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task Cancelling_ends_the_plan_at_the_end_of_the_commitment()
    {
        var salon = await FreeSalonAsync();
        try
        {
            await TestSalons.SubscribePremiumAsync(salon.Owner, salon.Id);
            var subscription = (await OverviewAsync(salon)).Subscription!;
            (await salon.Owner.Client.DeleteAsync($"/api/v1/pro/subscriptions/{subscription.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

            // Still premium until the commitment is over.
            await RunMaintenanceAsync();
            var running = await OverviewAsync(salon);
            running.Subscription!.CancelAtCommitmentEnd.Should().BeTrue();
            running.EffectivePlanCode.Should().Be("premium");

            await WithDbAsync(db => db.Subscriptions.Where(s => s.Id == subscription.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.CommitmentEndDate, api.Clock.GetUtcNow().AddDays(-1))));
            await RunMaintenanceAsync();

            var ended = await OverviewAsync(salon);
            ended.Subscription.Should().BeNull();
            ended.EffectivePlanCode.Should().Be("free");
            await WithDbAsync(async db => (await db.Establishments.AsNoTracking().SingleAsync(e => e.Id == salon.Id)).BookingAllowed.Should().BeFalse());
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task A_price_change_leaves_existing_subscriptions_untouched()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await FreeSalonAsync();
        var original = (await admin.Client.GetFromJsonAsync<List<PlanDto>>("/api/v1/admin/plans"))!.Single(p => p.Code == "premium");
        try
        {
            await TestSalons.SubscribePremiumAsync(salon.Owner, salon.Id);

            var changed = await admin.Client.PutAsJsonAsync($"/api/v1/admin/plans/{original.Id}",
                new PlanUpdate(original.Name, 20000, 200000, original.Features, true));
            changed.EnsureSuccessStatusCode();

            (await OverviewAsync(salon)).Subscription!.UnitPrice.Should().Be(15000);
            using var anonymous = api.CreateClient();
            (await anonymous.GetFromJsonAsync<List<PlanDto>>("/api/v1/plans"))!.Single(p => p.Code == "premium").MonthlyPrice.Should().Be(20000);
            await WithDbAsync(async db => (await db.PlanPriceHistory.CountAsync(h => h.PlanId == original.Id)).Should().BeGreaterThan(0));

            // Not an admin: no access.
            (await salon.Owner.Client.GetAsync("/api/v1/admin/plans")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
        finally
        {
            await admin.Client.PutAsJsonAsync($"/api/v1/admin/plans/{original.Id}", new PlanUpdate(original.Name, original.MonthlyPrice, original.AnnualPrice, original.Features, original.IsActive));
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task Subscriptions_and_invoices_belong_to_their_owner()
    {
        var salon = await FreeSalonAsync();
        using var intruder = await TestAccounts.PartnerAsync(api);
        try
        {
            var checkout = await TestSalons.SubscribePremiumAsync(salon.Owner, salon.Id);

            (await intruder.Client.GetAsync(Sub(salon))).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await intruder.Client.PostAsJsonAsync(Sub(salon), new SubscribeInput("premium", "Monthly"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await intruder.Client.GetAsync($"/api/v1/pro/invoices/{checkout.InvoiceId}/pdf")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await intruder.Client.PostAsync($"/api/v1/pro/invoices/{checkout.InvoiceId}/pay", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await intruder.Client.DeleteAsync($"/api/v1/pro/subscriptions/{checkout.SubscriptionId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await intruder.Client.GetFromJsonAsync<List<InvoiceDto>>("/api/v1/pro/invoices"))!.Should().BeEmpty();
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task Refreshing_after_the_return_from_the_payment_page_settles_a_payment_the_provider_never_notified()
    {
        var salon = await FreeSalonAsync();
        try
        {
            var checkout = await TestSalons.SubscribePremiumAsync(salon.Owner, salon.Id, pay: false);
            var refresh = $"{Sub(salon)}/refresh";

            // The customer is back but has not paid: the provider still says pending, nothing changes.
            var waiting = await salon.Owner.Client.PostAsync(refresh, null);
            waiting.StatusCode.Should().Be(HttpStatusCode.OK);
            (await waiting.Content.ReadFromJsonAsync<int>()).Should().Be(0);
            (await OverviewAsync(salon)).Subscription!.Status.Should().Be("PendingPayment");

            // The customer pays, and the provider sends no notification at all.
            api.Services.GetRequiredService<FakePaymentGateway>().Settle(checkout.TransactionId, GatewayStatus.Accepted).Should().BeTrue();
            (await OverviewAsync(salon)).Subscription!.Status.Should().Be("PendingPayment");

            var settled = await salon.Owner.Client.PostAsync(refresh, null);
            settled.StatusCode.Should().Be(HttpStatusCode.OK);
            (await settled.Content.ReadFromJsonAsync<int>()).Should().Be(1);
            (await OverviewAsync(salon)).Subscription!.Status.Should().Be("Active");
            (await salon.Owner.Client.GetFromJsonAsync<List<InvoiceDto>>("/api/v1/pro/invoices"))!.Should().ContainSingle().Which.Status.Should().Be("Paid");

            // Asking again is harmless: nothing is pending any more.
            (await (await salon.Owner.Client.PostAsync(refresh, null)).Content.ReadFromJsonAsync<int>()).Should().Be(0);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task Refreshing_never_trusts_a_changed_amount_and_is_reserved_to_the_owner()
    {
        var salon = await FreeSalonAsync();
        using var intruder = await TestAccounts.PartnerAsync(api);
        try
        {
            var checkout = await TestSalons.SubscribePremiumAsync(salon.Owner, salon.Id, pay: false);
            var refresh = $"{Sub(salon)}/refresh";

            // Somebody else's establishment: same answer as an unknown one, and nothing is read from the provider.
            (await intruder.Client.PostAsync(refresh, null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
            using var anonymous = api.CreateClient();
            (await anonymous.PostAsync(refresh, null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

            // The provider reports another amount than the one requested: the payment is refused, the plan stays locked.
            var gateway = api.Services.GetRequiredService<FakePaymentGateway>();
            gateway.OverrideAmount(checkout.TransactionId, 1);
            gateway.Settle(checkout.TransactionId, GatewayStatus.Accepted);
            (await salon.Owner.Client.PostAsync(refresh, null)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await OverviewAsync(salon)).Subscription!.Status.Should().Be("PendingPayment");
            (await EnableBookingAsync(salon)).StatusCode.Should().Be(HttpStatusCode.PaymentRequired);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task Refreshing_is_rate_limited_per_user_so_the_provider_cannot_be_hammered_through_the_api()
    {
        var salon = await FreeSalonAsync();
        using var other = await TestAccounts.PartnerAsync(api);
        try
        {
            var url = $"{Sub(salon)}/refresh";

            // 40 calls a minute per user (fixed one-minute windows: the first refusal comes after 40 calls, or up to 80 if the window
            // rolled over in between). The subscription page itself polls at most 30 times a minute.
            var statuses = new List<HttpStatusCode>();
            for (var i = 0; i < 90 && !statuses.Contains(HttpStatusCode.TooManyRequests); i++)
            {
                statuses.Add((await salon.Owner.Client.PostAsync(url, null)).StatusCode);
            }

            statuses.Should().Contain(HttpStatusCode.TooManyRequests);
            statuses.Take(40).Should().AllBeEquivalentTo(HttpStatusCode.OK);

            // The ceiling follows the user, not the address: someone else on the same address is not slowed down by it.
            (await other.Client.PostAsync(url, null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task The_photo_limit_follows_the_plan()
    {
        var salon = await FreeSalonAsync();
        try
        {
            var detailUrl = $"/api/v1/pro/establishments/{salon.Id}";
            (await salon.Owner.Client.GetFromJsonAsync<KekeBeauty.Infrastructure.Partner.PartnerEstablishmentDetail>(detailUrl))!.MaxPhotos.Should().Be(5);

            await TestSalons.SubscribePremiumAsync(salon.Owner, salon.Id);
            (await salon.Owner.Client.GetFromJsonAsync<KekeBeauty.Infrastructure.Partner.PartnerEstablishmentDetail>(detailUrl))!.MaxPhotos.Should().Be(30);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task Demo_establishments_left_without_a_subscription_get_their_premium_plan_back()
    {
        await WithDbAsync(async db =>
        {
            var demoIds = await db.Establishments.Where(e => e.OwnerUserId == null && e.BookingEnabled).Select(e => e.Id).ToListAsync();
            demoIds.Should().NotBeEmpty();
            await db.Subscriptions.Where(s => demoIds.Contains(s.EstablishmentId)).ExecuteDeleteAsync();
            await db.Establishments.Where(e => demoIds.Contains(e.Id)).ExecuteUpdateAsync(set => set.SetProperty(e => e.BookingAllowed, false));

            await DemoDataSeeder.SeedAsync(db);
            await DemoDataSeeder.SeedAsync(db); // idempotent

            (await db.Subscriptions.CountAsync(s => demoIds.Contains(s.EstablishmentId) && s.Status == SubscriptionStatus.Active)).Should().Be(demoIds.Count);
            (await db.Establishments.CountAsync(e => demoIds.Contains(e.Id) && e.BookingAllowed)).Should().Be(demoIds.Count);
        });
    }
}
