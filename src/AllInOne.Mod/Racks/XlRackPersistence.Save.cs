extern alias unity;

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using AllInOne.Core.Racks;
using AllInOne.Mod.Network;
using AllInOne.Mod.Persistence;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using unity::UnityEngine;
using Progression = SaveManager.ProgressionContainer;
using Object = unity::UnityEngine.Object;

namespace AllInOne.Mod.Racks;

internal static partial class XlRackPersistence
{
    // Native identities are short-lived, shop-local evidence. Never put a
    // pointer into a save. One root can produce nested host/network callbacks.
    private static readonly HashSet<IntPtr> transferRoots = new();
    private static readonly HashSet<IntPtr> saleCandidates = new();
    private static bool verifySale;

    private static void Returned()
    {
        awaitingUnits = 0;
        transferRoots.Clear();
    }

    private static bool ObserveReturn(SaveManager game)
    {
        if (Selected(game) != loaded || !PhotonAuthority.IsLocalMaster || packing != 0) return false;
        var graph = game.Progression;
        if (!Bound(graph) || Units(graph) < awaitingUnits || !Physical(graph, out _)) return false;
        // A subsequent installation may allocate new RackData for the same
        // item. Retire identities only after the full scene is accounted for.
        Returned();
        return true;
    }

    private static void ObserveSales(Progression graph)
    {
        if (saleCandidates.Count == 0) return;
        var boxes = graph.FurnitureBoxDatas;
        int removed = saleCandidates.RemoveWhere(id =>
        {
            for (int i = 0; i < boxes.Count; i++)
                if (boxes[i]?.Pointer == id) return false;
            transferRoots.Remove(id);
            return true;
        });
        if (removed == 0) return;
        verifySale = true;
        knownUnits = Math.Max(0, knownUnits - removed);
        awaitingUnits = Math.Max(0, awaitingUnits - removed);
        if (awaitingUnits == 0) Returned();
        missingUnits = -1;
    }

    // The native transfer can remove the old root before the package is
    // visible. Observe the call without changing placement, ownership or RPCs.
    private static void Packing(RackInteraction __instance, ref bool __state)
    {
        if (!Main || __instance.m_Rack?.m_ID != XlRackSpec.Id || XlRackCatalog.Foreign()) return;
        __state = true;
        packing++;
        int expected = 1;
        try
        {
            if (SaveManager.HasInstance && SaveManager.Instance.Progression is { } graph)
            {
                ObserveSales(graph);
                // Snapshot the original roots only once. A package which
                // appears during the transfer is a replacement, not a new unit.
                if (awaitingUnits == 0)
                {
                    var racks = graph.RackDatas;
                    var boxes = graph.FurnitureBoxDatas;
                    for (int i = 0; i < (racks?.Count ?? 0); i++)
                        if (racks![i]?.FurnitureID == XlRackSpec.Id) transferRoots.Add(racks[i].Pointer);
                    for (int i = 0; i < (boxes?.Count ?? 0); i++)
                        if (boxes![i]?.FurnitureID == XlRackSpec.Id) transferRoots.Add(boxes[i].Pointer);
                }
                if (__instance.m_Rack.m_RackData is { } moving) transferRoots.Add(moving.Pointer);
                expected = Math.Max(knownUnits, Math.Max(1, transferRoots.Count));
            }
        }
        catch (Exception) { /* Keep the last verified count on a transient scene change. */ }
        knownUnits = Math.Max(knownUnits, expected);
        awaitingUnits = Math.Max(awaitingUnits, expected);
        missingUnits = -1;
        if (save != null) save.Guard = save.Failed = true;
    }

    private static void Packed(bool __state)
    {
        if (!__state || packing <= 0 || --packing != 0) return;
        try
        {
            if (SaveManager.HasInstance) ObserveReturn(SaveManager.Instance);
        }
        catch (Exception) { /* Keep pending roots until a verified later observation. */ }
    }

