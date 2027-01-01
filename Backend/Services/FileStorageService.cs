using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using AirBridge.Backend.Models;

namespace AirBridge.Backend.Services;

public enum DeleteFileResult
{
    Deleted,
    NotFound,
    InUse,
}

public sealed class FileStorageService
{
    private const string SharedSeparator = "__";
    private const string HiddenPartPrefix = ".airbridge-";
    private const string PartExtension = ".part";
    private const int DefaultMaxFileNameLength = 150;
    private const int GuidPrefixLength = 32 + 2; // 32 hex chars + "__"
    private const int SafeMaxPathLength = 248;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private sealed record LinkedSharedFile(
        string Id,
        string FullPath,
        string Name,
        DateTime AddedUtc,
        List<string>? TargetDeviceIds = null,
        string TargetLabel = "");

    private readonly string _sharedDirectory;
    private readonly string _uploadsDirectory;
    private readonly string _stagingDirectory;
    private readonly string _linksManifestPath;
    private readonly bool _stageUploadsLocally;
    private readonly int _maxFileNameLength;
    private readonly ConcurrentDictionary<string, string> _sharedPathIndex = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _linksGate = new();
    private readonly Dictionary<string, LinkedSharedFile> _linkedFiles = new(StringComparer.OrdinalIgnoreCase);

    public event Action<FileItem>? UploadSaved;

    public string UploadsDirectory => _uploadsDirectory;

    public FileStorageService(IWebHostEnvironment environment, IConfiguration configuration)
    {
        var configuredRoot = configuration["Storage:Root"];
        var root = string.IsNullOrWhiteSpace(configuredRoot)
            ? Path.Combine(environment.ContentRootPath, "storage")
            : configuredRoot;

        var configuredUploads = configuration["Storage:Uploads"];
        _sharedDirectory = Path.Combine(root, "shared");
        _uploadsDirectory = string.IsNullOrWhiteSpace(configuredUploads)
            ? Path.Combine(root, "uploads")
            : configuredUploads;
        _stagingDirectory = Path.Combine(root, ".tmp");
        _linksManifestPath = Path.Combine(root, "shared-links.json");
        _stageUploadsLocally = !IsSameVolume(_stagingDirectory, _uploadsDirectory);

        Directory.CreateDirectory(_sharedDirectory);
        Directory.CreateDirectory(_uploadsDirectory);
        Directory.CreateDirectory(_stagingDirectory);

        var longestBasePath = Math.Max(_sharedDirectory.Length + 1 + GuidPrefixLength, _uploadsDirectory.Length + 1 + 10);
        _maxFileNameLength = Math.Clamp(SafeMaxPathLength - longestBasePath, 32, DefaultMaxFileNameLength);

        CleanupStagingDirectory();
        LoadLinkedFiles();
    }

