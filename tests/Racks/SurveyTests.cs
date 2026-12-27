extern alias unity;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AllInOne.Mod.Racks;
using unity::UnityEngine;
using Object = unity::UnityEngine.Object;

internal static class SurveyTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        var lines = new List<string>();
        var survey = new RackSurvey();
        Check(!survey.Record(0, lines.Add) && lines.Count == 0, "wait for models");
        var empty = new RackSurvey();
        Check(empty.Record(Environment.TickCount64 + 16000, lines.Add) &&
            lines.Single() == "Rack survey furniture=0 racks=0 errors=0", "empty catalogue timeout");
        lines.Clear();
        var prefabRack = new Rack(7)
        {
            m_PlacingMode = new() { m_PlacingModeCollider = new() { size = new(1.59f, 2.6f, 1.79f) } }
        };
        var prefab = new GameObject(prefabRack, new FurnitureSnapPointSetup(),
            new RackSlot { m_InteractionPosition = new() }, new RackSlot());
        var models = IDManager.Instance.m_Furnitures;
        models.AddRange([new FurnitureSO(6), new RackSO(7, prefab)]);
        var viewer = new FurnituresViewer();
        Object.Scene = [viewer];
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
            Check(!survey.Record(100, lines.Add), "keep waiting for an actual rack and sales list");
        }
        finally { CultureInfo.CurrentCulture = culture; }
        Check(lines.Count == 2 && lines[0] ==
            "Rack survey id=7 cost=25.5 main=1 listed=-1 prefab=1 sections=1 network=0 views=0 slots=-1 children=2 approaches=1 collider=1 width=1.590 x=1.590 y=2.600 z=1.790" &&
            lines[1] == "Rack survey furniture=2 racks=1 errors=0", "component count is distinct from unavailable slots");
        int scans = prefab.Scans;
        viewer.m_ShelvesSalesItems.AddRange([new(6), new(7), new(7)]);
        var live = new Rack(7) { m_PhotonView = new() };
        live.m_NetworkRack = new(live, live.m_PhotonView);
        live.m_RackData = new(7, [new(402091), new(402092)]);
        live.m_RackSlots = live.m_RackData.RackSlots.Select(d => new RackSlot
            { m_Rack = live, m_InteractionPosition = new(), m_Data = new(d.Pointer) }).ToArray();
        live.m_PlacingMode.m_PlacingMode = true;
        var placed = RackManager.Instance.m_Racks;
        placed.Add(live);
        Check(!survey.Record(400, lines.Add) && lines.Count == 2, "no per-frame rescans");
        Check(!survey.Record(2100, lines.Add) && lines.Count == 3 && lines[2] == "Rack survey id=7 listed=1",
            "late listing only once, skip carried rack");
        live.m_PlacingMode.m_PlacingMode = false;
        Check(survey.Record(4100, lines.Add) && lines.Count == 4 && lines[3] ==
            "Rack placed id=7 slots=2 unique=2 owned=2 approaches=2 stored=2 matched=2 sameModel=1 networkRef=1 viewRef=1 linked=1",
            "one placed sample with matching ordered data and network references, no raw identifiers");
        Check(Object.Searches == 1 && prefab.Scans == scans && prefabRack.m_RackSlots == null &&
            placed.Single() == live && live.m_RackData.RackSlots[0].Pointer == 402091, "read-only, no duplicate scans");
        Console.WriteLine("PASS rack catalogue, inactive prefab components, delayed sales and placed slot references");

        lines.Clear();
        placed.Clear();
        var broken = new Rack(7) { m_RackData = new(9, [new(13)]), m_PhotonView = new() };
        broken.m_NetworkRack = new(live, broken.m_PhotonView);
        var foreign = new RackSlot { m_Rack = live, m_Data = new(14) };
        broken.m_RackSlots = [foreign, null!, foreign];
        placed.AddRange(Enumerable.Range(1, 16).Select(_ => new Rack(8)));
        placed.Add(broken);
        survey = new RackSurvey();
        Check(!survey.Record(0, lines.Add) && lines.Count == 2, "bounded manager traversal");
        Check(survey.Record(2000, lines.Add) && lines.Count == 3 && lines[2] ==
            "Rack placed id=7 slots=3 unique=1 owned=0 approaches=0 stored=1 matched=0 sameModel=0 networkRef=1 viewRef=1 linked=0",
            "duplicate, missing, foreign, different stored row and mismatched network links");
        models.Add(new FurnitureSO(7));
        lines.Clear();
        Check(new RackSurvey().Record(0, lines.Add) && lines.Contains("Rack survey id=7 ambiguous=1") &&
            !lines.Any(s => s.StartsWith("Rack placed")), "shared ID does not attach an unrelated rack");
        models.RemoveAt(models.Count - 1);
        Console.WriteLine("PASS bounded rack observations, duplicate catalogue IDs and inconsistent slot data");

        lines.Clear();
        var template = new FurnituresViewer();
        Object.Scene = [template];
        placed.Clear();
        survey = new RackSurvey();
        Check(!survey.Record(0, lines.Add), "uninitialized store");
        int initialSearches = Object.Searches;
        Object.Scene = [template, viewer];
        Check(!survey.Record(2000, lines.Add) && lines.Count == 2, "throttled scene lookup");
        Check(!survey.Record(15000, lines.Add) && Object.Searches == initialSearches && lines.Count == 2,
            "no new scene search while away from the PC");
        PlayerManager.Instance.LocalPlayer.ComputerInteraction.m_Computer.m_IsOpen = true;
        Check(!survey.Record(17000, lines.Add) && lines.Count == 3 && lines[2] == "Rack survey id=7 listed=1",
            "viewer created when opening the PC with the old empty viewer still alive");
        Check(survey.Record(300000, lines.Add) && lines.Count == 3, "bounded wait with no placed rack");
        Check(new RackSurvey().Record(0, _ => throw new Exception("private")), "logger failure isolated");
        Console.WriteLine("PASS late viewer, survey timeout and logger failure containment");
    }
}
