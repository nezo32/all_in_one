using System;
using System.Collections.Generic;
using System.Reflection;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using __Project__.Scripts.Computer;

namespace __Project__.Scripts.Computer.Management.Hiring_Tab
{
    public sealed class ListPanel : UnityEngine.Object { public RectTransform m_Content = null!; }
    public sealed class ColorState : UnityEngine.Object
    {
        public bool m_IsSelected;
        public void Apply(bool instant) { }
    }
    public sealed class HiringTab : Component
    {
        public int m_CurrentIndex = 6;
        public bool Available(int index) => index == m_CurrentIndex;
        public bool m_Opening;
        public WindowTab m_Tab = null!;
        public List<Button> m_TabButtons = new();
        public ListPanel[] m_Lists = new ListPanel[8];
        public GameObject OpenPanel = null!;
        public ColorState[] m_TabColorStates = [];
        public Image[] m_TabBackgrounds = new Image[8];
        public TMP_Text[] m_TabLabels = new TMP_Text[8];
        public Color m_NormalTabColor, m_SelectedTabColor, m_NormalTabTextColor, m_SelectedTabTextColor;
        public void PaintTabStrip() { }
    }
}

namespace __Project__.Scripts.Computer
{
    public sealed class PlayerManager
    {
        public static readonly PlayerManager Instance = new();
        public static bool HasInstance => true;
        public Player LocalPlayer = null!;
    }
    public sealed class Player : UnityEngine.Object
    {
        public ComputerInteraction ComputerInteraction = null!, CurrentInteraction = null!;
    }
    public sealed class ComputerInteraction : UnityEngine.Object
    {
        public Computer CurrentComputer = null!, m_Computer = null!;
        public bool PlacingMode, isInDoorCamera;
        public int Cancellations;
        public void OnCancel()
        {
            if (HarmonyLib.Harmony.Prefix?.Invoke(this) != false) Cancellations++;
        }
    }
    public sealed class Computer : Component
    {
        public bool m_IsOpen, OpenPC, IsInPlacingMode;
        public Player OccupiedPlayer = null!;
        public GameObject m_ComputerScreen = null!;
        public Canvas m_DesktopCanvas = null!;
        public NetworkComputer NetworkComputer = null!;
    }
    public sealed class AppWindow : Component { }
    public sealed class WindowTab : Component { }
    public sealed class NetworkComputer : UnityEngine.Object
    {
        public Computer Computer = null!;
        public Desktop ComputerOperatingSystem = null!;
        public Tabs TabManager = null!;
    }
    public sealed class Desktop : UnityEngine.Object
    {
        public AppWindow m_CurrentWindow = null!;
        public AppWindow[] m_AppWindows = [];
    }
    public sealed class Tabs : UnityEngine.Object { public WindowTab currentTab = null!; }
}

// Capture the actual registered prefix. OnCancel counts entries into the native handler.
namespace HarmonyLib
{
    public static class AccessTools
    {
        public static MethodInfo? Method(Type type, string name) => type.GetMethod(name);
    }
    public sealed record HarmonyMethod(Type Type, string Name);
    public sealed class Harmony
    {
        public Harmony(string id) { }
        public static Func<ComputerInteraction, bool>? Prefix;
        public MethodInfo Patch(MethodInfo target, HarmonyMethod prefix)
        {
            if (target != typeof(ComputerInteraction).GetMethod(nameof(ComputerInteraction.OnCancel)))
                throw new InvalidOperationException("Wrong prefix target");
            Prefix = prefix.Type.GetMethod(prefix.Name, BindingFlags.Static | BindingFlags.NonPublic)!
                .CreateDelegate<Func<ComputerInteraction, bool>>();
            return target;
        }
        public void UnpatchSelf() => Prefix = null;
    }
}

namespace AllInOne.Mod.UI
{
    internal sealed class CartNotice
    {
        public void Update(Computer current, SessionSnapshot? snapshot, Action<string> log) { }
        public void Reset() { }
        public void Dispose() { }
    }
}

namespace AllInOne.Mod.Staff
{
    public sealed class Profile : UnityEngine.Object
    {
        public Sprite Portrait = new();
        public string RestockerName = "";
        public int ID;
    }
    public static class StaffController
    {
        public static Profile Template(EmployeeRole role) =>
            new() { RestockerName = role == EmployeeRole.Buyer ? "Вера" : "Матвей" };
        public static bool TryQuote(EmployeeRole role, out long cost, out long wage)
        {
            (cost, wage) = role == EmployeeRole.Buyer ? (11000, 7000) : (12000, 7500);
            return true;
        }
        public static string Activity(EmployeeRole role) => role == EmployeeRole.Buyer ? "Осматривает склад" : "Собирает заказ";
    }
    public enum HrEmployeeKind { Restocker }
    public static class HrLoc
    {
        public static bool Ready => false;
        public static string EmployeeName(HrEmployeeKind kind, int id) => "";
    }
}

// No PUN, sockets or game threads. The production queue, codec, host and replica exchange actual packets.
namespace AllInOne.Mod.Network
{
    internal sealed class PhotonBridge(int actor, Func<SessionHost> create)
        : SessionChannel(create, () => default, () => Time.frameCount * 16L)
    {
        private readonly Queue<byte[]> sent = new();
        public int Packets => sent.Count;
        public void Join() => Enter(actor, 1);
        public void Exit() => Leave();
        public void FlushTo(PhotonBridge other)
        {
            while (sent.TryDequeue(out var packet)) other.Receive(actor, packet);
            other.Tick();
        }
        public void Process() => Tick();
        protected override bool IsMember(int id) => id is 1 or 2;
        protected override bool Send(int target, byte[] data)
        {
            sent.Enqueue(data);
            return true;
        }
    }
}
