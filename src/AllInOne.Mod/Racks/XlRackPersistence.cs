extern alias unity;

using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AllInOne.Core.Racks;
using AllInOne.Mod.Network;
using AllInOne.Mod.Persistence;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Photon.Pun;
using Progression = SaveManager.ProgressionContainer;
using Native = Il2CppSystem.Object;

namespace AllInOne.Mod.Racks;

// A save is proven only by a real cache read followed by a successful synchronous
// write in the same shop. A different serializer or a deferred writer never
// grants permission to buy. All vanilla saves pass through unchanged.
internal static partial class XlRackPersistence
{
    private sealed record Selection(IntPtr Manager, int Slot, string File);

    private sealed class Attempt
    {
        internal readonly SaveManager Game;
        internal readonly Selection Target;
        internal readonly NativeSnapshot? Before;
        internal NativeSnapshot? After;
        internal ES3File? File, Shadow;
        internal string? CachePath;
        internal int Units;
        internal Il2CppSystem.Action? Finish;
        internal byte[]? Links, Digest, Expected;
        internal bool Failed, Serialized, Guard, Stored, Finished, Busy, Published;
        internal Attempt(SaveManager game, Selection target, NativeSnapshot? before) =>
            (Game, Target, Before) = (game, target, before);
    }

    private static int thread;
    private static int creating;
    private static Selection? loaded, written;
    private static NativeSnapshot? checkpoint;
    private static ShopSession owner;
    private static Attempt? save, load;
    private static ES3File? confirmedFile;
    private static string? confirmedPath;
    private static IntPtr monitored;
    private static int packing, awaitingUnits, knownUnits, missingUnits = -1, missingFrame;
    private static bool newShop;
    internal static bool ReviewRequired { get; private set; }
    internal static bool NeedsSave => loaded != null && written != loaded;
    internal static bool NeedsReload => newShop && loaded == null;

    internal static bool AcknowledgeReview()
    {
        if (!Ready || XlRackCatalog.CheckoutInProgress) return false;
        ReviewRequired = false;
        return true;
    }
    private static bool Main => thread == Environment.CurrentManagedThreadId;
    private static XlRackJournal Journal => new(Path.Combine(GameSaveRoot.Path, "AllInOne", "XL"));

    internal static void Install(Harmony harmony)
    {
        thread = Environment.CurrentManagedThreadId;
        Reset();
        void Bind(Type type, string name, string? before, string? after, string? finish, params Type[] args)
        {
            static HarmonyMethod? Hook(string? method) =>
                method == null ? null : new HarmonyMethod(typeof(XlRackPersistence), method);
            var target = type.GetMethod(name, args);
            if (target == null || harmony.Patch(target, prefix: Hook(before), postfix: Hook(after),
                finalizer: Hook(finish)) == null)
                throw new InvalidOperationException("XL save hook unavailable: " + name);
        }
        Bind(typeof(SaveManager), nameof(SaveManager.CreateLoadNewSave), nameof(Creating), null, nameof(Created), typeof(SaveInfo));
        Bind(typeof(SaveManager), nameof(SaveManager.CreateLoadNewSave_MP), nameof(Creating), null, nameof(Created), typeof(SaveInfo));
        Bind(typeof(SaveManager), nameof(SaveManager.ApplySaveData), nameof(BeginLoad), null, nameof(EndLoad));
        Bind(typeof(SaveManager), nameof(SaveManager.Save), nameof(BeginSave), null, nameof(EndSave), typeof(string));
        Bind(typeof(SaveManager), nameof(SaveManager.ShowSaveErrorMessage), nameof(SaveError), null, null, typeof(string));
        Bind(typeof(RackInteraction), nameof(RackInteraction.BoxUpRack), nameof(Packing), null, nameof(Packed));
        Bind(typeof(RackInteraction), nameof(RackInteraction.BoxUpRackNetwork), nameof(Packing), null, nameof(Packed));
        Bind(typeof(FurnitureBoxInteraction), nameof(FurnitureBoxInteraction.SellFurniture), nameof(Selling), null, null);
        Bind(typeof(FurnitureBoxInteraction), nameof(FurnitureBoxInteraction.SellFurnitureOrder), nameof(Selling), null, null);
        Bind(typeof(ES3File), nameof(ES3File.GetOrCreateCachedFile), null, nameof(Cache), null, typeof(ES3Settings));
        Bind(typeof(ES3), nameof(ES3.Serialize), nameof(Serialize), nameof(Serialized), null,
            typeof(Native), typeof(ES3Types.ES3Type), typeof(ES3Settings));
        Bind(typeof(ES3), nameof(ES3.StoreCachedFile), nameof(Store), nameof(Stored), null, typeof(string));
    }

