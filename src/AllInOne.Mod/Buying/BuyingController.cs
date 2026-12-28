extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Logistics;
using AllInOne.Mod.Network;
using AllInOne.Mod.Staff;
using unity::UnityEngine;
using Computer = __Project__.Scripts.Computer.Computer;
using Items = Il2CppSystem.Collections.Generic.List<ItemQuantity>;

namespace AllInOne.Mod.Buying;

internal sealed class BuyingController : IDisposable
{
    private const EmployeeRole Role = EmployeeRole.Buyer;
    private readonly Procurement purchases;
    private readonly Func<EmployeeRole, Vector3, bool> moveTo;
    private readonly Action<EmployeeRole, bool> work;
    private readonly Action<EmployeeRole> stop;
    private readonly Action<string> log;
    private readonly Func<bool>? canAct;
    private readonly Action<string>? activity;
    private readonly ShopSession session = PhotonAuthority.Current;
    private enum Stage { Idle, Inspect, Order }
    private Stage stage;
    private readonly List<(int Product, RackSlot Slot)> targets = new();
    private readonly HashSet<Vector3> blockedPoints = new();
    private readonly BoxInventory.Deliveries deliveries = new();
    private readonly SupplyWatch watch;
    public ManualSupply Supply { get; }
    private long observedSupply;
    private int target;
    private Computer? linkedComputer;
    private long nextAction, timeout, nextDiagnostic, nextObservation;
    private bool disposed, updating, stockRead;
    private string status = "";
    private const string Unconfirmed = "Сверьте оплату и доставку";
    private const string Delivered = "Заказ оплачен и доставлен";
    private const string SplitDelivery = "Партия оплачена, далее новый сбор";
    private const string AwaitDelivery = "Сверьте оплаченную поставку";
    private const string CheckTransit = "Сверьте ящики в пути";
    private const string AwaitTransfer = "Ждёт передачи ящика";
    private const string Registering = "Ждёт остальные ящики поставки";
    private const string AwaitStreet = "Ждёт данных о выгрузке";

    public BuyingController(EmployeeRoster roster, Func<EmployeeRole, Vector3, bool> moveTo,
        Action<EmployeeRole, bool> work, Action<EmployeeRole> stop, Action<string> log, Func<bool>? canAct = null,
        Action<string>? activity = null)
    {
        purchases = new Procurement(roster);
        this.moveTo = moveTo;
        this.work = work;
        this.stop = stop;
        this.log = log;
        this.canAct = canAct;
        this.activity = activity;
        watch = new SupplyWatch(roster, () => !disposed && Host);
        if (watch.Review != 0) observedSupply = -1; // Distinguish an inherited pause from a new payment.
        Supply = new ManualSupply(watch, deliveries,
            physical => ReadBoxes(null, out _, out _, physical: physical));
    }

    private bool Host => (canAct?.Invoke() ?? true) && PhotonAuthority.IsLocalMaster &&
        session == PhotonAuthority.Current;

    public void FlushSignals() => Supply.FlushSignals();

    public void Update(SessionSnapshot snapshot) => Tick(snapshot, Environment.TickCount64);

