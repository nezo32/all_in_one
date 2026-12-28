extern alias unity;

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using AllInOne.Core.Racks;
using unity::UnityEngine;
using Progression = SaveManager.ProgressionContainer;
using RackList = Il2CppSystem.Collections.Generic.List<RackData>;
using Boxes = Il2CppSystem.Collections.Generic.List<FurnitureBoxData>;
using Slots = Il2CppSystem.Collections.Generic.List<RackSlotData>;
using Items = Il2CppSystem.Collections.Generic.List<ItemQuantity>;

namespace AllInOne.Mod.Racks;

// Only the paths which differ are copied. Neither the native save graph nor
// any existing slot, product box or cart dictionary is ever written through.
internal sealed class XlRackProjection
{
    private readonly int slots;
    private readonly Vector3 half;
    private readonly BoxSize size;
    private readonly float cost;
    private const int Xl = XlRackSpec.Id, Base = XlRackSpec.BaseId;

    internal XlRackProjection(int slots, Vector3 half, BoxSize size, float cost)
    {
        Require(slots > 0 && slots <= int.MaxValue / 2 && half.sqrMagnitude > 0 &&
            float.IsFinite(half.sqrMagnitude) && cost > 0 && float.IsFinite(cost * 2));
        this.slots = slots;
        this.half = half;
        this.size = size;
        this.cost = cost;
    }

