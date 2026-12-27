using System;
using Photon.Pun;

namespace AllInOne.Mod.Network;

// Native solo has no Photon Room. Its generation changes even for a reload
// of the same file in the same scene, and can never alias a real room pointer.
internal readonly record struct ShopSession(IntPtr Room, long Generation, bool Offline)
{
    public bool Native => Generation != 0;
    public bool Active => Native || Room != IntPtr.Zero;
}

internal static class PhotonAuthority
{
    // Used only by the local queue. Offline rooms never receive or send Photon events.
    internal const int OfflineActor = 1;

    // Installed only while the native save and menu hooks are active.
    internal static Func<long>? NativeGeneration { get; set; }

    internal static ShopSession Current
    {
        get
        {
            // Observe transport changes even when a PUN room takes precedence.
            long generation = NativeGeneration?.Invoke() ?? 0;
            if (PhotonNetwork.InRoom)
                return PhotonNetwork.CurrentRoom is { } room
                    ? new ShopSession(room.Pointer, 0, PhotonNetwork.OfflineMode) : default;
            return generation != 0 ? new ShopSession(default, generation, true) : default;
        }
    }

    internal static bool IsOfflineRoom => Current.Offline;

    internal static bool IsLocalMaster => Current is { Active: true } session &&
        (session.Offline || (PhotonNetwork.IsMasterClient &&
            PhotonNetwork.LocalPlayer?.ActorNumber is > 0 &&
            PhotonNetwork.LocalPlayer.ActorNumber == PhotonNetwork.MasterClient?.ActorNumber));
}