    internal void Tick(SessionSnapshot snapshot, long now)
    {
        if (disposed || updating) return;
        updating = true;
        stockRead = false;
        bool observe = false;
        string failure = "Ошибка проверки рынка";
        try
        {
            if (!Host)
            {
                Finish(now, "");
                return;
            }
            observe = now >= nextObservation;
            try { Supply.Update(now); }
            catch (Exception) { Supply.Invalidate(); }
            if (watch.Version != observedSupply)
            {
                observedSupply = watch.Version;
                if (stage != Stage.Idle) Finish(now, "");
                log($"Buyer: external supply payment signal or delivery change ({watch.Reason}).");
            }
            if (!snapshot.Roster.BuyerHired) { Finish(now, ""); return; }
            if (purchases.Uncertain) { Finish(now, Unconfirmed); return; }
            if ((watch.Review != 0 && !Supply.WarehouseReview) || !watch.Current || Supply.Busy)
            {
                Finish(now, Supply.Registering ? Registering : Supply.CheckingTransit ? CheckTransit : AwaitDelivery);
                return;
            }
            if (status is AwaitDelivery or Registering || (status is CheckTransit or AwaitTransfer && !deliveries.HasMissing))
            {
                Show("");
                nextAction = now;
            }
            if (snapshot.DailyBudget == 0) { Finish(now, "Задайте дневной бюджет"); return; }
            if (now < nextAction || Time.timeScale <= 0) return;
            if (MarketBlocked(out var cart, out var pc) is string reason)
            {
                Finish(now, reason);
                return;
            }
            if (stage == Stage.Idle)
            {
                failure = "Ошибка проверки запасов";
                var result = Scan(snapshot, cart, preview: true);
                if (stage != Stage.Inspect) { Finish(now, result); return; }
                timeout = now + 60000;
                Show(result);
            }
            if (stage == Stage.Inspect)
            {
                failure = "Ошибка пути к стеллажу";
                var (product, slot) = targets[target];
                bool available = TryInspectionPoint(slot, product, out var point) && !blockedPoints.Contains(point);
                if (!available || now >= timeout || !moveTo(Role, point))
                {
                    if (available)
                    {
                        // A missing anchor only invalidates its slot. A failed path
                        // rules out all slots sharing the same approach this trip.
                        if (now < timeout && !StaffController.IsBlocked(Role)) return;
                        blockedPoints.Add(point);
                    }
                    if (++target >= targets.Count) Finish(now, "Нет пути к стеллажу");
                    else
                    {
                        timeout = now + 60000;
                        Show("Ищет другой стеллаж");
                    }
                    return;
                }
                work(Role, false);
                Show("Проверяет запасы");
                stage = Stage.Order;
                nextAction = now + 900;
                timeout = nextAction + 60000;
            }
            else
            {
                failure = "Ошибка пути к компьютеру";
                if (now >= timeout) { Finish(now, "Нет пути к компьютеру"); return; }
                Show("Идёт к компьютеру");
                if (!moveTo(Role, pc.m_PlayerPosition.position)) return;
                work(Role, false);
                // Do not spend a stale quote after walking through the shop.
                failure = "Ошибка проверки закупки";
                Finish(now, Scan(snapshot, cart, preview: false));
            }
        }
        catch (Exception error)
        {
            Finish(now, purchases.Uncertain ? Unconfirmed : failure, error);
        }
        finally
        {
            // A restored box may leave the street before the PC, budget or
            // buyer is available. Reuse a normal scan whenever one ran.
            if (observe && !stockRead && !disposed && !Supply.Busy)
            {
                try { ReadBoxes(null, out _, out _, observeOnly: true); }
                catch (Exception) { /* The next scan or checkpoint still requires a complete read. */ }
            }
            if (stockRead) nextObservation = now + 500;
            updating = false;
        }
    }

    private static bool TryInspectionPoint(RackSlot slot, int product, out Vector3 point)
    {
        point = default;
        try
        {
            if (!slot || !slot.HasLabel || slot.Data.ProductID != product) return false;
            var anchor = slot.m_InteractionPosition;
            if (!anchor) return false;
            point = anchor.position;
            return true;
        }
        catch (Exception)
        {
            // A scene reference can disappear between scan and arrival.
            // Keep the independent, complete inventory read mandatory at the PC.
            return false;
        }
    }

