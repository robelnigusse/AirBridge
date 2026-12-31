using System.Text;
using AirBridge.Backend.Models;

namespace AirBridge.Backend.Services;

public sealed class FileStorageService
{
    private const string SharedSeparator = "__";
    private const int MaxFileNameLength = 150;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private readonly string _sharedDirectory;
    private readonly string _uploadsDirectory;

    public FileStorageService(IWebHostEnvironment environment)
    {
        var root = Path.Combine(environment.ContentRootPath, "storage");
        _sharedDirectory = Path.Combine(root, "shared");
        _uploadsDirectory = Path.Combine(root, "uploads");
        Directory.CreateDirectory(_sharedDirectory);
        Directory.CreateDirectory(_uploadsDirectory);
    }

    public IReadOnlyList<FileItem> ListSharedFiles()
    {
        return Directory.EnumerateFiles(_sharedDirectory)
            .Select(path => new { Path = path, Item = ParseSharedPath(path) })
            .Where(entry => entry.Item is not null)
            .OrderBy(entry => File.GetLastWriteTimeUtc(entry.Path))
            .ThenBy(entry => entry.Item!.Name, StringComparer.OrdinalIgnoreCase)
            .Select(entry => entry.Item!)
            .ToList();
    }

    public SharedFileEntry? GetSharedFile(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return null;

        var path = FindSharedPath(id);
        if (path is null) return null;

        var item = ParseSharedPath(path);
        if (item is null) return null;

        return new SharedFileEntry(path, item.Name, new FileInfo(path).Length);
    }

    public async Task<FileItem> AddSharedFileAsync(
        string? originalName,
        Stream content,
        CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid().ToString("N");
        var safeName = SanitizeFileName(originalName);
        var path = Path.Combine(_sharedDirectory, $"{id}{SharedSeparator}{safeName}");

        await using var destination = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true);
        await content.CopyToAsync(destination, cancellationToken);

        return new FileItem(id, safeName, destination.Length);
    }

    public bool DeleteSharedFile(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return false;

        var path = FindSharedPath(id);
        if (path is null) return false;

        File.Delete(path);
        return true;
    }

    public async Task<FileItem> SaveUploadAsync(
        string? originalName,
        Stream content,
        CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid().ToString("N");
        var safeName = SanitizeFileName(originalName);
        var stem = Path.GetFileNameWithoutExtension(safeName);
        var extension = Path.GetExtension(safeName);

        var attempt = 0;
        FileStream destination;
        string? path;

        while (true)
        {
            var candidateName = attempt == 0 ? safeName : $"{stem} ({attempt}){extension}";
            path = Path.Combine(_uploadsDirectory, candidateName);
            try
            {
                destination = new FileStream(
                    path,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 81920,
                    useAsync: true);
                break;
            }
            catch (IOException) when (File.Exists(path))
            {
                attempt++;
            }
        }

        await using (destination)
        {
            await content.CopyToAsync(destination, cancellationToken);
            return new FileItem(id, Path.GetFileName(path), destination.Length);
        }
    }

    private string? FindSharedPath(string id)
    {
        var prefix = $"{id}{SharedSeparator}";
        return Directory.EnumerateFiles(_sharedDirectory)
            .FirstOrDefault(path =>
            {
                var fileName = Path.GetFileName(path);
                return fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
            });
    }

    private static FileItem? ParseSharedPath(string path)
    {
        var fileName = Path.GetFileName(path);
        var separatorIndex = fileName.IndexOf(SharedSeparator, StringComparison.Ordinal);
        if (separatorIndex <= 0) return null;

        var id = fileName[..separatorIndex];
        if (!Guid.TryParseExact(id, "N", out _)) return null;

        var name = fileName[(separatorIndex + SharedSeparator.Length)..];
        if (name.Length == 0) return null;

        return new FileItem(id, name, new FileInfo(path).Length);
    }

    private static string SanitizeFileName(string? fileName)
    {
        var name = Path.GetFileName(fileName ?? string.Empty).Trim();
        var invalidChars = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(name.Length);

        foreach (var character in name)
        {
            builder.Append(invalidChars.Contains(character) || char.IsControl(character) ? '_' : character);
        }

        name = builder.ToString().Trim().TrimEnd('.', ' ');
        if (name.Length == 0) return "file";

        var stem = Path.GetFileNameWithoutExtension(name);
        if (ReservedNames.Contains(stem)) name = $"_{name}";

        if (name.Length > MaxFileNameLength)
        {
            var extension = Path.GetExtension(name);
            if (extension.Length > 16) extension = string.Empty;
            var maxStemLength = MaxFileNameLength - extension.Length;
            name = name[..maxStemLength].TrimEnd('.', ' ') + extension;
        }

        return name.Length == 0 ? "file" : name;
    }
}
