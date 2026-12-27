extern alias unity;

using System;
using System.Linq;
using AllInOne.Core.Employees;
using AllInOne.Mod.Staff;
using TMPro;
using unity::UnityEngine;

internal static class LabelTests
{
    private static void Check(bool value,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(value))] string? why = null)
    {
        if (!value) throw new Exception(why);
    }

    public static void Run()
    {
        var model = new GameObject();
        model.transform.localScale = Vector3.one * 1.25f;
        var animator = model.AddComponent<Animator>();
        var head = animator.Head = new Transform { position = new(0, 1.8f, 0) };
        var font = new TMP_FontAsset();
        var label = new StaffLabel(model.transform, animator, EmployeeRole.Picker, font);
        var plate = (RectTransform)model.transform.Children.Single();
        var title = plate.GetChild(0).gameObject.GetComponent<TMP_Text>();
        var text = plate.GetChild(1).gameObject.GetComponent<TMP_Text>();
        Check(title.text == "Сборщик" && title.font == font && text.font == font);
        Check(!title.raycastTarget && !text.raycastTarget && !text.richText && !text.enableAutoSizing);
        label.Update("Иду к полке");
        Check(!plate.gameObject.activeSelf);
        var camera = Camera.main = new GameObject().AddComponent<Camera>();
        void Look(float distance, float fov, float x = 0)
        {
            camera.transform.position = new(x, head.position.y + .44f, -distance);
            camera.fieldOfView = fov;
            label.Update("Иду к полке");
        }
        foreach (float fov in new[] { 20f, 60f, 90f })
        foreach (float z in new[] { 1.1f, 3f, 5f, 6.9f })
        {
            Look(z, fov);
            Check(plate.gameObject.activeSelf && text.text == "Иду к полке");
            float scale = plate.localScale.y * model.transform.lossyScale.y;
            float projection = scale / (2 * z * MathF.Tan(fov * MathF.PI / 360));
            Check(MathF.Abs(plate.sizeDelta.y * projection - .055f) < .000001f);
            Check(plate.position.y - scale * plate.sizeDelta.y / 2 > head.position.y + .23f);
            foreach (int height in new[] { 720, 1080 })
            {
                float px = height * projection;
                Check(px * title.fontSize >= (height == 720 ? 15 : 22));
                Check(px * text.fontSize >= (height == 720 ? 12 : 18));
            }
        }
        foreach (float z in new[] { -1f, .8f, 1.099f, 7f, float.NaN })
        {
            Look(z, 60);
            Check(!plate.gameObject.activeSelf);
        }
        foreach (float fov in new[] { 0, 180, float.NaN })
        {
            Look(3, fov);
            Check(!plate.gameObject.activeSelf);
        }
        Look(6.9f, 60, 2);
        Check(!plate.gameObject.activeSelf);
        Physics.Occluded = true;
        Look(3, 60);
        Check(!plate.gameObject.activeSelf);
        Physics.Occluded = false;
        Look(3, 60);
        Check(plate.gameObject.activeSelf && text.text == "Иду к полке");
        Console.WriteLine("PASS label perspective 720/1080, 1.1/3/5/6.9 m, FOV 20/60/90, occlusion and cutoffs");

        var host = new StaffStatus();
        var client = new StaffStatus();
        var session = Guid.NewGuid();
        int sequence = 0;
        foreach (var (reason, caption) in new[]
        {
            ("На полке нет №2147483647", "Нет товара на полке"),
            ("Не найден товар №2147483647", "Товар не найден"),
            ("Полка отклонила №2147483647", "Полка не выдала товар"),
            ("Недоступен ящик №2147483647", "Ящик недоступен"),
            ("Ящик не выдал №2147483647", "Ящик не выдал товар"),
            ("Пакет заполнен", "Пакет заполнен"),
            ("Пакет не принял товар", "Пакет не принял товар"),
            ("Нет связи с упаковкой", "Нет связи с упаковкой"),
            ("Полка занята", "Полка занята"),
            ("Полка перемещена", "Полка перемещена"),
            ("Полка недоступна", "Полка недоступна"),
            ("Стеллаж перемещён", "Стеллаж перемещён"),
            ("Стеллаж недоступен", "Стеллаж недоступен"),
            ("№2147483647 ещё 2147483647 шт.", "Жду пополнения"),
            ("Со склада · собрано 2147483647 шт.", "Беру со склада"),
            ("Сбой восстановления. Повторю позже", "Сбой восстановления"),
            ("Бюджет на сегодня исчерпан", "Бюджет исчерпан"),
            ("Задайте дневной бюджет", "Задайте бюджет"),
            ("Достигнут резерв магазина", "Достигнут резерв")
        })
        {
            host.Set(reason);
            var pose = new StaffPose(EmployeeRole.Picker, ++sequence, 0, 0, 0, 0, 0, false, 0, host.Action);
            Check(StaffPose.TryRead(pose.Encode(session, 1), session, 1, out var received));
            Check(client.Receive(received));
            label.Update(client.Description(null));
            Check(text.text == caption && title.rectTransform.anchoredPosition.y > 0);
            Check(host.Description(null) == reason && client.Description(null) == reason);
        }
        foreach (var size in new[] { new Vector2(383, 30), new Vector2(300, 35), new Vector2(float.NaN, 0) })
        {
            text.Metrics = size;
            label.Update("Слишком большая строка");
            Check(text.text == "" && plate.gameObject.activeSelf && title.rectTransform.anchoredPosition.y == 0);
            text.Metrics = null;
            label.Update("Полка занята");
            Check(text.text == "Полка занята");
        }
        label.Update("Неполный статус…");
        Check(text.text == "");
        label.Update(null);
        Check(title.rectTransform.anchoredPosition.y == 0 && plate.sizeDelta.y == 44);
        Camera.main = null!;
        label.Update(null);
        Check(!plate.gameObject.activeSelf);
        Console.WriteLine("PASS refusal captions, full card and pose messages, invalid and overflowing font metrics");
    }
}