    private static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException("Inconsistent XL rack checkpoint.");
    }

    private static bool HasId(ItemQuantity item, int id) => item.Products?.ContainsKey(id) == true ||
        item.ProductPrice?.ContainsKey(id) == true || item.ItemProcessData?.ContainsKey(id) == true;

    private static bool HasId(FurnitureBoxData box) => box.FurnitureID == Xl || box.rackData?.FurnitureID == Xl;

    internal static bool Contains(Progression data)
    {
        var racks = data.RackDatas;
        var boxes = data.FurnitureBoxDatas;
        var cart = data.CartData?.FurnituresInCarts;
        var furniture = data.FurnitureDatas;
        var buckets = data.BucketBoxDatas;
        for (int i = 0; i < (racks?.Count ?? 0); i++) if (racks![i]?.FurnitureID == Xl) return true;
        for (int i = 0; i < (boxes?.Count ?? 0); i++) if (boxes![i] is { } box && HasId(box)) return true;
        for (int i = 0; i < (cart?.Count ?? 0); i++) if (cart![i] is { } row && HasId(row, Xl)) return true;
        for (int i = 0; i < (furniture?.Count ?? 0); i++) if (furniture![i]?.FurnitureID == Xl) return true;
        for (int i = 0; i < (buckets?.Count ?? 0); i++) if (buckets![i] is { } bucket && HasId(bucket)) return true;
        return false;
    }

    private static Progression Copy(Progression source)
    {
        var result = source.MemberwiseClone().Cast<Progression>();
        Require(result.Pointer != source.Pointer);
        result.RackDatas = new RackList();
        result.FurnitureBoxDatas = new Boxes();
        result.CartData = source.CartData.MemberwiseClone().Cast<CartData>();
        Require(result.CartData.Pointer != source.CartData.Pointer);
        result.CartData.FurnituresInCarts = new Items();
        return result;
    }

    internal Progression Split(Progression live, Func<FurnitureBoxData, TransformData> secondBox,
        out byte[] links)
    {
        Require(Contains(live));
        var disk = Copy(live);
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(slots);
        Write(writer, half);
        writer.Write(Fingerprint(live));
        Unique(live);
        for (int i = 0; i < live.RackDatas.Count; i++)
        {
            var rack = live.RackDatas[i];
            if (rack.FurnitureID != Xl) { disk.RackDatas.Add(rack); continue; }
            writer.Write(disk.RackDatas.Count);
            var (left, right) = SplitRack(rack, writer);
            disk.RackDatas.Add(left);
            disk.RackDatas.Add(right);
        }
        writer.Write(-1);
        for (int i = 0; i < live.FurnitureBoxDatas.Count; i++)
        {
            var box = live.FurnitureBoxDatas[i];
            if (!HasId(box)) { disk.FurnitureBoxDatas.Add(box); continue; }
            Require(box.FurnitureID == Xl && box.Size == size);
            writer.Write(disk.FurnitureBoxDatas.Count);
            var left = Box(box, Base);
            var right = new FurnitureBoxData(size, Base) { Transform = secondBox(box) };
            RequireEmpty(right);
            Require(((Vector3)left.Transform.Position - (Vector3)right.Transform.Position).sqrMagnitude > 0);
            var cargo = box.rackData;
            bool loaded = cargo?.RackSlots?.Count > 0;
            writer.Write(loaded);
            if (loaded) (left.rackData, right.rackData) = SplitRack(cargo!, writer);
            else
            {
                // Fresh packages may have an uninitialised rack shell as well
                // as unrelated, constructor-created furniture defaults.
                writer.Write(cargo?.FurnitureID == Xl);
                if (cargo?.FurnitureID == Xl) left.rackData = EmptyShell(cargo, Base);
            }
            disk.FurnitureBoxDatas.Add(left);
            disk.FurnitureBoxDatas.Add(right);
        }
        writer.Write(-1);
        SplitCart(live.CartData.FurnituresInCarts, disk.CartData.FurnituresInCarts, writer);
        Require(!Contains(disk));
        writer.Write(Fingerprint(disk));
        links = bytes.ToArray();
        return disk;
    }

    private static void RequireEmpty(FurnitureBoxData box)
    {
        Require(!(box.displayData?.DisplaySlots?.Count > 0) && !(box.vendingData?.VendingSlots?.Count > 0) &&
            (box.vendingData?.CollectedMoney ?? 0) == 0 && (box.bucketData?.paintAmount ?? 0) == 0 &&
            string.IsNullOrEmpty(box.categorySignData?.SignName) &&
            !(box.iceCreamStandData?.FlavourData?.Length > 0));
        if (box.iceCreamStandData?.ConeCounts is { } cones)
            for (int i = 0; i < cones.Length; i++) Require(cones[i] == 0);
    }

    private static void Unique(Progression data)
    {
        var used = new HashSet<IntPtr>();
        var uids = new HashSet<int>();
        void Add(BoxData product) => Require(used.Add(product.Pointer) && product.ProductCount >= 0 &&
            uids.Add(product.m_UID));
        void Visit(RackData rack)
        {
            Require(used.Add(rack.Pointer));
            var slots = rack.RackSlots;
            for (int i = 0; i < (slots?.Count ?? 0); i++)
            {
                var slot = slots![i];
                Require(used.Add(slot.Pointer));
                var goods = slot.RackedBoxDatas;
                for (int j = 0; j < (goods?.Count ?? 0); j++) Add(goods![j]);
            }
        }
        for (int i = 0; i < data.RackDatas.Count; i++) Visit(data.RackDatas[i]);
        for (int i = 0; i < data.FurnitureBoxDatas.Count; i++)
        {
            var box = data.FurnitureBoxDatas[i];
            Require(used.Add(box.Pointer));
            if (box.rackData != null) Visit(box.rackData);
        }
        var loose = data.BoxDatas;
        for (int i = 0; i < (loose?.Count ?? 0); i++) Add(loose![i]);
    }

    private (RackData Left, RackData Right) SplitRack(RackData rack, BinaryWriter writer)
    {
        Require(rack.FurnitureID == Xl && rack.RackSlots.Count == slots * 2);
        Vector3 center = rack.Transform.Position;
        Quaternion rotation = rack.Transform.Rotation;
        Require(MathF.Abs(Quaternion.Dot(rotation, rotation) - 1) < .001f);
        Write(writer, center);
        var delta = rotation * half;
        var left = new RackData { FurnitureID = Base, RackSlots = new Slots(),
            Transform = new TransformData(center - delta, rotation) };
        var right = new RackData { FurnitureID = Base, RackSlots = new Slots(),
            Transform = new TransformData(center + delta, rotation) };
        for (int i = 0; i < slots * 2; i++)
        {
            (i < slots ? left : right).RackSlots.Add(rack.RackSlots[i]);
        }
        return (left, right);
    }

    private static RackData EmptyShell(RackData source, int id)
    {
        var shell = source.MemberwiseClone().Cast<RackData>();
        Require(shell.Pointer != source.Pointer && !(shell.RackSlots?.Count > 0));
        shell.FurnitureID = id;
        return shell;
    }

    private FurnitureBoxData Box(FurnitureBoxData source, int id)
    {
        var copy = source.MemberwiseClone().Cast<FurnitureBoxData>();
        Require(copy.Pointer != source.Pointer && copy.Size == size);
        copy.FurnitureID = id;
        return copy;
    }

    internal Progression Join(Progression disk, byte[] links)
    {
        Require(!Contains(disk) && links.Length >= 32);
        Unique(disk);
        var digest = Fingerprint(disk);
        Require(links.AsSpan(links.Length - digest.Length).SequenceEqual(digest));
        using var bytes = new MemoryStream(links, 0, links.Length - digest.Length, false);
        using var reader = new BinaryReader(bytes);
        Require(reader.ReadInt32() == slots && (Read(reader) - half).sqrMagnitude == 0);
        var original = reader.ReadBytes(32);
        var live = Copy(disk);
        int next = reader.ReadInt32();
        for (int i = 0; i < disk.RackDatas.Count; i++)
        {
            if (i != next) { live.RackDatas.Add(disk.RackDatas[i]); continue; }
            Require(i + 1 < disk.RackDatas.Count);
            live.RackDatas.Add(JoinRack(disk.RackDatas[i], disk.RackDatas[i + 1], reader));
            i++;
            next = reader.ReadInt32();
        }
        Require(next == -1);
        next = reader.ReadInt32();
        for (int i = 0; i < disk.FurnitureBoxDatas.Count; i++)
        {
            var left = disk.FurnitureBoxDatas[i];
            if (i != next) { live.FurnitureBoxDatas.Add(left); continue; }
            Require(i + 1 < disk.FurnitureBoxDatas.Count);
            var right = disk.FurnitureBoxDatas[++i];
            Require(left.FurnitureID == Base && right.FurnitureID == Base && right.Size == size);
            RequireEmpty(right);
            var box = Box(left, Xl);
            if (reader.ReadBoolean()) box.rackData = JoinRack(left.rackData, right.rackData, reader);
            else
            {
                Require(!(left.rackData?.RackSlots?.Count > 0) && !(right.rackData?.RackSlots?.Count > 0));
                if (reader.ReadBoolean()) box.rackData = EmptyShell(left.rackData!, Xl);
            }
            live.FurnitureBoxDatas.Add(box);
            next = reader.ReadInt32();
        }
        Require(next == -1);
        JoinCart(disk.CartData.FurnituresInCarts, live.CartData.FurnituresInCarts, reader);
        Require(bytes.Position == bytes.Length && Contains(live) && original.AsSpan().SequenceEqual(Fingerprint(live)));
        return live;
    }

    private RackData JoinRack(RackData left, RackData right, BinaryReader reader)
    {
        Require(left.FurnitureID == Base && right.FurnitureID == Base &&
            left.RackSlots.Count == slots && right.RackSlots.Count == slots);
        var center = Read(reader);
        Quaternion rotation = left.Transform.Rotation;
        var delta = rotation * half;
        Require(((Vector3)left.Transform.Position - (center - delta)).sqrMagnitude < 1e-8f &&
            ((Vector3)right.Transform.Position - (center + delta)).sqrMagnitude < 1e-8f);
        var result = new RackData { FurnitureID = Xl, RackSlots = new Slots(),
            Transform = new TransformData(center, rotation) };
        for (int i = 0; i < slots; i++) result.RackSlots.Add(left.RackSlots[i]);
        for (int i = 0; i < slots; i++) result.RackSlots.Add(right.RackSlots[i]);
        return result;
    }

    private static int Find(Items cart, int id)
    {
        int index = -1;
        for (int i = 0; i < cart.Count; i++)
        {
            if (!HasId(cart[i], id)) continue;
            Require(index == -1);
            index = i;
        }
        return index;
    }

    private static (int Count, bool? Processed, bool Priced) Line(ItemQuantity item, int id, float price)
    {
        bool priced = item.ProductPrice?.Count > 0;
        Require(item.Products.Count == 1 && item.Products[id] > 0 &&
            (!priced || (item.ProductPrice!.Count == 1 && item.ProductPrice[id] == price)));
        var flags = item.ItemProcessData;
        if (flags == null || flags.Count == 0) return (item.Products[id], null, priced);
        Require(flags.Count == 1 && flags.ContainsKey(id));
        return (item.Products[id], flags[id], priced);
    }

    private static ItemQuantity Row(int id, int count, float price, bool? processed, bool priced)
    {
        Require(count > 0);
        var row = new ItemQuantity(id, price) { FirstItemCount = count };
        if (!priced) row.ProductPrice?.Clear();
        if (processed.HasValue) row.SetItemProcessed(id, processed.Value);
        else row.ItemProcessData?.Clear();
        Require(Line(row, id, price) == (count, processed, priced));
        return row;
    }

    private void SplitCart(Items live, Items disk, BinaryWriter writer)
    {
        int xl = Find(live, Xl);
        writer.Write(xl);
        if (xl == -1) { for (int i = 0; i < live.Count; i++) disk.Add(live[i]); return; }
        int normal = Find(live, Base);
        var (count, flag, priced) = Line(live[xl], Xl, cost * 2);
        writer.Write(priced);
        writer.Write(flag.HasValue);
        int amount = checked(count * 2);
        if (normal >= 0)
        {
            var existing = Line(live[normal], Base, cost);
            Require((existing.Processed ?? false) == (flag ?? false));
            flag = existing.Processed;
            priced = existing.Priced;
            amount = checked(amount + existing.Count);
        }
        writer.Write(normal);
        writer.Write(count);
        for (int i = 0; i < live.Count; i++)
        {
            if (i == xl && normal >= 0) continue;
            disk.Add(i == normal || i == xl ? Row(Base, amount, cost, flag, priced) : live[i]);
        }
    }

    private void JoinCart(Items disk, Items live, BinaryReader reader)
    {
        int xl = reader.ReadInt32();
        if (xl == -1) { for (int i = 0; i < disk.Count; i++) live.Add(disk[i]); return; }
        bool xlPrice = reader.ReadBoolean();
        bool xlFlag = reader.ReadBoolean();
        int normal = reader.ReadInt32(), count = reader.ReadInt32();
        int total = checked(disk.Count + (normal == -1 ? 0 : 1));
        Require(xl >= 0 && xl < total && normal >= -1 && normal < total && normal != xl && count > 0);
        int combined = Find(disk, Base);
        Require(combined == (normal == -1 ? xl : normal > xl ? normal - 1 : normal));
        var (amount, flag, priced) = Line(disk[combined], Base, cost);
        int remaining = checked(amount - 2 * count);
        Require(normal == -1 ? remaining == 0 : remaining > 0);
        for (int i = 0; i < total; i++)
        {
            if (i == xl) live.Add(Row(Xl, count, cost * 2, xlFlag ? flag ?? false : null, xlPrice));
            else if (i == normal) live.Add(Row(Base, remaining, cost, flag, priced));
            else live.Add(disk[normal >= 0 && i > xl ? i - 1 : i]);
        }
    }

    internal bool AllowsCart(CartData cart, ItemQuantity? addition)
    {
        var rows = cart.FurnituresInCarts;
        int original = Find(rows, Base), xl = Find(rows, Xl);
        int Count(ItemQuantity row, int id)
        {
            var item = Line(row, id, id == Xl ? cost * 2 : cost);
            Require(item.Processed != true);
            return item.Count;
        }
        long total = original == -1 ? 0 : Count(rows[original], Base);
        if (xl >= 0) total += 2L * Count(rows[xl], Xl);
        if (addition != null)
        {
            int id = addition.FirstItemID;
            Require(id == Base || id == Xl);
            total += (id == Xl ? 2L : 1L) * Count(addition, id);
        }
        return total <= int.MaxValue && float.IsFinite(total * cost);
    }

    private static Vector3 Read(BinaryReader reader) =>
        new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

    private static void Write(BinaryWriter writer, Vector3 point)
    {
        Require(float.IsFinite(point.sqrMagnitude));
        writer.Write(point.x);
        writer.Write(point.y);
        writer.Write(point.z);
    }

    private static void Write(BinaryWriter writer, TransformData? transform)
    {
        writer.Write(transform != null);
        if (transform == null) return;
        Write(writer, (Vector3)transform.Position);
        Quaternion rotation = transform.Rotation;
        Require(float.IsFinite(Quaternion.Dot(rotation, rotation)));
        writer.Write(rotation.x);
        writer.Write(rotation.y);
        writer.Write(rotation.z);
        writer.Write(rotation.w);
    }

    private static void Write(BinaryWriter writer, RackData rack)
    {
        writer.Write(rack.FurnitureID);
        Write(writer, rack.Transform);
        if (rack.RackSlots == null) { writer.Write(-1); return; }
        writer.Write(rack.RackSlots.Count);
        for (int i = 0; i < rack.RackSlots.Count; i++)
        {
            var slot = rack.RackSlots[i];
            writer.Write(slot.ProductID);
            writer.Write(slot.BoxID);
            var boxes = slot.RackedBoxDatas;
            writer.Write(boxes?.Count ?? -1);
            for (int j = 0; j < (boxes?.Count ?? 0); j++)
            {
                var box = boxes![j];
                writer.Write(box.m_UID);
                writer.Write((int)box.Size);
                writer.Write(box.IsOpen);
                writer.Write(box.ProductID);
                writer.Write(box.ProductCount);
                Write(writer, box.Transform);
            }
        }
    }

    // Read the raw UID field. The native UID getter may allocate one on first
    // access. A changed label, quantity, transform, order or box rejects all links.
    internal static byte[] Fingerprint(Progression data)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(data.RackDatas.Count);
        for (int i = 0; i < data.RackDatas.Count; i++) Write(writer, data.RackDatas[i]);
        writer.Write(data.FurnitureBoxDatas.Count);
        for (int i = 0; i < data.FurnitureBoxDatas.Count; i++)
        {
            var box = data.FurnitureBoxDatas[i];
            writer.Write(box.FurnitureID);
            writer.Write((int)box.Size);
            Write(writer, box.Transform);
            writer.Write(box.rackData != null);
            if (box.rackData != null) Write(writer, box.rackData);
        }
        var cart = data.CartData.FurnituresInCarts;
        writer.Write(cart.Count);
        for (int i = 0; i < cart.Count; i++)
        {
            var row = cart[i];
            int id = row.FirstItemID;
            writer.Write(id);
            writer.Write(row.Products[id]);
            bool price = row.ProductPrice?.ContainsKey(id) == true;
            writer.Write(price);
            if (price) writer.Write(row.ProductPrice![id]);
            bool flag = row.ItemProcessData?.ContainsKey(id) == true;
            writer.Write(flag);
            if (flag) writer.Write(row.ItemProcessData![id]);
        }
        return SHA256.HashData(bytes.GetBuffer().AsSpan(0, (int)bytes.Length));
    }
}
