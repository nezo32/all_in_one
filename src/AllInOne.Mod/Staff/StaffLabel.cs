extern alias unity;

using AllInOne.Core.Employees;
using Il2CppInterop.Runtime;
using TMPro;
using unity::UnityEngine;
using unity::UnityEngine.UI;

namespace AllInOne.Mod.Staff;

// World-space UI has no raycaster or selectable controls. Occlusion is checked
// separately, including for games using a TMP material with depth testing off.
internal sealed class StaffLabel
{
    private readonly RectTransform plate;
    private readonly TMP_Text text;
    private readonly TMP_Text title;
    private readonly Transform owner;
    private readonly Transform? head;
    private string? last;

    public StaffLabel(Transform owner, Animator animator, EmployeeRole role, TMP_FontAsset? font)
    {
        this.owner = owner;
        head = animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
        plate = Rect(owner, "Staff label", 400, 76, 0);
        plate.gameObject.SetActive(false);
        plate.localScale = Vector3.one * .0035f;
        plate.gameObject.AddComponent<Canvas>().renderMode = RenderMode.WorldSpace;
        var background = plate.gameObject.AddComponent<Image>();
        background.color = new Color(.045f, .10f, .14f, .91f);
        background.raycastTarget = false;
        title = Line(true);
        title.text = role == EmployeeRole.Buyer ? "Закупщик" : "Сборщик";
        text = Line(false);
        text.text = "";
        Size(false);

        TMP_Text Line(bool bold)
        {
            var line = Rect(plate, bold ? "Role" : "Activity", 382, 34, bold ? 16 : -16)
                .gameObject.AddComponent<TextMeshProUGUI>();
            if (font) line.font = font;
            line.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
            line.richText = line.raycastTarget = false;
            line.enableAutoSizing = true;
            line.fontSizeMin = 15;
            line.fontSizeMax = line.fontSize = bold ? 29 : 23;
            line.alignment = TextAlignmentOptions.Center;
            line.textWrappingMode = TextWrappingModes.NoWrap;
            line.color = Color.white;
            return line;
        }
    }

    private static RectTransform Rect(Transform parent, string name, float w, float h, float y)
    {
        var go = new GameObject(name, Il2CppType.Of<RectTransform>());
        var rect = go.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.sizeDelta = new Vector2(w, h);
        rect.anchoredPosition = new Vector2(0, y);
        return rect;
    }

    private void Size(bool hasActivity)
    {
        plate.sizeDelta = hasActivity ? new Vector2(400, 76) : new Vector2(200, 44);
        title.rectTransform.anchoredPosition = new Vector2(0, hasActivity ? 16 : 0);
    }

    public void Update(string? activity)
    {
        var camera = Camera.main;
        var anchor = head ? head!.position + Vector3.up * .37f : owner.position + Vector3.up * 2.1f;
        bool show = camera && Vector3.Distance(camera.transform.position, anchor) < 7 &&
            Vector3.Dot(camera.transform.forward, anchor - camera.transform.position) > 0 &&
            !Physics.Linecast(camera.transform.position, anchor, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
        if (plate.gameObject.activeSelf != show) plate.gameObject.SetActive(show);
        if (!show) return;
        plate.SetPositionAndRotation(anchor, camera.transform.rotation);
        if (activity == last) return;
        last = activity;
        text.text = activity ?? "";
        Size(activity != null);
    }
}
