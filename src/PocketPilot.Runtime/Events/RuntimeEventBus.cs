using System.Runtime.CompilerServices;
using System.Threading.Channels;
using PocketPilot.Contracts;
using PocketPilot.Core;

namespace PocketPilot.Runtime.Events;

/// <summary>
/// Fan-out pub/sub bus for runtime events.
/// </summary>
public sealed class RuntimeEventBus : ITurnEventSink
{
    private sealed class Subscription
    {
        /// <summary>
        /// Gets, sets, or exposes the init member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public required Guid Id { get; init; }
        /// <summary>
        /// Gets, sets, or exposes the init member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public required string? SessionFilter { get; init; }
        /// <summary>
        /// Gets, sets, or exposes the init member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public required Channel<RuntimeEvent> Channel { get; init; }
    }

    private readonly object _lock = new();
    private readonly Dictionary<Guid, Subscription> _subscribers = new();

    /// <summary>
    /// Synchronous observer hook fired whenever an event is published.
    /// </summary>
    public event Action<RuntimeEvent>? Published;

    /// <summary>
    /// Publishes an event to all matching subscribers without blocking.
    /// </summary>
    public void Publish(RuntimeEvent runtimeEvent)
    {
        Published?.Invoke(runtimeEvent);

        List<Subscription> targets;
        lock (_lock)
        {
            if (_subscribers.Count == 0) return;
            targets = _subscribers.Values.ToList();
        }

        foreach (Subscription sub in targets)
        {
            if (sub.SessionFilter is not null &&
                runtimeEvent.SessionId is not null &&
                !string.Equals(sub.SessionFilter, runtimeEvent.SessionId, StringComparison.Ordinal))
            {
                continue;
            }
            sub.Channel.Writer.TryWrite(runtimeEvent);
        }
    }

    /// <summary>
    /// Subscribes to runtime events until cancellation.
    /// </summary>
    public async IAsyncEnumerable<RuntimeEvent> SubscribeAsync(
        string? sessionId = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        Guid id = Guid.NewGuid();
        Channel<RuntimeEvent> channel = Channel.CreateBounded<RuntimeEvent>(new BoundedChannelOptions(1024)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest,
        });

        Subscription sub = new Subscription
        {
            Id = id,
            SessionFilter = string.IsNullOrWhiteSpace(sessionId) ? null : sessionId,
            Channel = channel,
        };

        lock (_lock) _subscribers[id] = sub;
        try
        {
            await foreach (RuntimeEvent item in channel.Reader.ReadAllAsync(ct))
                yield return item;
        }
        finally
        {
            lock (_lock) _subscribers.Remove(id);
            channel.Writer.TryComplete();
        }
    }

    /// <summary>
    /// Completes all active subscriptions during shutdown.
    /// </summary>
    public void CompleteAll()
    {
        List<Subscription> all;
        lock (_lock)
        {
            all = _subscribers.Values.ToList();
            _subscribers.Clear();
        }
        foreach (Subscription sub in all)
            sub.Channel.Writer.TryComplete();
    }
}
