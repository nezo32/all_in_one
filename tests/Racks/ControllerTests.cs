extern alias unity;
using System;
using System.Linq;
using AllInOne.Core.Persistence;
using AllInOne.Mod.Racks;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Realtime;
using static Photon.Pun.PhotonNetwork;
using unity::UnityEngine;

internal static class ControllerTests
{
    public static void Run()
    {
        OfflineMode = false;
        InRoom = IsConnected = IsMasterClient = true;
        CurrentRoom = new Room(3);
        CurrentRoom.Players[1] = LocalPlayer = MasterClient = new Player(1);
        CurrentRoom.Players[2] = new Player(2);
        NetworkingClient = new LoadBalancingClient(4);
        bool ready = true;
        using var controller = new RackController(message => throw new InvalidOperationException(message), () => ready);
        controller.Restore(new ShopState());
        var handler = NetworkingClient.Handlers.Single();
        var pair = new RackPair(17, 20);
        void Edit(bool join, int revision, bool paused, int count)
        {
            var packet = new RackPairs(revision).Edit(pair, join);
            ready = !paused;
            handler.Invoke(new(174, 2, new Il2CppStructArray<byte>(packet)));
            ready = true;
            var snapshot = new ShopState();
            controller.Capture(snapshot);
            if (snapshot.Racks.Count != count) throw new Exception("Unexpected XL mutation during shop transition");
        }
        Edit(true, 1, true, 0);
        Edit(true, 1, false, 1);
        Edit(false, 2, true, 1);
        Edit(false, 2, false, 0);
        Console.WriteLine("PASS XL event 174 cannot join or split while the host shop is paused, edits resume");
    }
}

namespace UnityEngine.InputSystem
{
    internal class Keyboard
    {
        public static Keyboard? current => null;
        public Keyboard ctrlKey => this;
        public Keyboard kKey => this;
        public bool isPressed => false;
        public bool wasPressedThisFrame => false;
    }
}

namespace AllInOne.Mod.Racks
{
    // Only geometry and rendering are substituted. The real PUN handler
    // validates membership, ownership, shop readiness and the edit revision.
    internal readonly record struct RackSection(int View)
    {
        public Vector3 Center => default;
        public RackSize Size => default;
        public bool Fits(RackSection other) => true;
        public static bool Read(Rack rack, out RackSection section) => throw new NotSupportedException();
        public static RackIndex Scan()
        {
            var index = new RackIndex();
            index.Add(new RackAnchor("left", 17, 101));
            index.Add(new RackAnchor("right", 20, 102));
            return index;
        }
        public static bool? Inspect(RackPair pair, out RackSection left, out RackSection right)
        {
            left = new(pair.Left);
            right = new(pair.Right);
            return pair == new RackPair(17, 20);
        }
    }

    internal sealed class RackFrame : IDisposable
    {
        public RackFrame(RackSection left, RackSection right) { }
        public bool Matches(RackSection left, RackSection right) => true;
        public void Dispose() { }
    }
}
