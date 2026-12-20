using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using KekeBeauty.Infrastructure.Admin;
using KekeBeauty.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KekeBeauty.IntegrationTests;

/// <summary>The payout parameters: SuperAdmin only, validated, audited with a mandatory reason.</summary>
[Collection(ApiCollection.Name)]
public sealed class PayoutSettingsTests(ApiFixture api)
{
    private const string Route = "/api/v1/admin/settings/payouts";

    private static object Body(int runHour = 9, string reason = "Ajustement de test") =>
        new { runHour, minimumAmount = 5000, retentionHours = 168, operationsEmail = "", enabled = true, reason };

    [Fact]
    public async Task An_admin_who_is_not_superadmin_gets_403_on_read_and_write()
    {
        using var admin = await TestAccounts.AdminAsync(api);

        (await admin.Client.PutAsJsonAsync(Route, Body())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await admin.Client.GetAsync(Route)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_superadmin_writes_validated_values_and_must_give_a_reason()
    {
        using var superAdmin = await TestAccounts.SuperAdminAsync(api);
        try
        {
            (await superAdmin.Client.PutAsJsonAsync(Route, Body(runHour: 24))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await superAdmin.Client.PutAsJsonAsync(Route, Body(reason: "ab"))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

            (await superAdmin.Client.PutAsJsonAsync(Route, Body(runHour: 18))).StatusCode.Should().Be(HttpStatusCode.OK);
            (await superAdmin.Client.GetFromJsonAsync<PayoutSettingsDto>(Route))!.RunHour.Should().Be(18);

            await using var scope = api.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>();
            // The audit data is jsonb: EF cannot translate Contains on it, so the reason is searched among the rows read.
            var audited = await db.AuditLogs.Where(a => a.Action == "settings.payouts.update").Select(a => a.Data).ToListAsync();
            audited.Should().Contain(d => d != null && d.Contains("Ajustement de test"));
        }
        finally
        {
            await using var scope = api.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>();
            await db.AppSettings.Where(s => s.Key.StartsWith("payouts.")).ExecuteDeleteAsync();
        }
    }
}