    private string? MarketBlocked(out MarketShoppingCart cart, out Computer pc)
    {
        cart = null!;
        pc = null!;
        // During load the managers can precede the local player and the restored inventory.
        if (!PlayerManager.HasInstance || !PlayerManager.Instance.LocalPlayer) return "Ждёт загрузки игрока";
        if (!DayCycleManager.HasInstance) return "Ждёт загрузки дня";
        if (DayCycleManager.Instance.EndOfDay) return "Рабочий день завершён";
        if (!CartManager.HasInstance) return "Ждёт загрузки рынка";
        cart = CartManager.Instance.MarketShoppingCart;
        if (!cart) return "Ждёт загрузки рынка";
        // m_canPurchase belongs to the player's cart. The buyer has its own
        // CartData, quote, affordability check and delivery confirmation.
        if (cart.TooLateToOrderGoods) return "Время закупок истекло";
        if (cart.CloseMarket) return "Рынок закрыт";
        pc = cart.m_computerRef;
        if (!pc)
        {
            // When the UI is inactive the reverse reference may be the only
            // one available. Never route to a different shop's computer.
            if (!linkedComputer || linkedComputer!.MarketShoppingCart != cart)
            {
                linkedComputer = null;
                foreach (var candidate in unity::UnityEngine.Object.FindObjectsOfType<Computer>())
                    if (candidate && candidate.MarketShoppingCart == cart)
                    {
                        linkedComputer = candidate;
                        break;
                    }
            }
            pc = linkedComputer!;
        }
        if (!pc || !pc.m_PlayerPosition) return "Нет точки у компьютера";
        if (pc.IsOccupied) return "Ждёт свободный компьютер";
        if (pc.NeedRepair) return "Почините компьютер";
        if (pc.IsInPlacingMode) return "Завершите установку ПК";
        return null;
    }

    private static string? StockBlocked()
    {
        if (!InventoryManager.HasInstance) return "Ждёт данных о запасах";
        if (!EmployeeManager.HasInstance) return "Ждёт данных о грузчиках";
        if (!StorageStreet.HasInstance) return AwaitStreet;
        if (!RackManager.HasInstance) return "Ждёт данных о стеллажах";
        return null;
    }

