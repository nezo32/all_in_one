using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using ExitGames.Client.Photon;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Realtime;
using Obj = Il2CppSystem.Object;

namespace Il2CppSystem
{
    class Object
    {
        private static int next;
        public readonly IntPtr Pointer = new(++next);
        private readonly object? value;
        public Object(object? value = null) => this.value = value;
        public T? TryCast<T>() where T : class => this as T;
        public T Cast<T>() where T : class => (T)(object)this;
        public T Unbox<T>() => (T)value!;
        public override int GetHashCode() => value?.GetHashCode() ?? base.GetHashCode();
        public override bool Equals(object? other) => ReferenceEquals(this, other) ||
            (value != null && other is Object box && value.Equals(box.value));
        public static implicit operator Object(byte value) => new(value);
    }
    sealed class String : Object
    {
        private String(string value) : base(value) { }
        public static implicit operator String(string value) => new(value);
        public static implicit operator string?(String? value) => value?.Unbox<string>();
    }
    sealed class Action<T>
    {
        public readonly System.Action<T> Invoke;
        private Action(System.Action<T> invoke) => Invoke = invoke;
        public static implicit operator Action<T>(System.Action<T> invoke) => new(invoke);
    }
}

namespace Il2CppSystem.Collections.Generic
{
    class Dictionary<K, V> : Obj where K : notnull
    {
        private readonly System.Collections.Generic.Dictionary<K, V> items = new();
        public int Count => items.Count;
        public V this[K key] { get => items[key]; set => items[key] = value; }
        public bool ContainsKey(K key) => items.ContainsKey(key);
        public bool FailLookup { get; set; }
        public bool TryGetValue(K key, out V item)
        {
            if (FailLookup) throw new InvalidOperationException();
            return items.TryGetValue(key, out item!);
        }
        public bool Remove(K key) => items.Remove(key);
        public void Clear() => items.Clear();
        public bool FailCopy { get; set; }
        public Iterator GetEnumerator() => FailCopy ? throw new InvalidOperationException() : new(items.GetEnumerator());
        public sealed class Iterator : IDisposable
        {
            private readonly IEnumerator<KeyValuePair<K, V>> source;
            public Iterator(IEnumerator<KeyValuePair<K, V>> source) => this.source = source;
            public K Key => source.Current.Key;
            public V Value => source.Current.Value;
            public bool MoveNext() => source.MoveNext();
            public void Dispose() => source.Dispose();
        }
    }
}

namespace Il2CppInterop.Runtime.InteropTypes.Arrays
{
    sealed class Il2CppStructArray<T> : Obj
    {
        private readonly T[] data;
        public Il2CppStructArray(T[] data) => this.data = data;
        public int Length => data.Length;
        public Span<T> AsSpan() => data;
    }
    sealed class Il2CppReferenceArray<T> : Obj
    {
        private readonly T[] data;
        public Il2CppReferenceArray(params T[] data) => this.data = data;
        public int Length => data.Length;
        public T this[int i] => data[i];
    }
}

static class KickManager { public static byte KickEventCode { get; set; } = 9; }
namespace Workbench.Wolfsbane.Multiplayer { static class NetworkedAnimation { public static byte PlayAnimationEventCode => 10; } }
namespace Photon.Pun.UtilityScripts { static class PunTurnManager { public static byte EvMove => 11; public static byte EvFinalMove => 12; } }

namespace ExitGames.Client.Photon
{
    sealed class Hashtable : Il2CppSystem.Collections.Generic.Dictionary<Obj, Obj>
    {
        public Hashtable(int capacity = 0) { }
    }
    static class EventCode { public const byte Join = 255, Leave = 254; }
    sealed record EventData(byte Code, int Sender, Obj? CustomData);
    enum DeliveryMode { Reliable, Unreliable }
    readonly record struct SendOptions(DeliveryMode DeliveryMode, byte Channel = 0)
    {
        public static SendOptions SendReliable => new(DeliveryMode.Reliable);
    }
}

namespace Photon.Realtime
{
    sealed class Player : Obj
    {
        public readonly int ActorNumber;
        public bool HasRejoined { get; set; }
        public bool IsInactive { get; set; }
        public Player(int actor) => ActorNumber = actor;
    }
    sealed class Room : Obj
    {
        public readonly Dictionary<int, Player> Players = new();
        public Player? GetPlayer(int id, bool fallback) => Players.GetValueOrDefault(id);
    }
    sealed class LoadBalancingClient : Obj
    {
        public readonly List<Il2CppSystem.Action<EventData>> Listeners = new();
        public void add_EventReceived(Il2CppSystem.Action<EventData> handler) => Listeners.Add(handler);
        public void remove_EventReceived(Il2CppSystem.Action<EventData> handler) => Listeners.Remove(handler);
        public void Receive(EventData message)
        {
            foreach (var listener in Listeners.ToArray()) listener.Invoke(message);
        }
    }
    enum EventCaching { DoNotCache, AddToRoomCache }
    enum ReceiverGroup { Others, MasterClient }
    sealed class RaiseEventOptions
    {
        public ReceiverGroup Receivers { get; set; }
        public int[]? TargetActors { get; set; }
        public byte InterestGroup { get; set; }
        public byte SequenceChannel { get; set; }
        public EventCaching CachingOption { get; set; }
    }
}

namespace Photon.Pun
{
    sealed class PhotonView : Obj { public int ViewID { get; set; } = 42; }
    enum RpcTarget { MasterClient, Others }
    static class PunEvent { public const byte RPC = 200; }
    sealed class Settings { public readonly List<string> RpcList = new() { "Other", "Purchase_Response" }; }
    static class PhotonNetwork
    {
        public static bool InRoom { get; set; } = true;
        public static bool OfflineMode { get; set; }
        public static Player LocalPlayer = null!;
        public static Player MasterClient = new(1);
        public static bool IsMasterClient => LocalPlayer == MasterClient;
        public static readonly Room CurrentRoom = new();
        public static LoadBalancingClient NetworkingClient = null!;
        public static readonly Settings PhotonServerSettings = new();
        public static readonly Dictionary<string, int> rpcShortcuts = new() { ["Purchase_Response"] = 1 };
        public static readonly Hashtable rpcEvent = new();
        public static readonly Queue<(int Target, EventData Message)> Events = new();
        public static Action<PhotonView, string, Il2CppReferenceArray<Obj>> SendRpc = null!;
        public static Action<Hashtable> Deliver = null!;
        public static Hashtable? Sent;
        public static int Executions;

        public static bool RaiseEvent(byte code, Obj data, RaiseEventOptions options, SendOptions reliable)
        {
            Events.Enqueue((options.TargetActors![0], new EventData(code, LocalPlayer.ActorNumber, data)));
            return true;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void RPC(PhotonView view, string method, RpcTarget target, Player? player, bool encrypted,
            Il2CppReferenceArray<Obj> args) => SendRpc(view, method, args);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool RaiseEventInternal(byte code, Obj table, RaiseEventOptions options, SendOptions send)
        {
            Sent = table.Cast<Hashtable>();
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ExecuteRpc(Hashtable table, Player sender)
        {
            Executions++;
            Deliver(table);
        }
    }
}
