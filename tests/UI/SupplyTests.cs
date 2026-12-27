using System;
using AllInOne.Core.Employees;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;
using AllInOne.Mod.UI;

internal static class SupplyTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Run()
    {
        const long token = (1L << 49) + 17;
        long now = 0;
        var saved = new ShopState
        {
            SupplyRevision = token, SupplyPending = true, Roster = new RosterSnapshot(true, true, null, null)
        };
        var host = new Node(() => SessionHost.Restore(saved, (_, _) => throw new Exception("Unexpected hire")),
            () => now);
        var peer = new Node(() => throw new Exception("Created host on peer"), () => now);
        using var owner = new ShopEditor(host, _ => null);
        using var client = new ShopEditor(peer, _ => null);
        void RoundTrip()
        {
            peer.Transfer(host);
            host.Transfer(peer);
        }
        void Read()
        {
            client.ReviewSupply();
            client.ReviewSupply();
            Check(client.ReviewingSupply && !client.ConfirmSupply() && !client.CanRefresh &&
                client.Status == "Ждём ответ…" && peer.Outbox.Count == 1 &&
                SessionReply.TryRequest(peer.Outbox.Peek(), out _), "First click only reads the host once");
            RoundTrip();
            Check(client.CanConfirmSupply && peer.Outbox.Count == 0, "Fresh read required before confirmation");
        }

        host.Join(1);
        peer.Join(2);
        Check(!client.CanReviewSupply && !client.ConfirmSupply(), "No check while joining");
        RoundTrip();
        var roster = host.Host!.Roster;
        var buyer = HiringRow.For(EmployeeRole.Buyer, peer.Current, null, false);
        var picker = HiringRow.For(EmployeeRole.Picker, peer.Current, null, false);
        Check(buyer.SupplyPaused && buyer.Paused && buyer.Activity("ПК занят") == HiringRow.SupplyPause &&
            !picker.SupplyPaused && picker.Activity("Собирает заказ") == "Собирает заказ",
            "Supply warning outranks zero budget and never displaces picker activity");
        Check(!client.ConfirmSupply() && !owner.ConfirmSupply(), "No blind confirmation on either endpoint");
        var input = new PanelInput();
        var cancel = new PanelFocus(4);
        input.Bind(peer.Current, 1);
        client.ReviewSupply();
        Check(input.RestoreSupplyFocus(cancel, false, true, peer.Refreshing), "Review selects Cancel");
        client.Cancel();
        Check(!client.CanReviewSupply && peer.Refreshing, "Esc before the read returns leaves the row disabled");
        Check(input.RestoreSupplyFocus(cancel, true, false, peer.Refreshing) &&
            input.RestoreSupplyFocus(default, false, false, peer.Refreshing),
            "Waiting redraws never advance to a different control");
        RoundTrip();
        input.Bind(peer.Current, 2);
        Check(client.CanReviewSupply && input.RestoreSupplyFocus(default, false, false, peer.Refreshing) &&
            !input.RestoreSupplyFocus(default, false, false, peer.Refreshing) && !client.ConfirmSupply(),
            "Late reply returns focus to the review button once without consent");
        foreach (PanelFocus? moved in new PanelFocus?[] { new(2), new(null, Foreign: true), null })
        {
            input.RestoreSupplyFocus(cancel, true, false, true);
            input.ObserveFocus(moved);
            Check(!input.RestoreSupplyFocus(default, false, false, false),
                "Changing selection or leaving the tab cancels the deferred return");
        }
        input.RestoreSupplyFocus(cancel, true, false, true);
        Check(!input.RestoreSupplyFocus(new PanelFocus(null, Foreign: true), false, false, false),
            "Native control selected on the response frame keeps focus");
        input.RestoreSupplyFocus(cancel, true, false, true);
        input.Reset();
        Check(!input.RestoreSupplyFocus(default, false, false, false) &&
            input.RestoreSupplyFocus(cancel, true, false, false) &&
            !input.RestoreSupplyFocus(default, false, false, false),
            "Session reset forgets pending focus and immediate cancellation still returns once");
        Console.WriteLine("PASS early Escape, delayed reply, selection changes and session reset");
        Read();
        client.Edit(SessionAction.SetDailyBudget);
        client.Confirm(EmployeeRole.Picker);
        Check(client.Editing == null && client.Confirming == null && !client.Submit(peer.State.Version),
            "A review cannot turn into a settings or staffing command");
        client.Cancel();
        Check(!client.ConfirmSupply() && peer.Outbox.Count == 0 && roster.SupplyReview == token,
            "Cancel, section change or leaving the PC discards consent");
        owner.ReviewSupply();
        Check(owner.CanConfirmSupply && host.Pending == null && roster.SupplyReview == token,
            "Local owner's first click reads without mutation");
        owner.Cancel();
        host.Transfer(peer);
        Read();
        Check(client.ConfirmSupply() && !client.ConfirmSupply() && !client.CanReviewSupply &&
            client.Status == "Ждём ответ…" && peer.Outbox.Count == 1 &&
            SessionCodec.TryDecodeCommand(peer.Outbox.Peek(), out var command) &&
            command.Action == SessionAction.ConfirmSupply && command.Value == token &&
            command.SessionId == peer.State.SessionId && command.ExpectedVersion == peer.State.Version,
            "Exactly one command with the full original token and shop version");
        RoundTrip();
        Check(!client.Busy && !client.CanReviewSupply && !owner.CanReviewSupply && client.Status == "" &&
            peer.State.SupplyReview == 0 && host.State.Equals(peer.State) &&
            HiringRow.For(EmployeeRole.Buyer, peer.Current, null, false).Activity(null)!.Contains("$0"),
            "Acknowledgement restores actual budget status without a delivery claim");
        input.RestoreSupplyFocus(cancel, true, false, true);
        input.Bind(peer.Current, 3);
        Check(!input.RestoreSupplyFocus(default, false, false, false), "A removed supply row drops focus");
        Console.WriteLine("PASS shared supply warning, read, cancel, 64-bit confirmation, one submission");

        roster.RequireSupplyReview();
        host.Publish();
        host.Transfer(peer);
        Read();
        owner.Edit(SessionAction.SetDailyBudget);
        owner.Text = "5";
        Check(owner.Submit(host.State.Version), "Competing budget change");
        host.Frame();
        host.Transfer(peer);
        Check(!client.ReviewingSupply && !client.ConfirmSupply() && client.Status.Contains("Данные изменились"),
            "Same supply, newer shop version invalidates consent");
        roster.RequireSupplyReview(); // Host has not broadcast the changed supply yet.
        client.ReviewSupply();
        RoundTrip();
        Check(!client.ReviewingSupply && !client.ConfirmSupply() && client.Status.Contains("Сверьте ещё раз"),
            "First read detects a replacement supply without adopting it for confirmation");
        Read();
        peer.CanSend = false;
        Check(!client.ConfirmSupply() && !client.ReviewingSupply && !client.ConfirmSupply() &&
            client.Status.Contains("Не удалось отправить"), "Transport refusal requires a new review");
        peer.CanSend = true;
        Read();
        Check(client.ConfirmSupply(), "Queue confirmation before timeout");
        peer.Outbox.Clear();
        now += 8001;
        peer.Frame();
        Check(client.Busy && !client.ConfirmSupply() && peer.Outbox.Count == 1 &&
            SessionReply.TryRequest(peer.Outbox.Peek(), out _), "Timeout reads without replay");
        RoundTrip();
        Check(client.CanReviewSupply && !client.ConfirmSupply() && client.Status.Contains("автозакупок"),
            "A fresh snapshot after timeout requires a new review");
        Read();
        peer.Exit();
        peer.Join(2);
        RoundTrip();
        Check(!client.ReviewingSupply && client.CanReviewSupply && !client.ConfirmSupply(),
            "Rejoining the same shop cannot reuse previous consent");
        roster.RequireSupplyReview();
        owner.ReviewSupply();
        Check(!owner.ReviewingSupply && owner.CanReviewSupply && !owner.ConfirmSupply() &&
            owner.HiringStatus.Contains("Данные изменились"), "Local review re-reads unpublished supply changes");
        roster.RequireSupplyReview();
        host.Publish();
        Check(owner.HiringStatus.Contains("Сверьте ещё раз"), "Another supply update must not hide the warning");
        owner.ReviewSupply();
        Check(owner.ConfirmSupply() && !owner.ConfirmSupply(), "Host confirms separately, once");
        host.Frame();
        host.Transfer(peer);
        Check(!owner.Busy && !client.CanReviewSupply && roster.SupplyReview == 0 && peer.State.Equals(host.State),
            "Host and client converge");
        Console.WriteLine("PASS changed supply and budget, failed send, timeout, reconnect, host review");

        host.Exit();
        saved.Roster = default;
        host.Join(1);
        var vacancy = HiringRow.For(EmployeeRole.Buyer, host.Current, new Quote(1, 1), false);
        Check(owner.CanReviewSupply && vacancy is { Hired: false, SupplyPaused: true, Enabled: true } &&
            vacancy.Activity(null) == HiringRow.SupplyPause && !owner.ConfirmSupply(),
            "A disputed purchase before hiring remains visible in a new session without inheriting consent");

        foreach (var layout in new[] { new SupplyLayout(580, 38, true), new SupplyLayout(580, 49, true),
            new SupplyLayout(705, 58, false), new SupplyLayout(960, 66, false) })
            Check(layout.TextWidth >= 260 && layout.FirstWidth >= 160 && layout.ConfirmWidth >= 112 &&
                layout.FirstX + layout.FirstWidth + 8 <= layout.ConfirmX &&
                layout.ConfirmX + layout.ConfirmWidth <= layout.Width && layout.ButtonHeight >= 36 &&
                layout.ButtonTop >= 0 && layout.ButtonTop + layout.ButtonHeight <= layout.Height,
                "Separate hit targets in the compact and full rows with and without footer");
        Console.WriteLine("PASS supply review and confirmation geometry");
    }
}
