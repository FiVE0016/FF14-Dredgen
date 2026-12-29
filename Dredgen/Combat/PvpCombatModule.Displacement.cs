using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using Character = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Skill = Lumina.Excel.Sheets.Action;
using Kind = LocalToolkit.PvpDisplacementKind;
using Dash = LocalToolkit.PvpDisplacementPolicy;
using Planner = LocalToolkit.PvpDisplacementPlanner;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private const ulong NoDashTarget = 0xE0000000UL;
    private const int MaxDashContacts = 128;
    // BMR can hold several different manual buttons for up to three seconds.
    // Keep each request isolated until an actual sequence advance or expiry.
    private const int DashQueueMs = 3200;
    private readonly Dictionary<uint, Dash.Intent> dashIntents = new();
    private readonly record struct Departure(uint Return, uint Owner, uint Zone, Vector3 Position, long At);
    private Departure departure;

    private ulong DashSelection() => Dash.Pinned(softTargetId(), visibleTarget(), 0, 0);

    // Classify hostile players independently of this skill's flags, range and
    // facing. Unattackable enemies can still make a landing dangerous.
    private int DashThreats(IPlayerCharacter player, Span<Vector3> enemies, out float nearest, float radius = Dash.Nearby,
        Span<ulong> enemyLocks = default)
    {
        var n = 0;
        var origin = player.Position;
        nearest = float.PositiveInfinity;
        if (ActionManager.MemberFunctionPointers.ClassifyTarget == null) return 0;
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj is not IPlayerCharacter { Address: not 0, IsDead: false, CurrentHp: > 0 } other ||
                other.EntityId == player.EntityId || !IsDuelOpponent(other.EntityId)) continue;
            var pos = other.Position;
            var distance = new Vector2(pos.X - origin.X, pos.Z - origin.Z).Length();
            if (!(distance <= radius) ||
                ActionManager.ClassifyTarget((Character*)other.Address) != ActionManager.TargetCategory.Enemy) continue;
            nearest = Math.Min(nearest, distance);
            if (n < enemyLocks.Length) enemyLocks[n] = other.TargetObjectId;
            enemies[n++] = pos;
            if (n == enemies.Length) break;
        }
        return n;
    }

    private bool DashReach(IPlayerCharacter player, uint id, IBattleChara pc,
        ActionManager* turn = null, bool escaping = false)
    {
        var source = (GameObject*)player.Address;
        var target = (GameObject*)pc.Address;
        if (!ActionManager.CanUseActionOnTarget(id, target)) return false;
        var spec = PvpDisplacementCatalog.Get(id);
        if (id == 29066 && Edge(player, pc) > spec.Range) return false;
        var status = ActionManager.GetActionInRangeOrLoS(id, source, target);
        if (status == 0) return true;
        // 565 also covers out-of-range units. Never turn while ranking allies.
        var mayFace = spec.Kind is Kind.Ally or Kind.Backstep || escaping && spec.Kind == Kind.Protect;
        if (status != 565 || !mayFace || Edge(player, pc) > spec.Range ||
            !GroundLineClear(player.Position, pc.Position)) return false;
        if (turn == null) return true;
        return FaceDash(turn, player, Kind.Forward, pc.Position) &&
            ActionManager.GetActionInRangeOrLoS(id, source, target) == 0;
    }

    private bool DashUnit(ActionManager* manager, IPlayerCharacter player, uint id, ulong target, out IBattleChara unit,
        bool escaping = false)
    {
        unit = null!;
        if (!Dash.HasTarget(target) || target == player.GameObjectId ||
            objects.SearchById(target) is not IBattleChara
                { Address: not 0, IsTargetable: true, IsDead: false, CurrentHp: > 0 } pc ||
            pc.GameObjectId != target || !DashReach(player, id, pc, manager, escaping))
            return false;
        unit = pc;
        return true;
    }

    private IPlayerCharacter? DashAlly(IPlayerCharacter player, uint id, PvpDisplacementSpec spec,
        ulong pinned, ReadOnlySpan<Vector3> enemies, bool automatic, float? escapeGain = null,
        ReadOnlySpan<ulong> enemyLocks = default)
    {
        if (DuelBlocksPractice || ActionManager.MemberFunctionPointers.ClassifyTarget == null) return null;
        var range = automatic ? Math.Min(spec.Range, RotationRange((int)spec.Range)) : spec.Range;
        Span<Planner.Candidate> candidates = stackalloc Planner.Candidate[MaxDashContacts];
        var n = 0;
        foreach (var obj in objects.CharacterManagerObjects)
        {
            if (obj is not IPlayerCharacter { Address: not 0, IsTargetable: true, IsDead: false, CurrentHp: > 0 } ally ||
                ally.EntityId == player.EntityId || !Dash.AllowsTarget(pinned, ally.GameObjectId) ||
                !(Edge(player, ally) <= range) || id == 29066 && !InParty(ally) ||
                ActionManager.ClassifyTarget((Character*)ally.Address) == ActionManager.TargetCategory.Enemy ||
                !DashReach(player, id, ally, escaping: escapeGain.HasValue)) continue;
            candidates[n++] = new(ally.GameObjectId, ally.Position, ally.CurrentHp);
            if (n == candidates.Length || pinned != 0) break;
        }
        var chosen = Planner.ChooseAlly(id, player.Position, candidates[..n], enemies,
            automatic ? Preferences.Current.PvpDash.SectorDegrees : 90, escapeGain, enemyLocks);
        return chosen.Id == 0 ? null : objects.SearchById(chosen.Id) as IPlayerCharacter;
    }

    private bool TryDashPoint(IPlayerCharacter player, PvpDisplacementSpec spec, ulong pinned,
        ReadOnlySpan<Vector3> enemies, bool automatic, out Vector3 landing)
    {
        landing = default;
        var origin = player.Position;
        var ground = spec.Kind == Kind.Ground;
        var distance = ground && automatic ? Math.Min(spec.Distance, RotationRange((int)spec.Distance)) : spec.Distance;
        var range = ground ? distance : distance + .25f;
        if (Dash.HasTarget(pinned))
        {
            if (objects.SearchById(pinned) is not IBattleChara
                { Address: not 0, IsDead: false, IsTargetable: true, CurrentHp: > 0 } unit ||
                unit.GameObjectId != pinned || unit.EntityId == player.EntityId ||
                InDuel && !IsDuelOpponent(unit.EntityId)) return false;
            var point = unit.Position;
            if (!ground && !Dash.AimAt(origin, point, distance, out point)) return false;
            return TryPvpGround(origin, point, range, out landing);
        }

        // A ground action can take a shorter step around terrain. A directional
        // skill always travels its native distance, even next to a wall.
        var floor = default(Vector3);
        bool Reachable(Vector3 point) => TryPvpGround(origin, point, range, out floor);
        for (var step = ground ? distance - .25f : distance; step > 0; step -= 4)
        {
            if (Planner.TryEscape(origin, step, enemies, out _, Reachable))
            {
                landing = floor;
                return true;
            }
            if (!ground) break;
        }
        return false;
    }

    private bool FaceDash(ActionManager* manager, IPlayerCharacter player, Kind kind, Vector3 landing)
    {
        var origin = player.Position;
        var face = Dash.FacePoint(kind, origin, landing);
        if (Dash.Faces(origin, face, player.Rotation)) return true;
        if (previewing || ActionManager.MemberFunctionPointers.AutoFaceTargetPosition == null) return false;
        manager->AutoFaceTargetPosition(&face);
        // Respect the game's auto-face setting. Never turn by writing rotation.
        return Dash.Faces(origin, face, player.Rotation);
    }

    private void RememberDeparture(uint id, IPlayerCharacter player, Vector3 from, long now)
    {
        if (id == PvpPaladinPolicy.Guardian)
            guardianRequest = new(player.EntityId, client.TerritoryType, now);
        if (id is 29550 or 41506)
            departure = new(id + 1, player.EntityId, client.TerritoryType, from, now);
        else if (id is 29551 or 41507) departure = default;
    }
}
