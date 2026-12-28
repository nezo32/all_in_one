extern alias unity;

using System.Collections;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Photon.Pun;
using unity::UnityEngine;
using unity::UnityEngine.AI;

namespace Il2CppInterop.Runtime.InteropTypes.Arrays
{
    internal sealed class Il2CppReferenceArray<T>(T[] items) : IEnumerable<T>
    {
        public Il2CppReferenceArray(int count) : this(new T[count]) { }
        public int Length => items.Length;
        public T this[int i] { get => items[i]; set => items[i] = value; }
        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)items).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
namespace Il2CppSystem.Collections.Generic
{
    internal sealed class List<T> : System.Collections.Generic.List<T>
    {
        private static int next;
        public readonly nint Pointer = ++next;
    }
}
namespace Photon.Pun
{
    internal sealed class PhotonView : Component { public static PhotonView Find(int id) => throw new System.NotSupportedException(); }
}
namespace AllInOne.Mod.Network
{
    internal sealed class PhotonAuthority
    {
        public static readonly PhotonAuthority Current = new();
        public bool Native => true;
    }
}

internal sealed class NetworkRack : Component
{
    public int ViewId => GetInstanceID();
    public Rack m_Rack = null!;
    public PhotonView m_PhotonView = null!;
}
internal class FurnitureSO : Object { public int ID; }
internal sealed class RackSO : FurnitureSO
{
    public GameObject FurniturePrefab = null!;
    public float Cost;
    public bool IsMainFurniture = true;
}
internal sealed class Rack : Component
{
    public int ID => m_ID;
    public NetworkRack OwnNetworkRack => m_NetworkRack;
    public bool IsPlacingMode => false;
    public FurniturePlacingMode PlacingMode => m_PlacingMode;
    public int m_ID;
    public bool isActiveAndEnabled => gameObject.activeInHierarchy;
    public RackData m_RackData = null!;
    public NetworkRack m_NetworkRack = null!;
    public PhotonView m_PhotonView = null!;
    public FurniturePlacingMode m_PlacingMode = null!;
    public Il2CppReferenceArray<RackSlot> m_RackSlots = null!;
    public Highlightable m_Highlightable = null!;
}
internal sealed class RackData
{
    public int FurnitureID;
    public List<RackSlotData> RackSlots = null!;
}
internal sealed class RackSlotData
{
    private static int next;
    public readonly nint Pointer = ++next;
    public List<int> RackedBoxDatas = null!;
}
internal sealed class RackSlot : Component
{
    public Rack m_Rack = null!;
    public RackSlotData m_Data = null!;
    public Transform m_InteractionPosition = null!;
    public RackLabelMaskController m_LabelMaskController = null!;
    public Label m_Label = null!;
    public Il2CppSystem.Collections.Generic.List<int> m_Boxes = null!, m_Buckets = null!;
}
internal sealed class Label : Component
{
    public RackSlot m_RackSlot = null!;
    public MeshRenderer m_Renderer = null!;
}
internal sealed class RackLabelMaskController : Component
{
    public Renderer m_Renderer = null!;
    public FurniturePlacingMode m_PlacingMode = null!;
    public Il2CppReferenceArray<RackSlot> m_RackSlot = null!;
}
internal sealed class Highlightable : Component
{
    public Il2CppSystem.Collections.Generic.List<Renderer> m_RenderersToHighlight = null!;
}
internal sealed class FurniturePlacingMode : Component
{
    public PhotonView m_ParentPhotonView = null!;
    public bool IsPlacingMode => m_PlacingMode;
    public Il2CppReferenceArray<Collider> PhysicalColliders => m_PhysicalColliders;
    public BoxCollider m_PlacingModeCollider = null!, m_PlacingModeCollider2 = null!;
    public Collider m_PlacingCollider = null!;
    public GameObject m_Furniture = null!;
    public bool m_PlacingMode = false;
    public Il2CppReferenceArray<Collider> m_PhysicalColliders = null!;
    public Il2CppReferenceArray<Renderer> m_Renderers = null!;
    public List<Collider> m_AllColliders = null!;
    public List<Collider> m_OwnerCollider = null!;
    public Il2CppReferenceArray<NavmeshBuildSourceObject> m_Objects = null!;
    public Il2CppReferenceArray<NavMeshObstacle> m_NavMeshObstacles = null!;
}
internal sealed class NavmeshBuildSourceObject : Component
{
    public Vector3 m_Offset;
    public Object m_MeshSource = null!;
}
internal sealed class FurnitureSnapPointSetup : Component
{
    public Vector3 FootprintCenter, FootprintEuler = default;
    public Vector2 FootprintSize;
    public Transform FrontLeft = null!, FrontRight = null!, BackLeft = null!, BackRight = null!;
}

// Unused scene lookups in the same production file as RackFootprint.
internal sealed class RackManager
{
    public static bool HasInstance => true;
    public static RackManager Instance { get; } = new();
    public List<Rack> m_Racks = [];
}
internal sealed class IDManager
{
    public static bool HasInstance => false;
    public static IDManager Instance => throw new System.NotSupportedException();
    public List<FurnitureSO> m_Furnitures = [];
}
internal sealed class FurnituresViewer : Object
{
    public List<Item> m_ShelvesSalesItems = [];
    internal sealed class Item : Object { public int m_ProductId => 0; }
}
internal sealed class PlayerManager : Object
{
    public static bool HasInstance => false;
    public static PlayerManager Instance => throw new System.NotSupportedException();
    public PlayerManager LocalPlayer => this;
    public PlayerManager ComputerInteraction => this;
    public PlayerManager m_Computer => this;
    public bool m_IsOpen => false;
}
