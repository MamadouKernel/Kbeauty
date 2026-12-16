using System.Text;
using FluentAssertions;
using KekeBeauty.Infrastructure.Storage;
using Microsoft.Extensions.Options;

namespace KekeBeauty.UnitTests;

public sealed class DiskFileStorageTests : IDisposable
{
    private const string Bucket = "public-media";
    private const string Key = "uploads/salon/photo.webp";
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"keke-storage-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    /// <summary>A new instance each time, as after a restart of the application.</summary>
    private DiskFileStorage Storage() => new(Options.Create(new StorageOptions { Provider = "Disk", Path = _folder }));

    private static MemoryStream Text(string value) => new(Encoding.UTF8.GetBytes(value));

    private static async Task<string> ReadAsync(Stream stream)
    {
        await using (stream)
        {
            using var reader = new StreamReader(stream);
            return await reader.ReadToEndAsync();
        }
    }

    [Fact]
    public async Task A_file_survives_a_restart_and_can_be_replaced()
    {
        await Storage().PutAsync(Bucket, Key, Text("first"), "image/webp");
        await Storage().PutAsync(Bucket, Key, Text("second"), "image/webp");

        var file = await Storage().OpenReadAsync(Bucket, Key);

        file!.ContentType.Should().Be("image/webp");
        (await ReadAsync(file.Content)).Should().Be("second");
        (await Storage().StatAsync(Bucket, Key))!.Length.Should().Be(6);
        Directory.GetFiles(_folder, "*.partial", SearchOption.AllDirectories).Should().BeEmpty();
    }

    [Fact]
    public async Task A_range_is_inclusive_and_stops_at_the_end_of_the_file()
    {
        await Storage().PutAsync(Bucket, "uploads/a.mp4", Text("0123456789"), "video/mp4");

        (await ReadAsync((await Storage().OpenRangeAsync(Bucket, "uploads/a.mp4", 2, 4))!)).Should().Be("234");
        (await ReadAsync((await Storage().OpenRangeAsync(Bucket, "uploads/a.mp4", 8, 99))!)).Should().Be("89");
        (await Storage().OpenRangeAsync(Bucket, "uploads/a.mp4", 10, 12)).Should().BeNull();
    }

    [Fact]
    public async Task A_missing_file_is_null_and_deleting_it_is_harmless()
    {
        (await Storage().OpenReadAsync(Bucket, Key)).Should().BeNull();
        (await Storage().StatAsync(Bucket, Key)).Should().BeNull();
        await Storage().DeleteAsync(Bucket, Key);

        await Storage().PutAsync(Bucket, Key, Text("x"), "image/webp");
        await Storage().DeleteAsync(Bucket, Key);
        (await Storage().StatAsync(Bucket, Key)).Should().BeNull();
    }

    [Theory]
    [InlineData("../private-kyc/kyc/a.webp")]
    [InlineData("uploads/../../private-kyc/a.webp")]
    [InlineData("uploads\\..\\..\\a.webp")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("uploads//a.webp")]
    [InlineData("uploads/a.webp:hidden")]
    [InlineData("uploads/.. /a.webp")]
    [InlineData("uploads/a.webp.")]
    public async Task A_key_can_never_leave_its_bucket(string key)
    {
        var write = () => Storage().PutAsync(Bucket, key, Text("x"), "image/webp");

        await write.Should().ThrowAsync<ArgumentException>();
        (await Storage().OpenReadAsync(Bucket, key)).Should().BeNull("a wrong address is a missing photo, not a server error");
        (await Storage().StatAsync(Bucket, key)).Should().BeNull();
    }
}
