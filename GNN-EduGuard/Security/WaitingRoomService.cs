using System.Security.Cryptography;

namespace GNN_EduGuard.Security;

public sealed record Admission(string? Token, bool Admitted, long Room, int RoomsAhead, bool Full);

/// <summary>Bounded, process-local FIFO cohorts. Deploy exactly one web replica.</summary>
public sealed class WaitingRoomService
{
    public const int RoomSize = 100;
    private sealed class Room(long number)
    {
        public long Number { get; } = number;
        public int Issued { get; set; }
        public HashSet<string> Members { get; } = [];
        public DateTimeOffset? Deadline { get; set; }
    }
    private sealed class Ticket(Room room, DateTimeOffset now)
    {
        public Room Room { get; } = room;
        public DateTimeOffset LastSeen { get; set; } = now;
    }
    private readonly object _gate = new();
    private readonly Dictionary<string, Ticket> _tickets = new(StringComparer.Ordinal);
    private readonly LinkedList<Room> _rooms = new();
    private readonly TimeProvider _clock;
    private readonly int _capacity;
    private readonly TimeSpan _active, _idle, _queueIdle;
    private long _nextRoom;
    private DateTimeOffset _nextSweep;

    public WaitingRoomService(IConfiguration configuration, TimeProvider clock)
    {
        _clock = clock;
        _capacity = Math.Clamp(configuration.GetValue("WaitingRoom:MaxTickets", 10000), 100, 100000);
        _active = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("WaitingRoom:ActiveSeconds", 600), 10, 3600));
        _idle = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("WaitingRoom:IdleSeconds", 120), 10, 600));
        _queueIdle = TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("WaitingRoom:QueueIdleSeconds", 120), 90, 600));
    }

    public Admission Enter(string? token)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            Sweep(now);
            if (token is null || token.Length != 64 || !_tickets.TryGetValue(token, out var ticket))
            {
                if (_tickets.Count >= _capacity) return new(null, false, 0, 0, true);
                var room = _rooms.Last?.Value;
                if (room is null || room.Issued >= RoomSize)
                {
                    room = new Room(++_nextRoom);
                    _rooms.AddLast(room);
                }
                token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                ticket = new Ticket(room, now);
                _tickets.Add(token, ticket);
                room.Members.Add(token);
                room.Issued++;
                Promote(now);
            }
            ticket.LastSeen = now;
            var ahead = 0;
            foreach (var room in _rooms)
            {
                if (ReferenceEquals(room, ticket.Room)) break;
                ahead++;
            }
            return new(token, ahead == 0, ticket.Room.Number, ahead, false);
        }
    }

    public void Release(string? token)
    {
        if (token is null) return;
        lock (_gate)
        {
            if (_tickets.Remove(token, out var ticket)) ticket.Room.Members.Remove(token);
            Sweep(_clock.GetUtcNow());
        }
    }

    private void Sweep(DateTimeOffset now)
    {
        // Reclaim at most once per second, avoiding a full ticket scan per poll.
        if (now >= _nextSweep)
        {
            _nextSweep = now.AddSeconds(1);
            foreach (var pair in _tickets.ToArray())
            {
                var ticket = pair.Value;
                var active = ticket.Room.Deadline.HasValue;
                if (now - ticket.LastSeen >= (active ? _idle : _queueIdle) ||
                    (active && now >= ticket.Room.Deadline!.Value))
                {
                    _tickets.Remove(pair.Key);
                    ticket.Room.Members.Remove(pair.Key);
                }
            }
        }
        for (var node = _rooms.First; node is not null;)
        {
            var next = node.Next;
            if (node.Value.Members.Count == 0) _rooms.Remove(node);
            node = next;
        }
        Promote(now);
    }

    private void Promote(DateTimeOffset now)
    {
        if (_rooms.First?.Value is not { Deadline: null } room) return;
        room.Deadline = now + _active;
        foreach (var token in room.Members) _tickets[token].LastSeen = now;
    }
}
