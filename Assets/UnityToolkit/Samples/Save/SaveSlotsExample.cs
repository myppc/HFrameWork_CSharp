using System;
using System.IO;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

namespace UnityToolkit.Samples
{
    /// <summary>Self-contained uGUI sample. Never points at the host game's slot directory.</summary>
    public sealed class SaveSlotsExample : MonoBehaviour
    {
        [Serializable]
        sealed class Snapshot
        {
            public string sample;
            public int day;
            public int credits;
            public string savedAt;
        }

        sealed class Row
        {
            public Image fill;
            public Image marker;
            public Text summary;
            public Text date;
            public bool occupied;
            public Snapshot info;
            public bool fromBackup;
        }

        const string Marker = "UnityToolkit.SaveSlotsExample.v1";
        const float Interval = 30;
        const int Quick = 3, Auto = 4;
        const float Width = 1024, Height = 640;
        static readonly string[] Ids = { "manual-1", "manual-2", "manual-3",
            SaveStore<Snapshot>.QuickSlot, SaveStore<Snapshot>.AutoSlot };
        static readonly string[] Names = { "Manual 01", "Manual 02", "Manual 03", "Quick save", "Autosave" };

        static readonly Dictionary<string, (string cn, string ru)> Labels = new()
        {
            ["SAVE SLOTS"] = ("存档管理", "СОХРАНЕНИЯ"),
            ["DEMO ONLY   /   LOCAL STORAGE"] = ("独立演示  /  本地存储", "ДЕМО   /   НА ЭТОМ УСТРОЙСТВЕ"),
            ["Refresh"] = ("刷新","Обновить"),
            ["Close"] = ("关闭","Закрыть"),
            ["SLOT"] = ("存档槽","ЯЧЕЙКА"),
            ["SNAPSHOT"] = ("存档进度","ПРОГРЕСС"),
            ["SAVED LOCALLY"] = ("保存时间","ВРЕМЯ ЗАПИСИ"),
            ["Save"] = ("保存","Сохранить"),
            ["Save as"] = ("另存为","Сохранить как"),
            ["Load"] = ("读档","Загрузить"),
            ["Delete"] = ("删除","Удалить"),
            ["CURRENT SESSION"] = ("当前进度","ТЕКУЩИЙ ПРОГРЕСС"),
            ["Advance day    +25 credits"] = ("前进一天    +25 金币","Следующий день    +25 монет"),
            ["QUICK SLOT"] = ("快速存档","БЫСТРОЕ СОХРАНЕНИЕ"),
            ["Quick save"] = ("快速保存","Быстро сохранить"),
            ["Quick load"] = ("快速读档","Быстро загрузить"),
            ["AUTOSAVE   /   30 SEC"] = ("自动保存  /  每 30 秒","АВТОСОХРАНЕНИЕ   /   30 СЕК."),
            ["Turn on"] = ("开启","Включить"),
            ["Turn off"] = ("关闭","Выключить"),
            ["Save now"] = ("立即保存","Сохранить сейчас"),
            ["DIRECTORY"] = ("相对目录","ПАПКА"),
            ["Delete save"] = ("删除存档","Удалить сохранение"),
            ["Cancel"] = ("取消","Отмена"),
            ["Manual 01"] = ("手动存档 01","Вручную 01"),
            ["Manual 02"] = ("手动存档 02","Вручную 02"),
            ["Manual 03"] = ("手动存档 03","Вручную 03"),
            ["Autosave"] = ("自动存档","Автосохранение"),
            ["Opening the sample directory"] = ("正在打开演示目录","Открытие папки"),
            ["Refreshing"] = ("正在刷新","Обновление"),
            ["Saving"] = ("正在保存","Сохранение"),
            ["Creating slot"] = ("正在创建存档","Создание сохранения"),
            ["Loading"] = ("正在读档","Загрузка"),
            ["Deleting"] = ("正在删除","Удаление"),
            ["Autosaving"] = ("正在自动保存","Автосохранение"),
            ["Empty"] = ("空槽","Пусто"),
            ["Cannot read"] = ("读取失败","Ошибка чтения"),
            ["Backup available"] = ("已使用备份","Из резервной копии"),
            ["Autosave enabled"] = ("已开启自动保存","Включено"),
            ["Off by default"] = ("未开启","Выключено")
        };

