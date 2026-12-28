using System;
using System.Collections.Generic;
using ExitGames.Client.Photon;
using Photon.Realtime;

// Exercise the actual PhotonBridge without loading Unity or opening a network connection.
namespace Il2CppSystem
{
    internal class Object
    {
        public T? TryCast<T>() where T : class => this as T;
        public T Cast<T>() where T : class => (T)(object)this;
    }

    internal sealed class Action<T>(System.Action<T> action)
    {
        public static implicit operator Action<T>(System.Action<T> action) => new(action);
        public void Invoke(T argument) => action(argument);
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
    internal enum SendOptions { SendReliable, SendUnreliable }
}

namespace Photon.Realtime
{
    internal enum ClientState { PeerCreated, ConnectingToMasterServer, Joined, Disconnected }
    internal sealed record Player(int ActorNumber, bool IsInactive = false, bool HasRejoined = false);
    internal sealed class Room(int id)
    {
        public IntPtr Pointer => id;
        public Dictionary<int, Player> Players { get; } = new();
        public Player? GetPlayer(int actor, bool findMaster) => Players.GetValueOrDefault(actor);
    }

    internal sealed class LoadBalancingClient(int id)
    {
        public IntPtr Pointer => id;
        public readonly List<Il2CppSystem.Action<EventData>> Handlers = new();
        public void add_EventReceived(Il2CppSystem.Action<EventData> handler) => Handlers.Add(handler);
        public void remove_EventReceived(Il2CppSystem.Action<EventData> handler) => Handlers.Remove(handler);
        public void Dispatch(EventData message)
        {
            foreach (var handler in Handlers.ToArray()) handler.Invoke(message);
        }
    }

    internal enum ReceiverGroup { Others, MasterClient }
    internal sealed class RaiseEventOptions
    {
        public ReceiverGroup Receivers { get; set; }
        public int[]? TargetActors { get; set; }
    }
}

namespace Photon.Pun
{
    internal static class PhotonNetwork
    {
        public static bool InRoom, OfflineMode, IsMasterClient;
        public static bool IsConnected { get; set; }
        public static ClientState NetworkClientState { get; set; }
        public static bool RefuseNextEvent { get; set; }
        public static Player? LocalPlayer, MasterClient;
        public static LoadBalancingClient? NetworkingClient;
        public static Room? CurrentRoom;
        public static readonly List<(byte Code, RaiseEventOptions Options, byte[] Payload)> Sent = new();

        public static bool RaiseEvent(byte code, Il2CppSystem.Object data, RaiseEventOptions options,
            SendOptions reliability)
        {
            if (RefuseNextEvent)
            {
                RefuseNextEvent = false;
                return false;
            }
            var bytes = data.Cast<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<byte>>();
            Sent.Add((code, options, bytes.AsSpan().ToArray()));
            return true;
        }
    }
}