    internal static void Reset()
    {
        loaded = written = null;
        confirmedFile = null;
        ReviewRequired = false;
        Returned();
        knownUnits = 0;
        saleCandidates.Clear();
        verifySale = false;
        missingUnits = -1;
        newShop = false;
        checkpoint = null;
        owner = default;
        if (save != null) save.Failed = true;
        if (load != null) load.Failed = true;
    }

    internal static void ChangeSession()
    {
        written = null;
        confirmedFile = null;
        owner = default;
        if (save != null) save.Failed = true;
        try
        {
            if (loaded != null && checkpoint != null && SaveManager.HasInstance &&
                Selected(SaveManager.Instance) == loaded &&
                NativeSnapshot.Read(SaveManager.Instance, loaded.Slot, loaded.File) == checkpoint) return;
        }
        catch (Exception) { }
        loaded = null;
        checkpoint = null;
        ReviewRequired = false;
    }

    private static void SaveError(SaveManager __instance)
    {
        if (save?.Game.Pointer == __instance.Pointer) save.Failed = true;
        if (written?.Manager == __instance.Pointer) written = null;
    }

    private static void Creating()
    {
        if (!Main) return;
        creating++;
        Reset();
        newShop = true;
    }

    private static void Created()
    {
        if (Main && creating > 0)
        {
            creating--;
            newShop = loaded == null;
        }
    }

    private static string PathOf(string name)
    {
        string path = NativeSnapshot.Resolve(GameSaveRoot.Path, name);
        return OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
    }

    private static Selection Selected(SaveManager game)
    {
        var info = game.m_SlotInfo;
        if (info == null || info.IsCorrupt || info.SlotIndex < 0 || !SaveManager.HasInstance ||
            SaveManager.Instance?.Pointer != game.Pointer) throw new InvalidDataException();
        var name = game.CurrentSaveFilePath;
        return new Selection(game.Pointer, info.SlotIndex, PathOf(string.IsNullOrWhiteSpace(name) ? info.Path : name));
    }

    private static XlRackProjection Model()
    {
        if (!XlRackCatalog.TryGet(out var model, out int slots, out var half))
            throw new InvalidOperationException("XL model unavailable.");
        return new XlRackProjection(slots, half, model.BoxSize, model.Cost / 2);
    }

    internal static bool AllowsCart(CartData? cart, ItemQuantity? addition)
    {
        try
        {
            if (!Main || packing != 0 || cart == null || !Model().AllowsCart(cart, addition)) return false;
            if (addition != null)
            {
                if (addition.FirstItemID == XlRackSpec.Id && SaveManager.HasInstance)
                    System.Threading.Interlocked.Exchange(ref monitored, SaveManager.Instance.Progression.Pointer);
                return true;
            }
            if (!Ready || confirmedFile == null || !Registered(confirmedFile, confirmedPath, loaded!) ||
                !XlRackCatalog.TryGet(out var model, out _, out _)) return false;
            var rows = cart.FurnituresInCarts;
            for (int i = 0; i < rows.Count; i++)
                if (rows[i].FirstItemID == XlRackSpec.Id)
                {
                    if (!XlRackSpace.CanFit(model.BoxSize, rows[i].FirstItemCount)) return false;
                    var graph = SaveManager.Instance.Progression;
                    if (cart.Pointer != graph.CartData.Pointer || Units(graph) < awaitingUnits ||
                        !Physical(graph, out _)) return false;
                    Returned();
                    var disk = Model().Split(graph, new XlRackSpace().Next, out var links);
                    string key = Key(confirmedFile);
                    var probe = Shadow(confirmedFile, key, disk);
                    var decoded = new Progression();
                    probe.LoadInto<Progression>(key, decoded);
                    return Same(graph, Model().Join(decoded, links));
                }
            return false;
        }
        catch (Exception) { return false; }
    }

