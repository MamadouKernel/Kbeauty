using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using KekeBeauty.Infrastructure.Admin;
using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Infrastructure.Scheduling;
using KekeBeauty.Modules.Scheduling.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KekeBeauty.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class AdminTrendsTests(ApiFixture api)
{
    [Fact]
    public async Task Curves_count_each_fact_on_its_own_day_and_month()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        Task<AdminTrendsDto?> Read(string period) => admin.Client.GetFromJsonAsync<AdminTrendsDto>($"/api/v1/admin/dashboard/trends?period={period}");
        var daysBefore = (await Read("days"))!;
        var monthsBefore = (await Read("months"))!;
        var today = DateOnly.FromDateTime(api.Clock.GetUtcNow().UtcDateTime);
        daysBefore.Points.Should().HaveCount(30);
        daysBefore.Points[^1].Start.Should().Be(today);
        monthsBefore.Points.Should().HaveCount(12);
        monthsBefore.Points[^1].Start.Should().Be(new DateOnly(today.Year, today.Month, 1));
        monthsBefore.Points.Select(p => p.Start).Should().OnlyHaveUniqueItems().And.BeInAscendingOrder();

        var salon = await TestSalons.PublishAsync(api, admin, subscribe: true, autoConfirm: true);
        using var client = await TestAccounts.ClientAsync(api);
        try
        {
            var response = await client.Client.PostAsJsonAsync(
                "/api/v1/appointments",
                new BookingRequest(salon.Id, [salon.ServiceHour], null, TestSalons.NextOpenDay(api, 3), "07 00 00 12 34", null));
            response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
            var appointment = (await response.Content.ReadFromJsonAsync<AppointmentDto>())!;

            // The visit took place ten days ago.
            var visit = api.Clock.GetUtcNow().AddDays(-10);
            await using (var scope = api.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>();
                await db.Appointments.Where(a => a.Id == appointment.Id).ExecuteUpdateAsync(set => set
                    .SetProperty(a => a.Status, AppointmentStatus.Completed)
                    .SetProperty(a => a.StartsAt, visit)
                    .SetProperty(a => a.EndsAt, visit.AddHours(1)));
            }

            var days = (await Read("days"))!;
            var months = (await Read("months"))!;

            // Booked today, earned on the day of the visit.
            days.Points[^1].Bookings.Should().Be(daysBefore.Points[^1].Bookings + 1);
            days.Points[^11].CompletedVolume.Should().Be(daysBefore.Points[^11].CompletedVolume + 10000);
            days.Points[^1].CompletedVolume.Should().Be(daysBefore.Points[^1].CompletedVolume);
            days.Points[^1].NewUsers.Should().Be(daysBefore.Points[^1].NewUsers + 2);

            months.Points.Sum(p => p.CompletedVolume).Should().Be(monthsBefore.Points.Sum(p => p.CompletedVolume) + 10000);
            months.Points.Sum(p => p.SubscriptionRevenue).Should().BeGreaterThan(monthsBefore.Points.Sum(p => p.SubscriptionRevenue));
            (await client.Client.GetAsync("/api/v1/admin/dashboard/trends")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }
}
