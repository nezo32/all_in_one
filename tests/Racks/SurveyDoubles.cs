extern alias unity;
using System.Collections.Generic;
using unity::UnityEngine;
using Photon.Pun;

namespace Photon.Pun
{
    public sealed class PhotonView : Object { }
}

internal sealed class IDManager
{
    public static bool HasInstance => Instance != null;
    public static IDManager Instance = new();
    public List<FurnitureSO> m_Furnitures = [];
}

internal static class PlayerManager
{
    public static bool HasInstance => true;
    public static Player Instance { get; } = new();
    public sealed class Player { public Avatar LocalPlayer = new(); }
    public sealed class Avatar : Object
    {
        public ComputerInteraction ComputerInteraction = new();
        public Interaction PlayerInteraction = new();
    }
    public sealed class Interaction : Object
    {
        public bool InInteraction => false;
        public bool IsInteractionStoped => false;
        public BoxCollider m_MainCamera => new();
        public bool HasLiveCurrentInteractable() => false;
        public Object? CurrentInteractable => null;
        public Hit m_Hit => new();
    }
    public sealed class Hit { public Object? collider => null; }
    public sealed class ComputerInteraction : Object { public Computer m_Computer = new(); }
    public sealed class Computer : Object { public bool m_IsOpen { get; set; } }
}

internal class FurnitureSO(int id) : Object
{
    public int ID => id;
}

internal sealed class RackSO(int id, GameObject prefab) : FurnitureSO(id)
{
    public float Cost => 25.5f;
    public bool IsMainFurniture => true;
    public GameObject FurniturePrefab => prefab;
}

internal sealed class FurnituresViewer : Object
{
    public List<FurnitureSalesItem> m_ShelvesSalesItems = [];
}

internal sealed class FurnitureSalesItem(int id) : Object
{
    public int m_ProductId => id;
}

internal sealed class FurniturePlacingMode : Object
{
    public bool m_PlacingMode { get; set; }
    public BoxCollider m_PlacingModeCollider { get; init; } = null!;
    public Object m_PlacingCollider { get; init; } = null!;
    public Object[] m_PhysicalColliders { get; init; } = [];
}

internal sealed class FurnitureSnapPointSetup : Object
{
    public Transform FrontLeft { get; } = new();
    public Transform FrontRight { get; } = new() { position = Vector3.right };
}

internal sealed class RackManager
{
    public static bool HasInstance => Instance != null;
    public static RackManager Instance = new();
    public List<Rack> m_Racks = [];
}

internal sealed class Rack(int id) : Object
{
    public int m_ID => id;
    public RackData m_RackData { get; set; } = null!;
    public RackSlot[] m_RackSlots { get; set; } = null!;
    public FurniturePlacingMode m_PlacingMode { get; init; } = new();
    public NetworkRack m_NetworkRack { get; set; } = null!;
    public PhotonView m_PhotonView { get; set; } = null!;
    public bool isActiveAndEnabled { get; set; } = true;
}

internal sealed class NetworkRack(Rack rack, PhotonView view) : Object
{
    public Rack m_Rack => rack;
    public PhotonView m_PhotonView => view;
}

internal sealed record RackData(int FurnitureID, List<RackSlotData> RackSlots);
internal sealed record RackSlotData(nint Pointer);

internal sealed class RackSlot : Object
{
    public Rack OwnRack => m_Rack;
    public Transform m_InteractionPosition { get; init; } = null!;
    public Rack m_Rack { get; init; } = null!;
    public RackSlotData m_Data { get; init; } = null!;
}