    internal static bool Ready
    {
        get
        {
            if (!Main || save != null || load != null || loaded == null || creating != 0 || packing != 0)
                return false;
            try
            {
                var game = SaveManager.HasInstance ? SaveManager.Instance : null;
                if (awaitingUnits > 0 && (game == null || !ObserveReturn(game))) return false;
                if (written != loaded) return false;
                if (!(game != null && game.IsSaveFileLoaded && Selected(game) == loaded &&
                    PhotonAuthority.IsLocalMaster && PhotonAuthority.Current == owner &&
                    game.m_ES3Settings?.location == ES3.Location.Cache && Bound(game.Progression) &&
                    XlRackCatalog.TryGet(out var model, out _, out _) && XlRackSpace.Supported(model.BoxSize)))
                    return false;
                if (XlRackProjection.Contains(game.Progression))
                {
                    System.Threading.Interlocked.Exchange(ref monitored, game.Progression.Pointer);
                    knownUnits = Math.Max(knownUnits, Units(game.Progression));
                }
                return true;
            }
            catch (Exception) { return false; }
        }
    }

    private static bool Bound(Progression data) =>
        RackManager.HasInstance && RackManager.Instance.m_RackDatas?.Pointer == data.RackDatas?.Pointer &&
        InventoryManager.HasInstance && InventoryManager.Instance.m_ShelfBoxes?.Pointer == data.FurnitureBoxDatas?.Pointer &&
        CartManager.HasInstance && CartManager.Instance.m_CartData?.Pointer == data.CartData?.Pointer &&
        data.RackDatas != null && data.FurnitureBoxDatas != null && data.CartData?.FurnituresInCarts != null;

    private static bool Registered(ES3File file, string? path, Selection target)
    {
        var files = ES3File.cachedFiles;
        return path != null && PathOf(path) == target.File && files != null &&
            files.ContainsKey(path) && files[path]?.Pointer == file.Pointer;
    }

    // ES3File.Save and LoadInto use the file's native cloned settings. A separate
    // cache lets LoadInto see the restored graph before the first manager reads it,
    // without changing the game's registered cache or its synchronization flags.
    private static string Key(ES3File file)
    {
        string? key = null;
        var expected = Il2CppType.Of<Progression>().Pointer;
        foreach (var candidate in file.GetKeys())
        {
            if (file.cache[candidate].type?.type?.Pointer != expected) continue;
            if (key != null) throw new InvalidDataException();
            key = candidate;
        }
        return key ?? throw new InvalidDataException();
    }

    private static ES3File Detached(ES3File file, string? omit = null)
    {
        var copy = file.MemberwiseClone().Cast<ES3File>();
        if (copy.Pointer == file.Pointer) throw new InvalidDataException();
        copy.syncWithFile = false;
        copy.cache = new();
        if (copy.cache.Pointer == file.cache.Pointer) throw new InvalidDataException();
        foreach (var name in file.GetKeys()) if (name != omit) copy.cache.Add(name, file.cache[name]);
        return copy;
    }

    private static ES3File Shadow(ES3File file, string key, Progression graph)
    {
        var copy = Detached(file, key);
        copy.Save<Progression>(key, graph);
        var roundTrip = new Progression();
        copy.LoadInto<Progression>(key, roundTrip);
        if (!Same(graph, roundTrip)) throw new InvalidDataException();
        return copy;
    }

    private static bool Same(Progression a, Progression b) =>
        XlRackProjection.Fingerprint(a).AsSpan().SequenceEqual(XlRackProjection.Fingerprint(b));

    private static void BeginLoad(SaveManager __instance, ref Attempt? __state)
    {
        if (!Main) return;
        Reset();
        if (load != null || save != null || (PhotonNetwork.InRoom && !PhotonAuthority.IsLocalMaster)) return;
        try
        {
            var target = Selected(__instance);
            var snapshot = NativeSnapshot.Read(__instance, target.Slot, target.File);
            if (snapshot == null && creating == 0) return;
            __state = load = new Attempt(__instance, target, snapshot);
            if (creating == 0 && snapshot is { } existing)
                load.Links = Journal.Read(existing.Key, existing.Written);
        }
        catch (Exception error)
        {
            if (load != null) load.Failed = true;
            Warning("XL checkpoint unavailable. Kept native furniture.", error);
        }
    }

