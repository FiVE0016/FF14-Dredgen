using System.Linq.Expressions;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

// The background draw list has no ImGui mouse ownership. Dalamud
// drops uncaptured wheel events from ImGui's queue and passes them to the game.
// Subscribe after its own handler and claim only an otherwise unhandled wheel.
internal sealed class PvpCrystalWheel : IDisposable
{
    private const string Namespace = "Dalamud.Hooking.WndProcHook.";
    private const uint MouseWheel = 0x020A;
    private const int MaxAge = 90;
    private readonly Lock gate = new();
    private readonly Func<nint> window;
    private readonly Func<nint, int, int, Vector2?> project;
    private readonly Func<long> clock;
    private readonly IPluginLog? log;
    private Action? detach;
    private nint target;
    private Vector2 mouse;
    private long published;
    private int pending;

    internal bool Active => Volatile.Read(ref detach) != null;

    internal PvpCrystalWheel(IDalamudPluginInterface pi, IPluginLog log)
        : this(() => pi.UiBuilder.WindowHandlePtr, ToClient, () => Environment.TickCount64)
    {
        this.log = log;
        try
        {
            var api = typeof(IDalamudPluginInterface).Assembly;
            if (!PvpClientCompatibility.SupportsWheel(api.GetName().Version))
                throw new NotSupportedException();
            var manager = api.GetType(Namespace + "WndProcHookManager", true)!;
            var service = api.GetType("Dalamud.Service`1", true)!.MakeGenericType(manager);
            var get = service.GetMethod("GetNullable", BindingFlags.Public | BindingFlags.Static)!;
            var none = Enum.Parse(get.GetParameters().Single().ParameterType, "None");
            Connect(get.Invoke(null, [none]) ?? throw new InvalidOperationException());
        }
        catch (Exception error)
        {
            log.Warning("[水晶小地图] 滚轮未接入，仍可使用加减按钮。{Error}", DiagnosticPrivacy.Error(error));
        }
    }

    private PvpCrystalWheel(Func<nint> window, Func<nint, int, int, Vector2?> project, Func<long> clock)
    {
        this.window = window;
        this.project = project;
        this.clock = clock;
    }

    private void Connect(object manager)
    {
        var evt = manager.GetType().GetEvent("PreWndProc")!;
        var handlerType = evt.EventHandlerType!;
        var argsType = handlerType.GetMethod("Invoke")!.GetParameters().Single().ParameterType;
        if (argsType.FullName != Namespace + "WndProcEventArgs" || evt.RemoveMethod == null)
            throw new NotSupportedException();
        // Compile once. Other messages should not box native handles, allocate
        // reflection arguments, touch ImGui or take the lock.
        var args = Expression.Parameter(argsType);
        var handled = Expression.Property(args, "SuppressCall");
        var wheel = Expression.Equal(Expression.Property(args, "Message"), Expression.Constant(MouseWheel));
        Expression Native(string name, Type type) => Expression.Convert(Expression.Property(args, name), type);
        Func<nint, nuint, nint, bool> accept = TryAccept;
        var accepted = Expression.Invoke(Expression.Constant(accept), Native("Hwnd", typeof(nint)),
            Native("WParam", typeof(nuint)), Native("LParam", typeof(nint)));
        var body = Expression.IfThen(Expression.AndAlso(wheel, Expression.AndAlso(Expression.Not(handled), accepted)),
            Expression.Assign(handled, Expression.Constant(true)));
        var callback = Expression.Lambda(handlerType, body, args).Compile();
        Action release = () => evt.RemoveEventHandler(manager, callback);
        evt.AddEventHandler(manager, callback);
        Volatile.Write(ref detach, release);
    }

    // Only publish after checking the actual disk, modifiers, overlays and UI
    // visibility in Draw. Mouse coordinates are relative to the main viewport.
    internal void Publish(Vector2 localMouse)
    {
        if (!Active) return;
        var hwnd = window();
        lock (gate)
        {
            var now = clock();
            if (target != hwnd || now - published > MaxAge) pending = 0;
            target = Active && float.IsFinite(localMouse.LengthSquared()) ? hwnd : 0;
            mouse = localMouse;
            published = now;
            if (target == 0) pending = 0;
        }
    }

    private bool TryAccept(nint hwnd, nuint wParam, nint lParam)
    {
        var delta = unchecked((short)(wParam >> 16));
        if (delta == 0 || (wParam & 0x73) != 0) return false; // never during a mouse drag
        lock (gate)
        {
            if (target == 0 || hwnd != target || !Active || (ulong)(clock() - published) > MaxAge)
                return false;
            var point = project(hwnd, unchecked((short)lParam), unchecked((short)(lParam >> 16)));
            if (point == null || !(Vector2.DistanceSquared(mouse, point.Value) <= 9)) return false;
            pending = Math.Clamp(pending + delta, -12 * 120, 12 * 120);
            return true;
        }
    }

    internal float Consume()
    {
        lock (gate)
        {
            var delta = pending;
            pending = 0;
            return delta / 120f;
        }
    }

    internal void Clear()
    {
        lock (gate)
        {
            target = 0;
            pending = 0;
        }
    }

    public void Dispose()
    {
        var release = Interlocked.Exchange(ref detach, null);
        Clear();
        try { release?.Invoke(); }
        catch (Exception error) { log?.Warning("[水晶小地图] 注销滚轮事件失败。{Error}", DiagnosticPrivacy.Error(error)); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { internal int X, Y; }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint hwnd, ref Point point);

    private static Vector2? ToClient(nint hwnd, int x, int y)
    {
        if (GetForegroundWindow() != hwnd || !ShortcutKeys.WheelAllowed()) return null;
        var point = new Point { X = x, Y = y };
        return ScreenToClient(hwnd, ref point) ? new Vector2(point.X, point.Y) : null;
    }
}