        static string L(string cn, string en, string ru) => Langue.Current == LangueTag.English
            ? en : Langue.Current == LangueTag.Russian ? ru : cn;
        static string Tr(string key) => Labels.TryGetValue(key, out var txt) ? L(txt.cn, key, txt.ru) : key;
        static string Day(int n) => L($"第 {n} 天", $"Day {n}", $"День {n}");
        static string Money(int n) => L($"{n:N0} 金币", $"{n:N0} credits", $"{n:N0} монет");
        static string Hint() => L("选择存档槽。可以先前进一天，再保存或读档对比进度。",
            "Choose a slot. Change the day before saving or loading to compare values.",
            "Выберите ячейку. Перейдите к следующему дню, затем сохраните или загрузите прогресс.");
        readonly Dictionary<Text, string> captions = new();
        bool ownsFont;

        static readonly Color Ink = new Color32(18, 31, 48, 255);
        static readonly Color Surface = new Color32(28, 45, 64, 255);
        static readonly Color Tile = new Color32(40, 60, 80, 255);
        static readonly Color Selected = new Color32(28, 79, 85, 255);
        static readonly Color Teal = new Color32(94, 221, 197, 255);
        static readonly Color Bright = new Color32(234, 242, 246, 255);
        static readonly Color Muted = new Color32(168, 192, 211, 255);
        static readonly Color Coral = new Color32(255, 166, 153, 255);
        static SaveSlotsExample current;
        static SaveStore<Snapshot> sharedStore;

        [Tooltip("Open the demo on Start when attached to an object under a Canvas.")]
        public bool showOnStart;
        readonly Row[] rows = new Row[Ids.Length];
        RectTransform root, panel;
        CanvasGroup controls;
        Font font;
        Text dayLabel, creditsLabel, status, timerLabel, pathLabel, prompt, autoLabel;
        Button loadButton, deleteButton, saveButton, saveAsButton, quickLoadButton;
        GameObject confirm;
        GameObject previousSelection;
        int day = 1, credits = 100, selected, pendingDelete = -1, lastSeconds = -1;
        bool busy, autoEnabled, dialog;
        string slotWarning;
        double due;

        void Start()
        {
            if (!dialog && showOnStart) Open();
        }

        public void Open() => Show(GetComponentInParent<Canvas>());

        public static void Show(Canvas canvas)
        {
            if (!canvas) throw new ArgumentNullException(nameof(canvas));
            if (current)
            {
                current.transform.SetAsLastSibling();
                return;
            }

            var overlay = new GameObject("Save slots example", typeof(RectTransform), typeof(Image));
            overlay.layer = canvas.gameObject.layer;
            var rt = (RectTransform)overlay.transform;
            rt.SetParent(canvas.transform, false);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            overlay.GetComponent<Image>().color = new Color32(5, 14, 24, 215);
            current = overlay.AddComponent<SaveSlotsExample>();
            current.dialog = true;
            current.root = rt;
            current.Build();
            Langue.Changed += current.Localize;
            current.Run("Opening the sample directory", current.Initialize);
        }

        async Task<string> Initialize()
        {
            if (string.IsNullOrWhiteSpace(Application.persistentDataPath))
                throw new InvalidOperationException("No persistent directory is available on this platform.");
            var folder = Path.Combine(Application.persistentDataPath, "UnityToolkitSamples", "SaveSlotsDemo_v1");
            sharedStore ??= new SaveStore<Snapshot>(folder, dataVersion: 1,
                validate: value => value.sample == Marker && value.day > 0 && value.credits >= 0);
            pathLabel.text = "UnityToolkitSamples/SaveSlotsDemo_v1/UnityToolkitSave/";
            return await Refresh();
        }

