extern alias unity;

using System;
using System.Collections.Generic;
using System.Linq;
using AllInOne.Mod.Delivery;
using unity::UnityEngine;
using unity::UnityEngine.AI;

static class StreetRouteTests
{
    private enum Fault { None, FirstWall, SecondWall, FirstPartial, SecondPartial, WrongEndpoint }

    public static void Run()
    {
        var street = StorageStreet.Instance;
        var marker = DeliveryManager.Instance.m_DeliveryPosition;
        var post = EmployeeManager.Instance.m_RestockerSpawnPositions[0];
        var prefab = IDManager.Instance.Boxes[0].BoxPrefab;
        var saved = (street.m_RestockableArea, street.Center, marker.position, post.position,
            prefab.LocalBounds, Physics.Blocked, NavMesh.Route, NavMesh.Corners);
        try
        {
            // Measured marker, post, first corner, box and area dimensions.
            // The offset rectangle and obstruction model the two conditions
            // under test: a near edge and a shortest path grazing a wall.
            street.m_RestockableArea = (43.5f, 35);
            street.Center = new Vector3(-6.75f, 0, 6.37f);
            marker.position = new Vector3(5.577f, 0, 4.870f);
            prefab.LocalBounds = new Bounds(default, new Vector3(.6f, .317f, .6f));
            var corner = new Vector3(2.225f, 0, 5.747f);
            Vector3 pivot = default;
            var jamb = new Vector3(3, 0, 10);
            var solid = new Bounds(jamb + Vector3.up, new Vector3(.1f, 2, .1f));
            var entrance = new Vector3(9.752f, 0, 16.778f);
            var rowEnd = new Vector3(9.752f, 0, 5.784f);
            static bool Near(Vector3 a, Vector3 b) => (a - b).sqrMagnitude < .002f * .002f;
            int first = 0, second = 0, bends = 0, queries = 0;
            bool straight = false;
            var fault = Fault.None;
            Physics.Blocked = b => { ++queries; return solid.Intersects(b); };
            NavMesh.Route = (from, to) =>
            {
                ++queries;
                if (Near(from, post.position) && Near(to, pivot)) return fault != Fault.FirstPartial;
                if (!Near(from, pivot)) return true;
                if (!Near(to, entrance)) return false;
                ++second;
                return fault != Fault.SecondPartial;
            };
            NavMesh.Corners = (from, to) =>
            {
                if (Near(from, pivot) && fault == Fault.SecondWall) return [from, jamb, to];
                if (Near(from, pivot) && fault == Fault.WrongEndpoint) return [from, to + Vector3.forward];
                if (!Near(from, post.position)) return [from, to];
                if (Near(to, marker.position)) return straight ? [from, to] : [from, corner, to];
                if (Near(to, rowEnd)) { ++bends; return [from, to]; }
                if (Near(to, pivot))
                {
                    ++first;
                    if (fault != Fault.FirstWall) return [from, to];
                }
                return [from, jamb, to];
            };

            Landing[]? Survey()
            {
                var manifest = new DeliveryManifest();
                var cart = new CartData { ProductInCarts = [new(0, 51)] };
                var survey = StreetSurvey.Read(DeliveryManager.Instance, cart, manifest, out string reason)
                    ?? throw new Exception(reason);
                var plan = survey.Plan(51, out reason);
                if (manifest.Total != 51 || manifest.Placed != 0 || street.Stock.Count != 0 ||
                    InventoryManager.Instance.Boxes.Count != 0) throw new Exception("survey placed stock");
                if (plan == null && (!reason.Contains("best=51/51") || reason.Contains("cutOff=0")))
                    throw new Exception("expected rejection by route check: " + reason);
                return plan;
            }

            var expected = new HashSet<(int X, int Z)>();
            for (int i = 0; i < 4; ++i)
            for (int j = -5; j <= 6; ++j)
                expected.Add((14402 - 929 * i, 4870 + 1829 * j));
            for (int j = -1; j <= 1; ++j) expected.Add((10686, 4870 + 1829 * j));
            int maxQueries = 0;
            foreach (var (start, via, direct) in new[] {
                (new Vector3(.973f, 0, 6.559f), new Vector3(2.001f, 0, 5.137f), false),
                (new Vector3(.958f, 0, 7.201f), new Vector3(1.932f, 0, 5.167f), false),
                (new Vector3(.986f, 0, 6.014f), new Vector3(3.124f, 0, 4.811f), true)
            })
            {
                post.position = start;
                pivot = via;
                straight = direct;
                first = second = bends = queries = 0;
                var plan = Survey() ?? throw new Exception("missed the accessible strip beyond the entrance");
                if (plan.Length != 51 || !expected.SetEquals(plan.Select(p =>
                    ((int)MathF.Round(p.X * 1000), (int)MathF.Round(p.Z * 1000)))))
                    throw new Exception("the far strip drifted from the marker grid");
                if (first == 0 || second != 1 || bends == 0 || queries > 3000)
                    throw new Exception($"unexpected approach work: first={first} second={second} " +
                        $"bends={bends} queries={queries}");
                maxQueries = Math.Max(maxQueries, queries);
            }
            Console.WriteLine($"PASS 3 posts, 51 measured positions via row end and pivot, max {maxQueries} overlap/path calls");

            foreach (var failure in Enum.GetValues<Fault>())
            {
                if (failure == Fault.None) continue;
                fault = failure;
                if (Survey() != null) throw new Exception("accepted a broken detour: " + fault);
            }
            Console.WriteLine("PASS solid or partial path on either leg and a wrong endpoint reject the full load");
        }
        finally
        {
            (street.m_RestockableArea, street.Center, marker.position, post.position,
                prefab.LocalBounds, Physics.Blocked, NavMesh.Route, NavMesh.Corners) = saved;
        }
    }
}
