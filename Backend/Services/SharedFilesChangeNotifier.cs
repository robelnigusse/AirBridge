using System.Collections.Concurrent;
using System.Threading.Channels;

namespace AirBridge.Backend.Services;

public sealed class SharedFilesChangeNotifier
{
    private sealed record Subscription(string? DeviceId, Channel<long> Channel);

    private readonly ConcurrentDictionary<Guid, Subscription> _subscribers = new();
    private long _version;

    public event Action? Changed;

    public long CurrentVersion => Volatile.Read(ref _version);

    public (Guid Id, ChannelReader<long> Reader) Subscribe(string? deviceId = null)
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<long>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
        _subscribers[id] = new Subscription(deviceId, channel);
        return (id, channel.Reader);
    }

    public void Unsubscribe(Guid id)
    {
        if (_subscribers.TryRemove(id, out var subscription))
        {
            subscription.Channel.Writer.TryComplete();
        }
    }

    public void NotifyChanged(IReadOnlyCollection<string>? targetDeviceIds = null)
    {
        var version = Interlocked.Increment(ref _version);
        HashSet<string>? targets = targetDeviceIds is { Count: > 0 }
            ? new HashSet<string>(targetDeviceIds, StringComparer.OrdinalIgnoreCase)
            : null;

        foreach (var subscription in _subscribers.Values)
        {
            if (targets is not null &&
                subscription.DeviceId is not null &&
                !targets.Contains(subscription.DeviceId))
            {
                continue;
            }

            subscription.Channel.Writer.TryWrite(version);
        }

        Changed?.Invoke();
    }
}
