using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;

namespace AllInOne.Core.Persistence;

/// <summary>One detached host snapshot. Money is in minor units. No live network or object IDs.</summary>
public sealed class ShopState
{
    public int OrderLimit { get; set; }
    public int UnloadingLimit { get; set; }
    // Expanded local rectangle only. Null leaves the game's original bounds intact.
    public (float X, float Z, float Width, float Height)? UnloadingArea { get; set; }
    public long DailyBudget { get; set; }
    public long MinimumBalance { get; set; }
    public RosterSnapshot Roster { get; set; }
    // Compared only between captures of the same live host. Not part of the file format.
    public long HireRevision { get; internal set; }
    public int? Day { get; set; }
    public long Spent { get; set; }
    public bool Uncertain { get; set; }
    public long SupplyRevision { get; set; }
    public bool SupplyPending { get; set; }
    public HashSet<string> Placed { get; } = new(StringComparer.Ordinal);
    public HashSet<string> Invoices { get; } = new(StringComparer.Ordinal);

    public HashSet<(int Id, int Day, float Time)> Tickets { get; } = new();
    public bool PickerUncertain { get; set; }
    public byte[] PickerState { get; set; } = Array.Empty<byte>();
    public List<(string Left, string Right)> Racks { get; } = new();
}
