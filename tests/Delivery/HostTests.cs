extern alias unity;

using System;
using System.Collections.Generic;
using System.Linq;
using AllInOne.Mod.Delivery;
using AllInOne.Mod.Network;
using HarmonyLib;
using Photon.Pun;
using unity::UnityEngine;
using unity::UnityEngine.AI;

static class HostTests
{
    delegate void Begin(DeliveryManager manager, CartData cart, ref bool state);
    delegate void Place(NetworkObjectGenerator generator, ref Vector3 point, Quaternion rotation,
        BoxData box, int view, int slot);
    delegate void Purchase(ref ISupplyObserver? state);
    delegate void Reserve(BoxGenerator generator, ProductSO product, ref Vector3 point,
        Quaternion rotation, ref bool state);
    private sealed class Receipt : ISupplyObserver
    {
        public readonly List<string> Events = new();
        public void EnterPurchase() => Events.Add("purchase");
        public void LeavePurchase(bool failed) => Events.Add($"paid:{!failed}");
        public bool EnterDelivery(CartData cart)
        {
            Events.Add($"cart:{cart.ProductInCarts.Single().FirstItemCount}");
            return true;
        }
        public void Spawned(BoxData data, int view, int slot) => Events.Add($"box:{data.UID}:{view}:{slot}");
        public void LeaveDelivery(bool failed) => Events.Add($"received:{!failed}");
        public void Invalidate() => Events.Add("invalid");
    }
    static T Hook<T>(string name) where T : Delegate =>
        AccessTools.Method(typeof(DeliveryController), name).CreateDelegate<T>();

