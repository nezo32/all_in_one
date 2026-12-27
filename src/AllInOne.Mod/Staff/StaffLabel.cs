extern alias unity;

using AllInOne.Core.Employees;
using Il2CppInterop.Runtime;
using TMPro;
using unity::UnityEngine;

namespace AllInOne.Mod.Staff;

// World-space UI has no raycaster or selectable controls. Occlusion is checked
// separately, including for games using a TMP material with depth testing off.
internal sealed class StaffLabel
{
    private const float LineWidth = 382, LineHeight = 34;
    private readonly RectTransform plate;
    private readonly TMP_Text text;
    private readonly TMP_Text title;
    private readonly Transform owner;
    private readonly Transform? head;
    private readonly float ownerScale;
    private string? last;

    public StaffLabel(Transform owner, Animator animator, EmployeeRole role, TMP_FontAsset? font)
    {
        this.owner = owner;
        var scale = owner.lossyScale;
        ownerScale = System.Math.Max(.01f, System.Math.Max(System.Math.Abs(scale.x), System.Math.Abs(scale.y)));
        head = animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
        plate = Rect(owner, "Staff label", 400, StaffStatus.LabelHeight, 0);
        plate.gameObject.SetActive(false);
        plate.gameObject.AddComponent<Canvas>().renderMode = RenderMode.WorldSpace;
        title = Line(true);
        title.text = role == EmployeeRole.Buyer ? "Закупщик" : "Сборщик";
        text = Line(false);
        text.text = "";
        Size(false);

        TMP_Text Line(bool bold)
        {
            var line = Rect(plate, bold ? "Role" : "Activity", LineWidth, LineHeight, bold ? 17 : -17)
                .gameObject.AddComponent<TextMeshProUGUI>();
            if (font) line.font = font;
            line.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
            line.richText = line.raycastTarget = false;
            line.enableAutoSizing = false;
            line.fontSize = bold ? 29 : 24;
            line.alignment = TextAlignmentOptions.Center;
            line.textWrappingMode = TextWrappingModes.NoWrap;
            line.color = Color.white;
            line.outlineColor = new Color32(21, 28, 31, 255);
            line.outlineWidth = .17f;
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
        plate.sizeDelta = hasActivity ? new Vector2(400, StaffStatus.LabelHeight) : new Vector2(200, 44);
        title.rectTransform.anchoredPosition = new Vector2(0, hasActivity ? 17 : 0);
    }

    // Only the overhead label uses short phrases. The card and pose retain
    // the full explanation, including the product number and quantities.
    private static string Caption(string? activity) => activity switch
    {
        null or "" => "",
        "Задайте дневной бюджет" => "Задайте бюджет",
        "Бюджет на сегодня исчерпан" => "Бюджет исчерпан",
        "Не хватает дневного бюджета" => "Не хватает бюджета",
        "Достигнут резерв магазина" => "Достигнут резерв",
        "Не хватает денег сверх резерва" => "Мало денег сверх резерва",
        "Ждёт свободный компьютер" => "Компьютер занят",
        "Освободите зону выгрузки" => "Выгрузка занята",
        "Сверьте оплаченную поставку" => "Сверьте поставку",
        "Ждёт остальные ящики поставки" => "Ждёт ящики",
        "Заказ оплачен и доставлен" => "Заказ доставлен",
        "Партия оплачена, далее новый сбор" => "Партия оплачена",
        "Сбой восстановления. Повторю позже" => "Сбой восстановления",
        "Нет активных заказов" => "Жду заказов",
        "Неизвестна вместимость пакета" => "Проверьте пакет",
        "Заказ не помещается в пакет" => "Пакет слишком мал",
        "Жду подтверждения резерва" => "Жду резерва",
        _ when activity.StartsWith("На полке нет №") => "Нет товара на полке",
        _ when activity.StartsWith("Не найден товар №") => "Товар не найден",
        _ when activity.StartsWith("Полка отклонила №") => "Полка не выдала товар",
        _ when activity.StartsWith("Недоступен ящик №") => "Ящик недоступен",
        _ when activity.StartsWith("Ящик не выдал №") => "Ящик не выдал товар",
        _ when activity.StartsWith("Товар №") && activity.EndsWith(" недоступен") => "Товар недоступен",
        _ when activity.StartsWith("№") && activity.Contains(" ещё ") => "Жду пополнения",
        _ when activity.StartsWith("С полки · собрано ") => "Беру с полки",
        _ when activity.StartsWith("Со склада · собрано ") => "Беру со склада",
        _ when activity.EndsWith("…") => "",
        _ => activity
    };

    public void Update(string? activity)
    {
        var camera = Camera.main;
        var anchor = head ? head!.position + Vector3.up * .44f : owner.position + Vector3.up * 2.2f;
        float scale = camera ? StaffStatus.LabelScale(camera.WorldToViewportPoint(anchor).z, camera.fieldOfView) : 0;
        bool show = scale > 0 && Vector3.Distance(camera.transform.position, anchor) < 7 &&
            !Physics.Linecast(camera.transform.position, anchor, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
        if (!show)
        {
            if (plate.gameObject.activeSelf) plate.gameObject.SetActive(false);
            return;
        }
        plate.localScale = Vector3.one * (scale / ownerScale);
        // Lift larger plates in the camera plane so their bottom edge stays
        // above the head without changing the depth used for the projection.
        float lift = System.Math.Max(0, scale * StaffStatus.LabelHeight / 2 - .2f);
        plate.SetPositionAndRotation(anchor + camera.transform.up * lift, camera.transform.rotation);
        if (!plate.gameObject.activeSelf) plate.gameObject.SetActive(true);
        if (activity == last) return;
        last = activity;
        var caption = Caption(activity);
        if (caption.Length > 0)
        {
            var size = text.GetPreferredValues(caption);
            if (!(size.x is > 0 and <= LineWidth && size.y is > 0 and <= LineHeight)) caption = "";
        }
        text.text = caption;
        Size(caption.Length > 0);
    }
}