    // Selling a box before the next save is legal. Observe that the missing
    // unit has actually returned to inventory before native sale removes it.
    // This prefix neither approves nor performs the sale.
    private static void Selling(FurnitureBoxInteraction __instance)
    {
        if (!Main || packing != 0) return;
        try
        {
            var sold = __instance.m_FurnitureBoxData;
            if (sold?.FurnitureID != XlRackSpec.Id || !SaveManager.HasInstance || XlRackCatalog.Foreign()) return;
            var graph = SaveManager.Instance.Progression;
            if (!Bound(graph)) return;
            for (int i = 0; i < graph.FurnitureBoxDatas.Count; i++)
            {
                if (graph.FurnitureBoxDatas[i]?.Pointer != sold.Pointer) continue;
                if (Units(graph) >= awaitingUnits) Returned();
                saleCandidates.Add(sold.Pointer);
                return;
            }
        }
        catch (Exception) { /* Unverified removal cannot resolve a transfer. */ }
    }

    private static int Units(Progression data)
    {
        int count = 0;
        var racks = data.RackDatas;
        var boxes = data.FurnitureBoxDatas;
        for (int i = 0; i < (racks?.Count ?? 0); i++)
            if (racks![i]?.FurnitureID == XlRackSpec.Id) count++;
        for (int i = 0; i < (boxes?.Count ?? 0); i++)
            if (boxes![i]?.FurnitureID == XlRackSpec.Id) count++;
        return count;
    }

    // Once packing was observed no timeout or empty frame proves completion.
    // Unrelated removals require two observations of a consistent graph/scene.
    private static bool Stable(int units)
    {
        if (units < awaitingUnits) return false;
        Returned();
        if (units >= knownUnits && !verifySale)
        {
            knownUnits = units;
            missingUnits = -1;
            return true;
        }
        if (units != missingUnits)
        {
            missingUnits = units;
            missingFrame = Time.frameCount;
            return false;
        }
        return Time.frameCount != missingFrame;
    }

    // In placing mode the game can remove a rack from the list still referenced
    // by Progression. Check both directions, including the boxed state, before
    // authorizing the only call which flushes the cache to the native file.
    private static bool Physical(Progression data, out bool present)
    {
        present = false;
        var racks = new HashSet<IntPtr>();
        var boxes = new HashSet<IntPtr>();
        bool valid = true;
        foreach (var rack in Object.FindObjectsOfType<Rack>())
        {
            if (!rack || rack.m_ID != XlRackSpec.Id) continue;
            present = true;
            var entry = rack.m_RackData;
            valid &= entry?.FurnitureID == XlRackSpec.Id && racks.Add(entry.Pointer) &&
                rack.m_PlacingMode && !rack.m_PlacingMode.m_PlacingMode && Matches(rack.transform, entry.Transform);
        }
        foreach (var box in Object.FindObjectsOfType<FurnitureBox>())
        {
            if (!box || box.m_Data?.FurnitureID != XlRackSpec.Id) continue;
            present = true;
            valid &= boxes.Add(box.m_Data.Pointer) && Matches(box.transform, box.m_Data.Transform);
        }
        for (int i = 0; i < data.RackDatas.Count; i++)
            if (data.RackDatas[i]?.FurnitureID == XlRackSpec.Id)
                valid &= racks.Remove(data.RackDatas[i].Pointer);
        for (int i = 0; i < data.FurnitureBoxDatas.Count; i++)
            if (data.FurnitureBoxDatas[i]?.FurnitureID == XlRackSpec.Id)
                valid &= boxes.Remove(data.FurnitureBoxDatas[i].Pointer);
        return valid && racks.Count == 0 && boxes.Count == 0;
    }

    private static bool Matches(Transform scene, TransformData saved)
    {
        Vector3 position = saved.Position;
        Quaternion rotation = saved.Rotation;
        return (scene.position - position).sqrMagnitude < .0001f &&
            MathF.Abs(Quaternion.Dot(scene.rotation, rotation)) > .9999f;
    }

    private static bool Reject(SaveManager game, Exception? error = null)
    {
        written = null;
        Warning("XL save skipped. Finish placing or unpacking furniture, check delivery, then save again.", error);
        try { game.ShowSaveErrorMessage("XL: завершите размещение или доставку и сохраните снова"); }
        catch (Exception) { }
        return false;
    }

