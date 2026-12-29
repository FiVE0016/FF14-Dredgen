using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

public sealed partial class Plugin : IDisposable
{
    private readonly MemoryMonitor? memory;
    private const string Command = "/dredgen";
    private readonly IDalamudPluginInterface pi;
    private readonly ICommandManager commands;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IPluginLog log;
    private readonly ICallGateSubscriber<bool> maintenance;
    private readonly DailyStartup daily;
    private readonly DailyTiming? timing;
    private readonly BossTargetPriorityAdapter boss;
    private readonly PvpBlessingGuard blessing;
    private readonly PvpCrystalWheel? crystalWheel;
    private readonly PvpCombatModule combat;
    private readonly DredgenHooks hooks;
    private readonly WrathPvpMonkFix? monk;
    private readonly DredgenWindow window;
    private readonly HotbarPalette? palette;
    private readonly MapHotbarButton? mapButton;
    private readonly DredgenApi? api;
    private readonly bool registered;
    private readonly CancellationTokenSource iconLifetime = new();
    private bool iconRequested;
    private long nextMaintenance, nextWarning;
    private bool inPvp, disposed;

    public Plugin(IDalamudPluginInterface pi, IGameInteropProvider interop, IObjectTable objects,
        ITargetManager targets, IDataManager data, ICommandManager commands, IChatGui chat,
        IPluginLog log, IFramework framework, IClientState clientState, ICondition condition,
        IDutyState dutyState, IPartyList party, IGameGui gameGui, ITextureProvider textures, ISigScanner scanner,
        IReliableFileStorage files)
    {
        this.pi = pi;
        this.commands = commands;
        this.framework = framework;
        client = clientState;
        this.log = log;
        ReloadBridgeMigration.BeforeInstall(log);
        var storage = ConfigStorage.Open(pi.ConfigFile.FullName, files);
        var preferences = new ToolboxPreferences(DredgenConfigStore.Load(storage, pi, log), storage.Save);
        ShortcutKeys.Attach(preferences, () => pi.UiBuilder.WindowHandlePtr);
        maintenance = pi.GetIpcSubscriber<bool>("LocalToolkit.Maintenance.v1");
        daily = new(pi, framework, preferences, log);
        boss = new(pi, log);
        blessing = new(pi, log);
        try
        {
            try { timing = new(pi, framework, clientState, objects, chat, log, data); }
            catch (Exception error) { log.Warning("[技能计时] 初始化失败。{Error}", DiagnosticPrivacy.Error(error)); }
            framework.Update += Update;
            combat = new(preferences, daily, pi, framework, clientState, condition, objects, targets, party,
                data, commands, chat, log, dutyState, interop, gameGui, scanner, () => hooks?.Ready == true);
            hooks = new(interop, framework, clientState, objects, log, combat);
            try { monk = new(daily, pi, preferences, framework, log); }
            catch (Exception e) { log.Warning("武僧连击补丁未加载。{Error}", DiagnosticPrivacy.Error(e)); }
            window = new(preferences, combat, monk, log, () => boss.PvpStatus, textures)
            {
                DirectorImagePath = FindDirectorImage(),
            };
            MaintenancePanel.BlessingStatus = () => blessing.Status;
            crystalWheel = new(pi, log);
            window.CrystalWheel = crystalWheel;
            log.Information("[战术地图] 已启用独立地形与雷达，原版标记只读，前线位置槽仅用于地图。");
            if (crystalWheel.Active) log.Information("[水晶小地图] 已接入悬停滚轮，设置 {Enabled}。", preferences.Current.PvpMap.CrystalWheel);
            try { mapButton = new(interop, framework, clientState, condition, log, () => window.TacticalMode); }
            catch (Exception e) { log.Warning("[地图热键] 未加载。{Error}", DiagnosticPrivacy.Error(e)); }
            try { palette = new(pi, gameGui, clientState, condition, objects, data, textures, commands, preferences, chat, log); }
            catch (Exception e) { log.Warning("热键栏功能页未加载。{Error}", DiagnosticPrivacy.Error(e)); }
            registered = commands.AddHandler(Command, new CommandInfo(OnCommand)
            {
                AllowedInMacros = true,
                HelpMessage = "打开 DREDGEN。hotbar 打开热键栏，keys 设置快捷键，mouse 关闭鼠标穿透，help 使用说明，combo 一键连招，mode 执行模式，map 全局地图，mapButton 地图热键，mapToggle 切换地图，original 本区域暂用原版，tactical 恢复接管，quick 战斗小窗，radar 战术地图，sound 提示音，dash 自动位移，stats 统计，memory 内存诊断。旧宏 /ltpvp 继续可用。",
            });
            if (!registered) throw new InvalidOperationException("命令 /dredgen 已占用。");
            pi.UiBuilder.Draw += window.Draw;
            pi.UiBuilder.OpenMainUi += window.Open;
            pi.UiBuilder.OpenConfigUi += window.Open;
            try { api = new(pi, combat, Open); }
            catch (Exception e) { log.Warning("AETHER GHOST 快捷入口未启用。{Error}", DiagnosticPrivacy.Error(e)); }
            memory = MemoryMonitor.Attach(this, preferences, framework, log, ReadMemoryCaches);
            var cfg = preferences.Current;
            log.Information("[职业循环] 命令 /dredgen、/ltpvp 已注册，模式 {Mode}，全技能 {All}，极限技时机 {Limit}，爆发时机 {Burst}，连段免等交防 {Relief}，手选优先 {Preferred}，圣灵药优先 {Elixir}。",
                cfg.PvpControl, cfg.PvpAllSkills, cfg.PvpSmartLimit, cfg.PvpSmartBurst,
                cfg.PvpGuardComboRelief, cfg.PvpPreferSelected, cfg.PvpPrioritizeElixir);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private string? FindDirectorImage()
    {
        try
        {
            var path = Path.Combine(pi.GetPluginConfigDirectory(), "Director.jpg");
            return File.Exists(path) ? path : null;
        }
        catch (Exception ex)
        {
            log.Warning("未读取可选主题徽记，{Error}", DiagnosticPrivacy.Error(ex));
            return null;
        }
    }

    private void OnCommand(string command, string args)
    {
        var topic = args.Trim().ToLowerInvariant();
        if (topic == "combo") combat.RequestCombo();
        else if (topic == "mode" || topic.StartsWith("mode ", StringComparison.Ordinal))
            combat.ControlCommand(topic[4..].Trim());
        else if (topic is "on" or "off" or "toggle" or "status")
            commands.ProcessCommand("/ltpvp " + topic);
        else if (topic is "original" or "tactical")
            combat.SelectOriginalMaps(topic == "original");
        else if (topic == "maptoggle")
            combat.ToggleMaps();
        else if (topic == "mapbutton")
        {
            if (mapButton?.Open() != true) Open(topic);
        }
        else Open(topic);
    }

    private void Open(string topic)
    {
        if (topic == "quick")
        {
            window.ToggleQuick();
            if (!combat.QuickOpen) return;
        }
        else if (topic is "" or "main") window.Open();
        else window.OpenTopic(topic);
        commands.ProcessCommand("/xlui show");
    }

    private void Update(IFramework sender)
    {
        if (disposed || sender.IsFrameworkUnloading || combat == null) return;
        if (!iconRequested && pi.IsDev)
        {
            iconRequested = true;
            _ = DredgenInstallerIcon.Refresh(pi, framework, log, iconLifetime.Token);
        }
        var now = Environment.TickCount64;
        if (now >= nextMaintenance)
        {
            nextMaintenance = now + 500;
            try { daily.HostMaintenance = maintenance.HasFunction && maintenance.InvokeFunc(); }
            catch { daily.HostMaintenance = false; }
        }

        blessing.Update(combat.Preferences.Current.PvpSnowBlessing && daily.Ready && !daily.Maintenance,
            client.IsLoggedIn && client.IsPvP, client.TerritoryType);
        // Give AG one framework tick to release its PvE target patch, in either load order.
        var active = client.IsLoggedIn && client.IsPvP && daily.Ready && !daily.Maintenance &&
            combat.Preferences.Current.PauseBossTargetInPvp;
        try
        {
            if (inPvp) boss.UpdatePvp(active);
            if (!active && boss.Ready) boss.Dispose();
            inPvp = active;
        }
        catch (Exception e)
        {
            if (now < nextWarning) return;
            nextWarning = now + 30000;
            log.Warning("BossMod 选敌保护暂时不可用。{Error}", DiagnosticPrivacy.Error(e));
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { DisposeComponents(); }
        finally { ReloadBridge.Detach(); }
    }

    private void DisposeComponents()
    {
        memory?.Dispose();
        ShortcutKeys.Detach();
        iconLifetime.Cancel();
        iconLifetime.Dispose();
        framework.Update -= Update;
        if (window != null)
        {
            pi.UiBuilder.Draw -= window.Draw;
            pi.UiBuilder.OpenMainUi -= window.Open;
            pi.UiBuilder.OpenConfigUi -= window.Open;
        }
        if (registered) commands.RemoveHandler(Command);
        MaintenancePanel.BlessingStatus = null;
        foreach (var component in new IDisposable?[] { crystalWheel, api, palette, mapButton, hooks, combat, monk, blessing, boss, timing, daily })
        {
            try { component?.Dispose(); }
            catch (Exception e) { log.Warning("DREDGEN 组件卸载异常。{Error}", DiagnosticPrivacy.Error(e)); }
        }
    }
}