        async Task<string> Refresh()
        {
            var slots = await sharedStore.ListSlotsAsync();
            slotWarning = null;
            for (int i = 0; i < rows.Length; ++i)
            {
                if (!this) return "";
                var row = rows[i];
                row.occupied = Array.IndexOf(slots, Ids[i]) >= 0;
                row.summary.color = row.occupied ? Bright : Muted;
                row.date.text = "";
                row.info = null;
                row.summary.text = Tr("Empty");
                if (!row.occupied) continue;
                try
                {
                    var info = await sharedStore.LoadAsync(Ids[i]);
                    if (!this) return "";
                    row.info = info;
                    row.fromBackup = sharedStore.LastLoadUsedBackup;
                    row.summary.text = Day(info.day) + "   /   " + Money(info.credits);
                    row.date.text = row.fromBackup ? Tr("Backup available") : info.savedAt;
                    row.date.color = sharedStore.LastLoadUsedBackup ? Coral : Muted;
                }
                catch (Exception e)
                {
                    if (!this) return "";
                    row.summary.text = Tr("Cannot read");
                    row.summary.color = Coral;
                    slotWarning ??= Tr(Names[i]) + " - " + Tr("Cannot read") + " (" + e.GetType().Name + ")";
                }
            }
            return Hint();
        }

        async void Run(string action, Func<Task<string>> operation)
        {
            if (busy || pendingDelete >= 0) return;
            busy = true;
            controls.interactable = false;
            Status(Tr(action) + "...");
            try
            {
                string result = await operation();
                if (!this) return;
                var warning = slotWarning;
                if (warning == null && !string.IsNullOrEmpty(sharedStore?.LastMaintenanceWarning))
                    warning = L("存档索引或备份清理异常，请刷新。", "Check the index or backup. Refresh the list.", "Проверьте индекс или резервную копию.");
                Status(string.IsNullOrEmpty(warning) ? result : result + "  " + warning, !string.IsNullOrEmpty(warning));
            }
            catch (Exception e)
            {
                if (!this) return;
                Status(Tr(action) + L("失败，请刷新并重试。", " failed. Refresh and try again.", " не удалось. Обновите список и повторите.") +
                    " (" + e.GetType().Name + ")", true);
                autoEnabled = false;
            }
            finally
            {
                if (this)
                {
                    busy = false;
                    controls.interactable = true;
                    Paint();
                }
            }
        }

        int NextFree()
        {
            for (int i = 0; i < Quick; ++i) if (!rows[i].occupied) return i;
            return -1;
        }

