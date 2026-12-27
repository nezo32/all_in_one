using Photon.Pun;

namespace AllInOne.Mod.Network;

internal static class PhotonAuthority
{
    // Used only by the local queue. Offline rooms never receive or send Photon events.
    internal const int OfflineActor = 1;

    internal static bool IsOfflineRoom =>
        PhotonNetwork.OfflineMode && PhotonNetwork.InRoom && PhotonNetwork.CurrentRoom != null;

    internal static bool IsLocalMaster => PhotonNetwork.InRoom && PhotonNetwork.CurrentRoom != null &&
        (PhotonNetwork.OfflineMode || (PhotonNetwork.IsMasterClient &&
            PhotonNetwork.LocalPlayer?.ActorNumber is > 0 &&
            PhotonNetwork.LocalPlayer.ActorNumber == PhotonNetwork.MasterClient?.ActorNumber));
}
