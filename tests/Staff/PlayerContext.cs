extern alias unity;

using System;
using System.Reflection;
using System.Runtime.Loader;

// The mod, Unity and Photon all use singletons. Give each player its own copy
// of the test executable (including the mod sources) and the Unity doubles.
// Only framework delegates and serialized packets cross the boundary.
internal sealed class PlayerContext : AssemblyLoadContext, IDisposable
{
    private readonly Assembly player;

    public PlayerContext() : base(isCollectible: true)
    {
        LoadFromAssemblyPath(typeof(unity::UnityEngine.GameObject).Assembly.Location);
        player = LoadFromAssemblyPath(typeof(PlayerContext).Assembly.Location);
    }

    public T Bind<T>(T entry) where T : Delegate
    {
        var type = player.GetType(entry.Method.DeclaringType!.FullName!, throwOnError: true)!;
        return type.GetMethod(entry.Method.Name, BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<T>();
    }

    public void Dispose() => Unload();
}
