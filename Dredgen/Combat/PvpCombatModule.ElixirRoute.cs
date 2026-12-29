using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Dalamud.Plugin;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace LocalToolkit;

internal sealed unsafe partial class PvpCombatModule
{
    private ElixirGround? elixirGround;
    private long elixirTypingUntil, elixirRouteRetry;

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    // ImGui is only safe to sample from Draw. Expire the sample if drawing stops.
    internal void CaptureElixirTyping(bool typing) =>
        Volatile.Write(ref elixirTypingUntil, typing ? Environment.TickCount64 + 350 : 0);

    private bool ManualElixirMovement()
    {
        var game = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.Instance();
        var input = UIInputData.Instance();
        var ui = RaptureAtkModule.Instance();
        if (game == null || game->WindowInactive || game->GameWindow == null ||
            game->GameWindow->WindowHandle == 0 || game->GameWindow->WindowHandle != GetForegroundWindow() ||
            input == null || ui == null || ui->IsTextInputActive() ||
            Environment.TickCount64 < Volatile.Read(ref elixirTypingUntil)) return false;
        // Neither retained game bits after alt-tab nor injected navigation alone count.
        return input->IsKeyDown(SeVirtualKey.W) && GetAsyncKeyState('W') < 0 ||
            input->IsKeyDown(SeVirtualKey.A) && GetAsyncKeyState('A') < 0 ||
            input->IsKeyDown(SeVirtualKey.S) && GetAsyncKeyState('S') < 0 ||
            input->IsKeyDown(SeVirtualKey.D) && GetAsyncKeyState('D') < 0;
    }

    // True while our query or movement is active. Never wait on a worker or
    // submit from a continuation: the caller revalidates the cast on every scan.
    private bool RunElixirRoute(Vector3 destination, long now)
    {
        if (now < elixirRouteRetry) return false;
        try
        {
            if (!disposed && !previewing && framework.IsInFrameworkUpdateThread && InPvpFight &&
                objects.LocalPlayer is { IsDead: false } player && !ManualElixirMovement() &&
                (elixirGround ??= new(pi, () => client.TerritoryType)).Tick(player.Position, destination, now))
                return true;
        }
        catch (Exception ex)
        {
            if (Preferences.Current.PvpOffenseDiagnostics)
                log.Debug("[圣灵药] 放弃短途寻路，{Kind}。", ex.GetType().Name);
        }
        StopElixirRoute();
        elixirRouteRetry = now + 250;
        return false;
    }

    private void StopElixirRoute()
    {
        if (elixirGround == null) return;
        if (framework.IsInFrameworkUpdateThread || framework.IsFrameworkUnloading)
            End(elixirGround);
        else if (Interlocked.Exchange(ref elixirGround, null) is { } old)
            // Only cancel the detached instance, never a later chase on the next frame.
            _ = framework.RunOnFrameworkThread(() => End(old));

        void End(ElixirGround current)
        {
            try { current.Release(); }
            catch (Exception ex)
            {
                log.Warning("[圣灵药] 无法确认原路线，未尝试全局停止。{Kind}", ex.GetType().Name);
            }
        }
    }

