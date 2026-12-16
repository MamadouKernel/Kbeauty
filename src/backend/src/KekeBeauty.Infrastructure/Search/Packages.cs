using KekeBeauty.Infrastructure.Persistence;
using KekeBeauty.Modules.Catalog.Domain;
using Microsoft.EntityFrameworkCore;

namespace KekeBeauty.Infrastructure.Search;

public sealed record PackagePart(Guid Id, string Name);

/// <summary>What a package contains, and what its services cost when booked one by one.</summary>
public sealed record PackageInfo(IReadOnlyList<PackagePart> Parts, decimal SeparatePrice);

public static class Packages
{
    public const int MinServices = 2;
    public const int MaxServices = 6;

    /// <summary>The content of every package among <paramref name="services"/>, by package id. Plain services have no entry.</summary>
    public static async Task<IReadOnlyDictionary<Guid, PackageInfo>> LoadAsync(
        KekeBeautyDbContext db,
        IReadOnlyList<Service> services,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var packages = services.Where(s => s.IsPackage).ToList();
        if (packages.Count == 0)
        {
            return new Dictionary<Guid, PackageInfo>();
        }

        // A salon may sell a service only inside a package: hidden ones are read too.
        var ids = packages.SelectMany(p => p.ComponentIds).Distinct().ToList();
        var parts = await db.Services.AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct);
        return packages.ToDictionary(p => p.Id, p =>
        {
            var content = p.ComponentIds.Where(parts.ContainsKey).Select(id => parts[id]).ToList();
            return new PackageInfo(content.Select(s => new PackagePart(s.Id, s.Name)).ToList(), content.Sum(s => s.EffectivePrice(now)));
        });
    }
}
