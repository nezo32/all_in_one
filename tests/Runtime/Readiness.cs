using System;
using System.IO;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod;
using AllInOne.Mod.Network;
using AllInOne.Mod.Persistence;
using AllInOne.Mod.Picking;
using AllInOne.Mod.Racks;
using AllInOne.Mod.Runtime;
using AllInOne.Mod.Staff;
using AllInOne.Mod.UI;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Realtime;
using static Photon.Pun.PhotonNetwork;

internal static class Readiness
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label + " " + string.Join(", ", Trace.Events));
    }

    public static void Run(SaveManager game)
    {
        foreach (bool checkpoint in new[] { false, true }) Resume(game, checkpoint);
    }

    private static void Resume(SaveManager game, bool checkpoint)
    {
        Trace.Events.Clear();
        Trace.Hires = 0;
        Sent.Clear();
        OfflineMode = false;
        IsConnected = InRoom = IsMasterClient = true;
        CurrentRoom = new Room(7);
        CurrentRoom.Players[1] = LocalPlayer = MasterClient = new Player(1);
        CurrentRoom.Players[2] = new Player(2);
        NetworkingClient = new LoadBalancingClient(4);
        string Select(int slot)
        {
            game.m_SlotInfo = new SaveInfo { SlotIndex = slot };
            game.CurrentSaveFilePath = game.GetSlotPath(slot);
            var path = Path.Combine(GameSaveRoot.Path, game.CurrentSaveFilePath);
            File.WriteAllText(path, "shop " + slot);
            return path;
        }
        string file = Select(checkpoint ? 4 : 3);
        game.IsSaveFileLoaded = true;
        var plugin = new Plugin();
        using var runtime = new GameRuntime(plugin, Trace.Record);
        var bridge = ShopPanel.Bridge;
        runtime.Update();
        SessionCommand Command(SessionAction action, long value)
        {
            var state = bridge.Current!.Value;
            return new(state.SessionId, state.Version, Guid.NewGuid(), action, value,
                action == SessionAction.Hire ? 10000 : 0, action == SessionAction.Hire ? 100 : 0);
        }
        void Apply(SessionAction action, long value)
        {
            Check(bridge.Submit(Command(action, value)), "submit " + action);
            runtime.Update();
        }
        void Pause()
        {
            var edit = Command(SessionAction.SetOrderLimit, 82);
            game.IsSaveFileLoaded = false;
            Check(!plugin.CanPurchase() && !bridge.HasFreshSnapshot && !bridge.Submit(edit),
                "checkout and commands close before Update");
            runtime.Update();
            Check(!bridge.ActiveHost && !bridge.HasFreshSnapshot && !plugin.CanPurchase() &&
                !bridge.Submit(edit), "paused host cannot act");
        }
        void ResumeFrames()
        {
            game.IsSaveFileLoaded = true;
            runtime.Update();
            runtime.Update();
        }

        Apply(SessionAction.Hire, (long)EmployeeRole.Picker);
        if (checkpoint) game.Save();
        var store = new SaveStore(Path.Combine(GameSaveRoot.Path, "AllInOne"));
        var native = NativeSnapshot.Read(game, game.m_SlotInfo.SlotIndex, file)!.Value;
        var read = store.Load(native.Key, out var previousShop);
        Check(checkpoint ? read == SaveRead.Loaded && previousShop is
            { Roster.PickerHired: true, Roster.BuyerHired: false } : read == SaveRead.Missing,
            "verify the exact previous checkpoint before hiring the buyer");
        Apply(SessionAction.Hire, (long)EmployeeRole.Buyer);
        Check(Trace.Hires == 2 && bridge.Current is { Roster.BuyerHired: true, Roster.PickerHired: true },
            "both hired before pause");
        var host = bridge.Host!;
        int wages = 0;
        bool Pay(long amount) { wages++; return true; }
        Check(host.TryPay(EmployeeRole.Buyer, 8, 100, Pay), "buyer payroll before readiness gap");
        bridge.Publish();
        var state = bridge.Current;
        var racks = RackController.Layout;
        var history = PickHistory.For(host.Roster.Ledger);
        var ticket = new PickTicket(34, 2, 7);
        history.Mark(ticket);
        Trace.Events.Clear();
        Pause();
        Check(bridge.Current.Equals(state) && !Trace.Events.Contains("picker") && !Trace.Events.Contains("racks")
            && !Trace.Events.Contains("reset") && Trace.Events.Contains("delivery:False"),
            "roster visible, all work suspended");
        Check(SessionReply.TryPause(Sent.Last().Payload, out var paused) && paused == state!.Value.SessionId,
            "clients receive a pause");
        int sent = Sent.Count;
        bridge.Refresh();
        Check(Sent.Count == sent, "refresh cannot broadcast a paused snapshot");
        ResumeFrames();
        Check(bridge.ActiveHost && bridge.HasFreshSnapshot && plugin.CanPurchase() && bridge.Current.Equals(state) &&
            bridge.Host == host && RackController.Layout == racks && PickHistory.For(host.Roster.Ledger).Touched(ticket) &&
            !Trace.Events.Contains("buyer disposed") && !Trace.Events.Contains("buyer created"),
            "readiness cannot restore a stale or empty roster");
        Apply(SessionAction.Hire, (long)EmployeeRole.Buyer);
        Check(Trace.Hires == 2 && bridge.Current.Equals(state) && bridge.Pending == null &&
            !bridge.Host!.TryPay(EmployeeRole.Buyer, 8, 100, Pay) && wages == 1,
            "hire and payroll cannot debit twice");
        Console.WriteLine("PASS both hires survive a readiness gap, no second debit, " +
            (checkpoint ? "real picker-only checkpoint" : "missing checkpoint"));

        void Gap(string reason, Action interrupt, Action restore)
        {
            var hire = Command(SessionAction.Hire, (long)EmployeeRole.Buyer);
            interrupt();
            Check(!plugin.CanPurchase() && !bridge.Submit(hire), reason + " before frame");
            runtime.Update();
            runtime.Update();
            Check(!bridge.ActiveHost && !bridge.HasFreshSnapshot && !bridge.Submit(hire) &&
                !plugin.CanPurchase() && bridge.Current.Equals(state), reason + " suspends the host");
            restore();
            ResumeFrames();
            Check(bridge.ActiveHost && bridge.HasFreshSnapshot && plugin.CanPurchase() &&
                bridge.Host == host && bridge.Current.Equals(state) && RackController.Layout == racks &&
                PickHistory.For(host.Roster.Ledger).Touched(ticket), reason + " resumes the same host");
            Apply(SessionAction.Hire, (long)EmployeeRole.Buyer);
            Check(Trace.Hires == 2 && !host.TryPay(EmployeeRole.Buyer, 8, 100, Pay) && wages == 1,
                reason + " cannot replay hire or wages");
        }
        var info = game.m_SlotInfo;
        int slot = info.SlotIndex;
        string path = game.CurrentSaveFilePath;
        Gap("singleton missing", () => SaveManager.HasInstance = false, () => SaveManager.HasInstance = true);
        Gap("singleton null", () => SaveManager.Instance = null!, () => SaveManager.Instance = game);
        Gap("slot missing", () => game.m_SlotInfo = null!, () => game.m_SlotInfo = info);
        Gap("slot corrupt", () => info.IsCorrupt = true, () => info.IsCorrupt = false);
        Gap("slot unavailable", () => info.SlotIndex = -1, () => info.SlotIndex = slot);
        Gap("slot and path disagree", () => info.SlotIndex++, () => info.SlotIndex = slot);
        Gap("unwritten slot", () => { info.SlotIndex = 77; game.CurrentSaveFilePath = game.GetSlotPath(77); },
            () => { info.SlotIndex = slot; game.CurrentSaveFilePath = path; });
        Gap("path missing", () => game.CurrentSaveFilePath = "", () => game.CurrentSaveFilePath = path);
        Gap("path invalid", () => game.CurrentSaveFilePath = "../outside", () => game.CurrentSaveFilePath = path);
        Gap("path not yet written", () => game.CurrentSaveFilePath = "pending", () => game.CurrentSaveFilePath = path);
        File.WriteAllText(Path.Combine(GameSaveRoot.Path, "unrelated"), "other shop");
        Gap("unconfirmed fallback", () => { info.Path = "unrelated"; game.CurrentSaveFilePath = ""; },
            () => { info.Path = ""; game.CurrentSaveFilePath = path; });
        Console.WriteLine("PASS transient missing manager, null instance, invalid path and slot without a duplicate payment");

        var edit = Command(SessionAction.SetDailyBudget, 800);
        Check(bridge.Submit(edit), "budget before pause");
        Pause();
        for (int n = 0; n < 4; ++n) runtime.Update();
        Check(bridge.Pending == edit.CommandId && bridge.Current.Equals(state), "queued edit retained without dispatch");
        ResumeFrames();
        Check(bridge.Pending == null && bridge.Current?.DailyBudget == 800 &&
            bridge.Current?.Version == state!.Value.Version + 1, "queued edit applied once");
        var confirm = Command(SessionAction.ConfirmSupply, bridge.Current!.Value.SupplyReview);
        Check(bridge.Submit(confirm), "queued review");
        Pause();
        StaffFunds.Observe(-3.5f, false, true);
        ResumeFrames();
        Check(bridge.Current?.SupplyReview > confirm.Value && bridge.Pending == null,
            "payment during pause invalidates a queued confirmation before dispatch");

        game.OnSaveRequested!.Invoke();
        Pause();
        File.WriteAllText(file, "native save during loaded flag gap " + checkpoint);
        if (checkpoint) game.OnSaveFinished!.Invoke();
        else
        {
            game.IsSaveFileLoaded = true;
            runtime.Update();
            game.OnSaveFinished!.Invoke();
        }
        ResumeFrames();
        Check(bridge.Host == host && plugin.CanPurchase() && ShopPanel.Notice() == null,
            "write across a loaded flag gap");
        game.OnSaveRequested!.Invoke();
        SaveManager.HasInstance = false;
        runtime.Update();
        File.WriteAllText(file, "native save " + checkpoint);
        if (checkpoint) game.OnSaveFinished!.Invoke();
        else
        {
            SaveManager.HasInstance = true;
            runtime.Update();
            Check(!bridge.ActiveHost, "wait for a pending save after singleton return");
            game.OnSaveFinished!.Invoke();
        }
        SaveManager.HasInstance = true;
        ResumeFrames();
        Check(bridge.Host == host && plugin.CanPurchase() && ShopPanel.Notice() == null,
            "save straddling the readiness gap is confirmed");
        var queued = Command(SessionAction.Fire, (long)EmployeeRole.Picker);
        Check(bridge.Submit(queued), "fire before load");
        Pause();
        game.LoadLast();
        ResumeFrames();
        Check(bridge.Current == null && bridge.Pending == null && !plugin.CanPurchase(), "await explicit load");
        game.OnSaveLoaded!.Invoke();
        runtime.Update();
        Check(bridge.Host != host && bridge.Current is { Roster.BuyerHired: true, Roster.PickerHired: true,
            Roster.BuyerPaidPeriod: 8, DailyBudget: 800 } && Trace.Hires == 2,
            "same-file reload restores checkpoint, discards commands");
        var staleLoad = game.OnSaveLoaded;
        var stale = Command(SessionAction.Fire, (long)EmployeeRole.Picker);
        Check(bridge.Submit(stale), "queue before manager replacement");
        var replacement = new SaveManager(2) { CurrentSaveFilePath = path, m_SlotInfo = info, IsSaveFileLoaded = true };
        SaveManager.Instance = replacement;
        ResumeFrames();
        staleLoad.Invoke();
        ResumeFrames();
        Check(!bridge.ActiveHost && !bridge.HasFreshSnapshot && !plugin.CanPurchase() && bridge.Current == null &&
            bridge.Pending == null && !bridge.Submit(stale) && ShopPanel.Notice() != null && Trace.Hires == 2,
            "replacement waits for its own load without paying again");
        replacement.OnSaveLoaded!.Invoke();
        ResumeFrames();
        Check(bridge.ActiveHost && bridge.Current is { Roster.BuyerHired: true, Roster.PickerHired: true } &&
            bridge.Current?.SessionId != stale.SessionId && !bridge.Submit(stale), "new manager loaded, old queue revoked");
        var previousRoom = bridge.Current!.Value.SessionId;
        InRoom = false;
        runtime.Update();
        InRoom = true;
        ResumeFrames();
        Check(!bridge.ActiveHost && !bridge.HasFreshSnapshot && !plugin.CanPurchase() && bridge.Current == null &&
            ShopPanel.Notice() != null && !bridge.Submit(stale) && Trace.Hires == 2,
            "same room pointer after disconnect cannot restore a stale roster");
        replacement.OnSaveLoaded.Invoke();
        ResumeFrames();
        Check(bridge.ActiveHost && bridge.Current?.SessionId != previousRoom &&
            bridge.Current is { Roster.BuyerHired: true, Roster.PickerHired: true }, "explicit room recovery");
        SaveManager.Instance = game;
        game.LoadLast();
        game.OnSaveLoaded!.Invoke();
        ResumeFrames();
        Check(bridge.ActiveHost && bridge.Current?.Roster.BuyerHired == true && Trace.Hires == 2,
            "manager load between frames");
        Console.WriteLine("PASS interrupted native write, replacement manager and room re-entry require matching evidence");
        var previous = bridge.Host;
        if (checkpoint) game.OnSaveRequested.Invoke();
        Pause();
        if (checkpoint)
        {
            File.WriteAllText(file, "intermediate write");
            game.OnSaveFinished!.Invoke();
        }
        File.WriteAllText(file, "unexplained replacement");
        ResumeFrames();
        Check(!bridge.ActiveHost && !bridge.HasFreshSnapshot && !plugin.CanPurchase() &&
            ShopPanel.Notice() != null, "changed bytes cannot silently roll back the active shop");
        if (checkpoint) File.WriteAllText(file, "intermediate write");
        game.LoadLast();
        game.OnSaveLoaded.Invoke();
        ResumeFrames();
        Check(bridge.ActiveHost && bridge.Host != previous && bridge.Current?.Roster.BuyerHired == false,
            "explicit reload authorizes a different native version without a mismatched deferred write");

        Apply(SessionAction.Hire, (long)EmployeeRole.Buyer);
        Pause();
        Select(checkpoint ? 6 : 5);
        ResumeFrames();
        Check(bridge.ActiveHost && bridge.Current?.Roster.BuyerHired == false, "switch slots during gap");
        Apply(SessionAction.Hire, (long)EmployeeRole.Picker);
        Pause();
        game.CreateLoadNewSave_MP(game.m_SlotInfo);
        ResumeFrames();
        Check(bridge.ActiveHost && bridge.Current is { Roster.PickerHired: false, SupplyReview: 0 },
            "new shop resets roster in the same slot");

        var hire = Command(SessionAction.Hire, (long)EmployeeRole.Buyer);
        void Deliver() => NetworkingClient!.Handlers.Single().Invoke(new(175, 2,
            new Il2CppStructArray<byte>(SessionCodec.Encode(hire))));
        Deliver();
        Pause();
        Deliver();
        int before = Trace.Hires;
        ResumeFrames();
        Check(Trace.Hires == before + 1 && bridge.Current?.Roster.BuyerHired == true,
            "one authorization for repeated network hire around pause");
        Deliver();
        runtime.Update();
        Check(Trace.Hires == before + 1, "late duplicate after pause");
        Pause();
        MasterClient = CurrentRoom.Players[2];
        IsMasterClient = false;
        ResumeFrames();
        Check(bridge.Suspended && bridge.Current == null && !plugin.CanPurchase(), "migration revokes paused host");
        InRoom = IsConnected = false;
        runtime.Update();
        IsMasterClient = InRoom = IsConnected = true;
        MasterClient = LocalPlayer;
        CurrentRoom = new Room(8);
        runtime.Update();
        Check(!bridge.ActiveHost && bridge.Current == null, "new room cannot reuse an unconfirmed store");
        game.OnSaveLoaded.Invoke();
        runtime.Update();
        Check(bridge.ActiveHost && bridge.Current?.SessionId != hire.SessionId &&
            bridge.Current?.Roster.BuyerHired == false, "fresh room never resumes paused workers");
        Console.WriteLine("PASS paused queue, payment, save, load, changed bytes, slot, new shop, remote hire and migration");

        // No checkpoint exists for the selected native bytes. Re-reading them
        // after an interruption used to expose both roles as payable vacancies.
        Apply(SessionAction.Hire, (long)EmployeeRole.Picker);
        Apply(SessionAction.Hire, (long)EmployeeRole.Buyer);
        var repeat = Command(SessionAction.Hire, (long)EmployeeRole.Buyer);
        int authorizations = Trace.Hires;
        if (checkpoint) InRoom = false;
        else SaveManager.Instance = new SaveManager(3) { IsSaveFileLoaded = true,
            CurrentSaveFilePath = game.CurrentSaveFilePath, m_SlotInfo = game.m_SlotInfo };
        runtime.Update();
        InRoom = true;
        ResumeFrames();
        Check(!bridge.HasFreshSnapshot && !bridge.Submit(repeat) && bridge.Current == null &&
            Trace.Hires == authorizations && ShopPanel.Notice() != null, "no paid vacancy before explicit load");
        SaveManager.Instance = game;
        Console.WriteLine("PASS no rehire without a checkpoint after " + (checkpoint ? "room loss" : "manager replacement"));
    }
}