    public IReadOnlyList<FileItem> ListSharedFiles(string? viewerDeviceId = null)
    {
        var entries = new List<(DateTime OrderUtc, FileItem Item)>();

        var directory = new DirectoryInfo(_sharedDirectory);
        if (directory.Exists)
        {
            foreach (var info in directory.EnumerateFiles())
            {
                try
                {
                    var item = ParseSharedFileInfo(info);
                    if (item is null) continue;

                    entries.Add((info.LastWriteTimeUtc, item));
                    _sharedPathIndex[item.Id] = info.FullName;
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or IOException)
                {
                    // Skip files removed or inaccessible mid-enumeration.
                }
            }
        }
        else
        {
            _sharedPathIndex.Clear();
        }

        foreach (var linked in GetLinkedFilesSnapshot())
        {
            if (!CanDeviceAccess(linked, viewerDeviceId))
            {
                continue;
            }

            try
            {
                var info = new FileInfo(linked.FullPath);
                if (!info.Exists) continue;
                entries.Add((linked.AddedUtc, new FileItem(linked.Id, linked.Name, info.Length)));
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or IOException)
            {
                // Skip unavailable linked files so phones don't see broken links.
            }
        }

        return entries
            .OrderBy(entry => entry.OrderUtc)
            .ThenBy(entry => entry.Item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(entry => entry.Item)
            .ToList();
    }

    public IReadOnlyList<DesktopSharedFileItem> ListDesktopSharedFiles()
    {
        var entries = new List<(DateTime OrderUtc, DesktopSharedFileItem Item)>();

        var directory = new DirectoryInfo(_sharedDirectory);
        if (directory.Exists)
        {
            foreach (var info in directory.EnumerateFiles())
            {
                try
                {
                    var item = ParseSharedFileInfo(info);
                    if (item is null) continue;

                    _sharedPathIndex[item.Id] = info.FullName;
                    entries.Add((
                        info.LastWriteTimeUtc,
                        new DesktopSharedFileItem(item.Id, item.Name, item.Size, info.FullName, IsLinked: false, IsMissing: false)));
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or IOException)
                {
                    // Skip files removed or inaccessible mid-enumeration.
                }
            }
        }
        else
        {
            _sharedPathIndex.Clear();
        }

        foreach (var linked in GetLinkedFilesSnapshot())
        {
            var isTargeted = linked.TargetDeviceIds is { Count: > 0 };
            try
            {
                var info = new FileInfo(linked.FullPath);
                var exists = info.Exists;
                var size = exists ? info.Length : 0;
                entries.Add((
                    linked.AddedUtc,
                    new DesktopSharedFileItem(
                        linked.Id,
                        linked.Name,
                        size,
                        linked.FullPath,
                        IsLinked: true,
                        IsMissing: !exists,
                        IsTargeted: isTargeted,
                        TargetLabel: linked.TargetLabel)));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                entries.Add((
                    linked.AddedUtc,
                    new DesktopSharedFileItem(
                        linked.Id,
                        linked.Name,
                        0,
                        linked.FullPath,
                        IsLinked: true,
                        IsMissing: true,
                        IsTargeted: isTargeted,
                        TargetLabel: linked.TargetLabel)));
            }
        }

        return entries
            .OrderBy(entry => entry.OrderUtc)
            .ThenBy(entry => entry.Item.Name, StringComparer.OrdinalIgnoreCase)
            .Select(entry => entry.Item)
            .ToList();
    }

    public FileItem AddSharedFileLink(string sourcePath, IReadOnlyList<ConnectedDeviceInfo>? targetDevices = null)
    {
        var fullPath = Path.GetFullPath(sourcePath);
        var info = new FileInfo(fullPath);
        if (!info.Exists)
        {
            throw new FileNotFoundException("The selected file could not be found.", fullPath);
        }

        List<string>? targetIds = null;
        var targetLabel = string.Empty;
        if (targetDevices is { Count: > 0 })
        {
            targetIds = targetDevices.Select(device => device.DeviceId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            targetLabel = targetDevices.Count == 1
                ? targetDevices[0].Name
                : $"{targetDevices.Count} phones";
        }

        lock (_linksGate)
        {
            var existing = _linkedFiles.Values.FirstOrDefault(item =>
                string.Equals(item.FullPath, fullPath, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                _linkedFiles[existing.Id] = existing with
                {
                    TargetDeviceIds = targetIds,
                    TargetLabel = targetLabel,
                };
                SaveLinkedFilesLocked();
                return new FileItem(existing.Id, existing.Name, info.Length);
            }

            var id = Guid.NewGuid().ToString("N");
            var name = info.Name;
            var entry = new LinkedSharedFile(id, fullPath, name, DateTime.UtcNow, targetIds, targetLabel);
            _linkedFiles[id] = entry;
            SaveLinkedFilesLocked();
            return new FileItem(id, name, info.Length);
        }
    }

    public IReadOnlyList<string>? GetSharedFileTargets(string id)
    {
        lock (_linksGate)
        {
            if (_linkedFiles.TryGetValue(id, out var linked) && linked.TargetDeviceIds is { Count: > 0 })
            {
                return [.. linked.TargetDeviceIds];
            }
        }

        return null;
    }

    public SharedFileEntry? GetSharedFile(string id, string? viewerDeviceId = null)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return null;

        LinkedSharedFile? linked;
        lock (_linksGate)
        {
            _linkedFiles.TryGetValue(id, out linked);
        }

        if (linked is not null)
        {
            if (!CanDeviceAccess(linked, viewerDeviceId))
            {
                return null;
            }

            try
            {
                var info = new FileInfo(linked.FullPath);
                if (!info.Exists) return null;
                return new SharedFileEntry(info.FullName, linked.Name, info.Length);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or IOException)
            {
                return null;
            }
        }

        var path = ResolveSharedPath(id);
        if (path is null) return null;

        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                _sharedPathIndex.TryRemove(id, out _);
                return null;
            }

            var item = ParseSharedFileInfo(info);
            if (item is null) return null;

            return new SharedFileEntry(info.FullName, item.Name, item.Size);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException)
        {
            _sharedPathIndex.TryRemove(id, out _);
            return null;
        }
    }

