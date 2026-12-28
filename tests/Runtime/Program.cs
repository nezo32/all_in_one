using System;
using System.IO;
using System.Linq;
using AllInOne.Core.Session;
using AllInOne.Mod;
using AllInOne.Mod.Network;
using AllInOne.Mod.Persistence;
using AllInOne.Mod.Runtime;
using AllInOne.Mod.Staff;
using AllInOne.Mod.UI;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Realtime;
using static Photon.Pun.PhotonNetwork;

static void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label + " " + string.Join(", ", Trace.Events));
}

var dir = Directory.CreateTempSubdirectory("aio-runtime-");
try
{
    GameSaveRoot.Path = dir.FullName;
    SaveManager.HasInstance = true;
    var manager = SaveManager.Instance;
    manager.m_SlotInfo = new SaveInfo { SlotIndex = 0, IsCorrupt = false };
    manager.CurrentSaveFilePath = manager.GetSlotPath(0);
    var file = Path.Combine(dir.FullName, manager.CurrentSaveFilePath);
    File.WriteAllText(file, "solo");
    Lifecycle(manager);
    Checkpoints.Run(manager, file);
    Readiness.Run(manager);
    NativeSolo(manager);
    SaveRaces.Run(manager);
    AreaLifecycle.Run(manager);
}
finally { dir.Delete(true); }

