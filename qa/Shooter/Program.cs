using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FlaUI.UIA3;

// usage: Shooter <app.exe> <employees.xlsx> <outDir> [stamp.exe]
var exe = args[0]; var excel = Path.GetFullPath(args[1]); var outDir = args[2];
var stampExe = args.Length > 3 ? args[3] : null;
var offlineMode = args.Length > 4 && args[4] == "offline";
Directory.CreateDirectory(outDir);
var log = new List<string>();
int n = 0;
void L(string s) { Console.WriteLine(s); log.Add(s); }
void Shot(string name, AutomationElement? el = null)
{
    Thread.Sleep(700);
    var file = Path.Combine(outDir, $"{++n:00}-{name}.png");
    try { (el is null ? Capture.Screen() : Capture.Element(el)).ToFile(file); L("shot " + file); }
    catch (Exception ex) { L($"SHOT FAIL {name}: {ex.Message}"); }
}

using var automation = new UIA3Automation();
var app = Application.Launch(exe);
Window? main = null;
for (var i = 0; i < 40 && main is null; i++)
{
    try { main = app.GetMainWindow(automation, TimeSpan.FromSeconds(3)); } catch { }
    if (main is null) Thread.Sleep(1000);
}
if (main is null) { L("main window not found"); Shot("startup-screen"); File.WriteAllLines(Path.Combine(outDir, "log.txt"), log); return 1; }
Thread.Sleep(3500);
L($"main title={main.Title} bounds={main.BoundingRectangle}");

void DismissModals(string tag)
{
    for (var k = 0; k < 6; k++)
    {
        Window[] modals;
        try { modals = main!.ModalWindows; } catch { return; }
        if (modals.Length == 0) return;
        var m = modals[0];
        L($"modal [{tag}] title={m.Title}");
        if (k == 0) Shot($"{tag}-dialog");
        try { m.Focus(); } catch { }
        var key = m.Title.Contains("انتخاب فایل") ? VirtualKeyShort.ESCAPE : VirtualKeyShort.RETURN;
        Keyboard.Press(key); Keyboard.Release(key);
        Thread.Sleep(1200);
    }
}

AutomationElement? Find(AutomationElement root, string name) =>
    root.FindFirstDescendant(cf => cf.ByName(name));

bool Nav(string label)
{
    var el = Find(main!, label);
    if (el is null) { L("nav not found: " + label); return false; }
    try { el.Click(); } catch (Exception ex) { L("click fail " + label + ": " + ex.Message); return false; }
    Thread.Sleep(1800);
    return true;
}

void Step(string name, Action a)
{
    try { a(); } catch (Exception ex) { L($"STEP FAIL {name}: {ex.Message}"); }
}

DismissModals("startup");
Step("dashboard", () => Shot("dashboard", main));

if (offlineMode)
{
    Step("offline-issue", () =>
    {
        if (!Nav("صدور نامه")) return;
        Shot("offline-issue-letter", main);
        var list = main.FindFirstDescendant(cf => cf.ByControlType(ControlType.DataGrid));
        var row = list?.FindFirstDescendant(cf => cf.ByControlType(ControlType.DataItem));
        if (row != null) { row.Click(); Thread.Sleep(600); }
        var next = Find(main, "مرحلهٔ بعد ◄") ?? Find(main, "مرحلهٔ بعد");
        if (next != null) { next.Click(); Thread.Sleep(1200); }
        Shot("offline-issue-step2", main);
        var tplGrid = main.FindAllDescendants(cf => cf.ByControlType(ControlType.DataGrid)).LastOrDefault();
        var tplRow = tplGrid?.FindFirstDescendant(cf => cf.ByControlType(ControlType.DataItem));
        if (tplRow != null) { tplRow.Click(); Thread.Sleep(600); }
        next = Find(main, "مرحلهٔ بعد ◄") ?? Find(main, "مرحلهٔ بعد");
        if (next != null) { next.Click(); Thread.Sleep(2000); }
        DismissModals("offline-preview");
        Shot("offline-issue-preview", main);
    });
    Step("offline-settings", () =>
    {
        if (!Nav("تنظیمات")) return;
        Thread.Sleep(1500);
        var dlg = main.ModalWindows.FirstOrDefault();
        if (dlg is null) { Find(main, "ورود مدیر")?.Click(); Thread.Sleep(2000); dlg = main.ModalWindows.FirstOrDefault(); }
        if (dlg != null)
        {
            dlg.FindFirstDescendant(cf => cf.ByAutomationId("PasswordBox"))?.Focus();
            Keyboard.Type("admin123");
            Keyboard.Press(VirtualKeyShort.RETURN); Keyboard.Release(VirtualKeyShort.RETURN);
            Thread.Sleep(2000);
            DismissModals("after-login");
        }
        var r2 = main.BoundingRectangle; Mouse.MoveTo(new System.Drawing.Point(r2.X + r2.Width / 2, r2.Y + r2.Height / 2));
        for (var i = 0; i < 12; i++) { Mouse.Scroll(-3); Thread.Sleep(40); }
        Shot("offline-settings-sharing", main);
    });
    try { app.Kill(); } catch { }
    File.WriteAllLines(Path.Combine(outDir, "log.txt"), log);
    return 0;
}

