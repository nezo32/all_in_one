extern alias unity;

using System.Collections.Generic;
using System.Linq;
using AllInOne.Core.Employees;
using unity::UnityEngine;
using Computer = __Project__.Scripts.Computer.Computer;

namespace Il2CppInterop.Runtime.InteropTypes.Arrays
{
    internal sealed class Il2CppReferenceArray<T>(int length)
    {
        private readonly T[] values = new T[length];
        public T this[int index] { set => values[index] = value; }
        public static implicit operator T[](Il2CppReferenceArray<T> array) => array.values;
    }
}

namespace SupermarketSimulator.Clerk
{
    internal sealed class ClerkAnimationController
    {
        public const int SpeedHash = 1, CarryBoxHash = 2, RemoveLabelHash = 3;
        public Animator m_Animator = null!;
    }
    internal sealed class InfoDisplay : Object
    {
        public readonly Transform transform = new GameObject("name").transform;
        public InfoDisplay m_Text => this;
        public TMPro.TMP_FontAsset font { get; } = new();
    }
    internal partial class Clerk
    {
        public readonly ClerkAnimationController m_Animation = new();
        public readonly InfoDisplay m_InfoDisplay = new(), m_BoostIndicator = new();
        public readonly Transform m_BoxHolder = new GameObject("holder").transform;

        public Clerk()
        {
            m_Animation.m_Animator = gameObject.AddComponent<Animator>();
            m_Animation.m_Animator.runtimeAnimatorController = new Object();
            m_InfoDisplay.transform.SetParent(transform, false);
            m_BoostIndicator.transform.SetParent(transform, false);
            m_BoxHolder.SetParent(transform, false);
            var child = new GameObject("body");
            child.transform.SetParent(transform, false);
            var skin = child.AddComponent<SkinnedMeshRenderer>();
            skin.sharedMesh = new Mesh { blendShapeCount = 1, vertexCount = 10000 };
            skin.SetBlendShapeWeight(0, 23);
            skin.receiveShadows = true;
            skin.localBounds = new(new(-.5f, 0, -.3f), new(.5f, 1.75f, .3f));
            Transform Joint(string name)
            {
                var joint = new GameObject(name).transform;
                joint.SetParent(transform, false);
                return joint;
            }
            skin.bones = [transform, m_BoxHolder, Joint("Spine"), Joint("Head"),
                Joint("LeftArm"), Joint("RightArm"), Joint("LeftUpLeg"), Joint("RightUpLeg")];
            skin.rootBone = transform;
        }
    }
}

namespace __Project__.Scripts.Computer
{
    internal sealed class Computer : Object
    {
        public Transform m_PlayerPosition = new();
        public bool IsInPlacingMode;
        public Cart MarketShoppingCart => CartManager.Instance.MarketShoppingCart;
    }
}

namespace SupermarketSimulator.Courier
{
    internal sealed class CourierBagDropArea : Object
    {
        public static readonly List<CourierBagDropArea> s_Areas = new();
        public readonly Transform transform = new();
        public bool isActiveAndEnabled = true;
        public Transform[] m_Slots = [], m_CourierStandPoints = [];
    }
}

internal sealed class Cart : Object { public Computer m_computerRef = null!; }
internal static class CartManager
{
    public static bool HasInstance => Instance.MarketShoppingCart != null;
    public static CartData Instance { get; } = new();
    internal sealed class CartData { public Cart MarketShoppingCart = null!; }
}
internal sealed class Fixture : Object
{
    public bool IsPlacingMode { get; set; }
    public Transform m_InteractionPosition = new();
    public Vector3 InteractionPosition => m_InteractionPosition.position + new Vector3(.3f, 0, 0);
    public Quaternion InteractionRotation => m_InteractionPosition.rotation;
    public Fixture[] m_RackSlots = [], m_DisplaySlots = [];
    public readonly Transform transform = new();
}
internal sealed class PlayerManager
{
    public static bool HasInstance => true;
    public static readonly PlayerManager Instance = new();
    public readonly List<Fixture> PlayerInstances = new();
}
internal sealed class RackManager
{
    public static bool HasInstance => true;
    public static readonly RackManager Instance = new();
    public readonly List<Fixture> m_Racks = new();
}
internal sealed class DisplayManager
{
    public static int Reads;
    public static bool HasInstance { get { Reads++; return true; } }
    public static readonly DisplayManager Instance = new();
    public readonly List<Fixture> m_Displays = new();
}

namespace AllInOne.Mod.Staff
{
    internal static class AvatarFixture
    {
        public static int Live => GameObject.Roots.Count(root => root && root.activeSelf);
        public static System.Action? OnSpawn { set => GameObject.OnSpawn = value; }
        public static GameObject Root(EmployeeRole role) =>
            GameObject.Roots.Single(root => root && root.activeSelf && root.name == $"AllInOne.Staff.{role}");
    }
}
