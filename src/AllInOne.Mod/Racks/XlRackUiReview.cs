extern alias unity;

using System;
using AllInOne.Mod.UI;
using TMPro;
using UnityEngine.InputSystem;
using unity::UnityEngine;
using unity::UnityEngine.UI;

namespace AllInOne.Mod.Racks;

// A review never calls a purchase API. Two separate native button activations
// acknowledge the discrepancy. A third, fresh activation can add a new item.
internal static partial class XlRackUi
{
    // Co-op keeps the clock running behind Escape. Check the menu as well
    // as the time scale, including callbacks arriving before the next Update.
    private static bool ReviewAvailable()
    {
        try
        {
            var escape = Keyboard.current?.escapeKey;
            return Time.timeScale > 0 && escape?.isPressed != true && escape?.wasPressedThisFrame != true &&
                !(EscapeMenuManager.HasInstance && EscapeMenuManager.Instance.IsPauseMenuOpened);
        }
        catch (Exception) { return false; }
    }

    private sealed class Prompt
    {
        internal readonly FurnitureSalesItem Row;
        internal readonly Button Button;
        internal readonly TMP_Text Label;
        internal readonly string Text;
        internal readonly XlAvailability Stage;
        internal readonly int Frame = Time.frameCount;
        internal readonly long Earliest = Environment.TickCount64 + 650;
        internal bool Released;
        internal Prompt(FurnitureSalesItem row, Button button, TMP_Text label, XlAvailability stage)
        {
            Row = row;
            Button = button;
            Label = label;
            Text = label.text;
            Stage = stage;
        }
        internal bool Visible()
        {
            if (!ReviewAvailable() || !Row || !Row.isActiveAndEnabled || Row.m_ProductID != Id || Row.m_ProductId != Id ||
                !Button || !Button.isActiveAndEnabled || !Label || !Label.isActiveAndEnabled ||
                Label.text != Text || Label.isTextOverflowing || Label.canvasRenderer.cull) return false;
            var viewer = Row.m_ShelvesViewer;
            var pc = ComputerSurface.Local(out _);
            return pc && viewer && viewer.isActiveAndEnabled && viewer.m_computerRef == pc &&
                viewer.ShoppingCart == watched && viewer.m_ShelvesSalesItems.Contains(Row);
        }

        internal bool Fresh() => Released && Time.frameCount != Frame && Environment.TickCount64 >= Earliest &&
            Visible() && Button.IsInteractable() &&
            (Mouse.current?.leftButton.wasReleasedThisFrame == true ||
             Keyboard.current?.enterKey.wasPressedThisFrame == true ||
             Keyboard.current?.numpadEnterKey.wasPressedThisFrame == true ||
             Keyboard.current?.spaceKey.wasPressedThisFrame == true ||
             Gamepad.current?.buttonSouth.wasPressedThisFrame == true);
    }

    private static Prompt? prompt;
    private static FurnitureSalesItem? confirm;
    internal static bool AwaitingNewClick { get; private set; }

    internal static void ReviewTick()
    {
        if (prompt is not { } shown) return;
        try
        {
            if (shown.Visible())
            {
                if (shown.Frame != Time.frameCount &&
                    Keyboard.current?.enterKey.isPressed != true && Keyboard.current?.spaceKey.isPressed != true &&
                    Keyboard.current?.numpadEnterKey.isPressed != true && Mouse.current?.leftButton.isPressed != true &&
                    Gamepad.current?.buttonSouth.isPressed != true) shown.Released = true;
                return;
            }
        }
        catch (Exception) { }
        CancelPrompt();
    }

    private static void CancelPrompt()
    {
        prompt = null;
        confirm = null;
    }

    private static void Present(FurnitureSalesItem row, Button? button, XlAvailability stage)
    {
        if (!button || (stage != XlAvailability.Verify && stage != XlAvailability.Confirm &&
                       !(stage == XlAvailability.Ready && AwaitingNewClick))) return;
        var label = button!.GetComponentInChildren<TMP_Text>(true);
        if (!label || string.IsNullOrWhiteSpace(label.text)) return;
        if (prompt is { } old && old.Row == row && old.Button == button && old.Label == label &&
            old.Text == label.text && old.Stage == stage) return;
        var next = new Prompt(row, button, label, stage);
        if (!next.Visible()) return;
        prompt = next;
    }

    internal static bool Review(FurnitureSalesItem row)
    {
        if (!ReviewAvailable()) { CancelPrompt(); return false; }
        if (prompt is not { } shown || shown.Row != row || !shown.Fresh()) return false;
        if (shown.Stage == XlAvailability.Verify)
        {
            confirm = row;
            return false;
        }
        if (shown.Stage != XlAvailability.Confirm || confirm != row || !XlRackPersistence.AcknowledgeReview())
            return false;
        CancelPrompt();
        AwaitingNewClick = true;
        return true;
    }

    internal static bool FreshAfterReview(FurnitureSalesItem row)
    {
        if (!AwaitingNewClick) return true;
        if (prompt is not { Stage: XlAvailability.Ready } next || next.Row != row || !next.Fresh()) return false;
        AwaitingNewClick = false;
        CancelPrompt();
        return true;
    }
}
