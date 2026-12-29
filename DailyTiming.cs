using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

// Both plugins load this file in their own context. Only the time of the chat
// notice crosses contexts, never a delegate or a plugin/module reference.
internal sealed partial class DailyTiming : IDisposable
{
    private const string ModuleId = "m_78fac953";
    private const string ModuleName = "CustomActionCastRecastTime";
    private const string NoticeKey = "LocalToolkit.DailyTiming.Notice.1";
    private const string Checking = "正在检查 Daily 的自定义咏唱与复唱时间。";
    private const string Inactive = "未启用 Daily 自定义时间，使用游戏原生判定。";
    private const string Connected = "已检测到 Daily 自定义时间，按角色属性和状态读取原生咏唱与复唱时间。";
    private const string Degraded = "已检测到 Daily 自定义时间，原生接口未完全就绪。无法核实的自动操作会保守处理。";
    private static DailyTiming? active;
    private readonly IDalamudPluginInterface pi;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IObjectTable objects;
    private readonly IChatGui chat;
    private readonly IPluginLog log;
    private readonly IDataManager? data;
    private readonly ICallGateSubscriber<string, bool?> query;
    private Binding? binding;
    private bool enabled, disposed, notified, compared;
    private string status = Checking;
    private long nextPoll, nextError;

    internal DailyTiming(IDalamudPluginInterface pi, IFramework framework, IClientState client,
        IObjectTable objects, IChatGui chat, IPluginLog log, IDataManager? data = null)
    {
        this.pi = pi;
        this.framework = framework;
        this.client = client;
        this.objects = objects;
        this.chat = chat;
        this.log = log;
        this.data = data;
        query = pi.GetIpcSubscriber<string, bool?>("DailyRoutines.IsModuleEnabled");
        Volatile.Write(ref active, this);
        framework.Update += Update;
    }

    internal static string Status => Volatile.Read(ref active)?.status ?? Checking;
    internal static bool Enabled => Volatile.Read(ref active)?.enabled == true;
    internal static object? CurrentModule =>
        Volatile.Read(ref active) is { enabled: true, binding: { } b } && b.Module.TryGetTarget(out var target)
            ? target : null;

    private void Update(IFramework sender)
    {
        if (disposed || sender.IsFrameworkUnloading || Environment.TickCount64 < nextPoll) return;
        nextPoll = Environment.TickCount64 + 1500;
        try
        {
            bool? on = query.HasFunction ? query.InvokeFunc(ModuleId) ?? query.InvokeFunc(ModuleName) : null;
            if (on == null)
            {
                if (pi.InstalledPlugins.Any(p => p.IsLoaded && p.InternalName == "DailyRoutines"))
                    on = FindModule() != null ? true : null;
                else on = false;
            }
            if (on == false)
            {
                if (enabled)
                {
                    log.Information("[原生计时] Daily 自定义时间已关闭，恢复常规读取。");
                    AppDomain.CurrentDomain.SetData(NoticeKey, null);
                }
                enabled = notified = compared = false;
                binding = null;
                status = Inactive;
                return;
            }
            if (on == null) { status = Checking; return; }
            enabled = true;
            if (binding == null || !binding.Connected)
            {
                binding = null;
                if (FindModule() is { } module) binding = new Binding(module);
                compared = false;
            }
            var next = binding?.Connected == true ? Connected : Degraded;
            if (status != next)
            {
                status = next;
                log.Warning("[原生计时] {State} 不改动 Daily 的设置或其他插件。", next);
            }
            if (!client.IsLoggedIn || objects.LocalPlayer is not { Address: not 0 }) return;
            Notify();
            if (!compared && binding?.Connected == true) Compare();
        }
        catch (Exception error)
        {
            if (enabled)
            {
                status = Degraded;
                if (!notified && client.IsLoggedIn)
                    try { Notify(); } catch (Exception) { /* log below remains available */ }
            }
            Report(error);
        }
    }

    private object? FindModule()
    {
        var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => !a.IsDynamic &&
            a.GetName().Name == "DailyRoutines" && pi.GetPlugin(a) is { IsLoaded: true, InternalName: "DailyRoutines" });
        if (asm?.GetType("DailyRoutines.Module.ModuleIDs")?.GetField(ModuleName)?.GetRawConstantValue() is not ModuleId)
            return null;
        var type = asm.GetType("DailyRoutines.Manager.ModuleManager");
        var manager = type?.BaseType?.GetMethod("InstanceNullable", Type.EmptyTypes)?.Invoke(null, null);
        if (manager == null || type!.GetProperty("IsBusy")?.GetValue(manager) is not false) return null;
        var get = type.GetMethod("GetModuleByName", [typeof(string)]);
        var module = get?.Invoke(manager, [ModuleId]) ?? get?.Invoke(manager, [ModuleName]);
        return module?.GetType().GetProperty("IsEnabled")?.GetValue(module) is true ? module : null;
    }

    private void Notify()
    {
        if (notified) return;
        var now = Environment.TickCount64;
        if (AppDomain.CurrentDomain.GetData(NoticeKey) is not long previous || now - previous >= 30_000)
        {
            chat.Print("[原生计时] " + status + " Daily 设置保持不变。");
            AppDomain.CurrentDomain.SetData(NoticeKey, now);
        }
        notified = true;
    }

    private void Report(Exception error)
    {
        if (Environment.TickCount64 < nextError) return;
        nextError = Environment.TickCount64 + 30_000;
        log.Warning("[原生计时] 读取 Daily 计时状态失败，稍后重试。{Reason}", DiagnosticPrivacy.Error(error));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Interlocked.CompareExchange(ref active, null, this);
        framework.Update -= Update;
        binding = null;
    }
}
