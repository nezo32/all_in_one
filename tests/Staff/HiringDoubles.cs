extern alias unity;

using System;
using System.Collections.Generic;
using System.Reflection;
using AllInOne.Core.Employees;
using HarmonyLib;
using SupermarketSimulator.Clerk;
using unity::UnityEngine;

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
        private static readonly Dictionary<string, MethodInfo> Hooks = new();
        public Harmony(string id) { }
        public MethodInfo Patch(MethodInfo method, HarmonyMethod? prefix = null, HarmonyMethod? postfix = null)
        {
            Hooks.Add(method.Name, (prefix ?? postfix!).Method);
            return method;
        }
        public static void Call(string name, params object[] args) => Hooks[name].Invoke(null, args);
        public void UnpatchSelf() => Hooks.Clear();
    }
}

internal sealed class RestockerSO : unity::UnityEngine.Object
{
    public readonly Clerk RestockerPrefab = new();
    public float HiringCost = 100, DailyWage = 25;
}

internal sealed class IDManager
{
    public static readonly IDManager Instance = new();
    public static bool HasInstance => true;
    public readonly List<RestockerSO> m_Restockers = [new(), new()];
}

internal sealed class DayCycleManager
{
    public static readonly DayCycleManager Instance = new();
    public static bool HasInstance => true;
    public int CurrentDay => 7;
}

namespace __Project__.Scripts.Multiplayer
{
    internal sealed class NetworkMoneyManager : unity::UnityEngine.Object
    {
        public int Requests;
        public void OnMoneyTransition_MasterRequest(float delta, MoneyManager.TransitionType type)
        {
            Requests++;
            Harmony.Call(nameof(OnMoneyTransition_MasterRequest), delta, type);
        }
    }
}

internal sealed class MoneyManager : unity::UnityEngine.Object
{
    public enum TransitionType { STAFF, SUPPLY_COSTS }
    public static readonly MoneyManager Instance = new();
    public static bool HasInstance => true;
    public readonly __Project__.Scripts.Multiplayer.NetworkMoneyManager NetworkMoneyManager = new();
    public float Money = 1000, Pending;
    public int Transitions;
    public bool Deferred;
    public bool HasMoney(float price) => Money >= price;
    public void MoneyTransition(float delta, TransitionType type, bool show)
    {
        Harmony.Call(nameof(MoneyTransition), delta, type);
        Transitions++;
        if (Deferred)
        {
            NetworkMoneyManager.OnMoneyTransition_MasterRequest(delta, type);
            Pending += delta;
        }
        else Money += delta;
    }
    public void Finish() { Money += Pending; Pending = 0; }
}

namespace AllInOne.Mod.Staff
{
    internal sealed record StaffAvatar(Vector3 Home, Vector3 Position) : IDisposable
    {
        public static Action? OnSpawn;
        public static int Live;
        public StaffAvatar(EmployeeRole role, Clerk prefab, Vector3 start, bool host, Action<string> log)
            : this(start, start)
        {
            Live++;
            OnSpawn?.Invoke();
        }
        public bool Alive { get; private set; } = true;
        public Vector3 CarryPoint => Position;
        public string? Obstacle => null;
        public bool IsBlocked => false;
        public bool MoveTo(Vector3 point) => true;
        public void Work(bool carrying) { }
        public void Stop() { }
        public void Dispose() { if (Alive) Live--; Alive = false; }
        public void Update(StaffPose? pose, string? activity) { }
        public StaffPose Read(long serial, string? status) => default;
    }
}
