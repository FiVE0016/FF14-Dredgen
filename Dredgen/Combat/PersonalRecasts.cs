namespace LocalToolkit;

// A zero-duration external cooldown can already have been expired by the client
// before the next poll. Keep a bounded second opinion for the three affected
// single-charge PvP abilities. Never start a timer from a local attempt alone.
internal sealed class PersonalRecasts
{
    private struct Record
    {
        public long At, Until;
        public uint Sequence;
        public int Duration;
    }
    private readonly Record[] entries = new Record[3];
    private static int Index(uint id) => id switch { 29055 => 0, 29056 => 1, 29711 => 2, _ => -1 };
    internal static bool Tracks(uint id) => Index(id) >= 0;
    internal void Reset() => Array.Clear(entries);

    internal void Request(uint action, uint sequence, long at, int ms)
    {
        if (Index(action) is not (>= 0 and var i) || sequence == 0 || ms is <= 0 or > 60000) return;
        ref var item = ref entries[i];
        item.At = at;
        item.Sequence = sequence;
        item.Duration = ms;
    }

    internal void Reply(uint action, uint sequence, long at, uint error)
    {
        if (Index(action) is not (>= 0 and var i)) return;
        ref var item = ref entries[i];
        if (sequence == 0 || sequence != item.Sequence || at < item.At || at - item.At > 7000) return;
        if (error == 0) item.Until = item.At + item.Duration;
        item.Sequence = 0;
    }

    internal long Remaining(uint id, long now) =>
        Index(id) is >= 0 and var i ? Math.Max(0, entries[i].Until - now) : 0;
}