static void NativeSolo(SaveManager game)
{
    Trace.Events.Clear();
    Trace.SessionEvents.Clear();
    Sent.Clear();
    InRoom = OfflineMode = IsConnected = IsMasterClient = false;
    CurrentRoom = null;
    LocalPlayer = MasterClient = null;
    NetworkingClient = new LoadBalancingClient(44);
    NetworkClientState = ClientState.Disconnected;
    game.m_SlotInfo = new SaveInfo { SlotIndex = 2, Path = "private-solo.es3" };
    game.CurrentSaveFilePath = game.m_SlotInfo.Path;
    File.WriteAllText(Path.Combine(GameSaveRoot.Path, game.CurrentSaveFilePath), "private-content");
    game.IsSaveFileLoaded = MoneyManager.HasInstance = PlayerManager.Instance.LocalPlayer = true;
    var menu = new SaveSlotsLoadBehaviour();
    var plugin = new Plugin();
    using var runtime = new GameRuntime(plugin, Trace.Record);
    var bridge = ShopPanel.Bridge;
    void FrameWithoutShop(string message)
    {
        runtime.Update();
        Check(!plugin.CanPurchase() && bridge.Current == null && !PhotonAuthority.IsLocalMaster, message);
    }
    FrameWithoutShop("loaded world alone cannot authorize a disconnected peer");
    game.OnSaveLoaded!.Invoke();
    FrameWithoutShop("a late load is not a single-player choice");
    menu.m_IsMultiplayer = true;
    menu.OnSlotPressed(game.m_SlotInfo);
    game.OnSaveLoaded.Invoke();
    FrameWithoutShop("multiplayer flag denied");
    menu.m_IsMultiplayer = false;
    menu.OnSlotPressed(game.m_SlotInfo);
    menu.OnSlotPressed_MP(game.m_SlotInfo);
    game.OnSaveLoaded.Invoke();
    FrameWithoutShop("multiplayer path consumes pending solo choice");
    menu.OnSlotPressed(new SaveInfo { SlotIndex = 1 });
    game.OnSaveLoaded.Invoke();
    FrameWithoutShop("unexpected slot denied");
    menu.OnSlotPressed(game.m_SlotInfo);
    game.Clear();
    game.Load(game.m_SlotInfo);
    FrameWithoutShop("stale loaded flag cannot bypass native load event");
    game.IsSaveFileLoaded = MoneyManager.HasInstance = PlayerManager.Instance.LocalPlayer = false;
    game.OnSaveLoaded.Invoke();
    FrameWithoutShop("await native loaded flag");
    game.IsSaveFileLoaded = true;
    FrameWithoutShop("await native money");
    MoneyManager.HasInstance = true;
    FrameWithoutShop("await avatar");
    int waiting = Trace.SessionEvents.Count;
    for (int i = 0; i < 40; i++) runtime.Update();
    Check(Trace.SessionEvents.Count == waiting, "waiting diagnostic spam");
    PlayerManager.Instance.LocalPlayer = true;
    runtime.Update();
    Check(bridge.ActiveHost && PhotonAuthority.Current.Native && plugin.CanPurchase() &&
        Trace.Events.Contains("ready:solo") && Trace.Events.Contains("picker") &&
        Trace.Events.Contains("delivery:True") && Trace.Events.Contains("racks") &&
        Trace.SessionEvents.Contains("Solo binding=ready") &&
        !Trace.SessionEvents.Any(s => s.Contains("private") || s.Contains(GameSaveRoot.Path)), "native ready");
    var first = bridge.Current!.Value;
    Check(bridge.Submit(new(first.SessionId, first.Version, Guid.NewGuid(), SessionAction.SetDailyBudget, 568)),
        "local command queued");
    runtime.Update();
    Check(bridge.Current?.DailyBudget == 568 && Trace.Events.Contains("buyer:568"), "local settings");
    game.IsSaveFileLoaded = false;
    runtime.Update();
    Check(!bridge.ActiveHost && !bridge.HasFreshSnapshot && !plugin.CanPurchase(), "solo readiness gap");
    game.IsSaveFileLoaded = true;
    runtime.Update();
    Check(bridge.ActiveHost && bridge.Current?.SessionId == first.SessionId && bridge.Current?.DailyBudget == 568,
        "solo readiness resumes only the selected store");
    SaveManager.HasInstance = false;
    runtime.Update();
    Check(!plugin.CanPurchase() && !bridge.ActiveHost && !bridge.HasFreshSnapshot, "solo singleton gap");
    SaveManager.HasInstance = true;
    game.m_SlotInfo.IsCorrupt = true;
    runtime.Update();
    Check(!plugin.CanPurchase() && !bridge.ActiveHost, "solo slot unavailable");
    game.m_SlotInfo.IsCorrupt = false;
    runtime.Update();
    Check(bridge.ActiveHost && bridge.Current?.SessionId == first.SessionId && bridge.Current?.DailyBudget == 568,
        "solo resumes original manager and intact slot");
    game.Save();
    var previous = bridge.Current!.Value;
    Check(bridge.Submit(new(previous.SessionId, previous.Version, Guid.NewGuid(), SessionAction.SetDailyBudget, 999)),
        "stale command queued");
    game.Clear();
    Check(!plugin.CanPurchase(), "revoke on Clear before update");
    FrameWithoutShop("exit cleared local shop");
    game.OnSaveLoaded.Invoke();
    FrameWithoutShop("unexpected load cannot restore old authority");
    new MainMenuManager().Continue();
    game.LoadLast();
    game.OnSaveLoaded.Invoke();
    runtime.Update();
    Check(plugin.CanPurchase() && bridge.Current?.DailyBudget == 568 &&
        bridge.Current?.SessionId != first.SessionId && bridge.Pending == null &&
        NetworkingClient.Handlers.Count == 0 && Sent.Count == 0, "solo restore without network or queued action");
    Console.WriteLine("PASS explicit solo load, scene wait, local command, checkpoint, queue reset, no packets or PII");

    NetworkClientState = ClientState.ConnectingToMasterServer;
    Check(!plugin.CanPurchase(), "connection attempt revokes solo between frames");
    NetworkClientState = ClientState.Disconnected;
    FrameWithoutShop("failed network connection cannot revive solo");
    menu.OnSlotPressed(game.m_SlotInfo);
    IsConnected = true;
    FrameWithoutShop("network transition revokes pending selection");
    IsConnected = false;
    game.OnSaveLoaded.Invoke();
    FrameWithoutShop("late completion after disconnect");
    CurrentRoom = new Room(49);
    CurrentRoom.Players[1] = MasterClient = new Player(1);
    CurrentRoom.Players[2] = LocalPlayer = new Player(2);
    NetworkClientState = ClientState.Joined;
    IsConnected = InRoom = true;
    runtime.Update();
    Check(bridge.Refreshing && !bridge.IsHost && NetworkingClient.Handlers.Count == 1, "joined as client");
    int sent = Sent.Count;
    InRoom = IsConnected = false;
    CurrentRoom = null;
    NetworkClientState = ClientState.Disconnected;
    FrameWithoutShop("client disconnect cannot grant host");
    game.OnSaveLoaded.Invoke();
    FrameWithoutShop("late client load does not grant host");
    menu.OnSlotPressed(game.m_SlotInfo);
    game.Load(game.m_SlotInfo);
    game.OnSaveLoaded.Invoke();
    runtime.Update();
    Check(bridge.ActiveHost && PhotonAuthority.Current.Native && bridge.Current?.DailyBudget == 568 &&
        NetworkingClient.Handlers.Count == 0 && Sent.Count == sent, "fresh native selection after multiplayer");
    game.m_SlotInfo.SlotIndex++;
    Check(!plugin.CanPurchase(), "slot switch before next tick");
    game.m_SlotInfo.SlotIndex--;
    FrameWithoutShop("slot reversal cannot revive old authority");
    menu.OnSlotPressed(game.m_SlotInfo);
    game.CreateLoadNewSave(game.m_SlotInfo);
    runtime.Update();
    Check(bridge.ActiveHost && bridge.Current?.DailyBudget == 0, "new solo shop does not inherit old progress");
    PlayerManager.Instance.LocalPlayer = false;
    FrameWithoutShop("loss of avatar revokes current local session");
    PlayerManager.Instance.LocalPlayer = true;
    FrameWithoutShop("avatar alone cannot restore an old roster");
    Console.WriteLine("PASS network connection and client loss revoke solo, new slot and explicit return after multiplayer");
}