        async Task<string> Write(int index, bool createOnly = false)
        {
            if (index < 0) throw new IOException("No empty manual slot. Select a slot and use Save to replace it.");
            var data = new Snapshot { sample = Marker, day = day, credits = credits,
                savedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") };
            if (index == Auto) await sharedStore.AutoSaveAsync(data);
            else if (index == Quick) await sharedStore.QuickSaveAsync(data);
            else if (createOnly) await sharedStore.SaveAsAsync(Ids[index], data);
            else await sharedStore.SaveAsync(Ids[index], data);
            if (!this) return "";
            if (index != Auto) selected = index;
            else due = Time.unscaledTimeAsDouble + Interval;
            await Refresh();
            return L("已保存", "Saved", "Сохранено") + "   " + Tr(Names[index]) + "   /   " + Day(data.day);
        }

        async Task<string> Load(int index)
        {
            var data = index == Auto ? await sharedStore.LoadAutoAsync()
                : index == Quick ? await sharedStore.QuickLoadAsync() : await sharedStore.LoadAsync(Ids[index]);
            if (!this) return "";
            day = data.day;
            credits = data.credits;
            selected = index;
            due = Time.unscaledTimeAsDouble + Interval;
            return L("已读取", "Loaded", "Загружено") + "   " + Tr(Names[index]) + "   /   " + Day(day) +
                (sharedStore.LastLoadUsedBackup ? "   " + Tr("Backup available") : "");
        }

        void AskDelete()
        {
            if (busy || pendingDelete >= 0 || !rows[selected].occupied) return;
            pendingDelete = selected;
            controls.interactable = false;
            UpdatePrompt();
            confirm.SetActive(true);
        }

        void ChooseDelete(bool accepted)
        {
            if (pendingDelete < 0 || busy) return;
            int index = pendingDelete;
            pendingDelete = -1;
            confirm.SetActive(false);
            controls.interactable = true;
            if (!accepted) return;
            if (index == Auto) autoEnabled = false;
            Run("Deleting", async () =>
            {
                bool removed = await sharedStore.DeleteAsync(Ids[index]);
                if (this) await Refresh();
                return removed ? L("已删除 ", "Deleted ", "Удалено ") + Tr(Names[index]) :
                    L("存档槽已为空。","Slot was already empty.","Ячейка уже пуста.");
            });
        }

        void Close()
        {
            if (!dialog || busy || pendingDelete >= 0) return;
            autoEnabled = false;
            if (EventSystem.current)
                EventSystem.current.SetSelectedGameObject(previousSelection ? previousSelection : null);
            gameObject.SetActive(false);
            Destroy(gameObject);
        }

        void OnDestroy()
        {
            Langue.Changed -= Localize;
            if (ownsFont && font) Destroy(font);
            if (current == this) current = null;
        }

        void Status(string message, bool failed = false)
        {
            status.color = failed ? Coral : Teal;
            status.text = message;
        }

        void UpdatePrompt()
        {
            string name = Tr(Names[pendingDelete]);
            prompt.text = L($"确认删除「{name}」及备份？\n仅移除此槽的演示存档。",
                $"Delete {name} and its backup?\nOnly demo files for this slot will be removed.",
                $"Удалить «{name}» и резервную копию?\nБудут удалены только файлы этой демоячейки.");
        }

        void Localize()
        {
            foreach (var pair in captions) pair.Key.text = Tr(pair.Value);
            if (pendingDelete >= 0) UpdatePrompt();
            foreach (var row in rows)
            {
                row.summary.text = row.info == null ? Tr(row.occupied ? "Cannot read" : "Empty") :
                    Day(row.info.day) + "   /   " + Money(row.info.credits);
                if (row.info != null && row.fromBackup) row.date.text = Tr("Backup available");
            }
            Paint();
            Status(Hint());
        }

        void Paint()
        {
            dayLabel.text = Day(day);
            creditsLabel.text = Money(credits);
            for (int i = 0; i < rows.Length; i++)
            {
                rows[i].fill.color = i == selected ? Selected : Surface;
                rows[i].marker.enabled = i == selected;
            }
            loadButton.interactable = deleteButton.interactable = rows[selected].occupied;
            saveButton.interactable = selected < Quick;
            saveAsButton.interactable = NextFree() >= 0;
            quickLoadButton.interactable = rows[Quick].occupied;
            autoLabel.text = Tr(autoEnabled ? "Turn off" : "Turn on");
            timerLabel.text = Tr(autoEnabled ? "Autosave enabled" : "Off by default");
            lastSeconds = -1;
        }

        void Update()
        {
            if (!dialog || !autoEnabled || busy || pendingDelete >= 0) return;
            int seconds = Mathf.Max(0, Mathf.CeilToInt((float)(due - Time.unscaledTimeAsDouble)));
            if (seconds != lastSeconds)
            {
                timerLabel.text = L($"下次保存还剩 {seconds} 秒", $"Next save in {seconds}s", $"До записи {seconds} с");
                lastSeconds = seconds;
            }
            if (seconds == 0) Run("Autosaving", () => Write(Auto));
        }

        void OnRectTransformDimensionsChange()
        {
            if (root && panel) Fit();
        }

        void Fit()
        {
            float scale = Mathf.Min(1, Mathf.Min(root.rect.width / (Width + 32), root.rect.height / (Height + 32)));
            panel.localScale = Vector3.one * Mathf.Max(.01f, scale);
        }

        RectTransform Box(Transform parent, string name, float x, float y, float w, float h)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.gameObject.layer = parent.gameObject.layer;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.up;
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(w, h);
            return rect;
        }

