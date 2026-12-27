using System;
using System.IO;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod;
using AllInOne.Mod.Persistence;
using AllInOne.Mod.Runtime;
using AllInOne.Mod.UI;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Realtime;
using static Photon.Pun.PhotonNetwork;

internal static class SaveRaces
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label + " " + ShopPanel.Notice());
    }

    public static void Run(SaveManager game)
    {
        foreach (bool solo in new[] { false, true }) Exercise(game, solo);
    }

    private static void Exercise(SaveManager game, bool solo)
    {
        Trace.Hires = 0;
        OfflineMode = false;
        IsConnected = InRoom = IsMasterClient = !solo;
        NetworkClientState = solo ? ClientState.Disconnected : ClientState.Joined;
        NetworkingClient = new LoadBalancingClient(42);
        CurrentRoom = solo ? null : new Room(7);
        LocalPlayer = MasterClient = solo ? null : new Player(1);
        if (CurrentRoom != null)
        {
            CurrentRoom.Players[1] = LocalPlayer!;
            CurrentRoom.Players[2] = new Player(2);
        }
        int slot = solo ? 11 : 10;
        game.m_SlotInfo = new SaveInfo { SlotIndex = slot };
        game.CurrentSaveFilePath = game.GetSlotPath(slot);
        var file = Path.Combine(GameSaveRoot.Path, game.CurrentSaveFilePath);
        File.WriteAllText(file, "first");
        SaveManager.HasInstance = game.IsSaveFileLoaded = MoneyManager.HasInstance =
            PlayerManager.Instance.LocalPlayer = true;
        var plugin = new Plugin();
        using var runtime = new GameRuntime(plugin, Trace.Record);
        var bridge = ShopPanel.Bridge;
        runtime.Update();
        void Reload()
        {
            if (solo) new MainMenuManager().Continue();
            game.LoadLast();
            game.OnSaveLoaded!.Invoke();
            runtime.Update();
            runtime.Update();
        }
        if (solo) Reload();
        void Act(SessionAction action, EmployeeRole role, bool remote = false)
        {
            var state = bridge.Current!.Value;
            bool hire = action == SessionAction.Hire;
            var command = new SessionCommand(state.SessionId, state.Version, Guid.NewGuid(),
                action, (long)role, hire ? 10000 : 0, hire ? 100 : 0);
            if (remote)
            {
                var bytes = new Il2CppStructArray<byte>(SessionCodec.Encode(command));
                for (int n = 0; n < 2; ++n) NetworkingClient!.Handlers.Single().Invoke(new(175, 2, bytes));
            }
            else Check(bridge.Submit(command), "submit " + action);
            runtime.Update();
        }
        const EmployeeRole buyer = EmployeeRole.Buyer;
        Act(SessionAction.Hire, EmployeeRole.Picker);
        game.Save();
        Act(SessionAction.Hire, buyer);
        int debits = 0;
        bool Debit(long amount) { debits++; return true; }
        Check(bridge.Host!.TryPay(buyer, 8, 100, Debit), "first payroll");
        bridge.Publish();
        var initial = bridge.Current;
        void SetReady(bool singleton, bool ready)
        {
            if (singleton) SaveManager.HasInstance = ready;
            else game.IsSaveFileLoaded = ready;
        }
        // The sidecar still has only the picker. Run every timing before the
        // next successful save so a rollback can never pass unnoticed.
        foreach (bool singleton in new[] { false, true })
        {
            foreach (int frames in new[] { -1, 0, 1, 2, 240 })
            {
                SetReady(singleton, false);
                runtime.Update();
                if (frames < 0) game.OnSaveLoaded!.Invoke();
                SetReady(singleton, true);
                for (int i = 0; i < frames; i++) runtime.Update();
                if (frames >= 0) game.OnSaveLoaded!.Invoke();
                runtime.Update();
                game.OnSaveLoaded!.Invoke();
                runtime.Update();
                Check(bridge.ActiveHost && bridge.Current.Equals(initial) && Trace.Hires == 2,
                    $"late Loaded {frames} singleton={singleton} solo={solo}");
                Act(SessionAction.Hire, buyer, remote: !solo);
                Check(Trace.Hires == 2 && !bridge.Host!.TryPay(buyer, 8, 100, Debit) && debits == 1,
                    "no second hire or payroll after a duplicate Loaded");
            }
        }
        Console.WriteLine($"PASS repeated Loaded during the gap and after 0/1/2/240 frames, both readiness gaps, solo={solo}");
        foreach (bool singleton in new[] { false, true })
        {
            foreach (int frames in new[] { 119, 120, 121, 240 })
            {
                game.OnSaveRequested!.Invoke();
                SetReady(singleton, false);
                runtime.Update();
                File.WriteAllText(file, $"save {singleton} {frames}");
                SetReady(singleton, true);
                for (int i = 0; i < frames; i++) runtime.Update();
                Check(!bridge.ActiveHost && !plugin.CanPurchase() && bridge.Current.Equals(initial) &&
                    ShopPanel.Notice()?.Contains("Ждём подтверждения сохранения") == true,
                    "held until the matching finish");
                game.OnSaveFinished!.Invoke();
                runtime.Update();
                Check(bridge.ActiveHost && plugin.CanPurchase() && bridge.Current.Equals(initial) &&
                    ShopPanel.Notice() == null, $"late finish {frames} singleton={singleton} solo={solo}");
                var key = NativeSnapshot.Read(game, slot, file)!.Value.Key;
                var store = new SaveStore(Path.Combine(GameSaveRoot.Path, "AllInOne"));
                Check(store.Load(key, out var saved) == SaveRead.Loaded && saved is { Uncertain: false,
                    Roster.BuyerHired: true, Roster.PickerHired: true, Roster.BuyerPaidPeriod: 8 },
                    "matching checkpoint with the paid period");
            }
        }
        Reload();
        Check(bridge.Current is { Roster.PickerHired: true, Roster.BuyerHired: true, Roster.BuyerPaidPeriod: 8 } &&
            bridge.Current?.SessionId != initial?.SessionId, "real load replaces the host and restores both hires");
        Act(SessionAction.Hire, buyer);
        Check(!bridge.Host!.TryPay(buyer, 8, 100, Debit) && debits == 1 && Trace.Hires == 2,
            "confirmed late save cannot pay twice after reload");
        Console.WriteLine($"PASS late Loaded and Finish at 119/120/121/240 frames, both readiness gaps, solo={solo}");

        foreach (bool startsHired in new[] { true, false })
        {
            if (!startsHired) Act(SessionAction.Fire, buyer);
            int before = Trace.Hires;
            game.OnSaveRequested!.Invoke();
            if (startsHired) Act(SessionAction.Fire, buyer);
            Act(SessionAction.Hire, buyer, remote: !solo);
            if (!startsHired) Act(SessionAction.Fire, buyer);
            File.WriteAllText(file, $"ambiguous {startsHired}");
            game.OnSaveFinished!.Invoke();
            Check(bridge.Current?.PaymentBlocked == false && Trace.Hires == before + 1,
                "one confirmed hire, live ledger unchanged by checkpoint");
            // The next clean save belongs to a different native version.
            game.OnSaveRequested.Invoke();
            File.WriteAllText(file, $"clean {startsHired}");
            game.OnSaveFinished.Invoke();
            File.WriteAllText(file, $"ambiguous {startsHired}");
            Reload();
            Check(bridge.Current?.PaymentBlocked == true && bridge.Current?.Roster.BuyerHired == startsHired &&
                ShopPanel.Notice()?.Contains("Сверьте") == true, "intermediate debit survives matching roster");
            if (startsHired) Act(SessionAction.Fire, buyer);
            Act(SessionAction.Hire, buyer);
            Check(Trace.Hires == before + 1 && bridge.Current?.Roster.BuyerHired == false,
                "disputed checkpoint cannot pay another hire");
            File.WriteAllText(file, $"clean {startsHired}");
            Reload();
            Check(bridge.Current?.PaymentBlocked == false, "clean save stays usable");
        }
        Console.WriteLine($"PASS Hire/Fire and Fire/Hire checkpoint protection, solo={solo}");

        var checkpoints = new SaveStore(Path.Combine(GameSaveRoot.Path, "AllInOne"));
        var clean = File.ReadAllText(file);
        void CheckRecovery(int before)
        {
            var key = NativeSnapshot.Read(game, slot, file)!.Value.Key;
            Check(bridge.Current is { PaymentBlocked: true, Roster.BuyerHired: false,
                    Roster.PickerHired: false, SupplyReview: > 0, OrderLimit: 3, UnloadingLimit: 4 } &&
                Trace.Hires == before && ShopPanel.Notice()?.Contains("Загрузите копию магазина") == true &&
                checkpoints.Load(key, out _) == SaveRead.Missing, "no fabricated checkpoint after a lost Finish");
        }
        foreach (bool singleton in new[] { false, true })
        {
            Act(SessionAction.Hire, buyer);
            int before = Trace.Hires;
            game.OnSaveRequested!.Invoke();
            SetReady(singleton, false);
            runtime.Update();
            File.WriteAllText(file, $"lost {singleton}");
            SetReady(singleton, true);
            for (int i = 0; i < 240; i++) runtime.Update();
            Check(!bridge.ActiveHost && bridge.Current is { Roster.BuyerHired: true, Roster.PickerHired: true },
                "neither timeout nor new native bytes prove a write");
            if (singleton) game.OnSaveRequested.Invoke(); // Another autosave displaces the pending capture.
            Reload();
            CheckRecovery(before);
            Act(SessionAction.Hire, buyer, remote: !solo);
            Act(SessionAction.Hire, EmployeeRole.Picker);
            game.Save();
            Reload();
            CheckRecovery(before);
            game.DuringSave = () => File.WriteAllText(file, $"unconfirmed follow-up {singleton}");
            game.Save();
            game.DuringSave = null;
            game.OnSaveFinished!.Invoke();
            if (singleton) game.OnSaveFinished.Invoke();
            Reload();
            CheckRecovery(before);

            game.m_SlotInfo.SlotIndex = slot + 10;
            game.CurrentSaveFilePath = game.GetSlotPath(slot + 10);
            File.WriteAllText(Path.Combine(GameSaveRoot.Path, game.CurrentSaveFilePath), "old shop without mod");
            Reload();
            Check(bridge.Current is { PaymentBlocked: false, SupplyReview: > 0 }, "other slot remains usable");
            game.m_SlotInfo.SlotIndex = slot;
            game.CurrentSaveFilePath = game.GetSlotPath(slot);
            Reload();
            CheckRecovery(before);
            File.WriteAllText(file, clean);
            Reload();
            Check(bridge.Current is { PaymentBlocked: false, Roster.BuyerHired: false, Roster.PickerHired: true } &&
                Trace.Hires == before, "confirmed rollback unaffected by the interrupted write");
        }
        Console.WriteLine($"PASS lost Finish, blocked local and remote hire, no false save, other slot and rollback, solo={solo}");
    }
}