static void Lifecycle(SaveManager manager)
{
    var plugin = new Plugin();
    var runtime = new GameRuntime(plugin, Trace.Record);
    var bridge = ShopPanel.Bridge;
    Check(!plugin.CanPurchase(), "checkout blocked before first frame");
    OfflineMode = true;
    runtime.Update();
    Check(Trace.Events.SequenceEqual(new[] { "staff", "delivery:False", "panel" }), "menu");

    InRoom = true;
    CurrentRoom = new Room(1);
    runtime.Update();
    Check(!plugin.CanPurchase() && bridge.Current == null && !Trace.Events.Contains("picker") && ShopPanel.Notice() != null,
        "wait for native load before activating any worker");
    manager.IsSaveFileLoaded = true;
    Trace.Events.Clear();
    runtime.Update();
    Check(Trace.Events.SequenceEqual(new[] { "apply:3:4", "staff", "delivery:True", "racks",
        "panel", "buyer created", "buyer:0", "picker" }), "offline order without Photon client or actor");
    var solo = bridge.Current!.Value;
    Check(plugin.CanPurchase(), "confirmed solo checkout");
    manager.m_SlotInfo.SlotIndex++;
    Check(!plugin.CanPurchase(), "slot switch blocks before the next frame");
    manager.m_SlotInfo.SlotIndex--;
    Check(plugin.CanPurchase(), "confirmed selection restored");
    MoneyManager.HasInstance = true;
    runtime.Update();
    Check(!Trace.Events.Any(e => e.StartsWith("ready:")), "no readiness before avatar");
    PlayerManager.Instance.LocalPlayer = true;
    runtime.Update();
    runtime.Update();
    Check(Trace.Events.Count(e => e == "ready:offline") == 1 && Sent.Count == 0, "offline readiness");
    Trace.Events.Clear();
    InRoom = false;
    Check(!plugin.CanPurchase(), "checkout blocked on exit before update");
    runtime.Update();
    Check(Trace.Events.SequenceEqual(new[] { "picker disposed", "buyer disposed", "restore", "reset",
        "staff", "delivery:False", "panel" }) && bridge.Current == null, "exit");
    InRoom = true;
    runtime.Update();
    Check(bridge.Current == null && !plugin.CanPurchase() && ShopPanel.Notice() != null,
        "room flag cannot authorize a stale shop");
    manager.OnSaveLoaded!.Invoke();
    runtime.Update();
    Check(bridge.Current!.Value.SessionId != solo.SessionId && Trace.Events.Count(e => e == "ready:offline") == 1,
        "offline re-entry");
    Console.WriteLine("PASS menu, solo authority without network, delayed readiness, exit and re-entry");

    OfflineMode = false;
    CurrentRoom = new Room(2);
    NetworkingClient = new LoadBalancingClient(1);
    LocalPlayer = MasterClient = new Player(0);
    IsMasterClient = true;
    Trace.Events.Clear();
    runtime.Update();
    Check(bridge.Current == null && !Trace.Events.Contains("picker") && Trace.Events.Contains("delivery:False"),
        "no online authority without valid actors");
    LocalPlayer = MasterClient = new Player(1);
    manager.OnSaveLoaded!.Invoke();
    Trace.Events.Clear();
    runtime.Update();
    Check(Trace.Events.SequenceEqual(new[] { "apply:3:4", "staff", "delivery:True", "racks",
        "panel", "ready:host", "buyer created", "buyer:0", "picker" }), "host order");
    var snapshot = bridge.Current!.Value;
    Check(plugin.CanPurchase(), "confirmed online host checkout");
    Check(bridge.Submit(new SessionCommand(snapshot.SessionId, snapshot.Version, Guid.NewGuid(),
        SessionAction.SetDailyBudget, 123)), "submit");
    runtime.Update();
    Check(Trace.Events.Contains("buyer:123") && Trace.Events.Count(e => e == "buyer created") == 1 &&
        Trace.Events.Count(e => e == "ready:host") == 1, "fresh settings, same action history");
    snapshot = bridge.Current!.Value;
    Check(bridge.Submit(new SessionCommand(snapshot.SessionId, snapshot.Version, Guid.NewGuid(),
        SessionAction.SetOrderLimit, 46)), "remote order limit");
    runtime.Update();
    snapshot = bridge.Current!.Value;
    Check(snapshot.OrderLimit == 46 && plugin.CanPurchase(), "host uses changed limit");
    Console.WriteLine("PASS online authority, host, frame order and command propagation");

    void Confirm()
    {
        var state = bridge.Current!.Value;
        Check(state.SupplyReview > 0 && bridge.Submit(new SessionCommand(state.SessionId, state.Version,
            Guid.NewGuid(), SessionAction.ConfirmSupply, state.SupplyReview)), "queue supply confirmation");
    }
    Confirm();
    runtime.Update();
    Check(bridge.Current?.SupplyReview == 0 && bridge.Pending == null, "initial supply review");
    int broadcasts = Sent.Count;
    StaffFunds.Observe(-3.5f, false, true);
    long token = bridge.Host!.Roster.SupplyReview;
    Check(token > 0 && bridge.Current?.SupplyReview == 0, "synchronous safeguard before bridge tick");
    runtime.Update();
    Check(bridge.Current?.SupplyReview == token && Sent.Count == broadcasts + 1 &&
        SessionCodec.TryDecodeSnapshot(Sent.Last().Payload, out var pending) && pending.SupplyReview == token,
        "payment published before buyer hired");
    Confirm();
    System.Threading.Tasks.Task.Run(() => StaffFunds.Observe(-1.5f, false, true, request: true))
        .GetAwaiter().GetResult();
    runtime.Update();
    Check(bridge.Current?.SupplyReview > token && bridge.Pending == null, "late payment beats queued confirmation");
    Confirm();
    runtime.Update();
    long version = bridge.Current!.Value.Version;
    var roster = bridge.Host!.Roster;
    roster.RequireSupplyReview();
    Check(roster.TryCompleteSupply(roster.SupplyReview), "one complete receipt between frames");
    broadcasts = Sent.Count;
    runtime.Update();
    snapshot = bridge.Current!.Value;
    Check(snapshot.SupplyReview == 0 && snapshot.Version == version + 2 && Sent.Count == broadcasts + 1 &&
        SessionCodec.TryDecodeSnapshot(Sent.Last().Payload, out var done) && done.Equals(snapshot),
        "both edges published even if both snapshots say ready");
    Console.WriteLine("PASS host broadcasts manual supply, stale review conflict and complete between-frame cycle");

    IsMasterClient = false;
    LocalPlayer = new Player(2);
    CurrentRoom = new Room(3);
    CurrentRoom.Players[1] = MasterClient;
    Check(!plugin.CanPurchase(), "new room cannot reuse old confirmation");
    Trace.Events.Clear();
    runtime.Update();
    Check(Trace.Events.SequenceEqual(new[] { "picker disposed", "buyer disposed", "restore",
        "reset", "staff", "delivery:False", "panel" }), "client awaiting snapshot");
    Check(SessionReply.TryRequest(Sent.Last().Payload, out var nonce), "request");
    Check(!plugin.CanPurchase(), "client local limits cannot authorize early checkout");
    var reply = SessionReply.Encode(nonce, null, snapshot);
    NetworkingClient.Dispatch(new(175, 1, new Il2CppStructArray<byte>(reply)));
    Check(!plugin.CanPurchase(), "queued answer has not applied host limits");
    runtime.Update();
    Check(!plugin.CanPurchase() && Sent[^1].Code == 172, "wait for area confirmation");
    Check(DeliveryAreaPacket.TryRead(Sent[^1].Payload, out var read) && read.Shop == snapshot.SessionId &&
        read.Revision == 0, "client requests current delivery area");
    NetworkingClient.Dispatch(new(172, 1, new Il2CppStructArray<byte>((read with { Revision = 1 }).Encode())));
    runtime.Update();
    Check(Trace.Events.Count(e => e == "ready:client") == 1 && !Trace.Events.Contains("picker") &&
        !Trace.Events.Contains("buyer created") && bridge.Current.Equals(snapshot), "client cannot act");
    Check(plugin.CanPurchase() && plugin.MatchesSynchronizedLimits(46, 4), "confirmed client uses host limits");
    plugin.ApplySynchronizedLimits(3, 4);
    Check(!plugin.CanPurchase(), "mismatched limits block checkout");
    plugin.ApplySynchronizedLimits(46, 4);
    Check(plugin.CanPurchase(), "matching limits restore checkout");
    Console.WriteLine("PASS host cleanup, client handshake, readiness and worker gating");

    int reads = manager.SlotLookups;
    MasterClient = LocalPlayer;
    IsMasterClient = true;
    Check(!plugin.CanPurchase(), "migration blocks checkout before update");
    runtime.Update();
    manager.OnSaveRequested!.Invoke();
    manager.OnSaveFinished!.Invoke();
    Check(bridge.Suspended && bridge.Current == null && manager.SlotLookups == reads && ShopPanel.Notice() != null,
        "new master cannot bind or save a client shop");
    Console.WriteLine("PASS migration blocked before reading a native slot");

    IsMasterClient = true;
    LocalPlayer = MasterClient = new Player(1);
    CurrentRoom = new Room(4);
    manager.OnSaveLoaded!.Invoke();
    Trace.Events.Clear();
    Trace.FailReport = true;
    runtime.Update();
    runtime.Update();
    Check(bridge.Current!.Value.SessionId != snapshot.SessionId && Trace.Events.Count(e => e == "buyer:0") == 2 &&
        Trace.Events.Count(e => e == "Shop readiness check unavailable (InvalidOperationException).") == 1 &&
        !Trace.Events.Any(e => e.Contains("private")), "new shop with isolated diagnostic failure");
    Console.WriteLine("PASS fresh roster and single sanitized diagnostic after failure");

    Trace.Events.Clear();
    Trace.FailPurchase = true;
    runtime.Update();
    int afterFault = Trace.Events.Count;
    runtime.Update();
    runtime.Dispose();
    Check(!plugin.CanPurchase(), "disposed runtime blocks checkout");
    Check(Trace.Events.Count == afterFault && Trace.Events.Count(e => e == "buyer:0") == 1 &&
        !Trace.Events.Contains("picker") && Trace.Events.Contains("unload") &&
        Trace.Events.Contains("Could not release ShopPanel (InvalidOperationException).") &&
        Trace.Events.IndexOf("panel disposed") < Trace.Events.IndexOf("reset") &&
        NetworkingClient.Handlers.Count == 0 && bridge.Current == null &&
        Trace.Events.Contains("staff disposed") && Trace.Events.Contains("delivery disposed"),
        "stop before retry even after cleanup exception");
    Console.WriteLine("PASS uncertain native operation, no retry, idempotent unload");

    Trace.Events.Clear();
    Trace.FailConstruction = true;
    try { _ = new GameRuntime(plugin, Trace.Record); throw new Exception("Expected constructor failure"); }
    catch (InvalidOperationException) { }
    Check(Trace.Events.SequenceEqual(new[] { "racks disposed", "delivery disposed", "staff disposed" }),
        "partial startup rollback");
    Console.WriteLine("PASS partial startup rollback");
}