Step("hover", () =>
{
    var el = Find(main, "سوابق نامه‌ها");
    if (el != null) { Mouse.MoveTo(el.GetClickablePoint()); Thread.Sleep(500); Shot("dashboard-hover-nav", main); }
});

Step("employees-import", () =>
{
    if (!Nav("کارکنان")) return;
    DismissModals("employees-open");
    Shot("employees-empty", main);
    var btn = Find(main, "بارگذاری از Excel");
    if (btn is null) { L("import button not found"); return; }
    btn.Click();
    Thread.Sleep(2500);
    var dlg = main.ModalWindows.FirstOrDefault();
    if (dlg is null) { L("file dialog not found"); return; }
    try { dlg.Focus(); } catch { }
    Thread.Sleep(500);
    Keyboard.Type(excel);
    Thread.Sleep(600);
    Keyboard.Press(VirtualKeyShort.RETURN); Keyboard.Release(VirtualKeyShort.RETURN);
    // صبر تا پیام نتیجهٔ بارگذاری (حداکثر ۴۵ ثانیه) و بستن پیام‌های پشت‌سرهم
    for (var w = 0; w < 45 && main.ModalWindows.Length == 0; w++) Thread.Sleep(1000);
    for (var w = 0; w < 4; w++) { DismissModals("import"); Thread.Sleep(2500); }
    Thread.Sleep(3000);
    // جابه‌جایی برای بارگذاری دوبارهٔ فهرست
    Nav("داشبورد"); Nav("کارکنان");
    Thread.Sleep(1500);
    Shot("employees-grid", main);
    // انتخاب یک ردیف
    var grid = main.FindFirstDescendant(cf => cf.ByControlType(ControlType.DataGrid));
    var row = grid?.FindFirstDescendant(cf => cf.ByControlType(ControlType.DataItem));
    if (row != null) { row.Click(); Thread.Sleep(500); Shot("employees-row-selected", main); }
    var rows = grid?.FindAllDescendants(cf => cf.ByControlType(ControlType.DataItem));
    if (rows != null && rows.Length > 2) { Mouse.MoveTo(rows[2].GetClickablePoint()); Thread.Sleep(400); Shot("employees-row-hover", main); }
});

