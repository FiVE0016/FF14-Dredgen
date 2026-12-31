using FFXIVClientStructs.FFXIV.Client.Game;
using Skill = Lumina.Excel.Sheets.Action;
using static LocalToolkit.PvpTargetPolicy;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private readonly PvpControl control = new();
    private readonly PvpWrathPause wrathPause;
    private bool pressed, previewing;
    private uint previewAction;
    private long previewUntil;
    private readonly Dalamud.Plugin.Ipc.ICallGateSubscriber<bool> solverRunning;
    private bool yieldToSolver;
    private bool Driving => previewing || !yieldToSolver && (RotationEnabled || pressed);
    internal string WrathPauseStatus => yieldToSolver ? "RSR 正在运行，DREDGEN 暂停自动出招和一键连招。" :
        wrathPause?.Status ?? "未接入外部协调";
    internal PvpControlMode Mode => Preferences.Current.PvpControl;
    internal string ComboHint => Mode switch
    {
        PvpControlMode.OneKey => "按一次只检查一次，不补发。",
        PvpControlMode.Recommend when previewAction != 0 && Environment.TickCount64 <= previewUntil =>
            "推荐　" + (data.GetExcelSheet<Skill>().GetRowOrDefault(previewAction)?.Name.ExtractText(useSoftHyphen: false)
                ?? previewAction.ToString()),
        PvpControlMode.Recommend => "当前没有可用推荐。",
        _ => PvpControl.Describe(Mode)
    };

    internal void ControlCommand(string value)
    {
        var mode = value switch
        {
            "auto" => PvpControlMode.Automatic,
            "one" => PvpControlMode.OneKey,
            "hint" => PvpControlMode.Recommend,
            "off" => PvpControlMode.Off,
            _ => (PvpControlMode?)null
        };
        if (mode.HasValue) SelectControl(mode.Value);
        chat.Print($"DREDGEN　{PvpControl.Describe(Mode)}。/dredgen mode auto | one | hint | off　单次连招 /dredgen combo");
    }

    internal void SelectControl(PvpControlMode mode)
    {
        if (disposed || !Enum.IsDefined(mode)) return;
        try
        {
            if (Mode != mode) Preferences.Update(c => c.PvpControl = mode);
            ResetControl();
            ResetFullRotation();
            if (RotationEnabled != (mode == PvpControlMode.Automatic)) ToggleRotation();
            if (mode != PvpControlMode.Automatic) state = ComboHint;
            nextTick = 0;
        }
        catch (Exception ex) { Report(ex); }
    }

    private void ResetControl()
    {
        control.Clear();
        previewAction = 0;
        previewUntil = 0;
    }

    internal void RequestCombo()
    {
        if (disposed || Mode != PvpControlMode.OneKey || !client.IsLoggedIn || !client.IsPvP || completed ||
            !daily.Ready || daily.Maintenance || !ready() || !InPvp() || hasSoftTarget() ||
            objects.LocalPlayer is not { IsDead: false, CurrentHp: > 0, Address: not 0 } player) return;
        if (control.Press(Mode, Environment.TickCount64, client.TerritoryType, player.EntityId, player.ClassJob.RowId,
                visibleTarget(), scene.Duel.Opponent))
            nextTick = 0;
    }

    private void UpdateControl(long now)
    {
        var playing = client.IsLoggedIn && client.IsPvP && client.TerritoryType != 0 && !completed;
        var blocked = !daily.Ready || daily.Maintenance ||
            condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas] ||
            condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.BetweenAreas51];
        // RSR has no temporary pause lease and rejects re-enabling through
        // its IPC in PvP. Yield our own action requests without changing its mode.
        try { yieldToSolver = playing && !blocked && solverRunning.HasFunction && solverRunning.InvokeFunc(); }
        catch (Exception) { yieldToSolver = playing && !blocked; }
        if (!playing || blocked || yieldToSolver) ResetControl();
        wrathPause.Update(now, PvpControl.Coordinate(Mode, RotationEnabled, playing, blocked, Preferences.Current.PvpPauseWrath));
    }

    // Last common boundary for targeted, self and ground actions. No preview
    // may issue a request. One press may spend at most one request token.
    private bool AuthorizeControl(uint action)
    {
        if (previewing)
        {
            previewAction = action;
            previewUntil = Environment.TickCount64 + 400;
            return false;
        }
        return !yieldToSolver && control.Allow(Mode, RotationEnabled, pressed, action);
    }
}
