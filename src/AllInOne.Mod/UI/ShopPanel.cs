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
using __Project__.Scripts.Computer.Management.Hiring_Tab;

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
    private readonly ComputerSurface surface = new();
    private RectTransform? host;
    private PanelView? view;
    private TMP_FontAsset? font;
    private bool open, staff, dirty, hiringActive, hiringFallback;
    private bool HandlingCancel => view is { Alive: true } &&
        view.Selection.CanCancel(open, view.HiringEmbedded && (editor.Confirming.HasValue || editor.ReviewingSupply));
    private long retryAt, nextDiagnostic;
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
        if (panel == null || panel.interaction != __instance || !panel.OwnsComputer()) return true;
        if (panel.input.Cancelled(Time.frameCount)) return false;
        if (!panel.HandlingCancel) return true;
        if (panel.input.TryCancel(Time.frameCount)) panel.Back();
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

    private bool OwnsComputer()
    {
        try { return computer && ComputerSurface.Local(out _) == computer; }
        catch (Exception) { return false; } // Do not interrupt the game's own OnCancel during teardown.
    }

    private bool TryActivate() => !dirty && host && OwnsComputer() &&
        input.TryActivate(bridge.Current, Time.frameCount);
    private PanelNotices ReadNotices() => new(bridge.Current.HasValue, notice(), reviewOrder());

    private void Diagnostic(string reason)
    {
        if (Environment.TickCount64 < nextDiagnostic) return;
        nextDiagnostic = Environment.TickCount64 + 2000;
        log("Shop panel: " + reason);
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
        var keys = Keyboard.current;
        bool f8 = keys != null && keys.f8Key.wasPressedThisFrame;
        var current = ComputerSurface.Local(out interaction);
        surface.HideHint(current);
        if (!current)
        {
            if (view != null || computer is not null) Detach();
            if (f8)
            {
                surface.ShowHint();
                Diagnostic("F8 outside local PC, showing hint.");
            }
            return;
        }

        if (computer != current)
        {
            Detach();
            computer = current;
        }
        cart.Update(current!, bridge.HasFreshSnapshot ? bridge.Current : null, log);
        if (open && !dirty && editor.Editing.HasValue && view?.Field is { } field && field && !editor.Busy)
            editor.Text = field.text;
        var target = surface.Resolve(current!, f8, out var activeHiring);
        bool switched = host != target || hiring != activeHiring || (!open && surface.SelectionChanged);
        if (editor.ReviewingSupply && (switched || surface.SelectionChanged))
        {
            editor.Cancel();
            dirty = true;
        }
        if (switched)
        {
            if (!open && editor.Confirming.HasValue) editor.Cancel();
            host = target;
            hiring = activeHiring;
            var sample = host.GetComponentInChildren<TMP_Text>(true);
            font = sample ? sample!.font : null;
            dirty = true;
            if (surface.IsFallback) Diagnostic("No native PC canvas, using overlay.");
        }

        bool inHiring = hiring;
        if (f8)
        {
            if (!open && input.TryUse(Time.frameCount))
            {
                if (editor.Confirming.HasValue) editor.Cancel();
                Open(inHiring && view?.HiringEmbedded != true);
            }
            Diagnostic($"F8 local PC, hiring={inHiring}, overlay={surface.IsFallback}, snapshot={bridge.Current.HasValue}.");
        }
        if (keys != null && keys.escapeKey.wasPressedThisFrame && HandlingCancel &&
            input.TryCancel(Time.frameCount)) Back();
        // A new Canvas may not have a layout yet. Retain F8 for this PC only.
        if (host!.rect.width < 1 || host.rect.height < 1)
        {
            view?.Dispose();
            view = null;
            return;
        }

        bool showStaff = open ? staff : inHiring;
        var newBuyer = showStaff ? editor.Price(EmployeeRole.Buyer) : null;
        var newPicker = showStaff ? editor.Price(EmployeeRole.Picker) : null;
        editor.CheckOffer();
        string currentStatus = showStaff ? editor.HiringStatus : editor.Status;
        if (dirty || view == null || !view.Alive || geometry != host.rect || inHiring != hiringActive ||
            (showStaff && !editor.Confirming.HasValue && ActivityChanged()) ||
            !input.Current(bridge.Current) || ((open || inHiring) && (status != currentStatus ||
                      newBuyer != buyer || newPicker != picker)))
        {
            buyer = newBuyer;
            picker = newPicker;
            geometry = host.rect;
            hiringActive = inHiring;
            input.Bind(bridge.Current, Time.frameCount);
            status = currentStatus;
            dirty = false;
            PanelFocus? previous = !open && !switched && view is { HiringEmbedded: true, Alive: true }
                ? view.Selection : null;
            input.ObserveFocus(previous);
            view?.Dispose();
            view = new PanelView(host, font, open, TryActivate);
            Draw(view, previous.GetValueOrDefault());
            return;
        }
        if (!open && !view.HiringEmbedded) return;
        if (open)
        {
            view.ShowNotices(ReadNotices());
            updateValidation?.Invoke();
        }
        var focus = view.UpdateFocus();
        input.ObserveFocus(focus);
        if (keys == null || !focus.CanTab(open, view.HiringEmbedded)) return;
        if (keys.tabKey.wasPressedThisFrame && input.TryUse(Time.frameCount)) view.Tab(focus, keys.shiftKey.isPressed);
        if (keys.enterKey.wasPressedThisFrame || keys.numpadEnterKey.wasPressedThisFrame ||
            keys.spaceKey.wasPressedThisFrame) view.Activate();
    }

    private void Open(bool personnel)
    {
        if (editor.ReviewingSupply) editor.Cancel();
        if (!open) hiringFallback = personnel || (hiring && view?.HiringEmbedded != true);
        staff = personnel && !editor.Editing.HasValue;
        open = dirty = true;
        focusRow = 0;
    }

    private void Back()
    {
        if (editor.ReviewingSupply || editor.Confirming.HasValue || (editor.Editing.HasValue && !editor.Busy))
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
        surface.Dispose();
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
