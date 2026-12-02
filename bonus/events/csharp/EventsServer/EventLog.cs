using System.Text.Json.Nodes;

// One upstream event as the server recorded it. Seq is the position cursors point at.
public sealed record LogEntry(long Seq, string EventId, string Name, DateTimeOffset Timestamp, JsonObject Data);

// The "upstream" both delivery modes read from: a bounded, in-memory, append-only log.
// That makes this an emit-only source with a replay buffer: cursors work while the
// process lives and the entry is still retained, and every other case is reported as a
// gap (truncated: true), never as an error.
public sealed class EventLog
{
    private const int Retention = 500;

    private readonly Lock _gate = new();
    private readonly List<LogEntry> _entries = [];
    private readonly string _epoch = Guid.NewGuid().ToString("N")[..8];
    private TaskCompletionSource _appended = NewSignal();
    private long _head; // seq of the newest entry; 0 = nothing recorded yet

    // Identifies this process's history. It changes on restart, and old cursors with it.
    public string Epoch => _epoch;

    public void Append(string name, string eventId, JsonObject data)
    {
        TaskCompletionSource appended;
        lock (_gate)
        {
            _entries.Add(new LogEntry(++_head, eventId, name, DateTimeOffset.UtcNow, data));
            if (_entries.Count > Retention) _entries.RemoveAt(0);
            (appended, _appended) = (_appended, NewSignal());
        }
        appended.SetResult();
    }

    // Cursors are opaque to clients. This one is "<process epoch>.<seq>".
    public string Cursor(long position) => $"{_epoch}.{position}";

    // Turns a client cursor into a log position. Truncated means delivery starts later
    // than the cursor asked for, so the client may have missed events.
    public (long Position, bool Truncated) Resolve(string? cursor, long? maxAgeMs)
    {
        lock (_gate)
        {
            if (cursor is null) return (_head, false); // null = start from now

            var parts = cursor.Split('.');
            if (parts.Length != 2 || parts[0] != _epoch || !long.TryParse(parts[1], out var position) || position > _head)
                return (_head, true); // a cursor from an earlier process: its history is gone

            var truncated = false;
            var oldestRetained = _entries.Count > 0 ? _entries[0].Seq : _head + 1;
            if (position < oldestRetained - 1)
                (position, truncated) = (oldestRetained - 1, true); // fell out of the buffer

            // maxAgeMs is a replay floor: start from the later of the cursor and now - maxAgeMs.
            if (maxAgeMs is { } maxAge)
            {
                var floor = DateTimeOffset.UtcNow.AddMilliseconds(-maxAge);
                var tooOld = _entries.LastOrDefault(e => e.Seq > position && e.Timestamp < floor);
                if (tooOld is not null) (position, truncated) = (tooOld.Seq, true);
            }
            return (position, truncated);
        }
    }

    public List<LogEntry> ReadAfter(long position)
    {
        lock (_gate) return _entries.Where(e => e.Seq > position).ToList();
    }

    // Completes when something newer than position exists, or when the timeout passes.
    public async Task WaitForAppendAsync(long position, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Task appended;
        lock (_gate)
        {
            if (_head > position) return;
            appended = _appended.Task;
        }
        if (timeout <= TimeSpan.Zero) return;
        await Task.WhenAny(appended, Task.Delay(timeout, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