    public IReadOnlyList<ReceivedFileItem> ListUploads()
    {
        var directory = new DirectoryInfo(_uploadsDirectory);
        if (!directory.Exists)
        {
            return [];
        }

        var items = new List<ReceivedFileItem>();
        foreach (var info in directory.EnumerateFiles())
        {
            if (IsUploadTempFile(info.Name)) continue;

            try
            {
                items.Add(new ReceivedFileItem(info.Name, info.Length, info.LastWriteTimeUtc, info.FullName));
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or IOException)
            {
                // Skip files removed or inaccessible mid-enumeration.
            }
        }

        return items
            .OrderByDescending(item => item.LastWriteUtc)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public DeleteFileResult DeleteUpload(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName)
        {
            return DeleteFileResult.NotFound;
        }

        var uploadsRoot = Path.GetFullPath(_uploadsDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(_uploadsDirectory, fileName));
        if (!candidate.StartsWith(uploadsRoot, StringComparison.OrdinalIgnoreCase))
        {
            return DeleteFileResult.NotFound;
        }

        try
        {
            if (!File.Exists(candidate))
            {
                return DeleteFileResult.NotFound;
            }

            File.Delete(candidate);
            return DeleteFileResult.Deleted;
        }
        catch (FileNotFoundException)
        {
            return DeleteFileResult.NotFound;
        }
        catch (IOException)
        {
            return DeleteFileResult.InUse;
        }
    }