        Image Fill(Transform parent, string name, float x, float y, float w, float h, Color color)
        {
            var image = Box(parent, name, x, y, w, h).gameObject.AddComponent<Image>();
            image.color = color;
            return image;
        }

        Text Label(Transform parent, string caption, float x, float y, float w, float h, int size,
            Color color, bool bold = false, TextAnchor align = TextAnchor.MiddleLeft)
        {
            var text = Box(parent, "Text", x, y, w, h).gameObject.AddComponent<Text>();
            text.raycastTarget = false;
            text.font = font;
            text.text = Tr(caption);
            if (!string.IsNullOrEmpty(caption)) captions.Add(text, caption);
            text.color = color;
            text.fontSize = size;
            text.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            text.alignment = align;
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = 11;
            text.resizeTextMaxSize = size;
            return text;
        }

        Button ActionButton(Transform parent, string caption, int x, int y, int w, Action action,
            bool primary = false, bool warning = false)
        {
            var image = Fill(parent, caption, x, y, w, 42, primary ? Teal : Tile);
            var button = image.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            Label(image.transform, caption, 4, 0, w - 8, 42, 16, warning ? Coral : primary ? Ink : Bright, true, TextAnchor.MiddleCenter);
            button.onClick.AddListener(() => { if (button.IsInteractable()) action(); });
            return button;
        }

        void Build()
        {
            font = ToolkitDemo.Current?.Tips?.font;
            if (!font)
            {
                font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "PingFang SC", "Noto Sans CJK SC", "Arial" }, 20);
                ownsFont = font;
                if (!font) font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            }
            if (EventSystem.current)
            {
                previousSelection = EventSystem.current.currentSelectedGameObject;
                EventSystem.current.SetSelectedGameObject(null);
            }
            panel = Fill(root, "Panel", 0, 0, Width, Height, Ink).rectTransform;
            panel.anchorMin = panel.anchorMax = panel.pivot = Vector2.one * .5f;
            panel.anchoredPosition = Vector2.zero;
            Fit();
            var area = Box(panel, "Controls", 0, 0, Width, Height);
            controls = area.gameObject.AddComponent<CanvasGroup>();
            Label(area, "SAVE SLOTS", 28, 15, 230, 50, 28, Bright, true);
            Label(area, "DEMO ONLY   /   LOCAL STORAGE", 235, 20, 410, 44, 14, Teal, true);
            ActionButton(area, "Refresh", 765, 20, 110, () => Run("Refreshing", Initialize));
            ActionButton(area, "Close", 885, 20, 110, Close);
            Label(area, "SLOT", 43, 81, 150, 29, 13, Muted, true);
            Label(area, "SNAPSHOT", 197, 81, 165, 29, 13, Muted, true);
            Label(area, "SAVED LOCALLY", 408, 81, 180, 29, 13, Muted, true);

