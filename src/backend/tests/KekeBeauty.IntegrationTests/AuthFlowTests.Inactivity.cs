using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Modules.Identity.Application;
using KekeBeauty.Modules.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KekeBeauty.IntegrationTests;

public sealed partial class AuthFlowTests
{
    [Fact]
    public async Task Login_with_an_address_that_has_no_account_says_so_instead_of_wrong_password()
    {
        using var client = api.CreateClient();
        var email = NewEmail();
        await RegisterAsync(client, email);

        var unknown = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(NewEmail(), Password));
        var wrongPassword = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, "Mauvais@Mot2passe"));

        (await unknown.Content.ReadFromJsonAsync<Dictionary<string, object?>>())!["code"]!.ToString().Should().Be("auth.unknown_account");
        (await wrongPassword.Content.ReadFromJsonAsync<Dictionary<string, object?>>())!["code"]!.ToString().Should().Be("auth.invalid_credentials");
    }

    [Fact]
    public async Task A_dormant_client_signs_back_in_with_the_right_password()
    {
        var email = NewEmail();
        using var client = api.CreateClient();
        await RegisterAsync(client, email);

        using (var scope = api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KekeBeautyDbContext>();
            var user = await db.Users.SingleAsync(u => u.Email == email);
            user.MarkDormant();
            await db.SaveChangesAsync();
        }

        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, Password));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var check = api.Services.CreateScope();
        (await check.ServiceProvider.GetRequiredService<KekeBeautyDbContext>().Users.SingleAsync(u => u.Email == email))
            .Status.Should().Be(UserStatus.Active);
    }
}