    private sealed class ElixirGround(IDalamudPluginInterface api, Func<uint> territory)
    {
        internal bool Active => driver != null;
        private readonly NavexNavigation navex = new(api);
        private readonly VnavNavigation vnav = new(api);
        private readonly RealmNavigation realm = new(api) { Territory = territory };
        private readonly NavigationChannel nx = new(api.GetIpcSubscriber<ulong>("Navex.Move.CurrentPlanID"));
        private readonly NavigationChannel vn = new(api.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning"));
        private readonly NavigationChannel mt = new(api.GetIpcSubscriber<bool>("MappingTheRealm.IsPathing"));
        private NavigationEngine selected;
        private Assembly? provider;
        private INavigationDriver? driver;
        private Task<IReadOnlyList<Vector3>>? query;
        private CancellationTokenSource? cancel;
        private List<Vector3>? route;
        private Task? movement;
        private Vector3 start, goal;
        private uint zone;
        private long began, retryNavex, retryVnav;

        // Resolve only these three live endpoints. A stale or partially loaded
        // provider cannot be treated as an idle one when choosing a fallback.
        private Assembly? Live(NavigationChannel channel, string name)
        {
            var assembly = channel.Handler?.Method.Module.Assembly;
            return assembly != null && assembly.GetName().Name == name && api.GetPlugin(assembly) is { IsLoaded: true } plugin &&
                plugin.InternalName == name ? assembly : null;
        }

        internal bool Tick(Vector3 player, Vector3 destination, long now)
        {
            var direct = Vector3.Distance(player, destination);
            if (!(direct is > .8f and <= 44f) || MathF.Abs(player.Y - destination.Y) > 4) return false;
            var n = Live(nx, "Navex");
            var v = Live(vn, "vnavmesh");
            var m = Live(mt, "MappingTheRealm");
            var seenN = false;
            var seenV = false;
            var seenM = false;
            foreach (var plugin in api.InstalledPlugins)
            {
                if (!plugin.IsLoaded) continue;
                switch (plugin.InternalName)
                {
                    case "Navex": if (seenN || n == null) return false; seenN = true; break;
                    case "vnavmesh": if (seenV || v == null) return false; seenV = true; break;
                    case "MappingTheRealm": if (seenM || m == null) return false; seenM = true; break;
                }
            }
            if (seenN != (n != null) || seenV != (v != null) || seenM != (m != null)) return false;
            var state = new NavigationSnapshot(realm.Read(m), vnav.Read(v), navex.Read(n));
            if (driver == null)
            {
                selected = state.SelectFor(NavigationScene.Combat, excludeNavex: now < retryNavex,
                    excludeVnav: now < retryVnav);
                switch (selected)
                {
                    case NavigationEngine.Navex: driver = navex; provider = n; break;
                    case NavigationEngine.Vnav: driver = vnav; provider = v; break;
                    case NavigationEngine.Realm: driver = realm; provider = m; break;
                    default: return false;
                }
                if (provider == null) return false;
                zone = territory();
                start = player;
                goal = destination;
                began = now;
                cancel = new();
                query = driver.Calculate(provider, start, goal, cancel.Token);
                Observe(query);
                return true;
            }

            var live = selected == NavigationEngine.Navex ? n : selected == NavigationEngine.Vnav ? v : m;
            if (provider == null || provider != live || zone != territory() ||
                Vector3.DistanceSquared(goal, destination) > 1 || now - began > 5000) return false;
            if (route != null)
                return movement is { IsFaulted: false, IsCanceled: false } &&
                    state.CanContinue(selected, false, driver.Owns(provider, route));

            if (query == null || query.IsCanceled || Vector3.DistanceSquared(start, player) > 1 ||
                !state.CanContinue(selected, true, false)) return false;
            if (query.IsFaulted || now - began > 550) return Decline(now);
            // The provider may clear its own pending flag a frame after completing.
            if (!query.IsCompletedSuccessfully || !state.CanSubmit(selected)) return true;
            var points = query.Result;
            if (!Valid(points)) return Decline(now);
            route = [.. points];
            // MTR verifies continuous ground on at most ten metres at a time.
            if (selected == NavigationEngine.Realm) FirstSegment(route);
            movement = driver.Move(provider, route);
            Observe(movement);
            return !movement.IsFaulted && !movement.IsCanceled && driver.Owns(provider, route);
        }

        // Only a failed calculation permits a short fallback. The next scan must
        // still prove all three providers idle before a new query can start.
        private bool Decline(long now)
        {
            if (selected == NavigationEngine.Navex) retryNavex = now + 1800;
            if (selected == NavigationEngine.Vnav) retryVnav = now + 1800;
            return false;
        }

        private bool Valid(IReadOnlyList<Vector3> points)
        {
            if (points.Count is 0 or > 256 || Vector3.DistanceSquared(points[^1], goal) > 4) return false;
            var limit = Math.Min(48f, Vector3.Distance(start, goal) * 1.4f + 2);
            var previous = start;
            var length = 0f;
            foreach (var point in points)
            {
                var step = point - previous;
                length += step.Length();
                if (!float.IsFinite(length) || length > limit || MathF.Abs(point.Y - start.Y) > 4 ||
                    MathF.Abs(step.Y) > .7f + .65f * new Vector2(step.X, step.Z).Length()) return false;
                previous = point;
            }
            return length > .5f;
        }

        private void FirstSegment(List<Vector3> points)
        {
            var previous = start;
            var left = 10f;
            for (var i = 0; i < points.Count; i++)
            {
                var distance = Vector3.Distance(previous, points[i]);
                if (distance >= left)
                {
                    points[i] = Vector3.Lerp(previous, points[i], left / distance);
                    points.RemoveRange(i + 1, points.Count - i - 1);
                    return;
                }
                left -= distance;
                previous = points[i];
            }
        }

        private static void Observe(Task task) =>
            _ = task.ContinueWith(static done => _ = done.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        internal void Release()
        {
            if (driver == null) return;
            try
            {
                // Release can cancel Navex's pending query as well as stop the
                // exact submitted plan. Never call a provider-wide stop command.
                if (selected == NavigationEngine.Navex) navex.Abandon(provider);
                else if (route != null && provider != null && api.GetPlugin(provider) is { IsLoaded: true })
                    driver.Stop(provider, route); // Rechecks active plan or caller identity.
                else if (query is { IsCompleted: false }) cancel?.Cancel();
            }
            finally
            {
                cancel?.Dispose();
                cancel = null;
                query = null;
                movement = null;
                route = null;
                driver = null;
                provider = null;
                selected = NavigationEngine.None;
            }
        }
    }
}

// Shared vnavmesh driver additionally checks that remaining waypoints are an
// exact suffix of the original route, alongside the executor's plan identity.
internal static class CombatApproach
{
    internal static bool MatchesSuffix(IReadOnlyList<Vector3> submitted, IReadOnlyList<Vector3> remaining)
    {
        if (remaining.Count == 0 || remaining.Count > submitted.Count) return false;
        var offset = submitted.Count - remaining.Count;
        for (var i = 0; i < remaining.Count; i++)
            if (submitted[offset + i] != remaining[i]) return false;
        return true;
    }
}
