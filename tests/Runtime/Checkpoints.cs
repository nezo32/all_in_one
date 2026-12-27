using System;
using System.IO;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod;
using AllInOne.Mod.Buying;
using AllInOne.Mod.Persistence;
using AllInOne.Mod.Picking;
using AllInOne.Mod.Racks;
using AllInOne.Mod.Runtime;
using AllInOne.Mod.Staff;
using AllInOne.Mod.UI;
using Photon.Realtime;
using static Photon.Pun.PhotonNetwork;

internal static class Checkpoints
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label + " " + string.Join(", ", Trace.Events));
    }

    public static void Run(SaveManager game, string file)
    {
        Trace.Events.Clear();
        Trace.FailReport = Trace.FailPurchase = Trace.FailConstruction = false;
        InRoom = OfflineMode = true;
        CurrentRoom = new Room(5);
        var plugin = new Plugin();
        using var runtime = new GameRuntime(plugin, Trace.Record);
        var bridge = ShopPanel.Bridge;
        runtime.Update();
        void Submit(SessionAction action, long value)
        {
            var current = bridge.Current!.Value;
            Check(bridge.Submit(new SessionCommand(current.SessionId, current.Version,
                Guid.NewGuid(), action, value, action == SessionAction.Hire ? 10000 : 0,
                action == SessionAction.Hire ? 100 : 0)), "submit " + action);
        }
        void Apply(SessionAction action, long value)
        {
            Submit(action, value);
            runtime.Update();
        }
        void Reload(bool explicitLoad = true)
        {
            if (explicitLoad) game.LoadLast();
            game.OnSaveLoaded!.Invoke();
            runtime.Update();
            runtime.Update();
        }

        Check(bridge.Current!.Value.SupplyReview > 0, "existing native shop, missing mod checkpoint");
        Apply(SessionAction.ConfirmSupply, bridge.Current.Value.SupplyReview);
        Check(bridge.Current.Value.SupplyReview == 0 && bridge.Pending == null, "first review accepted");
        Apply(SessionAction.SetOrderLimit, 0);
        Apply(SessionAction.SetUnloadingLimit, 24);
        Apply(SessionAction.SetDailyBudget, 350);
        Apply(SessionAction.SetMinimumBalance, 100);
        Apply(SessionAction.Hire, (long)EmployeeRole.Buyer);
        Check(ShopPanel.Read(EmployeeRole.Buyer) == "Бюджет 350" && ShopPanel.Read(EmployeeRole.Picker) == null,
            "buyer activity only, without opening the computer");
        Apply(SessionAction.Hire, (long)EmployeeRole.Picker);
        Check(ShopPanel.Read(EmployeeRole.Buyer) == "Бюджет 350" && ShopPanel.Read(EmployeeRole.Picker) == "Ждёт заказ",
            "independent activities on the same runtime");
        var host = bridge.Host!;
        int wages = 0, orders = 0;
        bool Pay(long amount) { wages++; return true; }
        Check(host.TryPay(EmployeeRole.Buyer, 7, 100, Pay), "first payroll");
        // The real StaffController publishes the new roster version after payroll.
        bridge.Publish();
        float cash = 10;
        bool Buy(SessionHost owner, long transit)
        {
            var buyer = new Procurement(owner.Roster);
            return buyer.TryOrder(owner.Snapshot(), 7, StaffFunds.Cents(cash), 0,
                new[] { new ProductStock(1, 1, 5, 200, transit: transit) }, new() { new(1, 50, 0) },
                order => buyer.Settle(order, 100, cash, () => cash, () => { orders++; return true; },
                    amount => { StaffFunds.Observe(-amount, false, true); cash -= amount; }));
        }
        Check(Buy(host, 0) && cash == 8, "first purchase");
        var ticket = new PickTicket(42, 7, 9);
        var progress = new PickProgress(host.Roster, "42", new System.Collections.Generic.Dictionary<int, int> { [3] = 2 });
        Check(progress.Advance(_ => (2, 0), _ => true) && progress.Count == 1, "one item in bag");
        PickHistory.For(host.Roster.Ledger).Record(ticket, PickCheckpoint.Read(progress));
        var layout = RackController.Layout!;
        var index = new RackIndex();
        index.Add(new RackAnchor("L", 5, 15));
        index.Add(new RackAnchor("R", 6, 16));
        Check(layout.Apply(layout.Pairs.Edit(new RackPair(5, 6), true), () => index, _ => true), "XL joined");

        game.OnSaveRequested!.Invoke();
        Apply(SessionAction.SetDailyBudget, 999);
        Check(ShopPanel.Read(EmployeeRole.Buyer) == "Бюджет 999" && ShopPanel.Read(EmployeeRole.Picker) == "Ждёт заказ" &&
            Trace.Hires == 2 && Trace.Events.Count(e => e == "buyer created") == 1,
            "refreshing staff does not recreate workers or repeat hiring");
        PickHistory.For(host.Roster.Ledger).Complete(ticket);
        File.WriteAllText(file, "checkpoint");
        game.OnSaveFinished!.Invoke();
        Check(ShopPanel.Notice() == null, "successful save");
        Submit(SessionAction.Fire, (long)EmployeeRole.Buyer);
        game.LoadLast();
        Check(!plugin.CanPurchase(), "reload blocks checkout immediately");
        runtime.Update();
        Check(bridge.Current == null && bridge.Pending == null && RackController.Layout == null &&
            ShopPanel.Read(EmployeeRole.Buyer) == null && ShopPanel.Read(EmployeeRole.Picker) == null,
            "same-room reload drops old actions and visuals");
        runtime.Update();
        Check(bridge.Current == null && !plugin.CanPurchase(), "old loaded flag cannot resume an unfinished load");
        game.OnSaveLoaded!.Invoke();
        runtime.Update();
        var restored = bridge.Host!;
        var state = restored.Snapshot();
        Check(state.SessionId != host.Snapshot().SessionId && state.OrderLimit == 0 &&
            state.UnloadingLimit == 24 && state.DailyBudget == 350 && state.MinimumBalance == 100 &&
            state.Roster.BuyerHired && state.Roster.PickerHired && Trace.Hires == 2,
            "snapshot taken before later actions, with no rehire");
        Check(ShopPanel.Read(EmployeeRole.Buyer) == "Бюджет 350" && ShopPanel.Read(EmployeeRole.Picker) == "Ждёт заказ",
            "restored workers publish fresh activity");
        Console.WriteLine("PASS runtime activity routing, refresh, reset and restore without rehire");
        Check(!restored.TryPay(EmployeeRole.Buyer, 7, 100, Pay) && wages == 1 &&
            !Buy(restored, 5) && !Buy(restored, 0) && orders == 1 && cash == 8,
            "paid period and spent budget preserved");
        var history = PickHistory.For(restored.Roster.Ledger);
        history.Review(ticket);
        Check(history.Pending(ticket)?.Lines[3] == (2, 1) && ShopPanel.Review() == 42,
            "partial bag retained for review");
        var pending = RackController.Layout!;
        Check(pending.HasChoices && !pending.Pairs.All.Any(), "wait for native sections");
        pending.Reconcile(index, _ => true);
        Check(pending.Pairs.Contains(new RackPair(5, 6)), "late rack restore");
        Console.WriteLine("PASS runtime capture, settings, payroll, budget, pending XL, partial bag and stale commands");

        var folder = Path.Combine(GameSaveRoot.Path, "AllInOne");
        string path = Directory.GetFiles(folder, "*.aio").Single();
        var good = File.ReadAllBytes(path);
        Trace.FailCapture = true;
        game.OnSaveRequested.Invoke();
        game.OnSaveFinished.Invoke();
        Check(ShopPanel.Notice() != null && good.SequenceEqual(File.ReadAllBytes(path)),
            "capture failure cannot publish a partial shop");
        Trace.FailCapture = false;
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            game.Save();
            Check(ShopPanel.Notice()?.Contains("не записан") == true, "unavailable storage warning");
            Reload();
            Check(!plugin.CanPurchase() && bridge.Current == null && ShopPanel.Notice()?.Contains("недоступно") == true,
                "unavailable storage cannot seed empty state");
        }
        Reload();
        Check(bridge.Current?.DailyBudget == 350 && good.SequenceEqual(File.ReadAllBytes(path)),
            "explicit retry after storage recovery");
        File.WriteAllText(path, "broken");
        Reload();
        Check(bridge.Current?.DailyBudget == 350 && ShopPanel.Notice() != null, "backup recovery");
        File.WriteAllText(path + ".bak", "broken");
        Reload();
        game.OnSaveRequested.Invoke();
        game.OnSaveFinished.Invoke();
        Check(!plugin.CanPurchase() && bridge.Current == null && File.ReadAllText(path) == "broken" &&
            ShopPanel.Notice()?.Contains("повреждены") == true, "bad backup pauses actions and writes");
        File.WriteAllBytes(path, good);
        Reload();
        Check(plugin.CanPurchase() && bridge.Current?.DailyBudget == 350, "explicit reload after repair");
        Console.WriteLine("PASS checkout guard on reload, unreadable and corrupted checkpoints, repaired shop");
        Console.WriteLine("PASS incomplete capture, mirror recovery, blocked corrupt state and explicit repair");

        game.CreateLoadNewSave(game.m_SlotInfo);
        runtime.Update();
        runtime.Update();
        Check(bridge.Current is { DailyBudget: 0, OrderLimit: 3, Roster.BuyerHired: false, SupplyReview: 0 } &&
            !RackController.Layout!.HasChoices && ShopPanel.Review() == null &&
            ShopPanel.Read(EmployeeRole.Buyer) == null && ShopPanel.Read(EmployeeRole.Picker) == null,
            "fresh shop in occupied slot");
        game.OnSaveRequested.Invoke();
        game.OnSaveFinished.Invoke();
        Check(good.SequenceEqual(File.ReadAllBytes(path)), "new shop cannot replace untouched checkpoint");
        game.OnSaveRequested.Invoke();
        File.WriteAllText(file, "fresh");
        game.OnSaveFinished.Invoke();
        Reload();
        Check(bridge.Current is { DailyBudget: 0, SupplyReview: 0 } && ShopPanel.Notice() == null,
            "fresh first confirmed save");
        System.Threading.Tasks.Task.Run(() => StaffFunds.Observe(-3.5f, false, true, request: true))
            .GetAwaiter().GetResult();
        game.DuringSave = () => File.WriteAllText(file, "immediate checkpoint");
        game.Save(); // No Update between the request and saving.
        game.DuringSave = null;
        Reload();
        Check(bridge.Current is { SupplyReview: > 0, PaymentBlocked: false, Roster.BuyerHired: false },
            "unobserved payment before Tick survives a full save and load");
        Apply(SessionAction.ConfirmSupply, bridge.Current!.Value.SupplyReview);
        game.DuringSave = () => File.WriteAllText(file, "reviewed");
        game.Save();
        game.DuringSave = null;
        Reload();
        Check(bridge.Current is { SupplyReview: 0, PaymentBlocked: false }, "completed review stays complete");
        Console.WriteLine("PASS missing versus new shop, save before buyer Tick, reload, versioned confirmation");
        var first = PickHistory.For(bridge.Host!.Roster.Ledger);
        game.OnSaveRequested.Invoke();
        var loose = new PickCheckpoint(PickStage.Loose);
        loose.Lines.Add(3, (2, 1));
        first.Record(ticket, loose);
        File.WriteAllText(file, "first withdrawal during save");
        game.OnSaveFinished.Invoke();
        Check(ShopPanel.Notice() == null, "first withdrawal captured");
        Reload();
        var afterPick = PickHistory.For(bridge.Host!.Roster.Ledger);
        afterPick.Review(ticket);
        Check(afterPick.Touched(ticket) && afterPick.Pending(ticket)?.Stage == PickStage.Review &&
            ShopPanel.Review() == 42 && !bridge.Host.Roster.Ledger.Uncertain,
            "first withdrawal of one of two units during save cannot be repeated on reload");

        var sealedBag = new PickCheckpoint(PickStage.Sealed);
        sealedBag.Lines.Add(3, (2, 2));
        var unrelated = new PickTicket(42, 8, 9);
        var completed = new PickTicket(43, 7, 9);
        var newDuringSave = new PickTicket(44, 7, 9);
        afterPick.Record(ticket, sealedBag);
        afterPick.Record(unrelated, sealedBag);
        afterPick.Mark(completed);
        afterPick.Complete(completed);
        game.OnSaveRequested.Invoke();
        afterPick.Complete(ticket);
        afterPick.Record(newDuringSave, sealedBag);
        afterPick.Complete(newDuringSave);
        File.WriteAllText(file, "handover during save");
        game.OnSaveFinished.Invoke();
        Reload();
        var afterHandover = PickHistory.For(bridge.Host!.Roster.Ledger);
        Check(afterHandover.Pending(ticket)?.Stage == PickStage.Review &&
            afterHandover.Pending(newDuringSave)?.Stage == PickStage.Review &&
            afterHandover.Pending(unrelated)?.Stage == PickStage.Sealed &&
            afterHandover.Pending(unrelated)?.Lines[3] == (2, 2) &&
            afterHandover.Touched(completed) && afterHandover.Pending(completed) == null &&
            !afterHandover.Touched(new PickTicket(45, 7, 9)) && !bridge.Host.Roster.Ledger.Uncertain,
            "handover during save invalidates only disputed tickets, including newly completed orders");
        Check(afterPick.Pending(ticket) == null, "checkpoint review does not mutate live history");
        Console.WriteLine("PASS first withdrawal and handover during save, unrelated sealed and completed tickets preserved");
        File.WriteAllText(file, "checkpoint");
        Reload(explicitLoad: false);
        Check(bridge.Current?.DailyBudget == 350 && Trace.Hires == 2, "rollback restores correct shop");
        // A charge racing native serialization could leave either balance
        // on disk. A new digest says nothing about which balance was written.
        foreach (int nativeBalance in new[] { 875, 900 })
        {
            int balance = 900, debits = 0;
            bool Charge(long amount) { balance -= (int)amount; debits++; return true; }
            game.OnSaveRequested.Invoke();
            Check(bridge.Host!.TryPay(EmployeeRole.Buyer, 8, 25, Charge), "pay while saving");
            bridge.Publish();
            File.WriteAllText(file, "day 8, balance " + nativeBalance);
            game.OnSaveFinished.Invoke();
            Reload();
            balance = nativeBalance;
            Check(bridge.Host!.Roster.Ledger.Uncertain && bridge.Current?.Roster.BuyerPaidPeriod == 7 &&
                ShopPanel.Notice()?.Contains("Сверьте") == true &&
                !bridge.Host.TryPay(EmployeeRole.Buyer, 8, 25, Charge) && balance == nativeBalance && debits == 1,
                "ambiguous payroll requires review, no replay or invented paid period");
            File.WriteAllText(file, "checkpoint");
            Reload();
            Check(!bridge.Host!.Roster.Ledger.Uncertain && bridge.Current?.Roster.BuyerPaidPeriod == 7,
                "review is limited to the affected checkpoint");
        }
        Console.WriteLine("PASS payroll during save with either native balance, no repeated debit, isolated review");
        Apply(SessionAction.SetDailyBudget, 123);
        var ledger = bridge.Host!.Roster.Ledger;
        for (int i = 0; i < 65536 && !ledger.HistoryFull; i++)
            Check(ledger.TryCharge(() => true, () => true, "test-" + i), "fill invoice history");
        Check(ShopPanel.Notice() == "Журнал закупок заполнен. Автозакупки остановлены." && plugin.CanPurchase(),
            "full history warns about automation without blocking manual checkout");
        game.OnSaveRequested.Invoke();
        InRoom = false;
        runtime.Update();
        game.OnSaveFinished.Invoke();
        Check(good.SequenceEqual(File.ReadAllBytes(path)) && !Trace.Events.Any(e =>
            e.Contains(GameSaveRoot.Path) || e.Contains("private")), "exit drops pending writes without sensitive logs");
        Console.WriteLine("PASS new game, confirmed save, rollback and exit during save");
    }
}
