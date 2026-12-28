using System;
using System.IO;
using System.Linq;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod;
using AllInOne.Mod.Delivery;
using AllInOne.Mod.Network;
using AllInOne.Mod.Persistence;
using AllInOne.Mod.Runtime;
using AllInOne.Mod.UI;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Realtime;
using static Photon.Pun.PhotonNetwork;

internal static class AreaLifecycle
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message + " " + ShopPanel.Notice());
    }

    public static void Run(SaveManager game)
    {
        foreach (bool solo in new[] { false, true }) Exercise(game, solo);
    }

    private static void Exercise(SaveManager game, bool solo)
    {
        long now = 100;
        Sent.Clear();
        OfflineMode = false;
        IsConnected = InRoom = IsMasterClient = !solo;
        NetworkClientState = solo ? ClientState.Disconnected : ClientState.Joined;
        CurrentRoom = solo ? null : new Room(71);
        LocalPlayer = MasterClient = solo ? null : new Player(1);
        if (CurrentRoom != null)
        {
            CurrentRoom.Players[1] = LocalPlayer!;
            CurrentRoom.Players[2] = new Player(2);
        }
        NetworkingClient = new LoadBalancingClient(71);
        int slot = solo ? 34 : 32;
        string Select(int index)
        {
            game.m_SlotInfo = new SaveInfo { SlotIndex = index };
            game.CurrentSaveFilePath = game.GetSlotPath(index);
            return Path.Combine(GameSaveRoot.Path, game.CurrentSaveFilePath);
        }
        var path = Select(slot);
        File.WriteAllText(path, "area initial");
        SaveManager.HasInstance = game.IsSaveFileLoaded = MoneyManager.HasInstance =
            PlayerManager.Instance.LocalPlayer = true;
        var plugin = new Plugin();
        using var runtime = new GameRuntime(plugin, Trace.Record, () => now);
        var bridge = ShopPanel.Bridge;
        void Reload()
        {
            if (solo) new MainMenuManager().Continue();
            game.LoadLast();
            game.OnSaveLoaded!.Invoke();
            runtime.Update();
            runtime.Update();
        }
        void CheckSaved(DeliveryArea expected)
        {
            var key = NativeSnapshot.Read(game, slot, path)!.Value.Key;
            var store = new SaveStore(Path.Combine(GameSaveRoot.Path, "AllInOne"));
            Check(store.Load(key, out var state) == SaveRead.Loaded &&
                state?.UnloadingArea == (expected.X, expected.Z, expected.Width, expected.Height),
                "checkpoint bounds");
        }
        void CheckPublished(DeliveryArea? expected)
        {
            if (solo) Check(Sent.Count == 0, "native solo must stay local");
            else
            {
                var bytes = Sent.Last(e => e.Code == 172).Payload;
                Check(DeliveryAreaPacket.TryRead(bytes, out var packet) && packet.Area == expected &&
                    packet.Shop == bridge.Current?.SessionId && packet.Nonce == Guid.Empty,
                    "host publishes current applied area");
            }
        }
        runtime.Update();
        if (solo) Reload();
        var session = runtime.XlSession;
        Check(plugin.CanPurchase() && session != Guid.Empty && runtime.XlReady && DeliveryController.Installed == null,
            "no area in an original shop");
        CheckPublished(null);
        var first = new DeliveryArea(-6, -3, 12, 6);
        var second = new DeliveryArea(-6, -4, 12, 7);
        DeliveryController.Installed = first;
        game.Save(); // Delivered between frames, before Update can publish.
        CheckSaved(first);
        runtime.Update();
        CheckPublished(first);
        game.DuringSave = () =>
        {
            DeliveryController.Installed = second;
            File.WriteAllText(path, "area changed");
        };
        game.Save();
        game.DuringSave = null;
        CheckSaved(second);
        DeliveryController.StreetPresent = false;
        DeliveryController.Attempts = 0;
        Sent.Clear();
        Trace.Events.Clear();
        Reload();
        Check(!plugin.CanPurchase() && !runtime.XlReady && runtime.XlSession != Guid.Empty &&
            runtime.XlSession != session && DeliveryController.Installed == null &&
            ShopPanel.Notice()?.Contains("зоны выгрузки") == true && !Sent.Any(e => e.Code == 172),
            "do not publish the original area while restoring");
        session = runtime.XlSession;
        game.DuringSave = () => File.WriteAllText(path, "area pending");
        game.Save();
        game.DuringSave = null;
        CheckSaved(second);
        for (int i = 0; i < 120; ++i) runtime.Update();
        Check(DeliveryController.Attempts == 1 && !Trace.Events.Any(e => e.StartsWith("buyer:")),
            "bounded restore retries, no buyer until ready");
        DeliveryController.StreetPresent = true;
        now += 1000;
        runtime.Update();
        Check(DeliveryController.Installed == second && DeliveryController.Attempts == 2 &&
            plugin.CanPurchase() && runtime.XlReady && session == runtime.XlSession &&
            Trace.Events.Any(e => e.StartsWith("buyer:")), "resume after street activation");
        CheckPublished(second);
        DeliveryController.StreetPresent = false;
        Check(!plugin.CanPurchase() && !runtime.XlReady && runtime.XlSession == session,
            "street gap revokes purchase without changing session");
        Reload();
        Check(!plugin.CanPurchase() && DeliveryController.Installed == null, "pending old slot");
        File.WriteAllText(Select(slot + 1), "different area");
        Reload();
        DeliveryController.StreetPresent = true;
        now += 1000;
        runtime.Update();
        Check(plugin.CanPurchase() && DeliveryController.Installed == null, "deferred area leaked into another shop");
        CheckPublished(null);
        Select(slot);
        Reload();
        Check(plugin.CanPurchase() && DeliveryController.Installed == second, "reopen expanded shop");
        CheckPublished(second);
        var restored = bridge.Current!.Value;
        if (solo) new SaveSlotsLoadBehaviour().OnSlotPressed(game.m_SlotInfo);
        if (solo) game.CreateLoadNewSave(game.m_SlotInfo);
        else game.CreateLoadNewSave_MP(game.m_SlotInfo);
        runtime.Update();
        runtime.Update();
        Check(plugin.CanPurchase() && DeliveryController.Installed == null &&
            runtime.XlSession != restored.SessionId, "fresh shop in same slot");
        CheckPublished(null);
        var replacement = bridge.Current!.Value;
        Console.WriteLine($"PASS expanded area at save, during save and pending restore, buyer, slots and new shop, solo={solo}");
        if (solo) return;

        IsMasterClient = false;
        CurrentRoom = new Room(72);
        CurrentRoom.Players[1] = MasterClient!;
        CurrentRoom.Players[2] = LocalPlayer = new Player(2);
        runtime.Update();
        Check(SessionReply.TryRequest(Sent[^1].Payload, out var nonce), "guest shop challenge");
        NetworkingClient.Dispatch(new(175, 1, new Il2CppStructArray<byte>(SessionReply.Encode(nonce, null, restored))));
        runtime.Update();
        Check(DeliveryAreaPacket.TryRead(Sent[^1].Payload, out var request) && !plugin.CanPurchase() &&
            !runtime.XlReady && runtime.XlSession == restored.SessionId, "guest waits for delivery bounds");
        void Receive(DeliveryAreaPacket area) =>
            NetworkingClient!.Dispatch(new(172, 1, new Il2CppStructArray<byte>(area.Encode())));
        DeliveryController.StreetPresent = false;
        Receive(request with { Revision = 1, Area = first });
        runtime.Update();
        Check(DeliveryController.Installed == null && !plugin.CanPurchase(), "guest waits for street");
        DeliveryController.StreetPresent = true;
        now += 1000;
        runtime.Update();
        Check(DeliveryController.Installed == first && plugin.CanPurchase() && runtime.XlReady,
            "guest resumes with current street");
        Receive(new(restored.SessionId, default, 2, second));
        Check(!plugin.CanPurchase() && DeliveryController.Installed == first, "no guest native calls in callback");
        runtime.Update();
        Check(plugin.CanPurchase() && DeliveryController.Installed == second, "guest applies expansion");
        Receive(new(restored.SessionId, default, 1, first));
        runtime.Update();
        Check(DeliveryController.Installed == second, "late packet shrank guest area");
        void PauseAndResume(SessionSnapshot next)
        {
            NetworkingClient!.Dispatch(new(175, 1, new Il2CppStructArray<byte>(SessionReply.Pause(restored.SessionId))));
            runtime.Update();
            Check(!plugin.CanPurchase() && DeliveryController.Installed == second && bridge.Current == null,
                "temporary pause must keep current boxes inside the guest area");
            Check(SessionReply.TryRequest(Sent[^1].Payload, out var challenge), "guest paused read");
            NetworkingClient.Dispatch(new(175, 1, new Il2CppStructArray<byte>(SessionReply.Encode(challenge, null, next))));
            runtime.Update();
            Check(DeliveryAreaPacket.TryRead(Sent[^1].Payload, out var ask) && ask.Shop == next.SessionId &&
                !plugin.CanPurchase(), "require a fresh area after pause");
            bool same = next.SessionId == restored.SessionId;
            Check(DeliveryController.Installed == (same ? second : null), "wrong street after renewed shop challenge");
            Receive(ask with { Revision = same ? 2 : 1, Area = same ? second : first });
            runtime.Update();
            Check(plugin.CanPurchase() && DeliveryController.Installed == (same ? second : first),
                "guest reconfirmation after pause");
        }
        PauseAndResume(restored);
        PauseAndResume(replacement);
        InRoom = false;
        runtime.Update();
        Check(DeliveryController.Installed == null && !plugin.CanPurchase() && runtime.XlSession == Guid.Empty &&
            NetworkingClient.Handlers.Count == 0, "guest area retained after exit");
        Console.WriteLine("PASS late guest street, checkout revocation before next frame, stale area and exit");
    }
}
