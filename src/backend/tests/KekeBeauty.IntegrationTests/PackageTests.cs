using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using KekeBeauty.Infrastructure.Partner;
using KekeBeauty.Infrastructure.Scheduling;
using KekeBeauty.Infrastructure.Search;

namespace KekeBeauty.IntegrationTests;

/// <summary>Packages: several services of a salon sold together, at one price.</summary>
[Collection(ApiCollection.Name)]
public sealed class PackageTests(ApiFixture api)
{
    private const string Phone = "07 00 00 12 34";

    private static ServiceInput Package(Guid categoryId, params Guid[] parts) =>
        new("Forfait Beauté", null, 12000, "Fixed", 80, categoryId, null, true, true, ComponentIds: parts);

    private static async Task<Guid> CreatedIdAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<Dictionary<string, Guid>>())!["id"];
    }

    [Fact]
    public async Task A_package_is_sold_at_its_own_price_and_keeps_its_content_in_the_appointment()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, subscribe: true, autoConfirm: true);
        using var client = await TestAccounts.ClientAsync(api);
        using var visitor = api.CreateClient();
        var baseUrl = $"/api/v1/pro/establishments/{salon.Id}";
        try
        {
            var owner = salon.Owner.Client;
            var categoryId = (await owner.GetFromJsonAsync<PartnerEstablishmentDetail>(baseUrl))!.CategoryIds[0];
            var packageId = await CreatedIdAsync(await owner.PostAsJsonAsync($"{baseUrl}/services", Package(categoryId, salon.ServiceHour, salon.ServiceHalfHour)));

            // Everybody sees what it contains and what the services cost one by one.
            var fiche = (await visitor.GetFromJsonAsync<EstablishmentDetails>($"/api/v1/establishments/{salon.Slug}"))!;
            var shown = fiche.ServiceGroups.SelectMany(g => g.Services).Single(s => s.Id == packageId);
            shown.Package!.Parts.Select(p => p.Name).Should().Equal("Coupe longue", "Brushing");
            shown.Package.SeparatePrice.Should().Be(15000);

            // Booked once, at its own price and duration.
            var start = TestSalons.NextOpenDay(api, 3);
            var response = await client.Client.PostAsJsonAsync("/api/v1/appointments", new BookingRequest(salon.Id, [packageId], null, start, Phone, null));
            response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
            var booked = (await response.Content.ReadFromJsonAsync<AppointmentDto>())!;
            booked.TotalPrice.Should().Be(12000);
            (booked.EndsAt - booked.StartsAt).Should().Be(TimeSpan.FromMinutes(80));

            // Neither together with a service it already contains.
            (await client.Client.PostAsJsonAsync("/api/v1/appointments", new BookingRequest(salon.Id, [packageId, salon.ServiceHour], null, start.AddDays(1), Phone, null)))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest);

            // A service sold inside a package cannot disappear; a later change of the package leaves the appointment as it was.
            (await owner.DeleteAsync($"{baseUrl}/services/{salon.ServiceHour}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await owner.PutAsJsonAsync($"{baseUrl}/services/{packageId}", Package(categoryId) with { ComponentIds = null })).EnsureSuccessStatusCode();
            (await owner.DeleteAsync($"{baseUrl}/services/{salon.ServiceHour}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
            var mine = await client.Client.GetStringAsync("/api/v1/me/appointments");
            mine.Should().Contain("\"included\":[\"Coupe longue\",\"Brushing\"]");
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }

    [Fact]
    public async Task A_package_accepts_only_several_plain_services_of_the_salon()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, subscribe: true, autoConfirm: true);
        var other = await TestSalons.PublishAsync(api, admin, subscribe: true, autoConfirm: true);
        var baseUrl = $"/api/v1/pro/establishments/{salon.Id}";
        try
        {
            var owner = salon.Owner.Client;
            var categoryId = (await owner.GetFromJsonAsync<PartnerEstablishmentDetail>(baseUrl))!.CategoryIds[0];
            var packageId = await CreatedIdAsync(await owner.PostAsJsonAsync($"{baseUrl}/services", Package(categoryId, salon.ServiceHour, salon.ServiceHalfHour)));

            foreach (var refused in new[]
            {
                Package(categoryId, salon.ServiceHour),
                Package(categoryId, salon.ServiceHour, salon.ServiceHour),
                Package(categoryId, salon.ServiceHour, other.ServiceHour),
                Package(categoryId, salon.ServiceHour, packageId),
                Package(categoryId, salon.ServiceHour, salon.ServiceHalfHour) with { PriceType = "From" },
            })
            {
                (await owner.PostAsJsonAsync($"{baseUrl}/services", refused)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            }

            // Neither itself, nor a service that another package contains.
            (await owner.PutAsJsonAsync($"{baseUrl}/services/{packageId}", Package(categoryId, salon.ServiceHour, packageId))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await owner.PutAsJsonAsync($"{baseUrl}/services/{salon.ServiceHour}", Package(categoryId, salon.ServiceHalfHour, packageId))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId, other.Owner.UserId);
        }
    }

    [Fact]
    public async Task A_package_is_given_to_somebody_who_performs_all_its_services()
    {
        using var admin = await TestAccounts.AdminAsync(api);
        var salon = await TestSalons.PublishAsync(api, admin, subscribe: true, autoConfirm: true);
        using var visitor = api.CreateClient();
        var baseUrl = $"/api/v1/pro/establishments/{salon.Id}";
        try
        {
            var owner = salon.Owner.Client;
            var categoryId = (await owner.GetFromJsonAsync<PartnerEstablishmentDetail>(baseUrl))!.CategoryIds[0];
            var packageId = await CreatedIdAsync(await owner.PostAsJsonAsync($"{baseUrl}/services", Package(categoryId, salon.ServiceHour, salon.ServiceHalfHour)));
            (await owner.PostAsJsonAsync($"{baseUrl}/resources", new ResourceInput("Complète", [salon.ServiceHour, salon.ServiceHalfHour], true))).EnsureSuccessStatusCode();
            (await owner.PostAsJsonAsync($"{baseUrl}/resources", new ResourceInput("Coupe seule", [salon.ServiceHour], true))).EnsureSuccessStatusCode();

            var info = (await visitor.GetFromJsonAsync<BookingInfo>($"/api/v1/establishments/{salon.Slug}/booking"))!;

            info.Resources.Single(r => r.Name == "Complète").ServiceIds.Should().Contain(packageId);
            info.Resources.Single(r => r.Name == "Coupe seule").ServiceIds.Should().NotContain(packageId);
        }
        finally
        {
            await TestCleanup.DeleteEstablishmentsAsync(api, salon.Owner.UserId);
        }
    }
}
