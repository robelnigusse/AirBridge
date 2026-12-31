namespace AirBridge.Backend.Models;

public sealed record ReceivedFileItem(string Name, long Size, DateTime LastWriteUtc, string FullPath);