foreach (var (label, file) in new[] {
    ("مأموریت", "mission"),
    ("آشپزخانه", "kitchen"),
    ("پذیرش نیروی جدید", "onboarding"),
    ("صدور نامه", "issue-letter"),
    ("سوابق نامه‌ها", "history"),
    ("قالب‌ها", "templates"),
    ("آمار و نمودارها", "statistics"),
    ("یادآورها", "reminders") })
{
    Step(file, () =>
    {
        if (!Nav(label)) return;
        DismissModals(file);
        Shot(file, main);
        if (file == "onboarding")
        {
            var tb = main.FindFirstDescendant(cf => cf.ByControlType(ControlType.Edit));
            if (tb != null) { tb.Focus(); Keyboard.Type("سارا"); Thread.Sleep(400); Shot(file + "-textbox-focus", main); }
            var cb = main.FindFirstDescendant(cf => cf.ByControlType(ControlType.ComboBox));
            if (cb != null) { cb.Click(); Thread.Sleep(900); Shot(file + "-combobox-open"); Keyboard.Press(VirtualKeyShort.ESCAPE); Keyboard.Release(VirtualKeyShort.ESCAPE); Thread.Sleep(300); }
            foreach (var tab in new[] { "فایل‌ها و گروه‌ها", "سابقهٔ پذیرش‌ها" })
            {
                var t = Find(main, tab);
                if (t != null) { t.Click(); Thread.Sleep(1200); DismissModals(file + "-tab"); Shot(file + "-" + (tab.StartsWith("فایل") ? "files" : "records"), main); }
            }
        }
        if (file == "mission")
        {
            var grid = main.FindFirstDescendant(cf => cf.ByControlType(ControlType.DataGrid));
            var row = grid?.FindFirstDescendant(cf => cf.ByControlType(ControlType.DataItem));
            if (row != null) { row.Click(); Thread.Sleep(800); }
            var edits = main.FindAllDescendants(cf => cf.ByControlType(ControlType.Edit)).Where(e => !e.IsOffscreen).ToArray();
            L($"mission edits={edits.Length}: " + string.Join(" | ", edits.Select(e => $"{e.BoundingRectangle.X},{e.BoundingRectangle.Y},{e.BoundingRectangle.Width}")));
            // مبدأ و مقصد: دو جعبهٔ هم‌ردیف در ستون دوم (پایین‌ترین Y کوچک‌تر از ۴۰۰ بعد از جستجوی شخص)
            var pickers = edits.Where(e => e.BoundingRectangle.Width > 120).OrderBy(e => e.BoundingRectangle.Y).ThenByDescending(e => e.BoundingRectangle.X).ToArray();
            if (pickers.Length >= 3)
            {
                pickers[1].Click(); Keyboard.Type("بندرع"); Thread.Sleep(900); Shot(file + "-origin-search", main);
                Keyboard.Press(VirtualKeyShort.RETURN); Keyboard.Release(VirtualKeyShort.RETURN); Thread.Sleep(400);
                pickers[2].Click(); Keyboard.Type("عسل"); Thread.Sleep(900); Shot(file + "-dest-search", main);
                Keyboard.Press(VirtualKeyShort.RETURN); Keyboard.Release(VirtualKeyShort.RETURN); Thread.Sleep(400);
            }
            var two = Find(main, "۲ روز");
            two?.Click(); Thread.Sleep(500);
            Shot(file + "-filled", main);
            var hdr = Find(main, "۲. تاریخ مأموریت");
            if (hdr != null)
            {
                Mouse.MoveTo(hdr.GetClickablePoint()); Thread.Sleep(200);
                Mouse.Scroll(-10); Thread.Sleep(700);
                Shot(file + "-calendar", main);
                var day = main.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).FirstOrDefault(t => t.Name == "۱۵" && !t.IsOffscreen);
                var day2 = main.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)).FirstOrDefault(t => t.Name == "۱۸" && !t.IsOffscreen);
                if (day != null && day2 != null) { day.Click(); Thread.Sleep(300); Mouse.MoveTo(day2.GetClickablePoint()); Thread.Sleep(400); Shot(file + "-calendar-hover", main); day2.Click(); Thread.Sleep(500); Shot(file + "-calendar-range", main); }
                Mouse.Scroll(-10); Thread.Sleep(500); Shot(file + "-bottom", main);
            }
            foreach (var (tab, tag) in new[] { ("سوابق مأموریت", "history"), ("تنظیمات مأموریت", "settings") })
            {
                var t = Find(main, tab);
                if (t == null) { L("tab not found " + tab); continue; }
                t.Click(); Thread.Sleep(1300); DismissModals(file + "-" + tag);
                Shot(file + "-" + tag, main);
            }
            Find(main, "صدور حکم")?.Click(); Thread.Sleep(500);
        }
        if (file == "kitchen")
        {
            var edits = main.FindAllDescendants(cf => cf.ByControlType(ControlType.Edit));
            L($"kitchen edits={edits.Length}");
            if (edits.Length > 4)
            {
                var firstCount = edits.Where(e => e.BoundingRectangle.Width is > 80 and < 110)
                    .OrderBy(e => e.BoundingRectangle.Y).ThenByDescending(e => e.BoundingRectangle.X).FirstOrDefault();
                (firstCount ?? edits[1]).Click(); Thread.Sleep(300);
                var vals = new[] { "28", "28", "28", "30", "35", "34", "33", "23", "33", "18", "18", "15" };
                foreach (var v in vals)
                {
                    Keyboard.Type(v);
                    Keyboard.Press(VirtualKeyShort.RETURN); Keyboard.Release(VirtualKeyShort.RETURN);
                    Thread.Sleep(150);
                }
                Shot(file + "-typed", main);
                var save = Find(main, "ذخیره");
                if (save != null) { save.Click(); Thread.Sleep(1500); DismissModals(file + "-save"); Shot(file + "-saved", main); }
            }
            foreach (var (tab, tag) in new[] { ("سفارشات ماه", "extras"), ("اکسل ماهانهٔ مالی", "excel"), ("تنظیمات آشپزخانه", "settings") })
            {
                var t = Find(main, tab);
                if (t == null) { L("tab not found " + tab); continue; }
                t.Click(); Thread.Sleep(1300); DismissModals(file + "-" + tag);
                if (tag == "extras")
                {
                    var checks = main.FindAllDescendants(cf => cf.ByControlType(ControlType.CheckBox));
                    L($"kitchen checks={checks.Length}");
                    foreach (var c in checks.Where(c => c.IsEnabled).Take(3))
                    {
                        try { c.Click(); Thread.Sleep(200); } catch { }
                    }
                }
                Shot(file + "-" + tag, main);
            }
            var first = Find(main, "آمار روزانه");
            first?.Click(); Thread.Sleep(600);
        }
        if (file == "issue-letter")
        {
            // انتخاب اولین فرد برای دیدن فرم
            var list = main.FindFirstDescendant(cf => cf.ByControlType(ControlType.DataGrid));
            var row = list?.FindFirstDescendant(cf => cf.ByControlType(ControlType.DataItem));
            if (row != null) { row.Click(); Thread.Sleep(800); Shot(file + "-selected", main); }
            var next = Find(main, "مرحلهٔ بعد ◄") ?? Find(main, "مرحلهٔ بعد");
            if (next != null)
            {
                next.Click(); Thread.Sleep(1200);
                Shot(file + "-step2", main);
                var box = main.FindAllDescendants(cf => cf.ByControlType(ControlType.Edit)).FirstOrDefault(e => e.IsOffscreen == false);
                if (box != null) { box.Click(); Keyboard.Type("گواهی"); Thread.Sleep(800); Shot(file + "-step2-search", main); }
            }
        }
    });
}