    private static void Cache(ES3Settings __0, ref ES3File __result)
    {
        if (!Main || (load ?? save) is not { Busy: false } work) return;
        if (work.Failed)
        {
            if (save == work && !work.Published && work.Shadow != null &&
                work.File?.Pointer == __result.Pointer) __result = work.Shadow;
            return;
        }
        try
        {
            if (PathOf(__0.path) != work.Target.File) return;
            if (!Registered(__result, __0.path, work.Target) ||
                (work.File != null && work.File.Pointer != __result.Pointer)) throw new InvalidDataException();
            work.CachePath = __0.path;
            work.File = __result;
            if (load != work)
            {
                // Until Store validates the complete write, even a failed
                // serializer can only have changed this unregistered dictionary.
                if (work.Guard && !work.Published)
                    __result = work.Shadow ??= Detached(__result);
                return;
            }
            if (work.Shadow != null) { __result = work.Shadow; return; }
            if (work.Expected != null) return;
            work.Busy = true;
            string key = Key(__result);
            var native = new Progression();
            __result.LoadInto<Progression>(key, native);
            if (XlRackProjection.Contains(native)) throw new InvalidDataException();
            if (work.Links is { } links)
            {
                var map = ReadLinks(links, SHA256.HashData(__result.cache[key].bytes.AsSpan()), out bool review);
                native = Model().Join(native, map);
                work.Shadow = Shadow(__result, key, native);
                System.Threading.Interlocked.Exchange(ref monitored, work.Game.Progression.Pointer);
                ReviewRequired = review;
                __result = work.Shadow;
            }
            work.Expected = XlRackProjection.Fingerprint(native);
        }
        catch (Exception error)
        {
            work.Failed = true;
            if (work.Links != null) Warning("XL restore skipped. Kept native furniture.", error);
        }
        finally { work.Busy = false; }
    }

    private static void EndLoad(Attempt? __state, Exception? __exception)
    {
        if (__state == null || load != __state) return;
        load = null;
        try
        {
            if (__exception != null || __state.Failed || __state.Expected == null ||
                Selected(__state.Game) != __state.Target || NativeSnapshot.Read(__state.Game,
                    __state.Target.Slot, __state.Target.File) != __state.Before ||
                !__state.Expected.AsSpan().SequenceEqual(XlRackProjection.Fingerprint(__state.Game.Progression)))
                throw new InvalidDataException();
            loaded = __state.Target;
            checkpoint = __state.Before;
            knownUnits = Units(__state.Game.Progression);
            if (__state.Links == null)
                System.Threading.Interlocked.Exchange(ref monitored, IntPtr.Zero);
        }
        catch (Exception error)
        {
            if (__state.Links != null) Warning("XL load could not be confirmed. Check furniture.", error);
        }
    }

    private static byte[] WriteLinks(byte[] digest, byte[] links)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        writer.Write(digest);
        writer.Write(ReviewRequired || XlRackCatalog.RequiresReview);
        var key = Encoding.UTF8.GetBytes(XlRackCatalog.NetworkKey ?? "");
        if (key.Length > 1024) throw new InvalidDataException();
        writer.Write(key.Length);
        writer.Write(key);
        writer.Write(links);
        return output.ToArray();
    }

    private static byte[] ReadLinks(byte[] bytes, byte[] digest, out bool review)
    {
        using var input = new MemoryStream(bytes, false);
        using var reader = new BinaryReader(input);
        if (!reader.ReadBytes(32).AsSpan().SequenceEqual(digest)) throw new InvalidDataException();
        review = reader.ReadBoolean();
        int length = reader.ReadInt32();
        if (length < 0 || length > 1024 || input.Length - input.Position <= length) throw new InvalidDataException();
        string key = new UTF8Encoding(false, true).GetString(reader.ReadBytes(length));
        if (key.Length != 0 && PhotonNetwork.IsConnected)
        {
            XlRackCatalog.PrepareNetwork(key);
            if (XlRackCatalog.NetworkKey != key) throw new InvalidDataException();
        }
        return reader.ReadBytes((int)(input.Length - input.Position));
    }

    private static void Warning(string message, Exception? error = null)
    {
        try
        {
            var suffix = error == null ? "" : " (" + error.GetType().Name + ")";
            unity::UnityEngine.Debug.LogWarning((Il2CppSystem.String)("All In One: " + message + suffix));
        }
        catch (Exception) { }
    }
}