    private string Scan(SessionSnapshot state, MarketShoppingCart cart, bool preview)
    {
        long revision = observedSupply;
        bool Fresh() => watch.Current && watch.Review == 0 && !Supply.Busy && revision == watch.Version;
        if (!Fresh() && !(Supply.WarehouseReview && watch.Current && !Supply.Busy && revision == watch.Version))
            return AwaitDelivery;
        if (StockBlocked() is string reason) return reason;
        if (!PriceManager.HasInstance) return "Ждёт цен";
        if (!IDManager.HasInstance) return "Ждёт каталога товаров";
        if (!ProductLicenseManager.HasInstance) return "Ждёт данных о лицензиях";
        if (!MoneyManager.HasInstance) return "Ждёт данных о балансе";
        // Native stores have no Photon services. Even offline PUN rooms still
        // use them. Procurement applies the shop's own limits in either case.
        bool native = PhotonAuthority.Current.Native;
        if (!native && !NetworkLimiter.HasInstance) return "Ждёт сетевых лимитов";
        if (!DeliveryManager.HasInstance) return "Ждёт службу доставки";
        if (!native && !NetworkObjectGenerator.HasInstance) return "Ждёт сетевую поставку";
        var money = MoneyManager.Instance;
        if (!PhotonAuthority.IsOfflineRoom && !money.NetworkMoneyManager) return "Ждёт сетевой баланс";
        int day = DayCycleManager.Instance.CurrentDay;
        bool SameShop() => !disposed && Host && DayCycleManager.HasInstance && DayCycleManager.Instance.CurrentDay == day &&
            MoneyManager.HasInstance && money == MoneyManager.Instance;
        float balance = money.Money;
        if (Procurement.Cents(balance) <= state.MinimumBalance) return "Достигнут резерв магазина";
        var fees = new List<ShippingRate>();
        var rates = cart.m_ShippingCosts;
        if (rates == null || rates.Count == 0) return "Нет тарифов доставки";
        for (int i = 0; i < rates.Count; ++i)
        {
            var rate = rates[i];
            var range = rate.ItemCount;
            if (range.x < 0 || range.y < range.x || rate.ShippingPrice < 0) return "Ошибка тарифа доставки";
            fees.Add(new ShippingRate(range.x, range.y, Procurement.Cents(rate.ShippingPrice)));
        }

        var slots = new Dictionary<int, (int Count, List<RackSlot> Points)>();
        var boxes = ReadBoxes(slots, out int street, out bool invalidCapacity);
        deliveries.Confirm(boxes);
        if (slots.Count == 0 && !invalidCapacity) return "Назначьте товар на стеллаже";
        var products = new List<ProductStock>();
        bool withheld = false;
        var licenses = ProductLicenseManager.Instance;
        string result = invalidCapacity ? "Нет вместимости на стеллаже" : "Запаса достаточно";
        foreach (var entry in slots)
        {
            int id = entry.Key;
            var product = IDManager.Instance.ProductSO(id);
            if (!product || product.IsHiddenInMarketApp) { result = "Товар недоступен на рынке"; continue; }
            if (!licenses.IsProductLicenseUnlocked(id) || !licenses.IsProductLicenseActive(id) ||
                !licenses.ActiveProducts.Contains(id)) { result = "Проверьте лицензии и товары"; continue; }
            int pack = product.ProductAmountOnPurchase;
            long price = Procurement.Cents(PriceManager.Instance.TotalBoxPrice(id));
            if (pack <= 0 || price <= 0) { result = "Проверьте цену и упаковку"; continue; }
            var stock = boxes.Product(id, entry.Value.Count, pack, price);
            if (stock.MissingBoxes == 0) continue;
            if (deliveries.Missing(id)) { withheld = true; continue; }
            products.Add(stock);
        }
        if (Supply.CheckingTransit && watch.Version == revision && (products.Count != 0 || !deliveries.HasMissing))
        {
            Supply.ResumeOtherProducts();
            observedSupply = revision = watch.Version;
        }
        if (products.Count == 0)
        {
            if (!withheld) return result;
            if (deliveries.NeedsReview()) Supply.ReviewWarehouse();
            return deliveries.WarehouseOnly && !Supply.CheckingTransit ? AwaitTransfer : CheckTransit;
        }
        if (!Fresh()) return AwaitDelivery;
        // Only the zone limit includes deliveries awaiting street registration.
        // Product counts still come from the individual box UIDs in ReadBoxes.
        int? Occupancy(int registered) => state.UnloadingLimit == 0 ? registered : StreetOccupancy.Count(registered);
        if (Occupancy(street) is not int occupied) return AwaitStreet;
        result = "Заказ не подтверждён";
        bool split = false;
        var trace = new List<string>();
        BoxInventory? received = null;

        bool Submit(PurchaseOrder order)
        {
            if (!SameShop()) { result = "Магазин или день изменился"; return false; }
            if (!money.HasMoney((float)(order.Cost / 100d))) { result = "Недостаточно денег"; return false; }
            if (!StaffFunds.CanDebit(order.Cost, state.MinimumBalance, balance))
            {
                result = "Нельзя точно списать сумму заказа";
                return false;
            }
            if (!native && !NetworkLimiter.Instance.IsEnoughSpaceToAddBox_ProductBoxBox(order.Boxes))
            {
                result = "Игра отклонила число ящиков";
                return false;
            }
            if (preview)
            {
                var included = new HashSet<int>();
                void Include(int id)
                {
                    if (!included.Add(id)) return;
                    foreach (var slot in slots[id].Points)
                        if (TryInspectionPoint(slot, id, out _)) targets.Add((id, slot));
                }
                foreach (var line in order.Lines) Include(line.ProductId);
                // Even a one-box budget can require inspecting a different
                // labelled rack when all points of the first line are blocked.
                foreach (var item in products) Include(item.ProductId);
                if (targets.Count == 0) { result = "Нет пути к стеллажу"; return false; }
                stage = Stage.Inspect;
                result = "Идёт к стеллажу";
                return false;
            }

            // Purchase/Request/Broadcast operate on the player's shared cart.
            // Supply the delivery manager with a separate, product-only order.
            var data = new CartData
            {
                ProductInCarts = new Items(), FurnituresInCarts = new Items(),
                BucketsInCarts = new Items(), FloorBoxesInCarts = new Items()
            };
            foreach (var line in order.Lines)
            {
                var item = new ItemQuantity(line.ProductId, (float)(line.Cost / line.Boxes / 100d))
                    { FirstItemCount = line.Boxes };
                if (item.FirstItemID != line.ProductId || item.FirstItemCount != line.Boxes)
                {
                    result = "Ошибка состава заказа";
                    return false;
                }
                data.ProductInCarts.Add(item);
            }
            if (!Fresh()) { result = AwaitDelivery; return false; }
            // Pricing and native limit checks may have re-entered inventory
            // callbacks. Revalidate the order before arming the payment guard.
            slots.Clear();
            boxes = ReadBoxes(slots, out int latestStreet, out _);
            deliveries.Confirm(boxes);
            if (Occupancy(latestStreet) is not int latestOccupied) { result = AwaitStreet; return false; }
            if (!new AllInOne.Core.OrderLimits(state.OrderLimit, state.UnloadingLimit).AllowsZone(latestOccupied))
            {
                result = "Освободите зону выгрузки";
                return false;
            }
            foreach (var line in order.Lines)
            {
                if (deliveries.Missing(line.ProductId) || !slots.TryGetValue(line.ProductId, out var slot) ||
                    !boxes.Fits(line.ProductId, slot.Count, line.Boxes))
                {
                    result = "Запасы изменились";
                    return false;
                }
            }
            if (!Fresh()) { result = AwaitDelivery; return false; }
            if (order.Boxes == fees[0].Last && fees[0].Fee > 0)
            {
                long needed = 0;
                foreach (var product in products)
                    needed += product.MissingBoxes;
                split = needed > order.Boxes;
            }
            result = "Сверьте баланс и цену заказа";
            return purchases.Settle(order, state.MinimumBalance, balance,
                () => SameShop() && Fresh() ? money.Money : float.NaN,
                () =>
                {
                    trace.Add("Delivery begin");
                    Supply.OwnCart = data.Pointer;
                    try { DeliveryManager.Instance.Delivery(data); }
                    finally { Supply.OwnCart = IntPtr.Zero; }
                    trace.Add("Delivery returned");
                    if (!SameShop()) return false;
                    received = ReadBoxes(null, out _, out _);
                    if (!received.Received(boxes, order)) return false;
                    trace.Add("boxes verified");
                    return true;
                },
                amount => money.MoneyTransition(-amount, MoneyManager.TransitionType.SUPPLY_COSTS, true), trace.Add);
        }

        try
        {
            if (!purchases.TryOrder(state, day, Procurement.Cents(balance),
                    occupied, products, fees, Submit, reason => result = reason))
                return purchases.Uncertain ? Unconfirmed : result;
            deliveries.Confirm(received!);
            return split ? SplitDelivery : Delivered;
        }
        finally
        {
            // Never invoke a logger between a native payment and ledger commit.
            if (trace.Count > 0) log("Buyer: " + string.Join(" -> ", trace));
        }
    }

