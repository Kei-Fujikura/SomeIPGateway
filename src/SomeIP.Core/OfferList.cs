namespace SomeIP.Core;

/// <summary>Latest service advertisements from one configured SD peer.</summary>
public sealed record ObservedOffer(SdMessage Message, long ExpiresAt)
{
    public bool Matches(Station station) =>
        station.Discovery is {} d && Message.Service == d.ServiceId(station) &&
        Message.Instance == d.Instance && Message.Major == d.Major(station) &&
        Message.Detail == d.Minor && station.ECU.Socket.Equals(Message.Endpoint);
}

public sealed class OfferList
{
    const int Capacity = 64;
    readonly Dictionary<(ushort Service, ushort Instance, byte Major, uint Minor), ObservedOffer> entries = [];
    readonly TimeProvider clock;

    public OfferList(TimeProvider? clock = null) => this.clock = clock ?? TimeProvider.System;

    public void Observe(IEnumerable<SdMessage> messages)
    {
        lock(entries)
        {
            foreach (var message in messages)
            {
                if (message.Type != SdKind.OfferService) continue;
                var key = (message.Service, message.Instance, message.Major, message.Detail);
                if (message.Ttl <= 0)
                {
                    entries.Remove(key);
                    continue;
                }
                if (entries.Count >= Capacity && !entries.ContainsKey(key))
                    entries.Remove(entries.MinBy(x => x.Value.ExpiresAt).Key);
                entries[key] = new(message, clock.GetTimestamp() + clock.TimestampFrequency * message.Ttl);
            }
        }
    }

    public ObservedOffer[] Current()
    {
        lock(entries)
        {
            var now = clock.GetTimestamp();
            return entries.Values.Where(o => o.ExpiresAt > now).ToArray();
        }
    }
}