    private static bool BeginSave(SaveManager __instance, string __0, ref Attempt? __state)
    {
        bool tracking = Volatile.Read(ref monitored) != IntPtr.Zero;
        if (!Main)
        {
            if (!tracking) return true;
            // During a move the native list can be temporarily empty. Never
            // query Unity scene objects or IL2CPP collections on a writer thread.
            Warning("XL save skipped on an unverified background writer.");
            return false;
        }
        if (XlRackCatalog.Foreign())
        {
            Interlocked.Exchange(ref monitored, IntPtr.Zero);
            return true;
        }
        if (packing != 0) return Reject(__instance);
        bool guarded = XlRackCatalog.CheckoutInProgress;
        try
        {
            var graph = __instance.Progression;
            guarded |= tracking && graph?.Pointer == monitored;
            bool projected = graph != null && XlRackProjection.Contains(graph);
            guarded = projected || XlRackCatalog.CheckoutInProgress;
            if (creating != 0 || graph == null) return !guarded || Reject(__instance);
            if (loaded == null && !guarded && written == null && awaitingUnits == 0) return true;
            bool valid = Physical(graph, out bool present);
            guarded |= present;
            if (guarded && (!projected || XlRackCatalog.CheckoutInProgress || !valid || !Bound(graph)))
                return Reject(__instance);
            int units = Units(graph);
            ObserveSales(graph);
            if (knownUnits > units && (!valid || !Bound(graph))) return Reject(__instance);
            if (!Stable(units)) return Reject(__instance);
            if (save != null || load != null || !PhotonAuthority.IsLocalMaster ||
                __instance.m_ES3Settings?.location != ES3.Location.Cache) return !guarded || Reject(__instance);
            var target = Selected(__instance);
            if (PathOf(__0) != target.File || target != loaded) return !guarded || Reject(__instance);
            if (guarded)
            {
                // Do not enter the game writer at all when projection is already
                // impossible. SaveRequested callbacks may change the snapshot, so
                // the serializer must still revalidate it at the actual boundary.
                _ = Model().Split(graph, new XlRackSpace().Next, out _);
                Interlocked.Exchange(ref monitored, graph.Pointer);
            }
            var before = NativeSnapshot.Read(__instance, target.Slot, target.File);
            var work = new Attempt(__instance, target, before) { Guard = guarded, Units = units };
            work.Finish = new Action(() =>
            {
                if (save == work && Main && work.Stored) work.Finished = true;
            });
            __instance.OnSaveFinished += work.Finish;
            __state = save = work;
            return true;
        }
        catch (Exception error)
        {
            written = null;
            return !guarded || Reject(__instance, error);
        }
    }

    private static bool Serialize(ref Il2CppSystem.Object __0, ref Attempt? __state,
        ref Il2CppStructArray<byte> __result)
    {
        if (__0 == null) return true;
        var work = Main ? save : null;
        bool watched = __0.Pointer == Volatile.Read(ref monitored);
        if (!watched && (work == null || __0.Pointer != work.Game.Progression?.Pointer)) return true;
        bool protect = watched || work is { Guard: true };
        try
        {
            var graph = __0.Cast<Progression>();
            bool xl = XlRackProjection.Contains(graph);
            protect = xl || work is { Guard: true };
            if (work == null || work.Busy || graph.Pointer != work.Game.Progression?.Pointer)
            {
                if (!xl) return true;
                throw new InvalidDataException();
            }
            __state = work;
            if (xl && !work.Guard)
            {
                work.Guard = true;
                throw new InvalidDataException();
            }
            if (work.Serialized || work.Failed || xl != work.Guard ||
                (xl && work.Shadow == null)) throw new InvalidDataException();
            work.Serialized = true;
            if (xl)
            {
                var allocation = new XlRackSpace();
                var split = Model().Split(graph, allocation.Next, out var links);
                work.Links = links;
                __0 = split;
                graph = split;
            }
            work.Expected = XlRackProjection.Fingerprint(graph);
            return true;
        }
        catch (Exception error)
        {
            if (work != null)
            {
                work.Failed = true;
                work.Guard |= protect;
            }
            if (!protect) return true;
            // Never serialize the unknown ID. A late XL might have appeared in
            // a vanilla save after ES3File had already selected its dictionary.
            // Preserve its last verified bytes and reject the whole flush.
            try
            {
                if (work?.File != null && work.Shadow == null)
                {
                    string key = Key(work.File);
                    __result = work.File.cache[key].bytes;
                    work.Shadow = Detached(work.File);
                }
                else __result = new Il2CppStructArray<byte>(0);
            }
            catch (Exception) { __result = new Il2CppStructArray<byte>(0); }
            Warning("XL serialization rejected before writing the game cache.", error);
            return false;
        }
    }

