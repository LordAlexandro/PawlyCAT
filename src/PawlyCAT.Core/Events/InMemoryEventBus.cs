using System.Diagnostics;

namespace PawlyCAT.Core.Events;

public interface IEventBus
{
    IDisposable Subscribe<TEvent>(Action<TEvent> handler);
    void Publish<TEvent>(TEvent domainEvent);
}

public sealed class InMemoryEventBus : IEventBus
{
    private readonly object _gate = new();
    private readonly Dictionary<Type, List<Subscription>> _subscriptions = [];

    public IDisposable Subscribe<TEvent>(Action<TEvent> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var subscription = new Subscription(this, typeof(TEvent), value => handler((TEvent)value));
        lock (_gate)
        {
            if (!_subscriptions.TryGetValue(typeof(TEvent), out var subscribers))
                _subscriptions[typeof(TEvent)] = subscribers = [];
            subscribers.Add(subscription);
        }
        return subscription;
    }

    public void Publish<TEvent>(TEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        Subscription[] subscribers;
        lock (_gate)
            subscribers = _subscriptions.TryGetValue(typeof(TEvent), out var registered) ? [.. registered] : [];
        foreach (var subscriber in subscribers)
        {
            try { subscriber.Handler(domainEvent); }
            catch (Exception exception)
            {
                // A failed view refresh must never turn a committed write into a failed command.
                Trace.TraceError("PawlyCAT event subscriber failed: {0}", exception);
            }
        }
    }

    private void Unsubscribe(Subscription subscription)
    {
        lock (_gate)
        {
            if (!_subscriptions.TryGetValue(subscription.EventType, out var subscribers)) return;
            subscribers.Remove(subscription);
            if (subscribers.Count == 0) _subscriptions.Remove(subscription.EventType);
        }
    }

    private sealed class Subscription(InMemoryEventBus owner, Type eventType, Action<object> handler) : IDisposable
    {
        private int _disposed;
        public Type EventType { get; } = eventType;
        public Action<object> Handler { get; } = handler;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) owner.Unsubscribe(this);
        }
    }
}
