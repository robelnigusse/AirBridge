using System.Collections.Concurrent;
using System.Threading.Channels;

namespace AirBridge.Backend.Services;

public sealed class SharedFilesChangeNotifier
{
    private readonly ConcurrentDictionary<Guid, Channel<long>> _subscribers = new();
    private long _version;

    public event Action? Changed;

    public long CurrentVersion => Volatile.Read(ref _version);

    public (Guid Id, ChannelReader<long> Reader) Subscribe()
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<long>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
        _subscribers[id] = channel;
        return (id, channel.Reader);
    }

    public void Unsubscribe(Guid id)
    {
        if (_subscribers.TryRemove(id, out var channel))
        {
            channel.Writer.TryComplete();
        }
    }

    public void NotifyChanged()
    {
        var version = Interlocked.Increment(ref _version);
        foreach (var channel in _subscribers.Values)
        {
            channel.Writer.TryWrite(version);
        }

        Changed?.Invoke();
    }
}