    private static void Serialized(Attempt? __state, Il2CppStructArray<byte> __result)
    {
        if (__state == null || __state.Failed) return;
        try { __state.Digest = SHA256.HashData(__result.AsSpan()); }
        catch (Exception) { __state.Failed = true; }
    }

    private static bool Store(string __0, ref Attempt? __state)
    {
        if (save is not { } work) return true;
        if (!Main || work.Busy) return !work.Guard;
        try
        {
            work.Busy = true;
            var graph = work.Game.Progression;
            work.Guard |= XlRackProjection.Contains(graph) || XlRackCatalog.CheckoutInProgress;
            if (packing != 0 || Units(graph) != work.Units) work.Guard = work.Failed = true;
            if (work.Failed || work.File == null || !Registered(work.File, work.CachePath, work.Target) ||
                work.Expected == null || work.Digest == null ||
                work.Stored || PathOf(__0) != work.Target.File || Selected(work.Game) != work.Target ||
                !PhotonAuthority.IsLocalMaster || XlRackCatalog.CheckoutInProgress ||
                NativeSnapshot.Read(work.Game, work.Target.Slot, work.Target.File) != work.Before ||
                work.Guard != (work.Links != null)) throw new InvalidDataException();

            var file = work.Guard ? work.Shadow ?? throw new InvalidDataException() : work.File;
            string key = Key(file);
            var raw = file.cache[key].bytes;
            if (!work.Digest.AsSpan().SequenceEqual(SHA256.HashData(raw.AsSpan()))) throw new InvalidDataException();
            var disk = new Progression();
            file.LoadInto<Progression>(key, disk);
            if (XlRackProjection.Contains(disk) ||
                !work.Expected.AsSpan().SequenceEqual(XlRackProjection.Fingerprint(disk)))
                throw new InvalidDataException();

            if (work.Links != null)
            {
                if (!Physical(graph, out _) || !Bound(graph) || !Same(graph, Model().Join(disk, work.Links)))
                    throw new InvalidDataException();
                if (work.File.cache.Pointer == file.cache.Pointer || work.Published) throw new InvalidDataException();
                work.File.cache = file.cache;
                work.Published = true;
            }
            else if (written != loaded)
            {
                // Verify that this build can materialize a private cache and
                // run both closed generic methods before the first real sale.
                _ = Shadow(work.File, key, disk);
            }
            __state = work;
            return true;
        }
        catch (Exception error)
        {
            work.Failed = true;
            written = null;
            return !work.Guard || Reject(work.Game, error);
        }
        finally { work.Busy = false; }
    }

    private static void Stored(Attempt? __state)
    {
        if (__state == null) return;
        try
        {
            __state.After = NativeSnapshot.Read(__state.Game, __state.Target.Slot, __state.Target.File);
            __state.Stored = __state.After != null && __state.After != __state.Before;
        }
        catch (Exception) { __state.Stored = false; }
    }

    private static void EndSave(Attempt? __state, Exception? __exception)
    {
        if (__state == null || save != __state) return;
        var work = __state;
        save = null;
        try
        {
            work.Game.OnSaveFinished -= work.Finish;
            if (__exception != null || work.Failed || !work.Stored || !work.Finished ||
                work.Target != Selected(work.Game) || work.Target != loaded || !PhotonAuthority.IsLocalMaster ||
                NativeSnapshot.Read(work.Game, work.Target.Slot, work.Target.File) is not { } after ||
                after != work.After || after == work.Before) throw new InvalidDataException();
            if (work.Links != null)
            {
                Journal.Publish(after.Key, after.Written, WriteLinks(work.Digest!, work.Links));
            }
            else Interlocked.Exchange(ref monitored, IntPtr.Zero);
            owner = PhotonAuthority.Current;
            written = work.Target;
            checkpoint = after;
            confirmedFile = work.File;
            confirmedPath = work.CachePath;
            knownUnits = work.Units;
            verifySale = false;
            saleCandidates.Clear();
            missingUnits = -1;
        }
        catch (Exception error)
        {
            written = null;
            if (work.Guard && !work.Failed)
                Warning("XL link not confirmed. Preserve the previous checkpoint and check native sections.", error);
        }
    }
}
