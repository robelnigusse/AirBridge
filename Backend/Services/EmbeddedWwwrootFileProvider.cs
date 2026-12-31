using System.Collections;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace AirBridge.Backend.Services;

public sealed class EmbeddedWwwrootFileProvider : IFileProvider
{
    private readonly System.Reflection.Assembly _assembly;
    private readonly Dictionary<string, string> _resources;
    private readonly DateTimeOffset _lastModified;

    private EmbeddedWwwrootFileProvider(
        System.Reflection.Assembly assembly,
        Dictionary<string, string> resources,
        DateTimeOffset lastModified)
    {
        _assembly = assembly;
        _resources = resources;
        _lastModified = lastModified;
    }

    public static EmbeddedWwwrootFileProvider? TryCreate(
        System.Reflection.Assembly assembly,
        string resourcePrefix)
    {
        var resources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var resourceName in assembly.GetManifestResourceNames())
        {
            if (!resourceName.StartsWith(resourcePrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relative = resourceName[resourcePrefix.Length..]
                .Replace('\\', '/')
                .TrimStart('/');
            if (relative.Length == 0)
            {
                continue;
            }

            resources["/" + relative] = resourceName;
        }

        if (resources.Count == 0)
        {
            return null;
        }

        DateTimeOffset lastModified;
        try
        {
            var location = assembly.Location;
            lastModified = !string.IsNullOrEmpty(location) && File.Exists(location)
                ? File.GetLastWriteTimeUtc(location)
                : DateTimeOffset.UtcNow;
        }
        catch
        {
            lastModified = DateTimeOffset.UtcNow;
        }

        return new EmbeddedWwwrootFileProvider(assembly, resources, lastModified);
    }

    public IFileInfo GetFileInfo(string subpath)
    {
        var normalized = NormalizePath(subpath);
        if (_resources.TryGetValue(normalized, out var resourceName))
        {
            return new EmbeddedResourceFileInfo(_assembly, resourceName, normalized, _lastModified);
        }

        return new NotFoundFileInfo(subpath);
    }

    public IDirectoryContents GetDirectoryContents(string subpath)
    {
        var normalized = NormalizePath(subpath);
        var prefix = normalized == "/" ? "/" : normalized.TrimEnd('/') + "/";

        var directChildren = new List<IFileInfo>();
        var seenDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (path, resourceName) in _resources)
        {
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var remainder = path[prefix.Length..];
            var slashIndex = remainder.IndexOf('/');
            if (slashIndex >= 0)
            {
                var dirName = remainder[..slashIndex];
                if (seenDirectories.Add(dirName))
                {
                    directChildren.Add(new VirtualDirectoryInfo(dirName, _lastModified));
                }
            }
            else
            {
                directChildren.Add(new EmbeddedResourceFileInfo(_assembly, resourceName, path, _lastModified));
            }
        }

        return directChildren.Count > 0
            ? new VirtualDirectoryContents(directChildren)
            : NotFoundDirectoryContents.Singleton;
    }

    public IChangeToken Watch(string filter) => NullChangeToken.Singleton;

    private static string NormalizePath(string subpath)
    {
        if (string.IsNullOrWhiteSpace(subpath)) return "/";
        var normalized = subpath.Replace('\\', '/');
        if (!normalized.StartsWith('/')) normalized = "/" + normalized;
        return normalized;
    }

    private sealed class EmbeddedResourceFileInfo : IFileInfo
    {
        private readonly System.Reflection.Assembly _assembly;
        private readonly string _resourceName;
        private readonly Lazy<long> _length;

        public EmbeddedResourceFileInfo(
            System.Reflection.Assembly assembly,
            string resourceName,
            string logicalPath,
            DateTimeOffset lastModified)
        {
            _assembly = assembly;
            _resourceName = resourceName;
            Name = Path.GetFileName(logicalPath);
            LastModified = lastModified;
            _length = new Lazy<long>(() =>
            {
                using var stream = _assembly.GetManifestResourceStream(_resourceName);
                return stream?.Length ?? 0;
            });
        }

        public bool Exists => true;
        public long Length => _length.Value;
        public string? PhysicalPath => null;
        public string Name { get; }
        public DateTimeOffset LastModified { get; }
        public bool IsDirectory => false;

        public Stream CreateReadStream()
        {
            return _assembly.GetManifestResourceStream(_resourceName)
                ?? throw new FileNotFoundException($"Embedded resource not found: {_resourceName}");
        }
    }

    private sealed class VirtualDirectoryInfo : IFileInfo
    {
        public VirtualDirectoryInfo(string name, DateTimeOffset lastModified)
        {
            Name = name;
            LastModified = lastModified;
        }

        public bool Exists => true;
        public long Length => -1;
        public string? PhysicalPath => null;
        public string Name { get; }
        public DateTimeOffset LastModified { get; }
        public bool IsDirectory => true;

        public Stream CreateReadStream() => throw new NotSupportedException("Cannot open a directory as a stream.");
    }

    private sealed class VirtualDirectoryContents : IDirectoryContents
    {
        private readonly IReadOnlyList<IFileInfo> _entries;

        public VirtualDirectoryContents(IReadOnlyList<IFileInfo> entries)
        {
            _entries = entries;
        }

        public bool Exists => true;
        public IEnumerator<IFileInfo> GetEnumerator() => _entries.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