    public static void Run()
    {
        var begin = Hook<Begin>("Begin");
        var place = Hook<Place>("Place");
        var returned = Hook<Action<NetworkObjectGenerator, BoxData, int, int, Box?>>("Spawned");
        var reserve = Hook<Reserve>("ReserveLocal");
        var localReturned = Hook<Action<bool, Box?>>("ReturnedLocal");
        var finish = Hook<Action<bool, Exception?>>("End");
        void end(bool state) => finish(state, null);
        List<string> log = [];
        using var controller = new DeliveryController(() => true, log.Add);
        controller.Update();
        int uid = 1;
        var street = StorageStreet.Instance;
        var catalog = IDManager.Instance;
        var prefab = catalog.Boxes[0].BoxPrefab;
        void Check(bool ok, string test)
        {
            if (!ok) throw new Exception(test + " " + string.Join(" / ", log));
        }

        bool Open(int count, bool mixed = false)
        {
            log.Clear();
            bool state = false;
            var cart = new CartData { ProductInCarts = [new(0, count)] };
            if (mixed) cart.FurnituresInCarts.Add(new(4, 1));
            begin(DeliveryManager.Instance, cart, ref state);
            return state;
        }

        BoxData Spawn(bool expected, int? known = null, int view = -1, int slot = -1,
            BoxSize size = BoxSize.Standard, bool register = true)
        {
            var point = new Vector3(111, 222, 333);
            var box = new BoxData { UID = known ?? uid++, Size = size, ProductID = (int)size };
            place(NetworkObjectGenerator.Instance, ref point, Quaternion.identity, box, view, slot);
            if (!expected)
                Check(box.Transform == null && point.x == 111, "unexpected rewrite");
            else
            {
                Check(box.Transform?.Position.Equals(point) == true && point.x != 111,
                    "missing or inconsistent network position");
                var shape = catalog.Boxes.Single(entry => entry.BoxSize == size).BoxPrefab;
                var bounds = new Bounds(point + (shape.Component?.center ?? shape.LocalBounds.center),
                    shape.Component?.size ?? shape.LocalBounds.size);
                Check(street.IsWithinRestockableArea(bounds.min) &&
                    street.IsWithinRestockableArea(bounds.max) &&
                    street.Stock.All(old => !bounds.Intersects(old.Bounds)), "outside or overlapping");
                Check(Math.Abs(bounds.min.y - .02f) < .001f, "box did not land on ground");
                var live = new Box { Data = box, Bounds = bounds };
                live.transform.position = point;
                returned(NetworkObjectGenerator.Instance, box, view, slot, live);
                if (register) street.Stock.Add(live);
                InventoryManager.Instance.Boxes.Add(box);
            }
            return box;
        }

        void Receive(int count)
        {
            var state = Open(count);
            for (int i = 0; i < count; ++i) Spawn(true);
            end(state);
            Check(log.Single().Contains($"Assigned {count} "), "wrong batch accounting");
        }

        void EmptyStreet()
        {
            controller.Update();
            street.Stock.Clear();
            InventoryManager.Instance.Boxes.Clear();
        }

        void Reject(string reason, bool mixed = false)
        {
            var state = Open(1, mixed);
            Spawn(false);
            end(state);
            Check(log.Single().Contains(reason), "expected distinct rejection " + reason);
            if (reason.EndsWith('='))
                Check(!log.Single().Contains(reason + "0"), "missing rejection count " + reason);
        }

        var enter = Hook<Purchase>("EnterPurchase");
        var leave = Hook<Action<ISupplyObserver?, Exception?>>("LeavePurchase");
        var receipt = new Receipt();
        controller.Observer = receipt;
        ISupplyObserver? checkout = null;
        enter(ref checkout);
        bool manual = Open(1, mixed: true); // No mod placement plan.
        var delivered = Spawn(false);
        Check(receipt.Events.SequenceEqual(["purchase", "cart:1"]), "spawn prefix proved receipt");
        returned(NetworkObjectGenerator.Instance, delivered, -1, -1, new Box { Data = delivered });
        end(manual);
        leave(checkout, null);
        Check(receipt.Events.SequenceEqual(["purchase", "cart:1", $"box:{delivered.UID}:-1:-1",
            "received:True", "paid:True"]), "actual returned box missing when street plan declined");
        receipt.Events.Clear();
        checkout = null;
        enter(ref checkout);
        manual = Open(2, mixed: true);
        returned(NetworkObjectGenerator.Instance, delivered, -1, -1, null);
        returned(NetworkObjectGenerator.Instance, delivered, -1, -1, new Box { Data = new() { UID = 2000 } });
        var failure = new InvalidOperationException();
        finish(manual, failure);
        leave(checkout, failure);
        Check(receipt.Events.SequenceEqual(["purchase", "cart:2", "invalid", "invalid",
            "received:False", "paid:False"]), "missing box, UID substitution or exception accepted");
        receipt.Events.Clear();
        checkout = null;
        PhotonNetwork.IsMasterClient = false;
        enter(ref checkout);
        Check(!Open(1) && checkout == null && receipt.Events.Count == 0, "client opened checkout scope");
        PhotonNetwork.IsMasterClient = true;
        controller.Observer = null;
        Console.WriteLine("PASS host-only checkout, returned UID independent of placement, mismatch and failed calls");

        void Extend(int count)
        {
            street.Stock[0].Data.ProductCount = 3;
            var saved = street.Stock.Select(b => (b.Bounds, b.Data.UID, b.Data.ProductCount)).ToArray();
            Receive(count);
            Check(saved.SequenceEqual(street.Stock.Take(saved.Length).Select(b =>
                    (b.Bounds, b.Data.UID, b.Data.ProductCount))) &&
                street.Stock.Select(b => b.Data.UID).Distinct().Count() == saved.Length + count,
                "extension changed old stock or lost fresh boxes");
        }
        street.m_RestockableArea = (10, 6);
        foreach (int first in new[] { 1, 2, 10, 49 })
        {
            EmptyStreet();
            Receive(first);
            Extend(52 - first);
        }
        Console.WriteLine("PASS 10x6 full rows after 1+51, 2+50, 10+42 and 49+3 with unchanged marker");

        var original = street.m_RestockableArea;
        Check(controller.Area == null, "expanded an ordinary fit");
        bool untouched = Open(1);
        Check(street.m_RestockableArea == original && controller.Area == null, "wrote during planning");
        Spawn(false, known: street.Stock[0].Data.UID);
        end(untouched);
        Physics.Floor = p => Math.Abs(p.x) < 5 && Math.Abs(p.z) < 3 ? 0 : null;
        Reject("floor=");
        Physics.Floor = _ => 0;
        NavMesh.Route = (_, _) => false;
        Reject("route=");
        NavMesh.Route = (_, _) => true;
        Physics.Blocked = _ => true;
        Reject("blocked=");
        Physics.Blocked = _ => false;
        Check(street.Stock.Count == 52 && controller.Area == null && street.m_RestockableArea == original,
            "failed expansion changed street");
        foreach (bool error in new[] { false, true })
        {
            street.Predicate = p =>
            {
                if (error && street.m_RestockableArea != original) throw new InvalidOperationException();
                return Math.Abs(p.x) < 5 && Math.Abs(p.z) < 3;
            };
            bool rollback = Open(1);
            Spawn(false);
            end(rollback);
            Check(street.m_RestockableArea == original && controller.Area == null,
                "unverified write did not roll back");
        }
        street.Predicate = null;
        Console.WriteLine("PASS 52 occupied, no early writes on replay, void, blocked route, wall or failed native recheck");
        Physics.Floor = p => Math.Abs(p.x) <= 18 && Math.Abs(p.z) <= 18 ? 0 : null;
        foreach (int corner in new[] { -101, 101 })
            InventoryManager.Instance.Boxes.Add(new BoxData
            {
                UID = uid++, Transform = new(new Vector3(corner, .22f, corner), Quaternion.identity)
            });
        Extend(1);
        Physics.Floor = _ => 0;
        var after = controller.Area;
        var last = street.Stock.Last().Bounds;
        Check(street.Stock.Count == 53 && after != null && after.Value.Contains(new(-5, -3, 10, 6)) &&
            (Math.Abs(last.center.x) > 5 || Math.Abs(last.center.z) > 3) && controller.AreaReady,
            "52+1 outside the original boundary");
        Extend(97);
        Check(street.Stock.Count == 150 && controller.Area!.Value.Contains(after!.Value), "53+97");
        Console.WriteLine("PASS 10x6 52+1+97 = 150 with previous UIDs, quantities, positions and paths intact");
        EmptyStreet();
        controller.ResetArea();
        Check(street.m_RestockableArea == original && controller.Area == null, "reset changed original area");
        Receive(49);
        Extend(50);
        Extend(51);
        Check(street.Stock.Count == 150, "49+50+51");
        EmptyStreet();
        controller.ResetArea();
        Receive(150);
        Check(street.Stock.Count == 150 && controller.AreaReady, "one large load");
        EmptyStreet();
        controller.ResetArea();
        Receive(52);
        bool partial = Open(51);
        for (int i = 0; i < 25; ++i) Spawn(true);
        finish(partial, new InvalidOperationException());
        Check(street.Stock.Count == 77 && controller.Area != null && controller.AreaReady &&
            log.Single().Contains("25/51"), "lost the expanded street after an interruption");
        Extend(26);
        Check(street.Stock.Count == 103, "failed to receive remainder");
        EmptyStreet();
        controller.ResetArea();
        Console.WriteLine("PASS 10x6 49+50+51, 150 in one load, and 52+25/51 followed by the remaining 26");

        PhotonNetwork.IsMasterClient = false;
        controller.Update();
        StorageStreet.HasInstance = false;
        Check(!controller.ApplyArea(after) && controller.Area == null, "guest accepted unloaded street");
        StorageStreet.HasInstance = true;
        Check(controller.ApplyArea(after) && controller.ApplyArea(after) && controller.AreaReady &&
            street.IsWithinRestockableArea(last.center), "late guest missed outer edge");
        Check(!controller.ApplyArea(null) && !controller.ApplyArea(new(-5, -3, 10, 6)) &&
            controller.Area == after, "guest shrank a live area");
        street.m_RestockableArea = original;
        Check(!controller.AreaReady, "reopened street incorrectly ready");
        controller.Update();
        Check(!controller.AreaReady && street.m_RestockableArea == original, "unverified shop inherited an area");
        Check(controller.ApplyArea(after) && controller.AreaReady && street.IsWithinRestockableArea(last.center),
            "lost area on confirmed reopening");
        ++PhotonNetwork.CurrentRoom!.Pointer;
        controller.Update();
        Check(street.m_RestockableArea == original && controller.Area == null, "area crossed rooms");
        PhotonNetwork.IsMasterClient = true;
        controller.Update();
        Check(controller.ApplyArea(after) && controller.AreaReady, "host restore");
        controller.ResetArea();
        Console.WriteLine("PASS guest reapply, late street, reopening, monotonic boundary, room reset and host restore");

        Receive(49);
        bool waiting = Open(2);
        var late = new List<Box>();
        for (int i = 0; i < 2; ++i)
        {
            var box = new BoxData { UID = uid++ };
            Vector3 point = default;
            place(NetworkObjectGenerator.Instance, ref point, Quaternion.identity, box, -1, -1);
            Check(DeliveryController.CorrectStreetCount(49) == 49 + i, "prefix counted an in-transit box");
            var live = new Box { Data = box, Bounds = new Bounds(point, prefab.LocalBounds.size) };
            live.transform.position = point;
            late.Add(live);
            returned(NetworkObjectGenerator.Instance, box, -1, -1, live);
        }
        end(waiting);
        Check(DeliveryController.CorrectStreetCount(49) == 51, "49+2 before street subscription");
        late[0].transform.position += new Vector3(.2f, 0, 0);
        late[1].Data.ProductCount = 4;
        System.Threading.Thread.Sleep(2050);
        controller.Update();
        Check(DeliveryController.CorrectStreetCount(49) == 51, "long frame, sorting or partial removal lost stock");
        street.Stock.Add(late[0]);
        Check(DeliveryController.CorrectStreetCount(50) == 51, "partial registration duplicated a UID");
        late[1].IsBoxOccupied = true;
        Check(DeliveryController.CorrectStreetCount(50) == 50, "carried box still counted");
        late[1].IsBoxOccupied = false;
        Check(DeliveryController.CorrectStreetCount(50) == 50, "picked-up UID reappeared");
        street.Stock.Add(late[1]);
        Check(DeliveryController.CorrectStreetCount(51) == 51, "late registration doubled stock");
        EmptyStreet();
        Console.WriteLine("PASS 49+2 during network registration, prefix not counted, carried and late UIDs counted once");

        Receive(49);
        waiting = Open(2, mixed: true);
        void OriginalSpawn(int id, int view, float x)
        {
            var pos = new Vector3(x, .22f, 0);
            var data = new BoxData { UID = id, Transform = new(pos, Quaternion.identity) };
            var before = data.Transform;
            var live = new Box { Data = data, Bounds = new Bounds(pos, prefab.LocalBounds.size) };
            live.transform.position = pos;
            place(NetworkObjectGenerator.Instance, ref pos, Quaternion.identity, data, view, -1);
            Check(data.Transform == before && pos.x == x, "mixed cart was repositioned");
            returned(NetworkObjectGenerator.Instance, data, view, -1, live);
        }
        OriginalSpawn(street.Stock[0].Data.UID, -1, .1f);
        OriginalSpawn(uid++, 42, .2f);
        Check(DeliveryController.CorrectStreetCount(49) == 49, "counted a restored or existing mixed item");
        OriginalSpawn(uid++, -1, .3f);
        OriginalSpawn(uid++, -1, .4f);
        end(waiting);
        Check(DeliveryController.CorrectStreetCount(49) == 51, "missed original placements before subscription");
        controller.ResetArea();
        EmptyStreet();
        Console.WriteLine("PASS mixed cart counts fresh unregistered products without moving boxes or counting restoration");

        waiting = Open(1);
        var delayedData = new BoxData { UID = uid++ };
        var delayedPoint = default(Vector3);
        place(NetworkObjectGenerator.Instance, ref delayedPoint, Quaternion.identity, delayedData, -1, -1);
        var delayedBox = new Box { Data = delayedData, Bounds = new Bounds(delayedPoint, prefab.LocalBounds.size) };
        delayedBox.transform.position = delayedPoint;
        StorageStreet.HasInstance = false;
        returned(NetworkObjectGenerator.Instance, delayedData, -1, -1, delayedBox);
        end(waiting);
        Check(DeliveryController.CorrectStreetCount(0) == null, "count claimed while street unavailable");
        StorageStreet.HasInstance = true;
        Check(DeliveryController.CorrectStreetCount(0) == 1, "lost pending box across singleton pause");
        street.Stock.Add(delayedBox);
        controller.Update();
        Check(DeliveryController.CorrectStreetCount(1) == 1, "temporary outage permanently blocked deliveries");
        Extend(1);
        EmptyStreet();
        Console.WriteLine("PASS street temporarily unavailable between native prefix and postfix recovers without overflow");

        var marker = DeliveryManager.Instance.m_DeliveryPosition;
        var previousShape = prefab.LocalBounds;
        prefab.LocalBounds = new Bounds(new Vector3(.39f, 0, -.1f), previousShape.size);
        street.transform.QuarterTurn = true;
        street.transform.lossyScale = new Vector3(1.5f, 1, .75f);
        street.Center = new Vector3(3, 0, 2);
        street.m_RestockableArea = new Rect(1, -5, 4, 5);
        marker.position = street.transform.TransformPoint(new Vector3(3, 0, -2.5f));
        Receive(53);
        Check(controller.Area != null && street.Stock.All(b =>
            street.IsWithinRestockableArea(b.transform.position) &&
            street.IsWithinRestockableArea(b.Bounds.center)), "turned street missed an offset pivot");
        EmptyStreet();
        controller.ResetArea();
        Check(street.m_RestockableArea == new Rect(1, -5, 4, 5), "changed original local rectangle");
        street.transform.QuarterTurn = false;
        street.transform.lossyScale = new Vector3(1, 1, 1);
        street.Center = marker.position = default;
        street.m_RestockableArea = original;
        prefab.LocalBounds = previousShape;
        Console.WriteLine("PASS translated, scaled and rotated local Rect with an offset collider and pivot");
        foreach (float z in new[] { .4f, .1f, .2f, .25f, .3f, .5f, .6f, .7f, .808f, -.808f, .9f, 1f })
        foreach (int first in new[] { 1, 2, 10, 49, 50 })
        {
            EmptyStreet();
            marker.position = new Vector3(0, 0, z);
            Receive(first);
            Extend(52 - first);
        }
        street.Center = new Vector3(12, 0, -7);
        foreach (int first in new[] { 1, 2, 10, 49 })
        {
            EmptyStreet();
            marker.position = street.Center + new Vector3(-.35f, 0, .808f);
            Receive(first);
            marker.position = street.Center;
            Extend(52 - first);
        }
        street.Center = marker.position = default;
        Console.WriteLine("PASS 10x6 partial loads retain all 52 places across marker shifts and a translated lot");

        street.m_RestockableArea = (20, 20);
        EmptyStreet();
        // The stale mesh says both sides are reachable. Only a search
        // shifted left keeps the entire batch on the side with the post.
        var divider = new Bounds(new Vector3(2, 1, 0), new Vector3(.2f, 2, 100));
        Physics.Blocked = b => divider.Intersects(b);
        Receive(51);
        Check(street.Stock.All(b => b.Bounds.max.x < divider.min.x) &&
            street.Stock.Any(b => b.Bounds.min.x < -5), "failed to relocate an inaccessible empty-lot layout");
        Physics.Blocked = _ => false;
        Console.WriteLine("PASS empty-lot survey shifts 51 away from a physical divider");

        foreach (var (first, next) in new[] { (49, 80), (50, 100) })
        {
            EmptyStreet();
            Receive(first);
            Extend(next);

            // A saved centered grid from before the half-row adjustment.
            EmptyStreet();
            void Restore(int col, int row)
            {
                var point = new Vector3(col * .717f, .22f, row * 1.617f);
                var saved = new BoxData { UID = uid++, Transform = new(point, Quaternion.identity) };
                street.Stock.Add(new Box { Data = saved, Bounds = new(point, prefab.LocalBounds.size) });
                InventoryManager.Instance.Boxes.Add(saved);
            }
            for (int col = -3; col <= 3; ++col)
            for (int row = -3; row <= 3; ++row)
                Restore(col, row);
            if (first == 50) Restore(4, 0);
            Extend(next);
        }
        Console.WriteLine("PASS 20x20 accessible extensions 49+80 and 50+100 with old stock intact");

        EmptyStreet();
        Receive(17);
        bool interrupted = Open(51);
        for (int i = 0; i < 20; ++i) Spawn(true);
        Spawn(false, known: street.Stock.Last().Data.UID);
        for (int i = 0; i < 30; ++i) Spawn(false);
        end(interrupted);
        Check(log.Single().Contains("Unrecognized") && street.Stock.Count == 37, "replayed partial order");
        interrupted = Open(51);
        for (int i = 0; i < 25; ++i) Spawn(true);
        PhotonNetwork.MasterClient = new(2);
        PhotonNetwork.IsMasterClient = false;
        for (int i = 0; i < 26; ++i) Spawn(false);
        end(interrupted);
        Check(log.Single().Contains("authority") && street.Stock.Count == 62, "stale partial order");
        controller.Update();
        Check(!Open(51), "client started a plan");
        ++PhotonNetwork.CurrentRoom!.Pointer;
        PhotonNetwork.MasterClient = new(1);
        PhotonNetwork.IsMasterClient = true;
        Check(!Open(51), "stale session after reconnect");
        controller.Update();
        Extend(51);
        Console.WriteLine("PASS 62+51 after replay, master change and rejoin");

        EmptyStreet();
        street.m_RestockableArea = (10, 6);
        var gate = new Bounds(new Vector3(0, 1, 6), new Vector3(4, 2, .2f));
        var surround = new[] {
            new Bounds(new Vector3(0, 1, 10), new Vector3(4, 2, .2f)),
            new Bounds(new Vector3(-2, 1, 8), new Vector3(.2f, 2, 4)),
            new Bounds(new Vector3(2, 1, 8), new Vector3(.2f, 2, 4))
        };
        void RejectBlockedPost()
        {
            bool closed = Open(51);
            for (int i = 0; i < 51; ++i) Spawn(false);
            end(closed);
            Check(log.Single().Contains("cutOff=") && !log.Single().Contains("cutOff=0") &&
                street.Stock.Count == 0, "walked through a wall on a stale NavMesh");
        }
        var wall = new Bounds(gate.center, new Vector3(50, 2, .2f));
        Physics.Blocked = b => wall.Intersects(b);
        RejectBlockedPost();
        Physics.Blocked = b => gate.Intersects(b) || surround.Any(w => w.Intersects(b));
        RejectBlockedPost();
        Physics.Blocked = b => surround.Any(w => w.Intersects(b));
        NavMesh.Corners = (from, to) => from.z == 8 ? [from, new Vector3(0, 0, 5), to] : [from, to];
        Receive(51);
        Console.WriteLine("PASS physical walls block direct and alternate paths, open gate admits 51");

        EmptyStreet();
        street.m_RestockableArea = (.8f, .8f);
        NavMesh.Route = (from, to) => from.z == 8 && to.z > 0;
        // The last corner is within the tolerated 10 cm of the approach.
        // Only the short remaining step brushes the edge of this post.
        NavMesh.Corners = (from, to) => [from, to + new Vector3(.09f, 0, 0)];
        var obstacle = new Bounds(new Vector3(-.42f, 1, .81f), new Vector3(.02f, 2, .05f));
        Physics.Blocked = b => obstacle.Intersects(b);
        Physics.Floor = p => Math.Abs(p.x) <= .4f && Math.Abs(p.z) <= .9f ? 0 : null;
        Reject("cutOff=");
        Physics.Floor = _ => 0;
        Physics.Blocked = _ => false;
        Receive(1);
        EmptyStreet();
        // A diagonal route can pass a wall inside its bounding rectangle.
        obstacle = new Bounds(new Vector3(.3f, 1, 5), new Vector3(.2f, 2, .2f));
        Physics.Blocked = b => obstacle.Intersects(b);
        NavMesh.Corners = (from, to) => [from, new Vector3(3, 0, 4), to];
        Receive(1);
        NavMesh.Route = (_, _) => true;
        Physics.Blocked = _ => false;
        NavMesh.Corners = (from, to) => [from, to];
        Console.WriteLine("PASS final step checks body clearance and diagonal detour avoids an obstacle");

        street.m_RestockableArea = (10, 6);
        foreach (var z in new[] { 0, .4f, -.4f })
        foreach (int count in new[] { 49, 50, 51, 52 })
        {
            EmptyStreet();
            DeliveryManager.Instance.m_DeliveryPosition.position = new Vector3(0, 0, z);
            Receive(count);
            var saved = street.Stock.Select(b => (b.Bounds, b.Data.UID)).ToArray();
            if (count == 49) Receive(2);
            if (count == 50) Receive(1);
            if (count < 52) Receive(1);
            Check(street.Stock.Count == 52 &&
                saved.SequenceEqual(street.Stock.Take(count).Select(b => (b.Bounds, b.Data.UID))),
                "offset marker lost an earlier box or a usable cell");
        }
        Console.WriteLine("PASS 10x6 lot, Z=0/+0.4/-0.4, 49 through 52 including 49+2 and 50+1+1");

        EmptyStreet();
        DeliveryManager.Instance.m_DeliveryPosition.position = new Vector3(.35f, 0, .4f);
        Receive(52);
        EmptyStreet();
        DeliveryManager.Instance.m_DeliveryPosition.position = default;
        InventoryManager.Instance.Boxes.Add(new BoxData { UID = uid++,
            Transform = new TransformData(new Vector3(0, 4, 0), Quaternion.identity) });
        Receive(52);
        EmptyStreet();
        EmployeeManager.HasInstance = false;
        Receive(3);
        Check(street.Stock.All(b => Math.Abs(b.Bounds.center.x) > .8f ||
            Math.Abs(b.Bounds.center.z) > .8f), "blocked fallback route origin");
        EmployeeManager.HasInstance = true;
        Console.WriteLine("PASS two-axis marker, different floor and missing restocker post");

        EmptyStreet();
        Receive(1);
        var pending = street.Stock.Single();
        controller.Update(); // Registration was already observed for this UID.
        street.Stock.Clear(); // The UID and spawn transform arrive before street registration.
        Receive(1);
        Check(!pending.Bounds.Intersects(street.Stock.Single().Bounds) &&
            InventoryManager.Instance.Boxes.Count == 2, "reused a pending inventory position");
        pending.Data.Transform = new TransformData(new Vector3(float.NaN, 0, 0), Quaternion.identity);
        Reject("Invalid pending");
        street.Stock.Add(pending); // Live geometry takes precedence over obsolete inventory transforms.
        Receive(1);
        Console.WriteLine("PASS pending inventory bounds, invalid pose and live street precedence");

        EmptyStreet();
        street.m_RestockableArea = (.9f, 8);
        Physics.Floor = p => Math.Abs(p.x) <= .45f && Math.Abs(p.z) <= 4 ? 0 : null;
        var sideWall = new Bounds(new Vector3(.55f, 1, 0), new Vector3(.2f, 2, 8));
        var otherWall = new Bounds(new Vector3(-.55f, 1, 0), new Vector3(.2f, 2, 8));
        var endWall = new Bounds(new Vector3(0, 1, -4.1f), new Vector3(1.1f, 2, .2f));
        Physics.Blocked = b => sideWall.Intersects(b) || otherWall.Intersects(b) || endWall.Intersects(b);
        NavMesh.Route = (from, to) => from.z >= 4 && Math.Abs(to.x) < .05f;
        bool trapped = Open(3);
        for (int i = 0; i < 3; ++i) Spawn(false);
        end(trapped);
        Check(log.Single().Contains("cutOff=") && !log.Single().Contains("cutOff=0") &&
            street.Stock.Count == 0, "batch sealed the only entrance");
        Receive(1);
        Reject("cutOff=");
        EmptyStreet();
        Physics.Floor = _ => 0;
        void RejectSideRoute(string test)
        {
            // Preserve open side aisles while ruling out a second landing
            // strip beyond the narrow lot.
            var obstruction = Physics.Blocked;
            Physics.Blocked = b => obstruction(b) || b.size.y < .5f &&
                (Math.Abs(b.center.x) + b.extents.x > .45f || Math.Abs(b.center.z) + b.extents.z > 4);
            bool rejected = Open(3);
            for (int i = 0; i < 3; ++i) Spawn(false);
            end(rejected);
            Physics.Blocked = obstruction;
            Check(log.Single().Contains("cutOff=") && !log.Single().Contains("cutOff=0") &&
                street.Stock.Count == 0, test);
        }
        var agent = catalog.m_Restockers[0].RestockerPrefab.m_NavmeshAgent;
        NavMesh.Areas = agent.areaMask = 7;
        Physics.Blocked = _ => false;
        // The post can reach either side of the lot. Neither leg of the
        // alternate route may cross a gap or leave the inspected corridor.
        NavMesh.Route = (from, to) => from.z == 8 || from.x == to.x;
        RejectSideRoute("partial cross-row path accepted");
        NavMesh.Route = (from, to) => from.z == 8 || from.x != to.x;
        RejectSideRoute("partial path along a row accepted");
        NavMesh.Route = (_, _) => true;
        NavMesh.Corners = (from, to) => from.z == 8 ? [from, to] : [from, from + Vector3.forward, to];
        RejectSideRoute("side path left the inspected corridor");
        NavMesh.Corners = (from, to) => from.z == 8 ? [from, to] : [from + Vector3.up * .05f, to];
        RejectSideRoute("side path started past a gap");
        NavMesh.Corners = (from, to) => from.z == 8 ? [from, to] : [from, to + Vector3.up * .05f];
        RejectSideRoute("side path ended before the target");
        NavMesh.Corners = (from, to) => from.z == 8 ? [from, to] : [];
        RejectSideRoute("missing side path accepted");
        NavMesh.Corners = (from, to) => [from, to];
        Physics.Blocked = b => b.size.x > 1f;
        RejectSideRoute("side path crossed a physical obstacle");
        Physics.Blocked = _ => false;
        Physics.Floor = _ => 0;
        Receive(3);
        Console.WriteLine("PASS single-entry batches, prior access, both side legs, corners, endpoints and clearance");

        EmptyStreet();
        street.m_RestockableArea = (20, 20);
        Receive(50);
        var old = street.Stock.Select(b => (b.Bounds, b.Data.UID)).ToArray();
        street.Stock[0].Data.ProductCount = 3;
        Receive(1);
        Receive(1);
        Check(street.Stock.Count == 52 && street.Stock[0].Data.ProductCount == 3 &&
            old.SequenceEqual(street.Stock.Take(50).Select(b => (b.Bounds, b.Data.UID))), "old load changed");
        Console.WriteLine("PASS host 50+1+1 network positions and partially filled previous load");

        EmptyStreet();
        Receive(49);
        Receive(2);
        var large = new Box { LocalBounds = new Bounds(default, new Vector3(.85f, .7f, .6f)) };
        catalog.Boxes.Add(new BoxSO { BoxSize = BoxSize.Large, BoxPrefab = large });
        var lanes = street.Stock.SelectMany(b => new[] { -1, 1 }.Select(d =>
            new Bounds(b.Bounds.center + Vector3.forward * (d * (b.Bounds.extents.z + .45f)),
                new Vector3(.7f, 2, .9f)))).ToArray();
        bool state = false;
        log.Clear();
        begin(DeliveryManager.Instance, new CartData { ProductInCarts = [new(0, 2), new(1, 2)] }, ref state);
        for (int i = 0; i < 2; ++i) { Spawn(true, size: BoxSize.Large); Spawn(true); }
        end(state);
        Check(log.Single().Contains("Assigned 4 ") && street.Stock.Count == 55 &&
            street.Stock.Skip(51).All(box => lanes.All(lane => !box.Bounds.Intersects(lane))),
            "new sizes blocked old aisles");
        catalog.Boxes.RemoveAt(1);
        Console.WriteLine("PASS host 49+2 then different sizes preserve both approaches to earlier loads");

        EmptyStreet();
        // The catalog points to a template whose runtime fields are initialized in Awake.
        prefab.Size = BoxSize.Large;
        prefab.LocalBounds = default;
        prefab.Component = new BoxCollider(prefab.transform) { size = new Vector3(.45f, .4f, .45f) };
        Receive(1);
        prefab.Size = BoxSize.Standard;
        prefab.LocalBounds = new Bounds(default, prefab.Component.size);
        EmptyStreet();
        street.m_RestockableArea = (.8f, .8f);
        DeliveryManager.Instance.m_DeliveryPosition.position = new Vector3(.36f, 0, 0);
        Receive(1);
        // The only supporting slab ends at the old boundary. A wider
        // virtual survey must not turn a previously impossible order into
        // drops into empty space.
        Physics.Floor = p => Math.Abs(p.x) <= .4f && Math.Abs(p.z) <= .9f ? 0 : null;
        Reject("blocked=");
        EmptyStreet();
        DeliveryManager.Instance.m_DeliveryPosition.position = default;
        state = Open(2);
        Spawn(false);
        Spawn(false);
        end(state);
        Check(log.Single().Contains("best=1/2"), "layout leaked a partial plan");
        Physics.Floor = _ => 0;
        NavMesh.Areas = agent.areaMask = 0;
        Reject("No walkable areas");
        NavMesh.Areas = agent.areaMask = 7;
        NavMesh.Elevation = .16f;
        NavMesh.Route = (from, to) => from.z == 8 && to.z < 0;
        NavMesh.Corners = (from, to) => [from, new Vector3(1, from.y, 1), new Vector3(1, to.y, to.z), to];
        Receive(1);
        NavMesh.Corners = (from, to) => [from, to];
        Console.WriteLine("PASS catalog collider, offset grid, restocker areas, raised mesh and reverse aisle");
        EmptyStreet();
        NavMesh.Route = (_, _) => false;
        Reject("route=");
        NavMesh.Route = (_, _) => true;
        NavMesh.Drift = .16f;
        Reject("route=");
        NavMesh.Drift = 0;
        Physics.Floor = _ => null;
        Reject("floor=");
        Physics.Floor = p => Math.Abs(p.x) > .4f || Math.Abs(p.z) > .9f ? null : p.x > .3f ? .06f : 0;
        Reject("floor=");
        Physics.Floor = _ => 0;
        Physics.Blocked = _ => true;
        Reject("blocked=");
        Physics.Blocked = _ => false;
        Reject("Mixed", mixed: true);
        catalog.Boxes.Add(new());
        Reject("Ambiguous");
        catalog.Boxes.RemoveAt(1);
        street.m_RestockableArea = (20, 20);
        state = Open(4097);
        Spawn(false);
        end(state);
        Check(log.Single().Contains("budget"), "missing planning bound");
        Console.WriteLine("PASS route, floor, step, obstacle, mixed cart, ambiguous catalog and work budget");

        state = Open(2);
        Spawn(false, view: 8);
        Spawn(false, slot: 1);
        Spawn(true);
        end(state);
        Check(log.Single().Contains("1/2"), "partial delivery");
        Spawn(false);
        state = Open(1);
        Spawn(false, known: street.Stock.Single().Data.UID);
        end(state);
        Check(log.Single().Contains("Unrecognized"), "replayed UID");
        state = Open(1);
        bool nested = Open(1);
        Spawn(false);
        end(nested);
        Spawn(false);
        end(state);
        Check(!nested && log.Single().Contains("Nested"), "nested delivery stole the outer plan");
        state = Open(2);
        Spawn(true);
        ++PhotonNetwork.CurrentRoom!.Pointer;
        Spawn(false);
        end(state);
        Check(log.Single().Contains("authority"), "stale room");
        PhotonNetwork.IsMasterClient = false;
        controller.Update();
        state = Open(1);
        Spawn(false);
        end(state);
        Check(!state && log.Count == 0, "client opened a plan");
        PhotonNetwork.OfflineMode = true;
        controller.Update();
        Receive(1);
        Console.WriteLine("PASS partial batch, restoration, replay, room change, client and offline recovery");
        PhotonNetwork.InRoom = PhotonNetwork.OfflineMode = false;
        PhotonNetwork.CurrentRoom = null;
        long generation = 1;
        PhotonAuthority.NativeGeneration = () => generation;
        controller.Update();
        NetworkObjectGenerator.HasInstance = false;
        BoxGenerator.HasInstance = false;
        controller.Observer = receipt;
        receipt.Events.Clear();
        checkout = null;
        enter(ref checkout);
        state = Open(1);
        Check(state && checkout == receipt, "native checkout skipped without generator");
        end(state);
        leave(checkout, null);
        Check(log.Single().Contains("No box generator") &&
            receipt.Events.SequenceEqual(["purchase", "cart:1", "received:True", "paid:True"]),
            "native delivery skipped observer or claimed a spawn without a returned UID");
        controller.Observer = null;
        BoxGenerator.HasInstance = true;
        Console.WriteLine("PASS native checkout without either generator preserves observer scope and reports no spawn");

        EmptyStreet();
        NavMesh.Elevation = 0;
        street.m_RestockableArea = (10, 6);
        Box LocalSpawn(int id, bool nestedNetwork = false)
        {
            bool reserved = false;
            var point = new Vector3(111, 222, 333);
            reserve(BoxGenerator.Instance, catalog.ProductSO(0), ref point, Quaternion.identity, ref reserved);
            Check(reserved && point.x != 111 && street.IsWithinRestockableArea(point), "bad native reservation");
            var data = new BoxData { UID = id, Transform = new TransformData(point, Quaternion.identity) };
            var live = new Box { Data = data, Bounds = new Bounds(point, prefab.LocalBounds.size) };
            live.transform.position = point;
            if (nestedNetwork)
            {
                var delegated = point;
                place(NetworkObjectGenerator.Instance, ref delegated, Quaternion.identity, data, -1, -1);
                returned(NetworkObjectGenerator.Instance, data, -1, -1, live);
                Check(delegated.Equals(point), "nested request repositioned the local reservation");
            }
            localReturned(reserved, live);
            return live;
        }
        state = Open(52);
        for (int i = 0; i < 52; ++i) street.Stock.Add(LocalSpawn(uid++));
        end(state);
        Check(controller.Area == null && DeliveryController.CorrectStreetCount(52) == 52, "local registration");
        controller.Observer = receipt;
        receipt.Events.Clear();
        state = Open(1);
        var solitary = LocalSpawn(uid++, nestedNetwork: true);
        end(state);
        Check(controller.Area != null && controller.AreaReady &&
            DeliveryController.CorrectStreetCount(52) == 53 &&
            receipt.Events.SequenceEqual(["cart:1", $"box:{solitary.Data.UID}:-1:-1", "received:True"]),
            "native 52+1 or nested receipt");
        solitary.Racked = true;
        Check(DeliveryController.CorrectStreetCount(52) == 52, "racked native UID was retained");
        receipt.Events.Clear();
        state = Open(1);
        LocalSpawn(street.Stock[0].Data.UID);
        end(state);
        Check(receipt.Events.Contains("invalid") && DeliveryController.CorrectStreetCount(52) == 52,
            "replayed native UID");
        receipt.Events.Clear();
        state = Open(2);
        bool reservedLocal = false;
        var localPoint = default(Vector3);
        reserve(BoxGenerator.Instance, catalog.ProductSO(0), ref localPoint, Quaternion.identity, ref reservedLocal);
        Hook<Action<bool, Exception?>>("LocalFailed")(reservedLocal, new Exception());
        reservedLocal = false;
        reserve(BoxGenerator.Instance, catalog.ProductSO(0), ref localPoint, Quaternion.identity, ref reservedLocal);
        end(state);
        Check(!reservedLocal && receipt.Events.Contains("invalid") && controller.AreaReady,
            "local exception left a reservation open");
        Console.WriteLine("PASS native 52+1 without network generator, single nested receipt, racking, replay, exception");
        controller.Observer = null;
        controller.ResetArea();
        EmptyStreet();
        NetworkObjectGenerator.HasInstance = true;
        Receive(1);
        state = Open(2);
        Spawn(true);
        ++generation;
        Spawn(false);
        end(state);
        Check(log.Single().Contains("authority"), "delivery crossed native loads");
        controller.Update();
        Receive(1);
        PhotonAuthority.NativeGeneration = null;
        Check(!Open(1), "delivery opened after solo exit");
        Console.WriteLine("PASS native delivery without a room, new load aborts old plan, exit before next frame");
    }
}
