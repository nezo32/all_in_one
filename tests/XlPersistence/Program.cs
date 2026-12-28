extern alias unity;

using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using AllInOne.Core.Persistence;
using AllInOne.Core.Racks;
using AllInOne.Mod.Network;
using AllInOne.Mod.Persistence;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using unity::UnityEngine;
using unity::UnityEngine.AI;
using Object = unity::UnityEngine.Object;
using Progression = SaveManager.ProgressionContainer;

namespace AllInOne.Mod.Racks;

internal static partial class XlRackPersistence
{
    private const int XL = XlRackSpec.Id, Base = XlRackSpec.BaseId;
    private static readonly Quaternion Identity = new(0, 0, 0, 1);
    private static int checks;

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
        checks++;
    }

    private static void Refuse(Action action, string name)
    {
        try { action(); }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or OverflowException or IOException)
        {
            Check(true, name);
            return;
        }
        throw new InvalidOperationException("Accepted " + name);
    }

    private static RackData Shelf(int id, int first)
    {
        var result = new RackData
        {
            FurnitureID = id,
            Transform = new TransformData(new(5, 1, 3), new(0, .70710677f, 0, .70710677f))
        };
        for (int i = 0; i < (id == XL ? 4 : 2); i++)
        {
            var slot = new RackSlotData { ProductID = 100 + i, BoxID = 200 + i };
            if (i != 2) slot.RackedBoxDatas.Add(new BoxData
            {
                m_UID = first + i, ProductID = slot.ProductID, ProductCount = i + 3, IsOpen = i == 3
            });
            result.RackSlots.Add(slot);
        }
        return result;
    }

    private static void RoundTrip()
    {
        var codec = new XlRackProjection(2, new(1, 0, 0), BoxSize.Large, 10);
        var live = new Progression { Money = 12345 };
        live.RackDatas.Add(Shelf(Base, 100));
        live.RackDatas.Add(Shelf(XL, 200));
        live.RackDatas.Add(Shelf(Base, 300));
        live.FurnitureBoxDatas.Add(new(BoxSize.Large, XL)
        {
            Transform = new(new(5, 2, 3), Identity), rackData = Shelf(XL, 400),
            bucketData = new Auxiliary()
        });
        live.FurnitureBoxDatas.Add(new(BoxSize.Large, XL)
        {
            Transform = new(new(5, 2, 8), Identity), rackData = new RackData { FurnitureID = XL }
        });
        var cart = live.CartData.FurnituresInCarts;
        var xl = new ItemQuantity(XL, 20) { FirstItemCount = 3 };
        xl.ProductPrice.Clear();
        cart.Add(xl);
        cart.Add(new(9, 11));
        cart.Add(new(Base, 10) { FirstItemCount = 4 });
        cart[2].SetItemProcessed(Base, false);
        var signature = XlRackProjection.Fingerprint(live);
        TransformData Next(FurnitureBoxData box) => new XlRackSpace().Next(box);
        Progression Split(out byte[] links) => codec.Split(live, Next, out links);
        var disk = Split(out var map);
        Check(!XlRackProjection.Contains(disk) && disk.Money == live.Money, "only native IDs and unchanged money");
        Check(disk.RackDatas.Count == 4 && disk.RackDatas[0] == live.RackDatas[0] &&
            disk.RackDatas[3] == live.RackDatas[2], "no inferred merge of adjacent native shelves");
        Check(MathF.Abs(disk.RackDatas[1].Transform.Position.z - 4) < 1e-5f &&
            MathF.Abs(disk.RackDatas[2].Transform.Position.z - 2) < 1e-5f, "rotated half offset");
        var last = disk.RackDatas[2].RackSlots[1];
        Check(last.ProductID == 103 && last.BoxID == 203 && last.RackedBoxDatas[0].m_UID == 203 &&
            last.RackedBoxDatas[0].ProductCount == 6 && last.RackedBoxDatas[0].IsOpen, "rightmost label, UID, partial box");
        Check(disk.FurnitureBoxDatas.Count == 4 && disk.FurnitureBoxDatas[1].rackData.RackSlots.Count == 2 &&
            disk.FurnitureBoxDatas[0].Transform.Position != disk.FurnitureBoxDatas[1].Transform.Position,
            "separate boxed poses, empty shell and two loaded halves");
        Check(disk.CartData.FurnituresInCarts.Count == 2 && disk.CartData.FurnituresInCarts[1].Products[Base] == 10,
            "merge 3 XL and 4 regular units into 10");
        var restored = codec.Join(disk, map);
        Check(signature.SequenceEqual(XlRackProjection.Fingerprint(restored)) &&
            signature.SequenceEqual(XlRackProjection.Fingerprint(live)) &&
            !ReferenceEquals(restored, live) && !XlRackProjection.Contains(disk), "exact round trip without mutating inputs");
        Check(restored.CartData.FurnituresInCarts[0].ProductPrice.Count == 0, "missing XL price retained");
        (cart[0], cart[2]) = (cart[2], cart[0]);
        disk = Split(out map);
        Check(Same(live, codec.Join(disk, map)), "native row before XL");
        disk.FurnitureBoxDatas[1].vendingData = new Auxiliary { CollectedMoney = 12 };
        Refuse(() => codec.Join(disk, map), "foreign cargo on discarded right package");
        disk = Split(out map);
        var corrupt = map.ToArray();
        corrupt[3] ^= 1;
        Refuse(() => codec.Join(disk, corrupt), "wrong geometry or corrupted links");
        Refuse(() => codec.Join(disk, map[..^1]), "truncated links");
        disk.RackDatas[2].RackSlots[1] = new RackSlotData();
        Refuse(() => codec.Join(disk, map), "lost slot or UID");
        Refuse(() => codec.Split(live, x => x.Transform, out _), "overlapping package origins");
        live.BoxDatas.Add(new BoxData { m_UID = 201 });
        Refuse(() => Split(out _), "loose stock aliases a racked UID");
        live.BoxDatas = new();
        live.RackDatas[0].RackSlots[0].RackedBoxDatas[0].m_UID = 203;
        Refuse(() => Split(out _), "ordinary rack aliases an XL UID");
        live.RackDatas[0].RackSlots[0].RackedBoxDatas[0].m_UID = 100;
        xl.FirstItemCount = int.MaxValue;
        Refuse(() => Split(out _), "cart quantity overflow");
        xl.FirstItemCount = 2;
        xl.ProductPrice[XL] = 19;
        Refuse(() => Split(out _), "ambiguous price");
        xl.ProductPrice[XL] = 20;
        cart.Add(xl);
        Refuse(() => Split(out _), "duplicate XL cart rows");
    }

    private static void Links(string root)
    {
        var journal = new XlRackJournal(root);
        var digest = SHA256.HashData(new byte[] { 1, 2 });
        var first = new SaveKey("shop A", digest);
        var now = DateTime.UtcNow;
        byte[] data = [1, 2, 3];
        journal.Publish(first, now, data);
        Check(journal.Read(first, now)!.SequenceEqual(data), "exact journal key");
        Check(journal.Read(new SaveKey("shop B", digest), now) == null, "different slot");
        Check(journal.Read(new SaveKey("shop A", SHA256.HashData(data)), now) == null, "different bytes");
        Check(journal.Read(first, now.AddTicks(1)) == null, "identical later vanilla rewrite");
        Refuse(() => journal.Publish(first, now, [4]), "cannot overwrite existing generation");
        string file = Directory.GetFiles(root, "*.xl").Single();
        var broken = File.ReadAllBytes(file);
        broken[^1] ^= 1;
        File.WriteAllBytes(file, broken);
        Refuse(() => journal.Read(first, now), "corrupt journal");
    }

    private static void Placement()
    {
        var box = new FurnitureBoxData(BoxSize.Large, XL) { Transform = new(new(2, .5f, 1), Identity) };
        var space = new XlRackSpace();
        var first = space.Next(box);
        var second = space.Next(box);
        Check(first.Position != box.Transform.Position && first.Position != second.Position,
            "two reserved second packages do not overlap");
        Physics.MissingFloor = true;
        Refuse(() => space.Next(box), "missing floor support");
        Physics.MissingFloor = false;
        Physics.OnVehicle = true;
        Refuse(() => space.Next(box), "movable surface");
        Physics.OnVehicle = false;
        Physics.Slope = true;
        Refuse(() => space.Next(box), "sloped surface");
        Physics.Slope = false;
        NavMesh.Isolated = true;
        Refuse(() => space.Next(box), "unreachable package");
        NavMesh.Isolated = false;
        Physics.Blocked = true;
        Refuse(() => space.Next(box), "occupied landing");
        Physics.Blocked = false;
        Check(XlRackSpace.CanFit(BoxSize.Large, 2), "delivery preflight checks original and backup footprints");
    }

    private static void Hooks()
    {
        Install(new Harmony());
        var game = SaveManager.Instance;
        var settings = game.m_ES3Settings;
        string fileName = Path.Combine(GameSaveRoot.Path, settings.path);
        File.WriteAllBytes(fileName, [1]);
        var cache = ES3File.cachedFiles[settings.path] = new();
        cache.Save("p", new Progression());
        void Bind()
        {
            RackManager.Instance.m_RackDatas = game.Progression.RackDatas;
            InventoryManager.Instance.m_ShelfBoxes = game.Progression.FurnitureBoxDatas;
            CartManager.Instance.m_CartData = game.Progression.CartData;
        }
        void Load()
        {
            Attempt? read = null;
            BeginLoad(game, ref read);
            var source = cache;
            Cache(settings, ref source);
            source.LoadInto("p", game.Progression);
            EndLoad(read, null);
            Bind();
        }
        void Write(byte fixture, bool finish = true, bool error = false, bool subsequent = false)
        {
            Attempt? a = null, b = null, c = null;
            Check(BeginSave(game, settings.path, ref a) && a != null, "open native save");
            var target = cache;
            Cache(settings, ref target);
            Il2CppSystem.Object data = game.Progression;
            var bytes = new Il2CppStructArray<byte>(1);
            Check(Serialize(ref data, ref b, ref bytes) && !XlRackProjection.Contains((Progression)data),
                "serializer receives only native graph");
            target.Save("p", (Progression)data);
            Serialized(b, target.cache["p"].bytes);
            Check(Store(settings.path, ref c), "verified native flush");
            File.WriteAllBytes(fileName, [fixture]);
            Stored(c);
            if (error) SaveError(game);
            if (subsequent) File.WriteAllBytes(fileName, [fixture, fixture]);
            if (finish) game.OnSaveFinished?.Invoke();
            EndSave(a, null);
        }

        Load();
        Check(!Ready, "load alone cannot authorize");
        Write(2, false);
        Check(!Ready, "missing finish cannot authorize");
        Write(11, error: true);
        Check(!Ready, "save error revokes subsequent finish");
        Write(12, subsequent: true);
        Check(!Ready, "replacement between store and finish cannot authorize");
        Write(3);
        Check(Ready, "matched read, typed cache, completed save grant readiness");
        var graph = game.Progression;
        var addition = new ItemQuantity(XL, 20);
        Check(AllowsCart(graph.CartData, addition), "allow reversible XL cart addition");
        graph.CartData.FurnituresInCarts.Add(addition);
        Check(AllowsCart(graph.CartData, null), "preflight actual cart through detached ES3 round trip");
        ES3File.cachedFiles.Remove(settings.path);
        Check(!AllowsCart(graph.CartData, null), "stale detached cache cannot authorize checkout");
        ES3File.cachedFiles[settings.path] = cache;
        Physics.Blocked = true;
        Check(!AllowsCart(graph.CartData, null), "no room for backup package prevents checkout");
        Physics.Blocked = false;
        bool movingNow = false;
        Packing(new RackInteraction { m_Rack = new Rack { m_ID = XL, m_RackData = Shelf(XL, 520) } }, ref movingNow);
        Check(!AllowsCart(graph.CartData, null), "new checkout cannot overlap packing");
        Packed(movingNow);
        Check(!AllowsCart(graph.CartData, null), "new order cannot replace missing package");
        var returned = new FurnitureBoxData(BoxSize.Large, XL) { Transform = new(new(1, 0, 1), Identity) };
        graph.FurnitureBoxDatas.Add(returned);
        Object.Scene = [new FurnitureBox { m_Data = returned, transform = new() { position = returned.Transform.Position, rotation = Identity } }];
        Check(AllowsCart(graph.CartData, null), "checkout resumes after matching physical package");
        graph.FurnitureBoxDatas = new();
        Bind();
        graph.CartData.FurnituresInCarts = new();
        var package = new FurnitureBoxData(BoxSize.Large, XL) { Transform = new(new(1, 2, 3), Identity) };
        graph.FurnitureBoxDatas.Add(package);
        Object.Scene = [new FurnitureBox { m_Data = package, transform = new() { position = package.Transform.Position, rotation = Identity } }];
        Attempt? call = null, ser = null, store = null;
        Check(BeginSave(game, settings.path, ref call), "begin projected save");
        var selected = cache;
        Cache(settings, ref selected);
        Check(selected.Pointer != cache.Pointer && !selected.syncWithFile, "private cache before serializer");
        Physics.Blocked = true;
        Il2CppSystem.Object argument = graph;
        var result = new Il2CppStructArray<byte>(1);
        Check(!Serialize(ref argument, ref ser, ref result), "split failure never invokes original serializer");
        var again = cache;
        Cache(settings, ref again);
        Check(again.Pointer == selected.Pointer && !Store(settings.path, ref store), "failed scope remains isolated and cannot flush");
        EndSave(call, null);
        Check(!XlRackProjection.Contains(cache.cache["p"].Graph) && game.Warnings > 0, "failed projection preserves original cache and warns");
        Physics.Blocked = false;
        Photon.Pun.PhotonNetwork.IsConnected = true;
        XlRackCatalog.NetworkKey = "catalogue/confirmed";
        XlRackCatalog.RequiresReview = true;
        Write(4);
        Check(!XlRackProjection.Contains(cache.cache["p"].Graph) && cache.cache["p"].Graph.FurnitureBoxDatas.Count == 2,
            "native file sees two packages");
        XlRackCatalog.NetworkKey = null;
        XlRackCatalog.RequiresReview = false;
        Load();
        Check(ReviewRequired && XlRackCatalog.NetworkKey == "catalogue/confirmed" && !AcknowledgeReview(),
            "restore verified network hint and hold disputed checkout");
        Check(graph.FurnitureBoxDatas.Count == 1 && graph.FurnitureBoxDatas[0].FurnitureID == XL &&
            !XlRackProjection.Contains(cache.cache["p"].Graph), "early load into one XL without changing native cache");
        ((FurnitureBox)Object.Scene[0]).m_Data = graph.FurnitureBoxDatas[0];
        Write(5);
        PhotonAuthority.IsLocalMaster = false;
        Check(!AcknowledgeReview(), "guest cannot acknowledge host review");
        PhotonAuthority.IsLocalMaster = true;
        Check(AcknowledgeReview() && !ReviewRequired && File.ReadAllBytes(fileName).SequenceEqual(new byte[] {5}),
            "owner acknowledgement does not rewrite or purchase");
        ChangeSession();
        Check(!Ready, "session change revokes checkout");
        Object.Scene = [];
        call = null;
        Check(!BeginSave(game, settings.path, ref call), "package missing from physical scene");
        graph.FurnitureBoxDatas = new();
        Object.Scene = [new Rack { m_ID = XL, m_RackData = Shelf(XL, 33), m_PlacingMode = new() { m_PlacingMode = true } }];
        Check(!BeginSave(game, settings.path, ref call), "carried rack missing from progression");
        Check(!Task.Run(() =>
        {
            Attempt? background = null;
            return BeginSave(game, settings.path, ref background);
        }).GetAwaiter().GetResult(), "background writer cannot bypass carry guard");
        Object.Scene = [];
        bool transition = false;
        Packing(new RackInteraction { m_Rack = new Rack { m_ID = XL } }, ref transition);
        Check(transition && !BeginSave(game, settings.path, ref call), "neither half can disappear during native packing");
        Packed(transition);
        Bind();
        Check(!BeginSave(game, settings.path, ref call), "last XL missing before second observation");
        Check(!BeginSave(game, settings.path, ref call), "duplicate save in transfer frame rejected");
        Time.frameCount++;
        Check(!BeginSave(game, settings.path, ref call), "late frame alone cannot resolve an observed transfer");
        Selling(new FurnitureBoxInteraction { m_FurnitureBoxData = package });
        Check(!BeginSave(game, settings.path, ref call), "sale absent from inventory cannot clear transfer");
        graph.FurnitureBoxDatas.Add(package);
        Selling(new FurnitureBoxInteraction { m_FurnitureBoxData = package });
        graph.FurnitureBoxDatas = new();
        Bind();
        Check(!BeginSave(game, settings.path, ref call), "first observation of a real sale");
        Time.frameCount++;
        Write(6);
        Check(Ready && !XlRackProjection.Contains(cache.cache["p"].Graph), "stable sale releases next save");
        graph.FurnitureBoxDatas.Add(package);
        XlRackCatalog.Other = true;
        argument = graph;
        Check(BeginSave(game, settings.path, ref call) && call == null && Serialize(ref argument, ref ser, ref result),
            "pre-existing foreign SKU passes through");
        XlRackCatalog.Other = false;
        graph.FurnitureBoxDatas = new();
        Bind();
        call = null;
        Check(BeginSave(game, settings.path, ref call), "begin ordinary save before late XL");
        selected = cache;
        Cache(settings, ref selected);
        graph.FurnitureBoxDatas.Add(package);
        argument = graph;
        Check(!Serialize(ref argument, ref ser, ref result), "late XL cannot serialize");
        graph.FurnitureBoxDatas = new();
        Check(!Store(settings.path, ref store), "transient XL cannot flush empty bytes");
        EndSave(call, null);
        var moving = Shelf(XL, 500);
        graph.FurnitureBoxDatas.Add(package);
        graph.RackDatas.Add(moving);
        Object.Scene = [new FurnitureBox { m_Data = package, transform = new() { position = package.Transform.Position, rotation = Identity } }];
        transition = false;
        Packing(new RackInteraction { m_Rack = new Rack { m_ID = XL, m_RackData = moving } }, ref transition);
        graph.RackDatas = new();
        Bind();
        Packed(transition);
        call = null;
        Check(!BeginSave(game, settings.path, ref call), "packing one of two newly acquired XL preserves total count");
        knownUnits = 0;
        transition = false;
        Packing(new RackInteraction { m_Rack = new Rack { m_ID = XL, m_RackData = moving } }, ref transition);
        Packed(transition);
        Check(!BeginSave(game, settings.path, ref call), "already carried rack counted in addition to boxed XL");
        // Two peers start carrying before either notification. Neither root
        // remains in Progression, and the host receives a duplicate callback.
        Returned();
        knownUnits = 0;
        graph.FurnitureBoxDatas = new();
        Bind();
        Object.Scene = [];
        var firstRoot = new RackInteraction { m_Rack = new Rack { m_ID = XL, m_RackData = moving } };
        var secondRoot = new RackInteraction { m_Rack = new Rack { m_ID = XL, m_RackData = Shelf(XL, 600) } };
        bool outer = false, inner = false;
        Packing(firstRoot, ref outer);
        Packing(firstRoot, ref inner);
        Packed(inner);
        Packed(outer);
        Check(awaitingUnits == 1 && packing == 0, "duplicate callbacks count a single moving root");
        Packing(secondRoot, ref outer);
        Packed(outer);
        Check(awaitingUnits == 2, "two moving roots counted without any prior checkpoint");
        FurnitureBox InScene(FurnitureBoxData box) => new()
        {
            m_Data = box, transform = new() { position = box.Transform.Position, rotation = Identity }
        };
        graph.FurnitureBoxDatas.Add(package);
        Object.Scene = [InScene(package)];
        Check(!Ready && !BeginSave(game, settings.path, ref call), "one of two packages cannot settle both transfers");
        Time.frameCount += 30;
        Check(!BeginSave(game, settings.path, ref call), "partial return still incomplete after 30 frames");
        graph.FurnitureBoxDatas.Add(returned);
        Object.Scene = [InScene(package), InScene(returned)];
        Write(7);
        Check(Ready && cache.cache["p"].Graph.FurnitureBoxDatas.Count == 4, "two packages become four ordinary sections");
        Selling(new FurnitureBoxInteraction { m_FurnitureBoxData = package });
        graph.FurnitureBoxDatas = new();
        Object.Scene = [];
        Bind();
        Packing(firstRoot, ref outer);
        Packed(outer);
        graph.FurnitureBoxDatas.Add(returned);
        Object.Scene = [InScene(returned)];
        Check(awaitingUnits == 1 && !BeginSave(game, settings.path, ref call), "sale before packing lowers required total");
        Time.frameCount++;
        Write(8);
        Check(Ready && graph.FurnitureBoxDatas.Count == 1, "single remaining package can be saved after other sale");
        foreach (var step in new[] {firstRoot, secondRoot})
        {
            graph.FurnitureBoxDatas = new();
            Bind();
            Object.Scene = [step.m_Rack!];
            Packing(step, ref outer);
            Packed(outer);
            graph.FurnitureBoxDatas.Add(returned);
            Object.Scene = [InScene(returned)];
            Check(Ready && awaitingUnits == 0, "observed full return clears prior rack identity");
        }
        Write(9);
        Check(cache.cache["p"].Graph.FurnitureBoxDatas.Count == 2, "repeated packing preserves just one XL");
        Reset();
        Creating();
        Created();
        Check(NeedsReload && !NeedsSave, "new shop without typed native read needs reload");
    }

    public static void MainTests()
    {
        GameSaveRoot.Path = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(GameSaveRoot.Path);
        try
        {
            RoundTrip();
            Placement();
            Links(Path.Combine(GameSaveRoot.Path, "journal"));
            Hooks();
            Console.WriteLine($"{checks} checks passed");
        }
        finally { Directory.Delete(GameSaveRoot.Path, true); }
    }
}

internal static class Program { public static void Main() => XlRackPersistence.MainTests(); }
