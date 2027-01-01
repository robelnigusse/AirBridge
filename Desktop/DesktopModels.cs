using System.IO;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace AirBridge.Desktop;

internal sealed class FileRowModel
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public string Extension { get; init; } = "FILE";
    public string SizeText { get; init; } = "0 B";
    public string Subtitle { get; init; } = string.Empty;
    public Brush SubtitleForeground { get; init; } = MutedFg;
    public bool CanReveal { get; init; } = true;
    public bool IsMissing { get; init; }
    public Brush BadgeBackground { get; init; } = SlateBg;
    public Brush BadgeBorder { get; init; } = SlateBorder;
    public Brush BadgeForeground { get; init; } = SlateFg;

    private static readonly Brush MutedFg = Freeze(Color.FromRgb(0x56, 0x65, 0x7E));
    private static readonly Brush MissingFg = Freeze(Color.FromRgb(0xA6, 0x2E, 0x1C));

    private static readonly Brush BlueBg = Freeze(Color.FromRgb(0xE9, 0xF0, 0xFA));
    private static readonly Brush BlueBorder = Freeze(Color.FromRgb(0xC6, 0xD8, 0xF1));
    private static readonly Brush BlueFg = Freeze(Color.FromRgb(0x19, 0x46, 0x84));

    private static readonly Brush GreenBg = Freeze(Color.FromRgb(0xE5, 0xF3, 0xEC));
    private static readonly Brush GreenBorder = Freeze(Color.FromRgb(0xBE, 0xE0, 0xCE));
    private static readonly Brush GreenFg = Freeze(Color.FromRgb(0x16, 0x62, 0x43));

    private static readonly Brush AmberBg = Freeze(Color.FromRgb(0xFB, 0xF1, 0xE3));
    private static readonly Brush AmberBorder = Freeze(Color.FromRgb(0xEC, 0xD2, 0xAD));
    private static readonly Brush AmberFg = Freeze(Color.FromRgb(0x8B, 0x52, 0x10));

    private static readonly Brush RedBg = Freeze(Color.FromRgb(0xFB, 0xEC, 0xE7));
    private static readonly Brush RedBorder = Freeze(Color.FromRgb(0xF0, 0xC8, 0xBD));
    private static readonly Brush RedFg = Freeze(Color.FromRgb(0x9E, 0x2E, 0x1D));

    private static readonly Brush SlateBg = Freeze(Color.FromRgb(0xEE, 0xF2, 0xF6));
    private static readonly Brush SlateBorder = Freeze(Color.FromRgb(0xD5, 0xDD, 0xE8));
    private static readonly Brush SlateFg = Freeze(Color.FromRgb(0x3E, 0x4F, 0x68));

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "JPG", "JPEG", "PNG", "GIF", "WEBP", "HEIC", "BMP", "SVG",
        "MP4", "MOV", "MKV", "AVI", "WEBM", "MP3", "WAV", "M4A", "FLAC", "OGG",
    };

    private static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "ZIP", "RAR", "7Z", "TAR", "GZ", "BZ2", "XZ",
    };

    private static readonly HashSet<string> PdfExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "PDF",
    };

    private static readonly HashSet<string> DocExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "DOC", "DOCX", "TXT", "MD", "RTF", "CSV", "XLS", "XLSX", "PPT", "PPTX", "JSON", "XML",
    };

    public static FileRowModel ForReceived(string name, long size, DateTime lastWriteUtc, string fullPath)
    {
        var ext = GetExtensionLabel(name);
        var (bg, border, fg) = GetBadgePalette(ext);
        return new FileRowModel
        {
            Id = name,
            Name = name,
            FullPath = fullPath,
            Extension = ext,
            SizeText = FormatBytes(size),
            Subtitle = $"{FormatBytes(size)}  ·  {FormatRelativeTime(lastWriteUtc)}",
            BadgeBackground = bg,
            BadgeBorder = border,
            BadgeForeground = fg,
        };
    }

    public static FileRowModel ForShared(
        string id,
        string name,
        long size,
        string fullPath,
        bool isLinked,
        bool isMissing,
        bool isTargeted = false,
        string targetLabel = "")
    {
        var ext = GetExtensionLabel(name);
        var (bg, border, fg) = isMissing ? (RedBg, RedBorder, RedFg) : GetBadgePalette(ext);
        string subtitle;
        if (isMissing)
        {
            subtitle = "Original file moved or deleted";
        }
        else if (isLinked)
        {
            subtitle = isTargeted && !string.IsNullOrWhiteSpace(targetLabel)
                ? $"{FormatBytes(size)}  ·  Direct  ·  {targetLabel}"
                : $"{FormatBytes(size)}  ·  Direct (no copy)";
        }
        else
        {
            subtitle = $"{FormatBytes(size)}  ·  Copied";
        }

        return new FileRowModel
        {
            Id = id,
            Name = name,
            FullPath = fullPath,
            Extension = ext,
            SizeText = FormatBytes(size),
            Subtitle = subtitle,
            SubtitleForeground = isMissing ? MissingFg : MutedFg,
            CanReveal = !isMissing,
            IsMissing = isMissing,
            BadgeBackground = bg,
            BadgeBorder = border,
            BadgeForeground = fg,
        };
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var order = Math.Min((int)Math.Floor(Math.Log(bytes, 1024)), units.Length - 1);
        var value = bytes / Math.Pow(1024, order);
        return order == 0 ? $"{value:0} {units[order]}" : $"{value:0.#} {units[order]}";
    }

    public static string FormatPin(string pin)
    {
        return pin.Length == 6 ? $"{pin[..3]} {pin[3..]}" : pin;
    }

    private static string GetExtensionLabel(string name)
    {
        var ext = Path.GetExtension(name).TrimStart('.');
        if (ext.Length == 0 || ext.Length > 4) return "FILE";
        return ext.ToUpperInvariant();
    }

    private static (Brush Bg, Brush Border, Brush Fg) GetBadgePalette(string ext)
    {
        if (MediaExtensions.Contains(ext)) return (GreenBg, GreenBorder, GreenFg);
        if (PdfExtensions.Contains(ext)) return (RedBg, RedBorder, RedFg);
        if (ArchiveExtensions.Contains(ext)) return (AmberBg, AmberBorder, AmberFg);
        if (DocExtensions.Contains(ext)) return (BlueBg, BlueBorder, BlueFg);
        return (SlateBg, SlateBorder, SlateFg);
    }

    private static string FormatRelativeTime(DateTime utcTime)
    {
        var local = utcTime.ToLocalTime();
        var elapsed = DateTime.Now - local;

        if (elapsed.TotalSeconds < 60) return "Just now";
        if (elapsed.TotalMinutes < 60) return $"{(int)elapsed.TotalMinutes}m ago";
        if (local.Date == DateTime.Today) return $"Today {local:HH:mm}";
        if (local.Date == DateTime.Today.AddDays(-1)) return $"Yesterday {local:HH:mm}";
        return local.Year == DateTime.Today.Year ? local.ToString("MMM d") : local.ToString("MMM d, yyyy");
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

internal sealed class ConnectedDeviceRowModel
{
    public static readonly Brush OnlineBrush = Freeze(Color.FromRgb(0x1D, 0x7A, 0x55));
    public static readonly Brush IdleBrush = Freeze(Color.FromRgb(0x9A, 0xA7, 0xB8));

    public string DeviceId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string Tooltip { get; init; } = string.Empty;
    public Brush StatusDotBrush { get; init; } = IdleBrush;

    public static ConnectedDeviceRowModel FromInfo(Backend.Models.ConnectedDeviceInfo info)
    {
        var statusText = info.IsOnline ? "Online" : FormatLastSeen(info.LastSeenUtc);
        var pairedLocal = info.ConnectedAtUtc.ToLocalTime();
        return new ConnectedDeviceRowModel
        {
            DeviceId = info.DeviceId,
            Name = info.Name,
            Subtitle = $"{info.IpAddress}  ·  {statusText}",
            Tooltip = $"{info.Name}\nIP: {info.IpAddress}\nPaired: {pairedLocal:HH:mm}",
            StatusDotBrush = info.IsOnline ? OnlineBrush : IdleBrush,
        };
    }

    public static string FormatLastSeen(DateTimeOffset utcTime)
    {
        var elapsed = DateTimeOffset.UtcNow - utcTime;
        if (elapsed.TotalSeconds < 60) return "Just now";
        if (elapsed.TotalMinutes < 60) return $"{(int)elapsed.TotalMinutes}m ago";
        if (elapsed.TotalHours < 24) return $"{(int)elapsed.TotalHours}h ago";
        return utcTime.ToLocalTime().ToString("MMM d");
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
