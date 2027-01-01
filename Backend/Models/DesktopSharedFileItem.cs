namespace AirBridge.Backend.Models;

public sealed record DesktopSharedFileItem(
    string Id,
    string Name,
    long Size,
    string FullPath,
    bool IsLinked,
    bool IsMissing,
    bool IsTargeted = false,
    string TargetLabel = "");
