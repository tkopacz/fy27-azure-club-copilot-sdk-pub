using System.Collections.Concurrent;
using System.Threading.Channels;

namespace AzureClub.Tickets.Sessions;

public sealed record UiEvent(string Type, object Data);

/// <summary>Zdarzenia sesji dla przeglądarki (SSE): każdy subskrybent dostaje własny kanał, wolni odbiorcy tracą najstarsze zdarzenia.</summary>
public sealed class EventStream
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, Channel<UiEvent>>> _subscribers = new();

    public sealed class Subscription : IDisposable
    {
        private readonly Action _release;

        internal Subscription(ChannelReader<UiEvent> reader, Action release)
        {
            Reader = reader;
            _release = release;
        }

        public ChannelReader<UiEvent> Reader { get; }

        public void Dispose() => _release();
    }

    public void Publish(string sessionId, UiEvent evt)
    {
        if (!_subscribers.TryGetValue(sessionId, out var channels)) return;
        foreach (var channel in channels.Values)
            channel.Writer.TryWrite(evt);
    }

    /// <summary>Rejestruje odbiorcę od razu (przed wysłaniem nagłówków SSE), żeby żadne zdarzenie nie przepadło.</summary>
    public Subscription Subscribe(string sessionId)
    {
        var channel = Channel.CreateBounded<UiEvent>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        var id = Guid.NewGuid();
        _subscribers.GetOrAdd(sessionId, _ => new ConcurrentDictionary<Guid, Channel<UiEvent>>())[id] = channel;
        return new Subscription(channel.Reader, () =>
        {
            if (!_subscribers.TryGetValue(sessionId, out var channels)) return;
            channels.TryRemove(id, out _);
            if (channels.IsEmpty) _subscribers.TryRemove(new KeyValuePair<string, ConcurrentDictionary<Guid, Channel<UiEvent>>>(sessionId, channels));
        });
    }

    public int SubscriberCount(string sessionId) => _subscribers.TryGetValue(sessionId, out var channels) ? channels.Count : 0;
}
