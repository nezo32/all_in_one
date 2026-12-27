extern alias unity;

using System;
using Il2CppInterop.Runtime;
using TMPro;
using unity::UnityEngine;
using unity::UnityEngine.UI;
using __Project__.Scripts.Computer;
using __Project__.Scripts.Computer.Management.Hiring_Tab;
using Object = unity::UnityEngine.Object;

namespace AllInOne.Mod.UI;

internal sealed class ComputerSurface : IDisposable
{
    private RectTransform? fallback;
    private RectTransform? hint, hiringNotice;
    private long hideAt, nextSearch, retryNativeAt;
    private AppWindow? window;
    private WindowTab? tab;
    private HiringTab? hiring;
    public bool SelectionChanged { get; private set; }

    public static Computer? Local(out ComputerInteraction? interaction)
    {
        var player = PlayerManager.HasInstance ? PlayerManager.Instance.LocalPlayer : null;
        interaction = player ? player!.ComputerInteraction : null;
        if (!interaction) return null;
        var pc = interaction!.CurrentComputer;
        bool directOpen = pc && pc.m_IsOpen;
        if (!pc) pc = interaction.m_Computer;
        if (!pc) return null;
        var current = player!.CurrentInteraction;
        var occupant = pc!.OccupiedPlayer;
        return ComputerAccess.Allowed(current ? current == interaction : null, occupant ? occupant == player : null,
            interaction.PlacingMode || interaction.isInDoorCamera || pc.IsInPlacingMode,
            pc.m_IsOpen || pc.OpenPC, pc.m_ComputerScreen && pc.m_ComputerScreen.activeInHierarchy,
            directOpen) ? pc : null;
    }

    private static RectTransform Overlay(bool interactive)
    {
        var node = new GameObject(interactive ? "AllInOne PC" : "AllInOne F8", Il2CppType.Of<RectTransform>());
        var canvas = node.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32000;
        if (interactive) node.AddComponent<GraphicRaycaster>();
        return node.GetComponent<RectTransform>();
    }

    public void ShowHint()
    {
        hideAt = Environment.TickCount64 + 4000;
        if (!hint) hint = Hint(ComputerAccess.Hint);
    }

    public void HiringNotice(bool show)
    {
        if (!show) Remove(ref hiringNotice);
        else if (!hiringNotice) hiringNotice = Hint(PanelView.NoHiringSpace);
    }

    private static RectTransform Hint(string message)
    {
        var hint = Overlay(false);
        var scaler = hint.gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1280, 720);
        scaler.matchWidthOrHeight = .5f;
        var background = new GameObject("Hint", Il2CppType.Of<RectTransform>()).AddComponent<Image>();
        background.raycastTarget = false;
        background.color = PanelView.Navy;
        var rect = background.rectTransform;
        rect.SetParent(hint, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, 1);
        rect.sizeDelta = new Vector2(650, 88);
        rect.anchoredPosition = new Vector2(0, -50);
        var text = new GameObject("Text", Il2CppType.Of<RectTransform>()).AddComponent<TextMeshProUGUI>();
        text.rectTransform.SetParent(rect, false);
        text.rectTransform.sizeDelta = new Vector2(630, 82);
        text.rectTransform.anchoredPosition = Vector2.zero;
        text.raycastTarget = false;
        text.alignment = TextAlignmentOptions.Center;
        text.color = Color.white;
        text.fontSize = 24;
        if (!text.font || !text.font.HasCharacter('К'))
            foreach (var asset in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
                if (asset && asset.HasCharacter('К') && asset.HasCharacter('ё'))
                {
                    text.font = asset;
                    break;
                }
        text.text = message;
        return hint;
    }

    private static void Remove(ref RectTransform? rect)
    {
        if (rect)
        {
            rect!.gameObject.SetActive(false);
            Object.Destroy(rect.gameObject);
        }
        rect = null;
    }

    public void HideHint(bool entered = false)
    {
        if (hint && (entered || Environment.TickCount64 >= hideAt)) Remove(ref hint);
    }

