extern alias unity;

using System;
using System.Collections.Generic;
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
    private readonly HashSet<string> hiringDiagnostics = new();
    private readonly Func<string?> notice;
    private readonly Func<int?> reviewOrder;
    private ComputerInteraction? interaction;
    private Computer? computer;
    private HiringTab? hiring;
    private readonly ComputerSurface surface = new();
    private RectTransform? host;
    private PanelView? view;
    private TMP_FontAsset? font;
    private bool open, dirty, hiringActive, focusCard, hiringTooSmall;
    private HiringTabs? professions;
    private bool Modal => editor.Confirming.HasValue || editor.ReviewingSupply ||
        (editor.Editing.HasValue && !bridge.Pending.HasValue);
    private bool HandlingCancel => view is { Alive: true } &&
        view.Selection.CanCancel(open, view.HiringEmbedded && Modal);
    private int dayFinished = -1;
    private long retryAt, nextDiagnostic, retryHiring;
    private int focusRow;
    private Rect geometry;
    private string status = "";
    private Quote? terms;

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
            // Never intercept OnCancel unless the game's forced exit is distinguishable.
            var finish = AccessTools.Method(typeof(PlayerInstance), nameof(PlayerInstance.OnDayFinished));
            var original = AccessTools.Method(typeof(ComputerInteraction), nameof(ComputerInteraction.OnCancel));
            if (finish == null || original == null || patches.Patch(finish,
                prefix: new HarmonyMethod(typeof(ShopPanel), nameof(FinishDay))) == null || patches.Patch(original,
                prefix: new HarmonyMethod(typeof(ShopPanel), nameof(AllowCancel))) == null)
                log("Computer back handling unavailable.");
        }
        catch (Exception ex) { log($"Computer back handling unavailable ({ex.GetType().Name})."); }
    }

    private static Quote? QuoteFor(EmployeeRole role) =>
        StaffController.TryQuote(role, out var cost, out var wage) ? new Quote(cost, wage) : null;

    // PlayerInstance.OnDayFinished calls ComputerInteraction.OnCancel itself. Release
    // the local PC first, even if the player's Escape was already used in this frame.
    private static void FinishDay(PlayerInstance __instance)
    {
        var panel = active;
        if (panel == null) return;
        try
        {
            if (!PlayerManager.HasInstance || PlayerManager.Instance.LocalPlayer != __instance) return;
            panel.dayFinished = Time.frameCount;
            panel.interaction = null;
            panel.input.Reset();
            panel.editor.Cancel();
            panel.Detach();
        }
        catch (Exception ex) { panel.log($"Shop panel day cleanup unavailable ({ex.GetType().Name})."); }
    }

    private PanelControl Control()
    {
        try
        {
            bool menu = EscapeMenuManager.HasInstance && EscapeMenuManager.Instance.IsPauseMenuOpened;
            var escape = Keyboard.current?.escapeKey;
            return input.Control(Time.frameCount, menu, Time.timeScale <= 0,
                escape?.wasPressedThisFrame == true, escape?.isPressed == true);
        }
        catch (Exception)
        {
            // The native menu can be destroyed during a window change. Leave input to the game.
            return PanelControl.GamePause;
        }
    }

    // Leave the game's controls untouched outside the local management window.
    private static bool AllowCancel(ComputerInteraction __instance)
    {
        var panel = active;
        if (panel == null || panel.interaction != __instance || !panel.OwnsComputer()) return true;
        var control = panel.Control();
        if (control == PanelControl.GamePause) return true;
        if (control == PanelControl.ResumeEscape || panel.input.Cancelled(Time.frameCount)) return false;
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

    private bool CanInteract() => dayFinished != Time.frameCount && Control() == PanelControl.Available && OwnsComputer();

    private bool TryActivate() => !dirty && host && CanInteract() &&
        (view is not { HiringEmbedded: true } || !HeldSubmit()) &&
        input.TryActivate(bridge.Current, Time.frameCount);
    private PanelNotices ReadNotices() => new(bridge.Current.HasValue, notice(), reviewOrder());

    private void Diagnostic(string reason)
    {
        if (Environment.TickCount64 < nextDiagnostic) return;
        nextDiagnostic = Environment.TickCount64 + 2000;
        log("Shop panel: " + reason);
    }

    // Attachment can be retried while Unity opens the panel. Do not let a
    // preceding wait hide either the first failing property or a later success.
    private void HiringDiagnostic(string reason)
    {
        if (hiringDiagnostics.Add(reason)) log("Shop panel: " + reason);
    }

    public void Update()
    {
        if (active != this || dayFinished == Time.frameCount || Environment.TickCount64 < retryAt) return;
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
        bool available = Control() == PanelControl.Available;
        bool f8 = available && keys != null && keys.f8Key.wasPressedThisFrame;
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
        if (!available) return;
        cart.Update(current!, bridge.HasFreshSnapshot ? bridge.Current : null, log);
        if (!dirty && editor.Editing.HasValue && view?.Field is { } field && field && !editor.Busy)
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
            DetachHiring();
            host = target;
            hiring = activeHiring;
            var sample = host.GetComponentInChildren<TMP_Text>(true);
            try { font = sample ? sample!.font : null; }
            catch (Exception error) when (hiring)
            {
                font = null;
                HiringDiagnostic($"Hiring tabs fallback at TMP.font ({error.GetType().Name}).");
            }
            dirty = true;
            if (surface.IsFallback) Diagnostic("No native PC canvas, using overlay.");
        }

        bool inHiring = hiring;
        if (inHiring && !surface.IsFallback && !open)
        {
            if (professions != null && !professions.RefreshLayout()) DetachHiring();
            if (professions?.ResizeCard() == true && view is { HiringEmbedded: true, Alive: true })
                view.ResizeEmployeeCard();
            if (professions == null && Environment.TickCount64 >= retryHiring)
            {
                retryHiring = Environment.TickCount64 + 400;
                professions = HiringTabs.Attach(hiring!, SelectProfession, out bool tooSmall, CanInteract, HiringDiagnostic);
                if (hiringTooSmall != tooSmall)
                {
                    hiringTooSmall = tooSmall;
                    dirty = true;
                }
            }
        }
        if (f8)
        {
            if (!open && input.TryUse(Time.frameCount))
            {
                Open();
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

        var selected = open ? null : professions?.Role;
        var newTerms = selected is { } role ? editor.Price(role) : null;
        editor.CheckOffer();
        string currentStatus = selected.HasValue ? editor.HiringStatus : editor.Status;
        if (dirty || view == null || !view.Alive || (!view.HiringEmbedded && geometry != host.rect) || inHiring != hiringActive ||
            (selected.HasValue && !Modal && ActivityChanged()) ||
            !input.Current(bridge.Current) || ((open || inHiring) && (status != currentStatus ||
                      newTerms != terms)))
        {
            terms = newTerms;
            geometry = host.rect;
            hiringActive = inHiring;
            input.Bind(bridge.Current, Time.frameCount);
            status = currentStatus;
            dirty = false;
            PanelFocus? previous = !open && !switched && view is { HiringEmbedded: true, Alive: true }
                ? view.Selection : null;
            input.ObserveFocus(previous);
            view?.Dispose();
            view = selected.HasValue ? new PanelView(professions!, TryActivate)
                : new PanelView(host, font, open, TryActivate);
            Draw(view, previous.GetValueOrDefault());
            return;
        }
        if (!open && !view.HiringEmbedded) return;
        if (open)
        {
            view.ShowNotices(ReadNotices());
        }
        updateValidation?.Invoke();
        var focus = view.UpdateFocus();
        input.ObserveFocus(focus);
        if (keys == null || !focus.CanTab(open, view.HiringEmbedded)) return;
        if (keys.tabKey.wasPressedThisFrame && input.TryUse(Time.frameCount)) view.Tab(focus, keys.shiftKey.isPressed);
        if (keys.enterKey.wasPressedThisFrame || keys.numpadEnterKey.wasPressedThisFrame ||
            keys.spaceKey.wasPressedThisFrame) view.Activate();
    }

    private void SelectProfession(EmployeeRole? role)
    {
        // This discards the local draft only. An in-flight command remains with its session.
        editor.Cancel();
        inlineConfirmation = inlineSupply = false;
        input.ObserveFocus(null);
        focusCard = role.HasValue;
        dirty = true;
        focusRow = 0;
    }

    private void DetachHiring()
    {
        if (professions != null)
        {
            if (!open) SelectProfession(null);
            professions.Dispose();
            professions = null;
        }
        retryHiring = 0;
        hiringTooSmall = false;
        surface.HiringNotice(false);
    }

    private void Open()
    {
        if (editor.ReviewingSupply || editor.Confirming.HasValue) editor.Cancel();
        DetachHiring();
        open = dirty = true;
        focusRow = 0;
    }

    private void Back()
    {
        if (Modal)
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
        DetachHiring();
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
