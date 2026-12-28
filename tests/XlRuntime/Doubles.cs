extern alias unity;

using System;
using System.Collections.Generic;
using System.Linq;
using AllInOne.Core.Racks;
using AllInOne.Mod.Runtime;
using ExitGames.Client.Photon;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Realtime;
using unity::UnityEngine;

namespace BepInEx.Unity.IL2CPP
{
    internal static class IL2CPPChainloader
    {
        public static AllInOneUpdate Driver = null!;
        public static T AddUnityComponent<T>() => (T)(object)(Driver = new AllInOneUpdate((IntPtr)1));
    }
}

namespace HarmonyLib
{
    internal class Harmony(string id)
    {
        public static int Removed;
        public void UnpatchSelf()
        {
            if (id != "sms.allinone.xlrack") throw new Exception();
            Removed++;
        }
    }
}

namespace AllInOne.Mod
{
    internal sealed class Plugin
    {
        public GameRuntime Game = null!;
        public Action Unload = null!;
    }
}

namespace AllInOne.Mod.Runtime
{
    internal sealed class GameRuntime
    {
        public GameRuntime(Plugin plugin, Action<string> log) => plugin.Game = this;
        public Guid XlSession;
        public bool XlReady, Disposed;
        public int Updates;
        public void Update() => Updates++;
        public void Dispose() => Disposed = true;
    }
}

namespace AllInOne.Mod.Racks
{
    internal static class XlRackPersistence
    {
        public static bool Failure, Ready;
        public static int Resets, Unloads;
        public static void Install(Harmony hooks)
        {
            if (Failure) throw new InvalidOperationException();
        }
        public static void ChangeSession() => Resets++;
        public static void Reset() => Unloads++;
    }

    internal sealed class RackSO
    {
        public int ID = XlRackSpec.Id;
        public float Cost = 480;
    }

    internal static class XlRackCatalog
    {
        public static int Installs, Updates, Resets, Preparations, Unloads;
        public static bool Registered, Failure;
        public static string? NetworkKey = "test/AllInOne.Rack.XL.27105";
        public static RackSO Model = new();
        public static int Slots = 3;
        public static Vector3 Offset = new(.8f, 0, 0);
        public static void Install(Harmony hooks) => Installs++;
        public static void PrepareNetwork(string key)
        {
            Preparations++;
            if (key == "test/AllInOne.Rack.XL.27105") NetworkKey = key;
        }
        public static void Update()
        {
            if (Failure) throw new InvalidOperationException();
            Updates++;
        }
        public static void ChangeSession() => Resets++;
        public static void Reset() => Unloads++;
        public static bool TryGet(out RackSO model, out int slots, out Vector3 offset)
        {
            (model, slots, offset) = (Model, Slots, Offset);
            return Registered;
        }
    }
}

namespace Il2CppSystem
{
    internal class Object
    {
        public T? TryCast<T>() where T : class => this as T;
        public T Cast<T>() where T : class => (T)(object)this;
    }

    internal sealed class Action<T>(System.Action<T> handler)
    {
        public static implicit operator Action<T>(System.Action<T> handler) => new(handler);
        public void Invoke(T message) => handler(message);
    }
}

namespace Il2CppInterop.Runtime.InteropTypes.Arrays
{
    internal sealed class Il2CppStructArray<T>(T[] data) : Il2CppSystem.Object
    {
        public int Length => data.Length;
        public Span<T> AsSpan() => data;
    }
}

namespace ExitGames.Client.Photon
{
    internal sealed record EventData(byte Code, int Sender, Il2CppSystem.Object? CustomData);
    internal enum SendOptions { SendReliable }
}

namespace Photon.Realtime
{
    internal static class EventCode { public const byte Join = 255, Leave = 254; }
    internal sealed record Player(int ActorNumber, IntPtr Pointer, bool IsInactive = false, bool HasRejoined = false);
    internal sealed class Room(int id)
    {
        public IntPtr Pointer => id;
        public Dictionary<int, Player> Actors = new();
        public int PlayerCount => Actors.Count;
        public Player? GetPlayer(int actor, bool findMaster) => Actors.GetValueOrDefault(actor);
    }

    internal sealed class LoadBalancingClient(int id)
    {
        public IntPtr Pointer => id;
        public List<Il2CppSystem.Action<EventData>> Handlers = new();
        public void add_EventReceived(Il2CppSystem.Action<EventData> handler) => Handlers.Add(handler);
        public void remove_EventReceived(Il2CppSystem.Action<EventData> handler) => Handlers.Remove(handler);
        public void Fire(int sender, byte[] data, byte code = 171) =>
            Handlers.Single().Invoke(new EventData(code, sender, new Il2CppStructArray<byte>(data)));
    }
    internal enum ReceiverGroup { MasterClient, Others }
    internal sealed class RaiseEventOptions { public ReceiverGroup Receivers; }
}

namespace Photon.Pun
{
    internal static class PhotonNetwork
    {
        public static bool InRoom, OfflineMode, IsMasterClient, Reject;
        public static Room? CurrentRoom;
        public static LoadBalancingClient? NetworkingClient;
        public static Player? MasterClient, LocalPlayer;
        public static Player[] PlayerList => CurrentRoom!.Actors.Values.ToArray();
        public static List<(ReceiverGroup Destination, byte[] Payload)> Sent = new();

        public static bool RaiseEvent(byte code, Il2CppSystem.Object message, RaiseEventOptions options,
            SendOptions reliability)
        {
            if (code != 171 || reliability != SendOptions.SendReliable) throw new Exception("Unexpected protocol");
            if (Reject) return false;
            Sent.Add((options.Receivers, message.Cast<Il2CppStructArray<byte>>().AsSpan().ToArray()));
            return true;
        }
    }
}
