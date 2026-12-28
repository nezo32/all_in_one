using System;
using System.Collections.Generic;
using System.Linq;
using AllInOne.Core.Persistence;
using AllInOne.Core.Session;
using AllInOne.Mod.Network;
using AllInOne.Mod.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using __Project__.Scripts.Computer;
using __Project__.Scripts.Computer.Management.Hiring_Tab;

internal sealed class HiringScene : IDisposable
{
    public readonly ComputerInteraction Interaction = new();
    public readonly ScrollRect Scroll;
    public readonly RectTransform Original;
    public readonly RectTransform Header, Strip;
    public readonly PhotonBridge Local;
    private readonly PhotonBridge? host;
    public PhotonBridge Host => host ?? throw new InvalidOperationException("Host runs in another context");
    public readonly List<SessionCommand> StaffActions = new();
    public SessionSnapshot State => Host.Current!.Value;
    private readonly ShopPanel panel;
    private readonly GameObject screen = new("Desktop");
    private readonly List<string> errors = new();
    public const string Attached = "Shop panel: Hiring tabs attached (8 native + 2).";
    public string? ExpectedDiagnostic;
    public readonly List<string> Diagnostics = new();

    public HiringScene(bool client = false, ShopState? saved = null, float viewportHeight = 424,
        float headerHeight = 110, bool noHeaderSpace = false, PhotonBridge? connection = null,
        Action<HiringScene, HiringTab>? prepare = null)
    {
        Time.timeScale = 1;
        EscapeMenuManager.HasInstance = true;
        EscapeMenuManager.Instance.IsPauseMenuOpened = false;
        EventSystem.current = new();
        var pc = screen.AddComponent<Computer>();
        pc.m_IsOpen = true;
        pc.m_ComputerScreen = screen;
        pc.m_DesktopCanvas = screen.AddComponent<Canvas>();
        screen.transform.sizeDelta = new(1377, 726);
        if (noHeaderSpace)
            PanelView.Node(screen.transform, "Stock title", -2000, -1000, 4000, 2000)
                .gameObject.AddComponent<TextMeshProUGUI>();
        Interaction.CurrentComputer = pc;
        PlayerManager.Instance.LocalPlayer = pc.OccupiedPlayer =
            new PlayerInstance { ComputerInteraction = Interaction, CurrentInteraction = Interaction };

        var tab = screen.AddComponent<HiringTab>();
        Header = PanelView.Node(screen.transform, "Header mask", 190, 106, 995, headerHeight);
        Header.gameObject.AddComponent<RectMask2D>();
        var strip = Strip = PanelView.Node(Header, "Header", 0, 0, 995, 44);
        strip.gameObject.AddComponent<LayoutGroup>();
        string[] labels = ["Кладовщик", "Консультант", "Кассир", "Мороженщик", "Уборщик", "Пекарь", "Охранник", "Курьер"];
        for (int i = 0; i < labels.Length; i++)
        {
            var entry = PanelView.Node(strip, "Native", i * 125, 0, 120, 44).gameObject;
            var button = entry.AddComponent<Button>();
            tab.m_TabButtons.Add(button);
            entry.AddComponent<Image>().raycastTarget = false; // Unrelated graphic before the real background.
            var background = PanelView.Node(entry.transform, "Background", 0, 0, 0, 0);
            background.anchorMin = Vector2.zero;
            background.anchorMax = new(1, 1);
            button.targetGraphic = tab.m_TabBackgrounds[i] = background.gameObject.AddComponent<Image>();
            var label = tab.m_TabLabels[i] = PanelView.Node(entry.transform, "Label", 0, 0, 120, 44)
                .gameObject.AddComponent<TextMeshProUGUI>();
            label.text = labels[i];
        }
        tab.m_TabButtons[6].interactable = false;
        var area = PanelView.Node(screen.transform, "Scroll", 185, 155, 1006, 477);
        Scroll = area.gameObject.AddComponent<ScrollRect>();
        Scroll.viewport = PanelView.Node(area, "Mask", 0, 0, 975, viewportHeight);
        Scroll.viewport.gameObject.AddComponent<RectMask2D>();
        Original = Scroll.content = PanelView.Node(Scroll.viewport, "Guards", 0, -600, 975, 1024);
        tab.m_Lists[6] = new ListPanel { m_Content = Original };
        prepare?.Invoke(this, tab);

        if (connection == null)
        {
            host = new PhotonBridge(1, () => SessionHost.Restore(saved, command =>
            {
                StaffActions.Add(command);
                return CommandResult.Applied;
            }));
            host.Join();
        }
        Local = connection ?? (client ? new PhotonBridge(2, () => throw new InvalidOperationException("Client became host")) : Host);
        if (Local != host) Local.Join();
        panel = new ShopPanel(Local, Log, () => null, () => null);
        Frame();
        Check(HarmonyLib.Harmony.Prefix != null, "OnCancel prefix was not installed");
    }

    private void Log(string line)
    {
        Diagnostics.Add(line);
        if (line != Attached && line != ExpectedDiagnostic &&
            !line.StartsWith("Shop panel: F8 local PC,") && !line.StartsWith("Shop panel: Not enough room"))
            errors.Add(line);
    }

    public static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    public IEnumerable<T> Active<T>() => screen.GetComponentsInChildren<T>();
    public bool Has(string label) => Active<TMP_Text>().Any(t => t.text == label);
    public Button Find(string label) => Active<Button>().Single(b => b.GetComponentInChildren<TMP_Text>().text == label);
    public TMP_InputField Field => Active<TMP_InputField>().Single();
    public GameObject Selected => EventSystem.current.currentSelectedGameObject;
    public void Focused(string label)
    {
        var target = Find(label);
        Check(Selected == target.gameObject && target.GetComponent<Outline>().enabled, "Missing focus on " + label);
    }

    public void Frame(Action<Keyboard>? before = null, Action? after = null)
    {
        Time.frameCount++;
        Keyboard.current = new();
        before?.Invoke(Keyboard.current);
        panel.Update();
        after?.Invoke();
        Check(errors.Count == 0, string.Join(", ", errors));
    }

    public void Click(string label, bool twice = false)
    {
        var button = Find(label);
        Check(button.IsInteractable(), "Disabled button " + label);
        Frame(_ =>
        {
            button.onClick.Click();
            if (twice) button.onClick.Click();
        });
    }

    public void Escape(bool nativeFirst, bool forwarded)
    {
        int before = Interaction.Cancellations;
        Frame(keys =>
        {
            keys.escapeKey.wasPressedThisFrame = true;
            if (nativeFirst) Interaction.OnCancel();
        }, () => { if (!nativeFirst) Interaction.OnCancel(); });
        Check(Interaction.Cancellations - before == (forwarded ? 1 : 0),
            $"Esc forwarded incorrectly (nativeFirst={nativeFirst}, forwarded={forwarded})");
    }

    public void Sync()
    {
        if (Local == Host) Host.Process();
        else
        {
            Local.FlushTo(Host);
            Host.FlushTo(Local);
        }
        Frame();
        Check(Local.HasFreshSnapshot && Local.Current.Equals(Host.Current) && !Local.Pending.HasValue,
            "Session state did not converge");
    }

    public void Dispose()
    {
        panel.Dispose();
        Check(HarmonyLib.Harmony.Prefix == null && HarmonyLib.Harmony.DayPrefix == null && Scroll.content == Original &&
            Original.anchoredPosition.y == 600 && Original.gameObject.activeInHierarchy &&
            Scroll.movementType == ScrollRect.MovementType.Elastic && Active<Button>().Count() == 8,
            "Native list, callbacks or scroll were not restored");
    }
}
