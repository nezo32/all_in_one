using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace AllInOne.Core.Employees;

public enum OnlineOrderStatus { Accepted, Waiting, Picking, Packed, HandedOff, Uncertain }
public enum PickerAction { TakeFromShelf, TakeFromWarehouse, Pack, HandOff }

public sealed class OnlineOrder
{
    private readonly Dictionary<int, int> picked = new();

    public string OrderId { get; }
    public OnlineOrderStatus Status { get; internal set; }
    public IReadOnlyDictionary<int, int> Requested { get; }
    public IReadOnlyDictionary<int, int> Picked { get; }
    public long CompletedSteps { get; internal set; }

    internal OnlineOrder(string orderId, IReadOnlyDictionary<int, int> items)
    {
        if (items.Count == 0) throw new ArgumentException("Empty order.", nameof(items));
        var requested = new SortedDictionary<int, int>();
        foreach (var item in items)
        {
            if (item.Key < 0 || item.Value <= 0) throw new ArgumentOutOfRangeException(nameof(items));
            requested.Add(item.Key, item.Value);
            picked.Add(item.Key, 0);
        }
        OrderId = orderId;
        Requested = new ReadOnlyDictionary<int, int>(requested);
        Picked = new ReadOnlyDictionary<int, int>(picked);
    }

    internal void Take(int productId, int units)
    {
        picked[productId] += units;
        Status = OnlineOrderStatus.Picking;
    }
}

/// <summary>The pair (OrderId, Sequence) identifies an action across retries.</summary>
public readonly struct PickerStep
{
    public OnlineOrder Order { get; }
    public long Sequence { get; }
    public PickerAction Action { get; }
    public int? ProductId { get; }
    public int Units { get; }

    internal PickerStep(OnlineOrder order, PickerAction action, int? productId = null, int units = 0)
    {
        Order = order;
        Sequence = order.CompletedSteps + 1;
        Action = action;
        ProductId = productId;
        Units = units;
    }
}

public sealed class OnlinePicker
{
    private readonly EmployeeRoster roster;
    private readonly EmployeeStock stock;
    private readonly Dictionary<string, OnlineOrder> orders = new(StringComparer.Ordinal);
    private readonly List<OnlineOrder> pending = new();

    public IEnumerable<OnlineOrder> Orders => orders.Values;
    public OnlineOrder this[string orderId] => orders[orderId];

    public OnlinePicker(EmployeeRoster roster, EmployeeStock stock)
    {
        this.roster = roster ?? throw new ArgumentNullException(nameof(roster));
        this.stock = stock ?? throw new ArgumentNullException(nameof(stock));
    }

    public bool TryAccept(string orderId, IReadOnlyDictionary<int, int> items, Func<OnlineOrder, bool> accept)
    {
        if (string.IsNullOrWhiteSpace(orderId)) throw new ArgumentException(nameof(orderId));
        if (items == null) throw new ArgumentNullException(nameof(items));
        if (accept == null) throw new ArgumentNullException(nameof(accept));
        if (!roster.IsHired(EmployeeRole.Picker) || orders.ContainsKey(orderId)) return false;
        var order = new OnlineOrder(orderId, items);
        try
        {
            if (!roster.Confirm(() => accept(order))) return false;
        }
        catch
        {
            order.Status = OnlineOrderStatus.Uncertain;
            orders.Add(orderId, order);
            throw;
        }
        orders.Add(orderId, order);
        pending.Add(order);
        return true;
    }

    // The host has verified the unique labelled world bag and its entire
    // contents. Rebuild only the handoff step, without a stock adjustment.
    public bool TryResumePacked(string orderId, IReadOnlyDictionary<int, int> requested,
        IReadOnlyDictionary<int, int> contents)
    {
        if (contents.Count != requested.Count || !TryAccept(orderId, requested, order =>
            {
                foreach (var pair in order.Requested)
                    if (!contents.TryGetValue(pair.Key, out int count) || count != pair.Value) return false;
                return true;
            })) return false;
        var order = orders[orderId];
        foreach (var pair in order.Requested) order.Take(pair.Key, pair.Value);
        order.Status = OnlineOrderStatus.Packed;
        return true;
    }

    /// <summary>
    /// Execute at most one host action. An incomplete native action returns false. The adapter
    /// confirms a step only once its stock change, packing or dispatch has actually succeeded.
    /// </summary>
    public bool TryAdvance(Func<PickerStep, bool> perform)
    {
        if (perform == null) throw new ArgumentNullException(nameof(perform));
        if (roster.Applying || !roster.IsHired(EmployeeRole.Picker)) return false;
        for (int i = 0; i < pending.Count; i++)
        {
            OnlineOrder order = pending[i];
            PickerStep? next = Plan(order);
            if (!next.HasValue)
            {
                order.Status = OnlineOrderStatus.Waiting;
                continue;
            }

            var step = next.Value;
            try
            {
                if (!roster.Confirm(() => perform(step))) return false;
            }
            catch
            {
                // An exception can occur after the native side effect. Keep the
                // ID claimed, but never replay this step or starve other orders.
                order.Status = OnlineOrderStatus.Uncertain;
                pending.RemoveAt(i);
                throw;
            }
            order.CompletedSteps++;
            switch (step.Action)
            {
                case PickerAction.TakeFromShelf:
                case PickerAction.TakeFromWarehouse:
                    int id = step.ProductId!.Value;
                    var area = step.Action == PickerAction.TakeFromShelf ? StockArea.Shelf : StockArea.Warehouse;
                    stock[id].Adjust(area, -step.Units);
                    order.Take(id, step.Units);
                    break;
                case PickerAction.Pack:
                    order.Status = OnlineOrderStatus.Packed;
                    break;
                case PickerAction.HandOff:
                    order.Status = OnlineOrderStatus.HandedOff;
                    pending.RemoveAt(i);
                    break;
            }
            return true;
        }
        return false;
    }

    private PickerStep? Plan(OnlineOrder order)
    {
        if (order.Status == OnlineOrderStatus.Packed)
            return new PickerStep(order, PickerAction.HandOff);

        // Check the entire remainder before taking anything. A blocked order must not
        // tie up the last few units that could complete a later order.
        PickerStep? shelf = null;
        PickerStep? warehouse = null;
        foreach (var item in order.Requested)
        {
            int needed = item.Value - order.Picked[item.Key];
            if (needed == 0) continue;
            long onShelf = stock.Available(item.Key, StockArea.Shelf);
            if (onShelf + stock.Available(item.Key, StockArea.Warehouse) < needed) return null;
            if (onShelf > 0)
                shelf ??= new PickerStep(order, PickerAction.TakeFromShelf, item.Key, (int)Math.Min(needed, onShelf));
            else
                warehouse ??= new PickerStep(order, PickerAction.TakeFromWarehouse, item.Key, needed);
        }
        return shelf ?? warehouse ?? new PickerStep(order, PickerAction.Pack);
    }
}
