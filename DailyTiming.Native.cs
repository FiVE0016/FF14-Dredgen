using System.Reflection;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using Cast = FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Delegates.GetAdjustedCastTime;
using Recast = FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Delegates.GetAdjustedRecastTime;
using Group = FFXIVClientStructs.FFXIV.Client.Game.ActionManager.Delegates.GetRecastGroupDetail;
using Proc = FFXIVClientStructs.FFXIV.Client.Game.ActionManager.CastTimeProc;
using Skill = Lumina.Excel.Sheets.Action;

namespace LocalToolkit;

internal sealed unsafe partial class DailyTiming
{
    // DR owns the hooks. Never change their state, install another detour, or
    // keep a trampoline alive between calls. Hook types are shared by Dalamud.
    private sealed class Binding
    {
        internal readonly WeakReference<object> Module;
        private readonly WeakReference<Hook<Cast>>? cast;
        private readonly WeakReference<Hook<Recast>>? recast;
        private readonly WeakReference<Hook<Group>>? group;
        private readonly WeakReference<Dictionary<uint, float>>? overrides;
        internal Binding(object module)
        {
            Module = new(module);
            var fields = module.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            WeakReference<Hook<T>>? Find<T>() where T : Delegate =>
                fields.SingleOrDefault(f => f.FieldType == typeof(Hook<T>))?.GetValue(module) is Hook<T> hook ? new(hook) : null;
            cast = Find<Cast>();
            recast = Find<Recast>();
            group = Find<Group>();
            foreach (var field in fields)
                if (field.FieldType.GetField("CustomRecastTimeSet") is { } values &&
                    field.GetValue(module) is { } config && values.GetValue(config) is Dictionary<uint, float> set)
                    overrides = new(set);
        }

        private static Hook<T>? Get<T>(WeakReference<Hook<T>>? weak) where T : Delegate =>
            weak != null && weak.TryGetTarget(out var hook) && !hook.IsDisposed ? hook : null;
        internal Hook<Cast>? CastHook => Get(cast);
        internal Hook<Recast>? RecastHook => Get(recast);
        internal Hook<Group>? GroupHook => Get(group);
        internal bool Connected => Module.TryGetTarget(out _) && CastHook != null && RecastHook != null && GroupHook != null;
        internal bool MatchesOverride(uint id, float total) => overrides != null && overrides.TryGetTarget(out var set) &&
            set.TryGetValue(id, out var value) && MathF.Abs(value - total) < 0.001f;
    }

    // A separate pinned buffer is only used for a demonstrably overwritten
    // active timer. Callers read the pointer immediately on the framework thread.
    private readonly RecastDetail[] corrected = GC.AllocateArray<RecastDetail>(87, pinned: true);

    internal static int GetAdjustedCastTime(ActionType type, uint action, bool applyProcs = true, Proc* outOptProc = null)
    {
        var owner = Volatile.Read(ref active);
        if (owner?.enabled != true || type != ActionType.Action)
            return ActionManager.GetAdjustedCastTime(type, action, applyProcs, outOptProc);
        try
        {
            if (owner.binding?.CastHook is { } hook)
                return hook.Original(type, action, applyProcs, outOptProc);
        }
        catch (Exception error) { owner.Report(error); }
        // Unknown proc state must never turn a known cast into an instant.
        if (outOptProc != null) *outOptProc = Proc.None;
        return owner.BaseTime(action, true);
    }

    internal static int GetAdjustedRecastTime(ActionType type, uint action, bool applyClassMechanics = true)
    {
        var owner = Volatile.Read(ref active);
        if (owner?.enabled != true || type != ActionType.Action)
            return ActionManager.GetAdjustedRecastTime(type, action, applyClassMechanics);
        try
        {
            if (owner.binding?.RecastHook is { } hook)
                return hook.Original(type, action, applyClassMechanics);
        }
        catch (Exception error) { owner.Report(error); }
        return owner.BaseTime(action, false);
    }

    private int BaseTime(uint action, bool isCast)
    {
        try
        {
            if (data?.GetExcelSheet<Skill>().GetRowOrDefault(action) is { } row)
                return (isCast ? row.Cast100ms : row.Recast100ms) * 100;
        }
        catch (Exception error) { Report(error); }
        return -1;
    }

    internal static RecastDetail* GetRecastGroupDetail(ActionManager* manager, int group)
    {
        if (manager == null || group is < 0 or >= 87) return null;
        var owner = Volatile.Read(ref active);
        if (owner?.enabled != true) return manager->GetRecastGroupDetail(group);
        try
        {
            var b = owner.binding;
            var raw = b?.GroupHook is { } hook ? hook.Original(manager, group)
                : group < manager->Cooldowns.Length ? (RecastDetail*)System.Runtime.CompilerServices.Unsafe.AsPointer(
                    ref manager->Cooldowns[group]) : null;
            if (raw == null || !raw->IsActive || raw->ActionId == 0 || b?.RecastHook is not { } recast ||
                !b.MatchesOverride(raw->ActionId, raw->Total)) return raw;
            // Preserve the original snapshot under haste changes and charge
            // bookkeeping. Only repair a single-charge timer matching the DR edit.
            var id = raw->ActionId;
            if (ActionManager.MemberFunctionPointers.GetMaxCharges == null ||
                ActionManager.GetMaxCharges(id, 0) > 1 || ActionManager.MemberFunctionPointers.GetRecastGroup == null ||
                manager->GetRecastGroup((int)ActionType.Action, id) != group) return raw;
            var ms = recast.Original(ActionType.Action, id, true);
            if (!CorrectSingleTimer(*raw, ms, out var copy)) return raw;
            return owner.Snapshot(group, copy);
        }
        catch (Exception error) { owner.Report(error); return null; }
    }

    private RecastDetail* Snapshot(int group, RecastDetail copy)
    {
        corrected[group] = copy;
        fixed (RecastDetail* result = &corrected[group]) return result;
    }

    internal static bool CorrectSingleTimer(RecastDetail detail, int ms, out RecastDetail result)
    {
        result = detail;
        if (!detail.IsActive || ms <= 0 || detail.ActionId == 0 || !float.IsFinite(detail.Elapsed) ||
            !float.IsFinite(detail.Total) || detail.Total < 0 || detail.Elapsed < 0 ||
            MathF.Abs(detail.Total - ms / 1000f) < .001f) return false;
        result.Total = ms / 1000f;
        return true;
    }

    private void Compare()
    {
        if (binding?.CastHook is not { } cast || binding.RecastHook is not { } recast ||
            ActionManager.MemberFunctionPointers.GetAdjustedCastTime == null ||
            ActionManager.MemberFunctionPointers.GetAdjustedRecastTime == null) return;
        compared = true;
        // Query only timing functions. Never invoke the DR cooldown-detail
        // detour for diagnostics: it may modify the returned timer in place.
        foreach (var id in new uint[] { 29056, 29055, 29711, 24287 })
            log.Information("[原生计时] #{Action} 毫秒，常规接口/原生 咏唱 {Cast}/{NativeCast}，复唱 {Recast}/{NativeRecast}。",
                id, ActionManager.GetAdjustedCastTime(ActionType.Action, id, true),
                cast.Original(ActionType.Action, id, true, null), ActionManager.GetAdjustedRecastTime(ActionType.Action, id, true),
                recast.Original(ActionType.Action, id, true));
    }
}
