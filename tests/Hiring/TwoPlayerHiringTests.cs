using System;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static HiringScene;
using Exchange = System.Func<byte[][], byte[][]>;

internal static class TwoPlayerHiringTests
{
    private static void Confirm(HiringScene ui, string action)
    {
        EventSystem.current.SetSelectedGameObject(null);
        ui.Frame(keys => keys.tabKey.wasPressedThisFrame = true);
        ui.Focused(action);
        ui.Click(action);
        ui.Focused("Отмена");
        ui.Frame(keys => keys.tabKey.wasPressedThisFrame = true);
        ui.Focused(action);
        Check(!ui.Local.Pending.HasValue, "Opening consent sent a command");
    }

    private static void Hide(HiringScene ui)
    {
        ui.Scroll.content.anchoredPosition = Vector2.zero;
        var viewport = ui.Scroll.viewport;
        var button = ui.Selected.transform;
        var top = viewport.InverseTransformPoint(button.TransformPoint(new(0, button.rect.yMax, 0))).y;
        Check(top < viewport.rect.yMin, "Selected confirmation still visible");
    }

    private static void Submit(HiringScene ui) => ui.Frame(keys =>
    {
        keys.enterKey.wasPressedThisFrame = true;
        EventSystem.current.Submit();
    });

    public static void Run()
    {
        using var owner = new HiringScene(viewportHeight: 175, headerHeight: 70);
        owner.Click("Закупщик");
        Confirm(owner, "Нанять");
        Hide(owner);
        byte[][] ExchangePackets(byte[][] requests)
        {
            bool competing = owner.State.Version == 0;
            owner.Host.Process(2, requests);
            if (competing && owner.State.Version == 1)
            {
                // The other player just hired this buyer. Unity dispatches a
                // stale Submit to the owner's old button before its redraw.
                Submit(owner);
                Check(owner.Has("В штате") && !owner.Has("Отмена") && !owner.Local.Pending.HasValue &&
                    owner.StaffActions.Single().Value == (long)EmployeeRole.Buyer, "Stale owner consent survived peer hire");
            }
            else owner.Frame();
            return owner.Host.Drain();
        }
        void HirePicker()
        {
            owner.Click("Сборщик");
            Confirm(owner, "Нанять");
            owner.Click("Нанять", twice: true);
            owner.Sync();
            Check(owner.Has("В штате") && owner.Has("Матвей") && owner.StaffActions.Count == 2 &&
                owner.StaffActions[1].Value == (long)EmployeeRole.Picker, "Picker not hired by owner");
            Check(owner.Host.Drain().Length == 1, "Expected a single broadcast lost while the peer was away");
        }

        using var peer = new PlayerContext();
        peer.Bind((Action<Exchange, Action>)RunPeer)(ExchangePackets, HirePicker);
        Check(owner.State.Version == 3 && owner.State.Roster.BuyerHired && !owner.State.Roster.PickerHired &&
            owner.Has("Вакансия") && owner.Has("Матвей") && owner.StaffActions.Count == 3 &&
            owner.StaffActions[2].Action == SessionAction.Fire && owner.StaffActions[2].Value == (long)EmployeeRole.Picker,
            "Peer dismissal did not update the owner's open card exactly once");
        Console.WriteLine("PASS two 1377x726 hiring panels, stale hidden consent, PC exit, missed broadcast, reconnect, pause and shared dismissal");
    }

    private static void RunPeer(Exchange exchange, Action hirePicker)
    {
        var local = new PhotonBridge(2, () => throw new InvalidOperationException("Peer became host"));
        using var ui = new HiringScene(viewportHeight: 175, headerHeight: 70, connection: local);
        void Sync()
        {
            local.Process(1, exchange(local.Drain()));
            ui.Frame();
            Check(local.HasFreshSnapshot && !local.Pending.HasValue, "Peer has no acknowledged snapshot");
        }
        ui.Click("Закупщик");
        Check(ui.Has("Проверяем штат…") && !ui.Has("Нанять"), "Exposed a vacancy before the initial reply");
        Sync();
        Confirm(ui, "Нанять");
        Hide(ui);
        Submit(ui);
        Check(local.Packets == 0 && ui.Has("Отмена") && ui.Scroll.content.anchoredPosition.y > 0,
            "Hidden peer confirmation submitted or remained out of view");
        ui.Click("Нанять", twice: true);
        Check(local.Packets == 1, "Double click sent more than one request");
        Sync();
        Check(ui.Has("В штате") && ui.Has("Вера"), "Client missed its own hire receipt");

        ui.Click("Сборщик");
        Confirm(ui, "Нанять");
        var stale = ui.Find("Нанять");
        var pc = ui.Interaction.CurrentComputer;
        ui.Interaction.CurrentComputer = null!;
        ui.Frame(_ => stale.onClick.Click());
        Check(local.Packets == 0 && ui.Active<Button>().Count() == 8 && !ui.Has("Закупщик") && !ui.Has("Сборщик") &&
            ui.Scroll.content == ui.Original && ui.Original.anchoredPosition.y == 600,
            "Leaving the PC submitted a command or left mod tabs on the native screen");
        ui.Escape(nativeFirst: true, forwarded: true);
        local.Exit();
        hirePicker();
        local.Join();
        ui.Interaction.CurrentComputer = pc;
        ui.Frame();
        ui.Click("Сборщик");
        Check(!ui.Has("Нанять") && !ui.Has("Уволить") && ui.Has("Проверяем штат…"),
            "Reopening the PC trusted the pre-disconnect vacancy");
        Sync();
        ui.Frame(_ => stale.onClick.Click());
        Check(ui.Has("В штате") && ui.Has("Матвей") && !ui.Has("Отмена") && local.Packets == 0,
            "Missed hire did not recover or old button remained active");

        Confirm(ui, "Уволить");
        Time.timeScale = 0;
        ui.Escape(nativeFirst: true, forwarded: true);
        Time.timeScale = 1;
        ui.Escape(nativeFirst: false, forwarded: false);
        Check(!ui.Has("Отмена") && local.Packets == 0, "Pause or Escape submitted dismissal");
        Confirm(ui, "Уволить");
        Hide(ui);
        Submit(ui);
        Check(local.Packets == 0 && ui.Has("Отмена"), "Hidden dismissal accepted");
        ui.Click("Уволить", twice: true);
        Sync();
        Check(ui.Has("Вакансия") && local.Current is { Version: 3, Roster: { BuyerHired: true, PickerHired: false } },
            "Wrong peer roster after dismissal");
        ui.Escape(nativeFirst: true, forwarded: true);
    }
}
