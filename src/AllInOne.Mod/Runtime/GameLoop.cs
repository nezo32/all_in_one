extern alias unity;

using System;
using BepInEx.Unity.IL2CPP;
using unity::UnityEngine;

namespace AllInOne.Mod.Runtime;

// Only expose Unity messages and the native pointer constructor to IL2CPP.
public sealed class AllInOneUpdate : MonoBehaviour
{
    internal Action? Tick;
    internal Action? Shutdown;

    public AllInOneUpdate(IntPtr pointer) : base(pointer) { }
    public void Update() => Tick?.Invoke();
    public void OnDestroy() => Shutdown?.Invoke();
}

internal static class GameLoop
{
    public static Action Attach(Plugin plugin, Action<string> log)
    {
        var runtime = new GameRuntime(plugin, log);
        try
        {
            var driver = IL2CPPChainloader.AddUnityComponent<AllInOneUpdate>();
            if (!driver) throw new InvalidOperationException("No Unity driver.");
            driver.Tick = runtime.Update;
            driver.Shutdown = () =>
            {
                driver.Shutdown = null;
                plugin.Unload();
            };
            return () =>
            {
                bool destroy = driver.Shutdown != null;
                driver.Tick = driver.Shutdown = null;
                try { runtime.Dispose(); }
                finally
                {
                    if (destroy && driver) unity::UnityEngine.Object.Destroy(driver);
                }
            };
        }
        catch
        {
            runtime.Dispose();
            throw;
        }
    }
}