    private static RectTransform? Usable(Component? owner)
    {
        if (!owner || !owner!.gameObject.activeInHierarchy) return null;
        var rect = owner.GetComponent<RectTransform>();
        if (!rect || rect.rect.width < 1 || rect.rect.height < 1) return null;
        var canvas = rect.GetComponentInParent<Canvas>();
        if (!canvas || !canvas.isActiveAndEnabled) return null;
        var group = rect.GetComponentInParent<CanvasGroup>();
        if (group && (!group.interactable || !group.blocksRaycasts || group.alpha <= 0)) return null;
        return rect;
    }

    private static HiringTab? FindHiring(Component? root)
    {
        if (root && root!.gameObject.activeInHierarchy)
            foreach (var candidate in root.GetComponentsInChildren<HiringTab>())
                if (candidate && candidate.isActiveAndEnabled) return candidate;
        return null;
    }

    public RectTransform Resolve(Computer pc, bool force, out HiringTab? activeHiring)
    {
        activeHiring = null;
        SelectionChanged = false;
        if (Environment.TickCount64 >= retryNativeAt)
        {
            try
            {
                var native = Native(pc, force, out activeHiring);
                if (native)
                {
                    if (fallback is not null) Remove(ref fallback);
                    return native!;
                }
            }
            catch (Exception)
            {
                // A partially constructed or destroyed native window must not
                // prevent opening the independent panel on this same PC.
                activeHiring = null;
                retryNativeAt = Environment.TickCount64 + 2000;
            }
        }
        if (!fallback) fallback = Overlay(true);
        return fallback!;
    }

    // Consult the local PC's own OS. Its canvas can be outside the furniture hierarchy.
    private RectTransform? Native(Computer pc, bool force, out HiringTab? activeHiring)
    {
        var network = pc.NetworkComputer;
        if (network && network.Computer && network.Computer != pc) network = null;
        var os = network ? network!.ComputerOperatingSystem : null;
        var tabs = network ? network!.TabManager : null;
        var app = os ? os!.m_CurrentWindow : null;
        var selected = tabs ? tabs!.currentTab : null;
        var screen = pc.m_ComputerScreen ? pc.m_ComputerScreen.transform : null;
        SelectionChanged = app != window || selected != tab;
        if (force || SelectionChanged || Environment.TickCount64 >= nextSearch)
        {
            nextSearch = Environment.TickCount64 + 300;
            window = app;
            tab = selected;
            hiring = FindHiring(selected) ?? FindHiring(app) ?? FindHiring(pc.m_DesktopCanvas)
                ?? FindHiring(screen) ?? FindHiring(pc);
            if (!hiring && os && os!.m_AppWindows != null)
                foreach (var other in os.m_AppWindows)
                    if ((hiring = FindHiring(other))) break;
        }

        activeHiring = null;
        var parent = hiring ? hiring!.GetComponentInParent<AppWindow>() : null;
        if (hiring)
        {
            var panel = hiring!.OpenPanel;
            var own = hiring.m_Tab;
            bool visible = hiring.isActiveAndEnabled && (!own || own.gameObject.activeInHierarchy) &&
                (!app || !app!.gameObject.activeInHierarchy || !parent || parent == app);
            if (ComputerAccess.InHiring(visible, selected && own ? selected == own : null,
                panel ? panel.activeInHierarchy : null)) activeHiring = hiring;
        }
        return (activeHiring ? Usable(parent) : null) ?? Usable(app) ??
            (activeHiring ? Usable(activeHiring!.GetComponentInParent<Canvas>()) : null) ??
            Usable(pc.m_DesktopCanvas) ?? Usable(screen);
    }

    public bool IsFallback => fallback;

    public void Dispose()
    {
        Remove(ref fallback);
        Remove(ref hint);
        Remove(ref hiringNotice);
        window = null;
        tab = null;
        hiring = null;
        nextSearch = retryNativeAt = 0;
    }
}
