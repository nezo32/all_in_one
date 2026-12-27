extern alias unity;

using System;
using System.Collections.Generic;
using AllInOne.Core.Employees;
using AllInOne.Mod.Staff;
using SupermarketSimulator.Clerk;
using unity::UnityEngine;
using unity::UnityEngine.AI;

namespace SupermarketSimulator.Clerk
{
    internal class Clerk : unity::UnityEngine.Object
    {
        public readonly GameObject gameObject = new();
        public NavMeshAgent m_NavmeshAgent = new() { agentTypeID = 7, areaMask = 11, radius = .4f, baseOffset = .75f };
        public readonly List<float> m_RestockerWalkingSpeeds = [2.5f];
        public readonly Transform transform = new();
    }
}

namespace AllInOne.Mod.Staff
{
    internal class EmployeeManager
    {
        public static readonly EmployeeManager Instance = new();
        public static bool HasInstance => true;
        public void ChargeDailyWages() => HarmonyLib.Harmony.Call(nameof(ChargeDailyWages), this);
        public readonly Transform[] m_RestockerSpawnPositions = [new()];
        public readonly List<Clerk> m_ActiveRestockers = new();
    }
    internal static class NavigationTests
    {
        public static void Run()
        {
            static void Check(bool pass, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(pass))] string? why = null)
            {
                if (!pass) throw new Exception(why);
            }
            var template = new Clerk();
            var native = new Clerk();
            native.transform.position = new Vector3(1.2f, 0, 0);
            EmployeeManager.Instance.m_ActiveRestockers.Add(native);
            Check(StaffNavigation.TryHome(EmployeeRole.Buyer, template, null, out var buyer));
            Check(Vector3.Distance(buyer, native.transform.position) >= .95f);
            Check(Vector3.Distance(buyer, default) >= .95f);
            var other = new StaffAvatar(buyer, new Vector3(-1.2f, 0, 0));
            Check(StaffNavigation.TryHome(EmployeeRole.Picker, template, other, out var picker));
            Check(Vector3.Distance(picker, other.Home) >= .95f && Vector3.Distance(picker, other.Position) >= .95f);
            NavMesh.Available = false;
            Check(!StaffNavigation.TryHome(EmployeeRole.Picker, template, other, out _));
            NavMesh.Available = true;
            var root = new GameObject();
            var agent = root.Agent;
            var route = new StaffNavigation(root, template, picker, EmployeeRole.Picker);
            Check(agent.speed == 2.5f && agent.agentTypeID == 7 && agent.areaMask == 11);
            Check(template.m_NavmeshAgent.speed == 0);
            var point = new Vector3(8, 0, 0);
            agent.partial = true;
            Check(!route.MoveTo(point) && !agent.hasPath && route.IsBlocked && route.Obstacle == "Нет пути к цели");
            int initial = agent.attempts;
            Check(!route.MoveTo(point) && agent.attempts == initial);
            Time.time = 1;
            agent.partial = false;
            agent.reject = true;
            Check(!route.MoveTo(point) && !agent.hasPath && route.Obstacle != null);
            Time.time = 2;
            agent.reject = false;
            Check(!route.MoveTo(point) && agent.hasPath && agent.target == point && !route.IsBlocked && route.Obstacle == null);
            Time.time = 2.1f;
            Check(!route.MoveTo(point));
            Time.time = 4;
            agent.nextPosition = new Vector3(3, 0, 0);
            Check(!route.MoveTo(point) && agent.target == point);
            Time.time = 6;
            Check(!route.MoveTo(point) && agent.target == point);
            Time.time = 7.2f;
            Check(!route.MoveTo(point) && agent.target != point && route.Obstacle == "Обходит препятствие");
            agent.nextPosition = agent.target + new Vector3(0, .75f, 0);
            Check(route.MoveTo(point) && !agent.hasPath && route.Obstacle == null);
            Check(route.MoveTo(point)); // The picker scans again before taking the item.
            NavMesh.DoorClosed = true;
            Check(agent.Raycast(point, out _) && !agent.Raycast(agent.target, out _));
            Check(!route.MoveTo(point) && route.IsBlocked && !route.MoveTo(point));
            NavMesh.DoorClosed = false;
            Time.time = 8.3f;
            Check(!route.MoveTo(point) && !route.IsBlocked && agent.hasPath);
            agent.nextPosition = point;
            Check(route.MoveTo(point));
            Console.WriteLine("PASS centre obstructed after detour, repeated approach denied, reopened route");
            route.ReturnHome();
            Time.time = 10;
            route.Update();
            Check(agent.hasPath && agent.target == picker);
            route.ReturnHome();
            Check(agent.hasPath);
            agent.nextPosition = picker;
            route.Update();
            Check(!agent.hasPath);
            agent.isOnNavMesh = false;
            Check(!route.Ready && !route.MoveTo(point));
            template.m_NavmeshAgent = null!;
            template.gameObject.Agent.agentTypeID = 7;
            template.gameObject.Agent.areaMask = 11;
            Check(StaffNavigation.TryHome(EmployeeRole.Picker, template, other, out _));
            Console.WriteLine("PASS shared spawn, native occupancy, partial/rejected path, retry, stall, detour, idle");
        }
    }
}
