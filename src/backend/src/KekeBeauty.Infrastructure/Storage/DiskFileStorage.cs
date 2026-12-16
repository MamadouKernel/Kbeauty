using KekeBeauty.SharedKernel;
using Microsoft.Extensions.Options;

namespace KekeBeauty.Infrastructure.Storage;

/// <summary>
/// <see cref="IFileStorage"/> in a folder of this computer, to run the application without Docker or MinIO.
/// One folder per bucket. The content type follows from the extension, which the application itself chooses.
/// </summary>
public sealed class DiskFileStorage : IFileStorage
{
    private readonly string _root;

    public DiskFileStorage(IOptions<StorageOptions> options)
    {
        if (string.IsNullOrWhiteSpace(options.Value.Path))
        {
            throw new InvalidOperationException("Storage:Path is required when Storage:Provider is Disk.");
        }

        _root = Path.GetFullPath(options.Value.Path);
    }

    public async Task PutAsync(string bucket, string key, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        var path = PathOf(bucket, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // Written aside then moved: a reader never sees half a file, and an interrupted upload leaves the previous one in place.
        var partial = $"{path}.{Guid.NewGuid():N}.partial";
        try
        {
            await using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await content.CopyToAsync(file, cancellationToken);
            }

            File.Move(partial, path, overwrite: true);
        }
        finally
        {
            File.Delete(partial);
        }
    }

    public Task<StoredFile?> OpenReadAsync(string bucket, string key, CancellationToken cancellationToken = default) =>
        Task.FromResult(Open(bucket, key) is { } file ? new StoredFile(file, ContentTypeOf(key)) : null);

    public Task<StoredObjectInfo?> StatAsync(string bucket, string key, CancellationToken cancellationToken = default)
    {
        var file = TryPathOf(bucket, key) is { } path ? new FileInfo(path) : null;
        return Task.FromResult(file is { Exists: true } ? new StoredObjectInfo(file.Length, ContentTypeOf(key)) : null);
    }

    public async Task<Stream?> OpenRangeAsync(string bucket, string key, long from, long to, CancellationToken cancellationToken = default)
    {
        await using var file = Open(bucket, key);
        if (file is null || from < 0 || to < from || from >= file.Length)
        {
            return null;
        }

        // ponytail: the range is copied in memory (a video is 50 MB at most); stream it if files get bigger.
        var bytes = new byte[Math.Min(to, file.Length - 1) - from + 1];
        file.Position = from;
        await file.ReadExactlyAsync(bytes, cancellationToken);
        return new MemoryStream(bytes, writable: false);
    }

    public Task DeleteAsync(string bucket, string key, CancellationToken cancellationToken = default)
    {
        var path = PathOf(bucket, key);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    private FileStream? Open(string bucket, string key)
    {
        if (TryPathOf(bucket, key) is not { } path)
        {
            return null;
        }

        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, useAsync: true);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Part of the key comes from the address of a public photo: only plain names are accepted, so it can never leave its bucket.</summary>
    private string? TryPathOf(string bucket, string key)
    {
        string[] parts = [bucket, .. key.Split('/')];
        if (parts.Any(part => part.Trim('.').Length == 0 || part.EndsWith('.') || !part.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')))
        {
            return null;
        }

        return Path.Combine([_root, .. parts]);
    }

    private string PathOf(string bucket, string key) =>
        TryPathOf(bucket, key) ?? throw new ArgumentException("Invalid storage key.", nameof(key));

    private static string ContentTypeOf(string key) => Path.GetExtension(key) switch
    {
        ".webp" => "image/webp",
        ".mp4" => "video/mp4",
        ".webm" => "video/webm",
        _ => "application/octet-stream",
    };
}