    public async Task<FileItem> AddSharedFileFromPathAsync(
        string sourcePath,
        long maxBytes,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        var info = new FileInfo(sourcePath);
        if (!info.Exists)
        {
            throw new FileNotFoundException("The selected file could not be found.", sourcePath);
        }

        if (info.Length > maxBytes)
        {
            throw new BadHttpRequestException(
                "Upload exceeds the 2 GB limit.",
                StatusCodes.Status413PayloadTooLarge);
        }

        var id = Guid.NewGuid().ToString("N");
        var safeName = SanitizeFileName(info.Name);
        var finalPath = Path.Combine(_sharedDirectory, $"{id}{SharedSeparator}{safeName}");
        var tempPath = CreateTempPath();

        try
        {
            await using var source = new FileStream(
                info.FullName,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: 81920,
                useAsync: true);

            var length = await WriteToTempFileAsync(tempPath, source, maxBytes, info.Length, progress, cancellationToken);
            File.Move(tempPath, finalPath, overwrite: false);
            _sharedPathIndex[id] = finalPath;
            return new FileItem(id, safeName, length);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    public async Task<FileItem> AddSharedFileAsync(
        string? originalName,
        Stream content,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid().ToString("N");
        var safeName = SanitizeFileName(originalName);
        var finalPath = Path.Combine(_sharedDirectory, $"{id}{SharedSeparator}{safeName}");
        var tempPath = CreateTempPath();

        try
        {
            var length = await WriteToTempFileAsync(tempPath, content, maxBytes, null, null, cancellationToken);
            File.Move(tempPath, finalPath, overwrite: false);
            _sharedPathIndex[id] = finalPath;
            return new FileItem(id, safeName, length);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    public DeleteFileResult DeleteSharedFile(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return DeleteFileResult.NotFound;

        lock (_linksGate)
        {
            if (_linkedFiles.Remove(id))
            {
                SaveLinkedFilesLocked();
                return DeleteFileResult.Deleted;
            }
        }

        var path = ResolveSharedPath(id);
        if (path is null) return DeleteFileResult.NotFound;

        try
        {
            if (!File.Exists(path))
            {
                _sharedPathIndex.TryRemove(id, out _);
                return DeleteFileResult.NotFound;
            }

            File.Delete(path);
            _sharedPathIndex.TryRemove(id, out _);
            return DeleteFileResult.Deleted;
        }
        catch (FileNotFoundException)
        {
            _sharedPathIndex.TryRemove(id, out _);
            return DeleteFileResult.NotFound;
        }
        catch (IOException)
        {
            return DeleteFileResult.InUse;
        }
    }

    public async Task<FileItem> SaveUploadAsync(
        string? originalName,
        Stream content,
        long maxBytes,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_uploadsDirectory);
        var id = Guid.NewGuid().ToString("N");
        var safeName = SanitizeFileName(originalName);
        var tempPath = CreateUploadTempPath();

        try
        {
            var length = await WriteToTempFileAsync(tempPath, content, maxBytes, null, null, cancellationToken);
            var finalPath = MoveToUniquePath(tempPath, _uploadsDirectory, safeName);
            var saved = new FileItem(id, Path.GetFileName(finalPath), length);
            UploadSaved?.Invoke(saved);
            return saved;
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private string CreateTempPath()
    {
        Directory.CreateDirectory(_stagingDirectory);
        return Path.Combine(_stagingDirectory, $"{Guid.NewGuid():N}{PartExtension}");
    }

    private string CreateUploadTempPath()
    {
        if (!_stageUploadsLocally)
        {
            return CreateTempPath();
        }

        return Path.Combine(_uploadsDirectory, $"{HiddenPartPrefix}{Guid.NewGuid():N}{PartExtension}");
    }

    private static async Task<long> WriteToTempFileAsync(
        string tempPath,
        Stream content,
        long maxBytes,
        long? expectedLength,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        await using var destination = new FileStream(
            tempPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true);

        var buffer = new byte[81920];
        long totalBytes = 0;
        var lastPercent = -1;

        while (true)
        {
            var read = await content.ReadAsync(buffer, cancellationToken);
            if (read == 0) break;

            totalBytes += read;
            if (totalBytes > maxBytes)
            {
                throw new BadHttpRequestException(
                    "Upload exceeds the 2 GB limit.",
                    StatusCodes.Status413PayloadTooLarge);
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);

            if (progress is not null && expectedLength is > 0)
            {
                var percent = (int)Math.Min(100, (totalBytes * 100) / expectedLength.Value);
                if (percent != lastPercent)
                {
                    lastPercent = percent;
                    progress.Report(percent);
                }
            }
        }

        await destination.FlushAsync(cancellationToken);
        if (progress is not null && lastPercent < 100)
        {
            progress.Report(100);
        }

        return totalBytes;
    }

    private static string MoveToUniquePath(string tempPath, string targetDirectory, string safeName)
    {
        var stem = Path.GetFileNameWithoutExtension(safeName);
        var extension = Path.GetExtension(safeName);

        for (var attempt = 0; ; attempt++)
        {
            var candidateName = attempt == 0 ? safeName : $"{stem} ({attempt}){extension}";
            var finalPath = Path.Combine(targetDirectory, candidateName);
            try
            {
                File.Move(tempPath, finalPath, overwrite: false);
                return finalPath;
            }
            catch (IOException) when (File.Exists(finalPath))
            {
                // Pick the next numeric suffix if another upload claimed the name concurrently.
            }
        }
    }

    private string? ResolveSharedPath(string id)
    {
        if (_sharedPathIndex.TryGetValue(id, out var cached))
        {
            if (File.Exists(cached)) return cached;
            _sharedPathIndex.TryRemove(id, out _);
        }

        var prefix = $"{id}{SharedSeparator}";
        var found = Directory.EnumerateFiles(_sharedDirectory)
            .FirstOrDefault(path => Path.GetFileName(path).StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

        if (found is not null)
        {
            _sharedPathIndex[id] = found;
        }

        return found;
    }

    private static FileItem? ParseSharedFileInfo(FileInfo info)
    {
        var fileName = info.Name;
        var separatorIndex = fileName.IndexOf(SharedSeparator, StringComparison.Ordinal);
        if (separatorIndex <= 0) return null;

        var id = fileName[..separatorIndex];
        if (!Guid.TryParseExact(id, "N", out _)) return null;

        var name = fileName[(separatorIndex + SharedSeparator.Length)..];
        if (name.Length == 0) return null;

        return new FileItem(id, name, info.Length);
    }

    private string SanitizeFileName(string? fileName)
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

        // Check the segment before the first dot to catch names like "CON.foo.bar".
        var firstDot = name.IndexOf('.');
        var baseSegment = (firstDot >= 0 ? name[..firstDot] : name).TrimEnd(' ');
        if (ReservedNames.Contains(baseSegment))
        {
            name = $"_{name}";
        }

        if (name.Length > _maxFileNameLength)
        {
            var extension = Path.GetExtension(name);
            if (extension.Length > 16) extension = string.Empty;
            var maxStemLength = Math.Max(1, _maxFileNameLength - extension.Length);
            name = name[..maxStemLength].TrimEnd('.', ' ') + extension;
        }

        return name.Length == 0 ? "file" : name;
    }

    private void CleanupStagingDirectory()
    {
        try
        {
            foreach (var stale in Directory.EnumerateFiles(_stagingDirectory))
            {
                TryDeleteFile(stale);
            }
        }
        catch
        {
            // Best-effort cleanup of abandoned temp files from previous runs.
        }

        if (_stageUploadsLocally)
        {
            try
            {
                foreach (var stale in Directory.EnumerateFiles(_uploadsDirectory, $"{HiddenPartPrefix}*{PartExtension}"))
                {
                    TryDeleteFile(stale);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }

    private static bool IsUploadTempFile(string name)
    {
        return name.StartsWith(HiddenPartPrefix, StringComparison.OrdinalIgnoreCase)
            && name.EndsWith(PartExtension, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSameVolume(string firstPath, string secondPath)
    {
        var firstRoot = Path.GetPathRoot(Path.GetFullPath(firstPath));
        var secondRoot = Path.GetPathRoot(Path.GetFullPath(secondPath));
        return !string.IsNullOrEmpty(firstRoot)
            && string.Equals(firstRoot, secondRoot, StringComparison.OrdinalIgnoreCase);
    }

    private List<LinkedSharedFile> GetLinkedFilesSnapshot()
    {
        lock (_linksGate)
        {
            return [.. _linkedFiles.Values];
        }
    }

    private void LoadLinkedFiles()
    {
        try
        {
            if (!File.Exists(_linksManifestPath)) return;
            var json = File.ReadAllText(_linksManifestPath);
            var loaded = JsonSerializer.Deserialize<List<LinkedSharedFile>>(json);
            if (loaded is null) return;

            lock (_linksGate)
            {
                _linkedFiles.Clear();
                foreach (var item in loaded)
                {
                    if (!Guid.TryParseExact(item.Id, "N", out _) ||
                        string.IsNullOrWhiteSpace(item.FullPath) ||
                        string.IsNullOrWhiteSpace(item.Name))
                    {
                        continue;
                    }

                    _linkedFiles[item.Id] = item;
                }
            }
        }
        catch
        {
            // Ignore unreadable or corrupted manifest; desktop starts cleanly.
        }
    }

    private static bool CanDeviceAccess(LinkedSharedFile linked, string? viewerDeviceId)
    {
        if (viewerDeviceId is null || linked.TargetDeviceIds is null || linked.TargetDeviceIds.Count == 0)
        {
            return true;
        }

        return linked.TargetDeviceIds.Contains(viewerDeviceId, StringComparer.OrdinalIgnoreCase);
    }

    private void SaveLinkedFilesLocked()
    {
        var tempPath = CreateTempPath();
        try
        {
            // Persist only untargeted links; targeted device IDs belong to in-memory pairing sessions.
            var persistable = _linkedFiles.Values
                .Where(item => item.TargetDeviceIds is null || item.TargetDeviceIds.Count == 0)
                .Select(item => item with { TargetDeviceIds = null, TargetLabel = string.Empty })
                .ToList();
            var payload = JsonSerializer.Serialize(persistable);
            File.WriteAllText(tempPath, payload, Encoding.UTF8);
            File.Move(tempPath, _linksManifestPath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
