using System.Reflection;
using System.Runtime.Loader;

namespace LocalToolkit;

internal sealed class TargetHarmonyPatch(MethodBase target, MethodInfo callback, string owner)
{
    private static readonly Guid HarmonyModule = new("dc2e7251-4b84-4883-90eb-eb05a041522c");
    private (object Harmony, MethodInfo Unpatch, MethodInfo Primary, MethodInfo? Finalizer)? binding;

    internal Assembly Assembly => target.DeclaringType!.Assembly;
    internal bool Installed { get; private set; }
    internal bool Owned => Installed && ReloadBridge.Owns(callback);

    internal static Assembly GetAssembly() => AssemblyLoadContext.Default.Assemblies.Single(
        assembly => assembly.GetName().Name == "0Harmony" && assembly.ManifestModule.ModuleVersionId == HarmonyModule);

    internal void Install(bool asTranspiler = false) => InstallCore(asTranspiler, asPostfix: false, finalizer: null);

    internal void InstallPostfix() => InstallCore(asTranspiler: false, asPostfix: true, finalizer: null);

    internal void InstallScoped(MethodInfo finalizer) => InstallCore(asTranspiler: false, asPostfix: false, finalizer);

    private void InstallCore(bool asTranspiler, bool asPostfix, MethodInfo? finalizer)
    {
        var assembly = BossTargetPriorityAdapter.LoadVerifiedHarmony();

        var harmonyType = assembly.GetType("HarmonyLib.Harmony", throwOnError: true)!;
        var methodType = assembly.GetType("HarmonyLib.HarmonyMethod", throwOnError: true)!;
        var harmony = Activator.CreateInstance(harmonyType, owner)!;
        var unpatch = harmonyType.GetMethod("Unpatch", [typeof(MethodBase), typeof(MethodInfo)])!;
        var install = harmonyType.GetMethod("Patch", [typeof(MethodBase), methodType, methodType, methodType, methodType])!;
        var route = ReloadBridge.Bind(callback, finalizer);
        var patchMethod = Activator.CreateInstance(methodType, route.Primary);
        binding = (harmony, unpatch, route.Primary, route.Finalizer);
        try
        {
            install.Invoke(harmony,
            [
                target,
                asTranspiler || asPostfix ? null : patchMethod,
                asPostfix ? patchMethod : null,
                asTranspiler ? patchMethod : null,
                route.Finalizer == null ? null : Activator.CreateInstance(methodType, route.Finalizer),
            ]);
            Installed = true;
        }
        catch
        {
            Remove();
            throw;
        }
    }

    internal void Remove()
    {
        Installed = false;
        if (binding is not { } current)
            return;
        if (current.Finalizer != null)
        {
            // Harmony rebuilds the replacement on every removal. Never leave a
            // finalizer without its prefix and __state during the intermediate rebuild.
            if (ReloadBridge.Owns(callback))
            {
                var harmony = current.Harmony.GetType();
                var kind = harmony.Assembly.GetType("HarmonyLib.HarmonyPatchType", true)!;
                harmony.GetMethod("Unpatch", [typeof(MethodBase), kind, typeof(string)])!
                    .Invoke(current.Harmony, [target, Enum.Parse(kind, "All"), owner]);
            }
        }
        else ReloadBridge.Unpatch(current.Harmony, current.Unpatch, target, current.Primary);
        binding = null;
    }
}
