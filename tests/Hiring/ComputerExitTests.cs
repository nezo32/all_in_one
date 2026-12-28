using System;
using System.Linq;
using AllInOne.Core.Persistence;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using __Project__.Scripts.Computer;
using static HiringScene;

internal static class ComputerExitTests
{
    private const string Budget = "Бюджет на день  $0.00";

    public static void Run()
    {
        foreach (bool nativeFirst in new[] { false, true })
        {
            foreach (bool client in new[] { false, true })
                foreach (string state in new[] { "hire", "draft", "F8", "supply", "Esc" })
                    FinishDay(client, nativeFirst, state);
            foreach (float scale in new[] { 1f, 0f })
                foreach (bool closedBeforeInput in new[] { false, true })
                    Resume(nativeFirst, closedBeforeInput, scale);
            Console.WriteLine($"PASS day exit, stale consent, pause menu, resume, held and fresh Esc (nativeFirst={nativeFirst})");
        }
        PendingHire();
    }

    private static void FinishDay(bool client, bool nativeFirst, string state)
    {
        using var ui = new HiringScene(client, state == "supply"
            ? new ShopState { SupplyPending = true, SupplyRevision = 42 } : null);
        ui.Sync();
        ui.Click("Закупщик");
        Button stale;
        switch (state)
        {
            case "draft":
                ui.Click(Budget);
                ui.Field.text = "10";
                ui.Frame();
                stale = ui.Find("Применить");
                break;
            case "F8":
                ui.Frame(keys => keys.f8Key.wasPressedThisFrame = true);
                stale = ui.Find("Обновить");
                break;
            case "supply":
                ui.Click("Сверить поставку");
                ui.Sync();
                stale = ui.Find("Снять паузу");
                break;
            default:
                ui.Click("Нанять");
                stale = ui.Find("Нанять");
                break;
        }
        Check(stale.IsInteractable(), $"Expected active {state} control before day exit");
        var pc = ui.Interaction.CurrentComputer;
        int packets = ui.Local.Packets;
        var snapshot = ui.State;
        void Finish()
        {
            PlayerManager.Instance.LocalPlayer.OnDayFinished();
            stale.onClick.Click();
        }
        ui.Frame(keys =>
        {
            if (state == "Esc")
            {
                keys.escapeKey.wasPressedThisFrame = true;
                if (nativeFirst) ui.Interaction.OnCancel();
            }
            else if (nativeFirst)
            {
                Finish();
                keys.f8Key.wasPressedThisFrame = true;
            }
        }, () =>
        {
            if (state == "Esc" && !nativeFirst) ui.Interaction.OnCancel();
            if (state == "Esc" || !nativeFirst) Finish();
        });
        Check(ui.Interaction.Cancellations == 1 && !ui.Has("Общий магазин") && !ui.Has("Отмена") &&
            ui.Scroll.content == ui.Original && ui.Original.anchoredPosition.y == 600 &&
            ui.Original.gameObject.activeInHierarchy && ui.Active<Button>().Count() == 8 &&
            ui.Scroll.movementType == ScrollRect.MovementType.Elastic, $"Lost native exit or roster for {state}");
        ui.Interaction.CurrentComputer = null!;
        ui.Frame();
        ui.Interaction.CurrentComputer = pc;
        ui.Frame();
        ui.Click("Закупщик");
        ui.Frame(_ => stale.onClick.Click());
        Check(ui.Has("Вакансия") && ui.Has(Budget) && !ui.Has("Отмена") && !ui.Has("Снять паузу") &&
            ui.Local.Packets == packets && !ui.Local.Pending.HasValue && ui.StaffActions.Count == 0 &&
            ui.State.Equals(snapshot), $"Day exit leaked a draft, consent or command for {state}");
        ui.Escape(nativeFirst, forwarded: true);
    }

    private static void Resume(bool nativeFirst, bool closedBeforeInput, float scale)
    {
        using var ui = new HiringScene(client: true);
        ui.Sync();
        ui.Click("Закупщик");
        ui.Click("Нанять");
        ui.Frame(keys => keys.tabKey.wasPressedThisFrame = true);
        ui.Focused("Нанять");
        var menu = EscapeMenuManager.Instance;
        Time.timeScale = scale;
        menu.IsPauseMenuOpened = true;
        void TryClick()
        {
            EventSystem.current.Submit();
            ui.Find("Нанять").onClick.Click();
            ui.Find("Сборщик").onClick.Click();
        }
        ui.Frame(keys =>
        {
            keys.tabKey.wasPressedThisFrame = keys.enterKey.wasPressedThisFrame = keys.f8Key.wasPressedThisFrame = true;
            if (nativeFirst) TryClick();
        }, () => { if (!nativeFirst) TryClick(); });
        ui.Focused("Нанять");
        Check(ui.Has("Вера") && ui.Has("Отмена") && !ui.Has("Общий магазин") && ui.Local.Packets == 0,
            "An action reached hiring through the pause menu");

        void ResumeGame()
        {
            menu.IsPauseMenuOpened = false;
            Time.timeScale = 1;
        }
        ui.Frame(keys =>
        {
            keys.escapeKey.isPressed = keys.escapeKey.wasPressedThisFrame = true;
            if (closedBeforeInput) ResumeGame();
            if (nativeFirst)
            {
                ui.Interaction.OnCancel();
                ResumeGame();
            }
        }, () =>
        {
            if (!nativeFirst)
            {
                ResumeGame();
                ui.Interaction.OnCancel();
            }
        });
        // Only an original call while the menu is still open belongs to the game.
        int forwarded = nativeFirst && !closedBeforeInput ? 1 : 0;
        for (int i = 0; i < 3; i++)
            ui.Frame(keys =>
            {
                keys.escapeKey.isPressed = true;
                if (nativeFirst) ui.Interaction.OnCancel();
            }, () => { if (!nativeFirst) ui.Interaction.OnCancel(); });
        Check(ui.Has("Отмена") && ui.Interaction.Cancellations == forwarded, "Esc leaked from the pause menu");
        ui.Frame(); // key released
        ui.Escape(nativeFirst, forwarded: false);
        ui.Focused("Нанять");
        Check(!ui.Has("Отмена") && ui.Local.Packets == 0, "First fresh Esc did not cancel only the consent");
        ui.Escape(nativeFirst, forwarded: true);
    }

    private static void PendingHire()
    {
        using var ui = new HiringScene(client: true);
        ui.Sync();
        ui.Click("Сборщик");
        ui.Click("Нанять");
        var remote = new PlayerInstance { ComputerInteraction = new ComputerInteraction() };
        remote.OnDayFinished();
        Check(remote.ComputerInteraction.Cancellations == 1 && ui.Has("Отмена"), "Remote exit changed local hiring");
        ui.Click("Нанять");
        PlayerManager.Instance.LocalPlayer.OnDayFinished();
        Check(ui.Interaction.Cancellations == 1 && ui.Local.Pending.HasValue && ui.Local.Packets == 1,
            "Forced exit dropped or repeated an in-flight hire");
        ui.Sync();
        ui.Click("Сборщик");
        Check(ui.Has("В штате") && ui.StaffActions.Count == 1 && ui.Local.Packets == 0, "Lost hire receipt or replay");
        Console.WriteLine("PASS remote day event and one in-flight hire across local forced exit");
    }
}