            for (int i = 0; i < rows.Length; i++)
            {
                int id = i;
                var bg = Fill(area, Ids[i], 28, 115 + i * 69, 563, 61, Surface);
                var button = bg.gameObject.AddComponent<Button>();
                button.targetGraphic = bg;
                button.onClick.AddListener(() =>
                {
                    if (busy || pendingDelete >= 0) return;
                    selected = id;
                    Paint();
                    Status(id >= Quick
                        ? L("点击读档恢复此进度，或另存当前进度到空的手动槽。", "Load this slot or save the current session to a free manual slot.", "Загрузите эту ячейку или сохраните текущий прогресс в свободную.")
                        : Tr(Names[id]) + L(" 已选中。另存为会使用首个空的手动槽。", " selected. Save as uses the first empty slot.", " выбрано. Новая запись займёт первую пустую ячейку."));
                });
                Label(bg.transform, Names[i], 15, 0, 151, 61, 17, Bright, true);
                rows[i] = new Row {
                    fill = bg, marker = Fill(bg.transform, "Selection", 0, 0, 4, 61, Teal),
                    summary = Label(bg.transform, "", 169, 0, 200, 61, 16, Bright),
                    date = Label(bg.transform, "", 380, 0, 178, 61, 14, Muted)
                };
            }
            saveButton = ActionButton(area, "Save", 28, 473, 130, () => Run("Saving", () => Write(selected)), true);
            saveAsButton = ActionButton(area, "Save as", 168, 473, 137, () => Run("Creating slot", () => Write(NextFree(), true)));
            loadButton = ActionButton(area, "Load", 315, 473, 137, () => Run("Loading", () => Load(selected)));
            deleteButton = ActionButton(area, "Delete", 462, 473, 129, AskDelete, warning: true);

            var live = Fill(area, "Session", 615, 87, 380, 428, Surface).transform;
            Label(live, "CURRENT SESSION", 20, 12, 335, 33, 14, Teal, true);
            dayLabel = Label(live, "", 20, 49, 160, 43, 27, Bright, true);
            creditsLabel = Label(live, "", 185, 49, 175, 43, 18, Bright, false, TextAnchor.MiddleRight);
            ActionButton(live, "Advance day    +25 credits", 20, 106, 340, () =>
            {
                ++day;
                credits += 25;
                Paint();
                Status(L("已前进一天，可以保存或读档对比进度。","Session advanced. Save or load a slot to compare.","Наступил следующий день. Сохраните или загрузите прогресс."));
            }, true);
            Label(live, "QUICK SLOT", 20, 166, 335, 34, 14, Teal, true);
            ActionButton(live, "Quick save", 20, 207, 165, () => Run("Quick save", () => Write(Quick)));
            quickLoadButton = ActionButton(live, "Quick load", 195, 207, 165, () => Run("Quick load", () => Load(Quick)));
            Label(live, "AUTOSAVE   /   30 SEC", 20, 270, 335, 33, 14, Teal, true);
            timerLabel = Label(live, "", 20, 303, 335, 36, 16, Muted);
            autoLabel = ActionButton(live, "Turn on", 20, 356, 165, () =>
            {
                autoEnabled = !autoEnabled;
                due = Time.unscaledTimeAsDouble + Interval;
                Paint();
                Status(autoEnabled ? L("此窗口打开时，每 30 秒自动保存一次。","Autosave runs every 30 seconds while this dialog is open.","Автосохранение каждые 30 секунд, пока окно открыто.")
                    : L("已关闭自动保存。","Autosave turned off.","Автосохранение отключено."));
            }).GetComponentInChildren<Text>();
            ActionButton(live, "Save now", 195, 356, 165, () => Run("Autosaving", () => Write(Auto)));

            status = Label(area, "", 28, 524, 964, 44, 16, Teal);
            Label(area, "DIRECTORY", 28, 572, 106, 45, 13, Muted, true);
            pathLabel = Label(area, "", 133, 572, 860, 45, 14, Muted);
            confirm = Fill(panel, "Delete confirmation", 0, 0, Width, Height, new Color32(4, 14, 24, 228)).gameObject;
            var modal = Fill(confirm.transform, "Dialog", 252, 204, 520, 232, Surface).transform;
            Label(modal, "Delete save", 26, 17, 460, 40, 23, Bright, true);
            prompt = Label(modal, "", 26, 62, 460, 76, 17, Bright);
            ActionButton(modal, "Cancel", 26, 161, 224, () => ChooseDelete(false));
            ActionButton(modal, "Delete", 265, 161, 229, () => ChooseDelete(true), warning: true);
            confirm.SetActive(false);
            Paint();
        }
    }
}
