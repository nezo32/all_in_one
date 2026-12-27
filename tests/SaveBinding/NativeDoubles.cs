using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace AllInOne.Mod.Persistence
{
    internal static class GameSaveRoot
    {
        public static string Path { get; set; } = "";
    }
}

internal sealed class SaveInfo
{
    public string Path = "";
    public int SlotIndex;
    public bool IsCorrupt;
}

internal sealed class SaveManager(int id)
{
    public static SaveManager Instance = new(1);
    public static bool HasInstance;
    public IntPtr Pointer => id;
    public bool IsSaveFileLoaded;
    public Il2CppSystem.Action? OnSaveLoaded, OnSaveRequested, OnSaveFinished;
    public SaveInfo m_SlotInfo = new();
    public string CurrentSaveFilePath = "";
    public int SlotLookups;
    public string GetSlotPath(int slot) { SlotLookups++; return $"slot{slot}.es3"; }

    public void CreateLoadNewSave(SaveInfo info)
    {
        Harmony.Invoke(this, nameof(CreateLoadNewSave), false);
        OnSaveRequested?.Invoke();
        OnSaveFinished?.Invoke();
        Harmony.Invoke(this, nameof(CreateLoadNewSave), true);
    }
    public void CreateLoadNewSave_MP(SaveInfo info)
    {
        Harmony.Invoke(this, nameof(CreateLoadNewSave_MP), false);
        Harmony.Invoke(this, nameof(CreateLoadNewSave_MP), true);
    }
    public void Load(SaveInfo info) => Harmony.Invoke(this, nameof(Load), false);
    public void LoadLast() => Harmony.Invoke(this, nameof(LoadLast), false);
    public void Clear() => Harmony.Invoke(this, nameof(Clear), false);
    public void ShowSaveErrorMessage(string key) => Harmony.Invoke(this, nameof(ShowSaveErrorMessage), false);
}

namespace Il2CppSystem
{
    internal sealed class Action(System.Action action)
    {
        private System.Action Handler => action;
        public void Invoke() => action();
        public static implicit operator Action(System.Action action) => new(action);
        public static Action? operator +(Action? a, Action? b) =>
            a?.Handler + b?.Handler is System.Action combined ? new(combined) : null;
        public static Action? operator -(Action? a, Action? b) =>
            a?.Handler - b?.Handler is System.Action remainder ? new(remainder) : null;
    }
}

namespace HarmonyLib
{
    internal static class AccessTools
    {
        public static MethodInfo? Method(Type type, string method) => type.GetMethod(method);
    }

    internal sealed class HarmonyMethod(Type type, string name)
    {
        public MethodInfo Method => type.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic)!;
    }

    internal sealed class Harmony
    {
        public Harmony(string id) { }
        private static readonly Dictionary<(string, bool), MethodInfo> Hooks = new();
        public MethodInfo Patch(MethodInfo method, HarmonyMethod? prefix, HarmonyMethod? postfix)
        {
            if (prefix != null) Hooks.Add((method.Name, false), prefix.Method);
            if (postfix != null) Hooks.Add((method.Name, true), postfix.Method);
            return method;
        }
        public static void Invoke(SaveManager manager, string name, bool after)
        {
            var method = Hooks[(name, after)];
            method.Invoke(null, method.GetParameters().Length == 0 ? null : new object[] { manager });
        }
        public void UnpatchSelf() => Hooks.Clear();
    }
}
