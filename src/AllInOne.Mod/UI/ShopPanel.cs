extern alias unity;

using System;
using AllInOne.Core.Employees;
using AllInOne.Mod.Network;
using AllInOne.Mod.Staff;
using HarmonyLib;
using TMPro;
using UnityEngine.InputSystem;
using unity::UnityEngine;
using __Project__.Scripts.Computer;
using __Project__.Scripts.Computer.Management.CustomizationTab;
using __Project__.Scripts.Computer.Management.Hiring_Tab;
using __Project__.Scripts.Computer.Management.MusicPlayerTab;

namespace AllInOne.Mod.UI;

internal sealed partial class ShopPanel : IDisposable
{
    private static ShopPanel? active;
    private readonly Harmony patches = new("sms.allinone.shopui");
    private readonly PhotonBridge bridge;
    private readonly ShopEditor editor;
    private readonly PanelInput input = new();
    private readonly CartNotice cart = new();
    private readonly Action<string> log;
    private readonly Func<string?> notice;
    private readonly Func<int?> reviewOrder;
    private ComputerInteraction? interaction;
    private Computer? computer;
    private HiringTab? hiring;
    private Component? anchor;
    private RectTransform? host;
    private PanelView? view;
    private TMP_FontAsset? font;
    private bool open, staff, dirty, hiringActive;
    private long retryAt, nextSearch;
    private int focusRow;
    private Rect geometry;
    private string status = "";
    private Quote? buyer, picker;

    public ShopPanel(PhotonBridge bridge, Action<string> log, Func<string?> notice, Func<int?> reviewOrder)
    {
        this.bridge = bridge;
        this.log = log;
        this.notice = notice;
        this.reviewOrder = reviewOrder;
        if (active != null) throw new InvalidOperationException("Shop panel already attached.");
        editor = new ShopEditor(bridge, QuoteFor);
        bridge.Reset += Reset;
        active = this;
        try
        {
            var original = AccessTools.Method(typeof(ComputerInteraction), nameof(ComputerInteraction.OnCancel));
            if (original == null || patches.Patch(original,
                prefix: new HarmonyMethod(typeof(ShopPanel), nameof(AllowCancel))) == null)
                log("Computer back handling unavailable.");
        }
        catch (Exception ex) { log($"Computer back handling unavailable ({ex.GetType().Name})."); }
    }

    private static Quote? QuoteFor(EmployeeRole role) =>
        StaffController.TryQuote(role, out var cost, out var wage) ? new Quote(cost, wage) : null;

    // Leave the game's controls untouched outside the local management window.
    private static bool AllowCancel(ComputerInteraction __instance)
    {
        var panel = active;
        if (panel == null || panel.interaction != __instance) return true;
        if (panel.input.Used(Time.frameCount)) return false;
        if (!panel.open || panel.view?.Alive != true) return true;
        if (panel.input.TryUse(Time.frameCount)) panel.Back();
        return false;
    }

    private void Reset()
    {
        input.Reset();
        // Defer Unity teardown to the panel update rather than the network callback.
        cart.Reset();
        updateValidation = null;
        focusRow = 0;
        dirty = true;
    }

    private bool TryActivate() => !dirty && host && anchor && input.TryActivate(bridge.Current, Time.frameCount);
    private PanelNotices ReadNotices() => new(bridge.Current.HasValue, notice(), reviewOrder());

    private bool FindManagement(Computer current)
    {
        // AppWindow alone also matches unrelated apps. Require a known management tab.
        if (host && anchor && (hiring || Environment.TickCount64 < nextSearch)) return true;
        if (!host || !anchor)
        {
            if (view != null) Close();
            host = null;
            font = null;
        }

        nextSearch = Environment.TickCount64 + 500;
        hiring = current.GetComponentInChildren<HiringTab>(true);
        Component? tab = hiring;
        if (!tab) tab = current.GetComponentInChildren<CustomizationTab>(true);
        if (!tab) tab = current.GetComponentInChildren<MusicPlayerTab>(true);
        if (!tab)
        {
            if (view != null) Close();
            anchor = null;
            host = null;
            return false;
        }
        if (anchor == tab && host) return true;
        anchor = tab;
        var management = tab!.GetComponentInParent<AppWindow>(true);
        host = (management ? management!.gameObject : tab.gameObject).GetComponent<RectTransform>();
        if (!host)
        {
            if (view != null) Close();
            return false;
        }
        var sample = tab.GetComponentInChildren<TMP_Text>(true);
        font = sample ? sample!.font : null;
        dirty = true;
        return true;
    }

