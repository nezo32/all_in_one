using AllInOne.Mod.Network;

namespace AllInOne.Mod.Picking;

// Resolve only local player components. Do not require the manager to have
// cached the interaction or activate the player's order screen to obtain it.
internal readonly record struct PickTools(int Capacity, NetworkOnlineOrderInteraction? Network,
    OrderPaperBag? Prefab)
{
    public static PickTools Read(OrderManager manager)
    {
        var player = PlayerManager.HasInstance ? PlayerManager.Instance.LocalPlayer : null;
        if (!player) return default;
        bool Local(OnlineOrderInteraction? candidate) => candidate &&
            (!candidate!.PlayerInstance || candidate.PlayerInstance == player);
        bool Usable(OnlineOrderInteraction? candidate) => Local(candidate) && candidate!.m_MaxBagItemCount > 0;
        bool LocalLink(NetworkOnlineOrderInteraction? candidate) => candidate &&
            (!candidate!.m_PlayerInstance || candidate.m_PlayerInstance == player);

        var local = player!.OnlineOrderInteraction;
        var cached = manager.m_Interaction;
        var source = Usable(local) ? local : Usable(cached) ? cached : null;
        if (!source)
            foreach (var child in player.GetComponentsInChildren<OnlineOrderInteraction>(true))
                if (Usable(child)) { source = child; break; }
        if (PhotonAuthority.Current.Native)
            return new PickTools(source ? source!.m_MaxBagItemCount : 0, null, OnlineOrderPaperBagContainer.Prefab);
        var link = source ? source!.m_NetworkOrderInteraction : null;
        if (!LocalLink(link) && Local(local)) link = local.m_NetworkOrderInteraction;
        if (!LocalLink(link) && Local(cached)) link = cached.m_NetworkOrderInteraction;
        if (!LocalLink(link))
        {
            link = null;
            if (player.NetworkObjectsContainer)
                foreach (var child in player.NetworkObjectsContainer.GetComponentsInChildren<NetworkOnlineOrderInteraction>(true))
                    if (LocalLink(child)) { link = child; break; }
            if (!link)
                foreach (var child in player.GetComponentsInChildren<OnlineOrderInteraction>(true))
                    if (Local(child) && LocalLink(child.m_NetworkOrderInteraction))
                    {
                        link = child.m_NetworkOrderInteraction;
                        break;
                    }
        }
        var prefab = manager.m_OrderPaperBagPrefab;
        if (!prefab && source) prefab = source!.m_OrderPaperBagPrefab;
        if (!prefab && NetworkOrderManager.HasInstance) prefab = NetworkOrderManager.Instance.m_OrderPaperBagPrefab;
        return new PickTools(source ? source!.m_MaxBagItemCount : 0, link, prefab);
    }

    public bool CanBroadcast => PhotonAuthority.IsOfflineRoom ||
        (Network && NetworkOrderManager.HasInstance && PlayerManager.HasInstance &&
         PlayerManager.Instance.LocalPlayer &&
         (!Network!.m_PlayerInstance || Network.m_PlayerInstance == PlayerManager.Instance.LocalPlayer));

    public void BroadcastTake(int display, int slot)
    {
        if (!PhotonAuthority.IsOfflineRoom) Network!.TakeProductFromDisplay_Broadcast(display, slot);
    }

    public void BroadcastLabel(int id, bool value)
    {
        if (!PhotonAuthority.IsOfflineRoom) Network!.RequestLabelIconEvent_All(id, value);
        else NetworkOrderManager.Instance.RaiseLabelIconRequest(id, value);
    }
}
