namespace AirBridge.Backend.Models;

public sealed record ConnectedDeviceInfo(
    string DeviceId,
    string Name,
    string IpAddress,
    DateTimeOffset ConnectedAtUtc,
    DateTimeOffset LastSeenUtc,
    bool IsOnline);
