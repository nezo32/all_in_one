using System;
using AllInOne.Mod.Network;
using AllInOne.Mod.Runtime;
using HarmonyLib;

namespace AllInOne.Mod.Racks;

// The original two-section racks keep their own controller, hooks and protocol.
internal static class XlRackRuntime
{
    private static GameRuntime? game;
    private static Harmony? hooks;
    private static Action<string>? log;
    private static int thread;
    private static bool failed;
    private static Guid shop;
    private static ShopSession room;
    private static XlRackRuntimePeers? peers;

    internal static void Install(GameRuntime owner, Action<string> warning)
    {
        if (game != null) throw new InvalidOperationException("XL hooks already installed.");
        game = owner;
        failed = false;
        log = warning;
        thread = Environment.CurrentManagedThreadId;
        try
        {
            hooks = new Harmony("sms.allinone.xlrack");
            XlRackCatalog.Install(hooks);
            XlRackPersistence.Install(hooks);
        }
        catch (Exception error)
        {
            Warn($"XL catalogue unavailable ({error.GetType().Name}).");
            Uninstall(owner);
        }
    }

    // Registration must be possible before a room snapshot arrives, in particular
    // for a late joiner's first cached Instantiate. Registration cannot authorize a sale.
    internal static void Update()
    {
        if (game == null || hooks == null || failed) return;
        try
        {
            Guid current = game.XlSession;
            var transport = PhotonAuthority.Current;
            // A client can temporarily lose the snapshot in the same live room.
            // Retain the registered model while the bridge challenges the owner.
            if (shop != Guid.Empty && (room != transport ||
                (current != Guid.Empty && current != shop))) Reset();
            if (current != Guid.Empty) shop = current;
            room = transport;
            XlRackCatalog.Update();

            bool online = current != Guid.Empty && room.Active && !room.Offline && game.XlReady;
            if (peers != null && (!online || !peers.Connected))
            {
                peers.Dispose();
                peers = null;
            }
            if (!online) return;
            peers ??= XlRackRuntimePeers.Attach(game, shop, room);
            peers?.Update();
        }
        catch (Exception error) { Disable(error); }
    }

    internal static bool SessionReady => Ready(owner: true);
    internal static bool ReplicaReady => Ready(owner: false);

    // Re-read authority and the entire live roster at the point of use, even
    // between Updates. A client confirming the catalogue cannot initiate checkout.
    private static bool Ready(bool owner)
    {
        if (game == null || hooks == null || failed || thread != Environment.CurrentManagedThreadId ||
            shop == Guid.Empty) return false;
        try
        {
            if (game.XlSession != shop || !game.XlReady || room != PhotonAuthority.Current ||
                owner != PhotonAuthority.IsLocalMaster || (owner && !XlRackPersistence.Ready)) return false;
            if (room.Offline) return room.Native && XlRackCatalog.TryGet(out _, out _, out _);
            return peers?.Confirmed == true;
        }
        catch (Exception error)
        {
            Disable(error);
            return false;
        }
    }

    private static void Reset(bool unload = false)
    {
        shop = default;
        room = default;
        var previous = peers;
        peers = null;
        try { previous?.Dispose(); }
        finally
        {
            try
            {
                if (unload) XlRackPersistence.Reset();
                else XlRackPersistence.ChangeSession();
            }
            finally
            {
                if (unload) XlRackCatalog.Reset();
                else XlRackCatalog.ChangeSession();
            }
        }
    }

    private static void Disable(Exception error)
    {
        // Keep the persistence and checkout guards installed for any existing
        // XL items. A local failure must not silently remove these protections.
        failed = true;
        try { peers?.Dispose(); }
        catch (Exception) { }
        peers = null;
        Warn($"XL sales paused ({error.GetType().Name}).");
    }

    internal static void Uninstall(GameRuntime owner)
    {
        if (game != owner) return;
        game = null;
        var installed = hooks;
        hooks = null;
        try { Reset(unload: true); }
        catch (Exception error) { Warn($"XL cleanup failed ({error.GetType().Name})."); }
        try { installed?.UnpatchSelf(); }
        catch (Exception error) { Warn($"XL hook cleanup failed ({error.GetType().Name})."); }
        log = null;
    }

    private static void Warn(string message)
    {
        try { log?.Invoke(message); }
        catch (Exception) { }
    }
}
