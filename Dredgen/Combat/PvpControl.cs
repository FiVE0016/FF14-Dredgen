namespace LocalToolkit;

// Zero keeps the saved startup and territory policy of existing installations.
public enum PvpControlMode { Automatic, OneKey, Recommend, Off }

internal sealed class PvpControl
{
    private readonly record struct Request(long Time, uint Zone, uint Owner, uint Job, ulong Visible, uint Duel);
    private Request? pending;
    private long lastPress = -1;

    internal static string Describe(PvpControlMode mode) => mode switch
    {
        PvpControlMode.Automatic => "自动循环",
        PvpControlMode.OneKey => "一键连招",
        PvpControlMode.Recommend => "仅推荐",
        _ => "关闭",
    };

    internal static bool Coordinate(PvpControlMode mode, bool enabled, bool pvp, bool paused, bool allowed) =>
        pvp && allowed && !paused && (mode == PvpControlMode.OneKey || mode == PvpControlMode.Automatic && enabled);

    internal bool Pending => pending.HasValue;
    private bool available;

    internal void Clear()
    {
        pending = null;
        available = false;
    }

    // Shared by every submission path, including ground actions and heals.
    internal bool Allow(PvpControlMode mode, bool automatic, bool pressed, uint action)
    {
        if (action == 0) return false;
        if (!pressed) return automatic && mode == PvpControlMode.Automatic;
        if (mode != PvpControlMode.OneKey || !available || automatic) return false;
        available = false;
        return true;
    }

    // A physical press is consumed by the next decision, including a failed
    // decision. Do not buffer it through a cast, a target change or a zoning.
    internal bool Press(PvpControlMode mode, long now, uint zone, uint owner, uint job, ulong visible, uint duel)
    {
        if (mode != PvpControlMode.OneKey || zone == 0 || owner is 0 or 0xE0000000 || job == 0 ||
            lastPress >= 0 && now - lastPress < 100 || Pending) return false;
        pending = new(now, zone, owner, job, visible, duel);
        lastPress = now;
        return true;
    }

    internal bool Consume(PvpControlMode mode, long now, uint zone, uint owner, uint job, ulong visible, uint duel)
    {
        var request = pending;
        pending = null;
        return available = mode == PvpControlMode.OneKey && request is { } key && now - key.Time is >= 0 and <= 200 &&
            key == new Request(key.Time, zone, owner, job, visible, duel);
    }
}