Step("settings", () =>
{
    if (!Nav("تنظیمات")) return;
    Thread.Sleep(1500);
    var dlg = main.ModalWindows.FirstOrDefault();
    if (dlg is null)
    {
        Find(main, "ورود مدیر")?.Click();
        Thread.Sleep(2000);
        dlg = main.ModalWindows.FirstOrDefault();
    }
    if (dlg != null)
    {
        Shot("login-dialog");
        var pw = dlg.FindFirstDescendant(cf => cf.ByAutomationId("PasswordBox"));
        pw?.Focus();
        Keyboard.Type("admin123");
        Keyboard.Press(VirtualKeyShort.RETURN); Keyboard.Release(VirtualKeyShort.RETURN);
        Thread.Sleep(2000);
        DismissModals("after-login");
    }
    Shot("settings-top", main);
    var r1 = main.BoundingRectangle; Mouse.MoveTo(new System.Drawing.Point(r1.X + r1.Width / 2, r1.Y + r1.Height / 2));
    for (var i = 0; i < 12; i++) { Mouse.Scroll(-3); Thread.Sleep(40); }
    Shot("settings-sharing-card", main);
    var r = main.BoundingRectangle; Mouse.MoveTo(new System.Drawing.Point(r.X + r.Width / 2, r.Y + r.Height / 2));
    for (var i = 0; i < 25; i++) { Mouse.Scroll(-3); Thread.Sleep(40); }
    Shot("settings-bottom", main);
});

try { app.Kill(); } catch { }

if (stampExe != null && File.Exists(stampExe))
{
    Step("stamp", () =>
    {
        var s = Application.Launch(stampExe);
        Thread.Sleep(5000);
        Shot("numberstamp-screen");
        try { s.Kill(); } catch { }
    });
}

File.WriteAllLines(Path.Combine(outDir, "log.txt"), log);
return 0;