    public void Update()
    {
        if (active != this || Environment.TickCount64 < retryAt) return;
        try { UpdatePanel(); }
        catch (Exception error)
        {
            retryAt = Environment.TickCount64 + 5000;
            log($"Shop panel unavailable ({error.GetType().Name}).");
            Detach();
        }
    }

    private void UpdatePanel()
    {
        var player = PlayerManager.HasInstance ? PlayerManager.Instance.LocalPlayer : null;
        interaction = player ? player!.ComputerInteraction : null;
        var current = interaction ? interaction!.CurrentComputer : null;
        if (!current || !current!.m_IsOpen)
        {
            if (view != null || computer != null) Detach();
            return;
        }

        if (computer != current)
        {
            Detach();
            computer = current;
        }
        cart.Update(current, bridge.HasFreshSnapshot ? bridge.Current : null, log);
        if (!FindManagement(current)) return;
        if (!host!.gameObject.activeInHierarchy || host.rect.width < 1 || host.rect.height < 1)
        {
            if (view != null) Close();
            return;
        }

        bool inHiring = hiring && hiring!.isActiveAndEnabled;
        var keys = Keyboard.current;
        if (!open && keys != null && keys.f8Key.wasPressedThisFrame && input.TryUse(Time.frameCount)) Open(inHiring);
        if (open && keys != null && keys.escapeKey.wasPressedThisFrame && input.TryUse(Time.frameCount)) Back();
        if (open && !dirty && editor.Editing.HasValue && view?.Field is { } field && field && !editor.Busy)
            editor.Text = field.text;

        var newBuyer = open && staff ? QuoteFor(EmployeeRole.Buyer) : null;
        var newPicker = open && staff ? QuoteFor(EmployeeRole.Picker) : null;
        editor.CheckOffer();
        if (dirty || view == null || !view.Alive || geometry != host.rect || inHiring != hiringActive ||
            !input.Current(bridge.Current) || (open && (status != editor.Status ||
                      newBuyer != buyer || newPicker != picker)))
        {
            buyer = newBuyer;
            picker = newPicker;
            geometry = host.rect;
            hiringActive = inHiring;
            input.Bind(bridge.Current, Time.frameCount);
            status = editor.Status;
            dirty = false;
            view?.Dispose();
            view = new PanelView(host, font, open, TryActivate);
            Draw(view);
            return;
        }
        if (!open) return;
        view.ShowNotices(ReadNotices());
        updateValidation?.Invoke();
        view.UpdateFocus();
        if (keys == null) return;
        if (keys.tabKey.wasPressedThisFrame && input.TryUse(Time.frameCount)) view.Tab(keys.shiftKey.isPressed);
        if (keys.enterKey.wasPressedThisFrame || keys.numpadEnterKey.wasPressedThisFrame ||
            keys.spaceKey.wasPressedThisFrame) view.Activate();
    }

    private void Open(bool personnel)
    {
        staff = personnel && !editor.Editing.HasValue;
        open = dirty = true;
        focusRow = 0;
    }

    private void Back()
    {
        if (editor.Confirming.HasValue || (editor.Editing.HasValue && !editor.Busy))
        {
            editor.Cancel();
            dirty = true;
        }
        else Close();
    }

    private void Close()
    {
        open = false;
        if (!bridge.Pending.HasValue) editor.Cancel();
        view?.Dispose();
        view = null;
        updateValidation = null;
    }

    private void Detach()
    {
        Close();
        cart.Dispose();
        computer = null;
        host = null;
        anchor = null;
        hiring = null;
        font = null;
    }

    public void Dispose()
    {
        if (active != this) return;
        active = null;
        bridge.Reset -= Reset;
        editor.Dispose();
        try { Detach(); }
        finally { patches.UnpatchSelf(); }
    }
}