    private BoxInventory ReadBoxes(Dictionary<int, (int Count, List<RackSlot> Points)>? capacities,
        out int street, out bool invalidCapacity, bool observeOnly = false, bool physical = true)
    {
        stockRead = true;
        var result = new BoxInventory();
        Exception? failure = null;
        // IL2CPP can fail while fetching a list or any of its entries. Continue
        // at the next independent entry, but never price an incomplete scan.
        void Source(Action read)
        {
            try { read(); }
            catch (Exception error) { failure ??= error; }
        }
        void Entries(int count, Action<int> read)
        {
            for (int i = 0; i < count; ++i)
            {
                try { read(i); }
                catch (Exception error) { failure ??= error; }
            }
        }

        int streetCount = 0;
        Source(() =>
        {
            if (!StorageStreet.HasInstance) throw new InvalidOperationException("Street unavailable.");
            var unloading = StorageStreet.Instance.GetAllBoxesFromStreet();
            streetCount = unloading.Count;
            Entries(streetCount, i => result.Observe(unloading[i].Data, StockArea.Unloading));
        });
        street = streetCount;
        // Loose boxes, including those being carried away by staff, still
        // belong to the store even after leaving the unloading zone.
        Source(() =>
        {
            if (!InventoryManager.HasInstance) throw new InvalidOperationException("Inventory unavailable.");
            var loose = InventoryManager.Instance.Boxes;
            Entries(loose.Count, i => result.Observe(loose[i], StockArea.Transit));
        });
        Source(() =>
        {
            if (!EmployeeManager.HasInstance) throw new InvalidOperationException("Restockers unavailable.");
            var carriers = EmployeeManager.Instance.m_ActiveRestockers;
            if (carriers == null) return;
            Entries(carriers.Count, i =>
            {
                var clerk = carriers[i];
                if (!clerk || !clerk.CarryingBox) return;
                var box = clerk.CurrentBox;
                if (!box) throw new InvalidOperationException("Missing carried box.");
                result.Observe(box.Data, StockArea.Transit, carried: true);
            });
        });

        bool invalid = false;
        void ReadRacks()
        {
            if (!RackManager.HasInstance) throw new InvalidOperationException("Racks unavailable.");
            var inventory = capacities == null ? null : InventoryManager.Instance;
            var racks = RackManager.Instance.m_Racks;
            // A rack or slot can be listed twice. Count native instances per scan.
            var seenSlots = new HashSet<int>();
            Entries(racks.Count, r =>
            {
                var slots = racks[r].RackSlots;
                Entries(slots.Count, s =>
                {
                    var slot = slots[s];
                    if (!slot) throw new InvalidOperationException("Missing rack slot.");
                    if (!seenSlots.Add(slot.GetInstanceID())) return;
                    var data = slot.Data;
                    var stored = data.RackedBoxDatas;
                    Entries(stored.Count, b => result.Observe(stored[b], StockArea.Warehouse));
                    // A serialized rack row can outlive the physical contents.
                    // The optional live reference is evidence only for its own UID.
                    if (stored.Count != 0)
                    {
                        var live = slot.Boxes;
                        if (live != null) Entries(live.Count, b => { if (live[b]) result.Track(live[b]); });
                    }
                    if (capacities == null || !slot.HasLabel || data.ProductID < 0) return;
                    int id = data.ProductID;
                    int capacity = inventory!.GetSlotBoxCapacity(slot, id);
                    if (capacity <= 0) { invalid = true; return; }
                    if (!capacities.TryGetValue(id, out var prior)) prior = (0, new List<RackSlot>());
                    prior.Points.Add(slot);
                    capacities[id] = (checked(prior.Count + capacity), prior.Points);
                });
            });
        }
        // A buyer hired after the store opens also needs the last known rack
        // UIDs. The normal idle observation is already throttled in Tick.
        Source(ReadRacks);
        if (failure == null && ((!observeOnly && physical) || deliveries.NeedsRecount))
            Source(() => deliveries.RecoverPhysical(result, () => unity::UnityEngine.Object.FindObjectsOfType<Box>()));
        invalidCapacity = invalid;
        if (failure != null)
        {
            if (!deliveries.Remember(result) && (watch.Review == 0 || Supply.CheckingTransit || Supply.Registering))
                watch.Change("conflicting delivery UID");
            if (!observeOnly)
            {
                if (result.Conflicting) throw new InvalidOperationException("Conflicting box inventory.", failure);
                throw new BoxInventory.UnavailableException(failure);
            }
        }
        else if (observeOnly) deliveries.Confirm(result);
        return result;
    }

    private void Show(string message)
    {
        if (status == message) return;
        status = message;
        activity?.Invoke(message);
    }

    private void Finish(long now, string message, Exception? error = null)
    {
        bool moving = stage != Stage.Idle;
        stage = Stage.Idle;
        targets.Clear();
        blockedPoints.Clear();
        target = 0;
        nextAction = now + 4000;
        if (moving) stop(Role);
        if (message == Delivered || message == SplitDelivery) log("Buyer confirmed delivery and payment.");
        else if (status != message && message.Length != 0 && (now >= nextDiagnostic || message == Unconfirmed))
        {
            nextDiagnostic = now + 30000;
            log(error == null ? $"Buyer: {message}" : $"Buyer: {message} ({error.GetType().Name}).");
        }
        Show(message);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        watch.Dispose();
        Finish(0, "");
    }
}
