using System.Diagnostics;
using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Application.Dtos;
using CertificateAutomation.Infrastructure;
using CertificateAutomation.Infrastructure.Data;
using Dapper;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

// usage: ScenarioTest orchestrate <workdir> <reportFile>
//        ScenarioTest child <command> [args...]   (env CERTAUTO_DATA_ROOT set by orchestrator)
Console.OutputEncoding = System.Text.Encoding.UTF8;
if (args.Length > 0 && args[0] == "child") return await Child.Run(args.Skip(1).ToArray());
return Orchestrator.Run(args[1], args[2]);

static class Orchestrator
{
    static readonly List<string> Report = new();
    static int Fails;
    static string Work = "";

    static void Log(string s) { Console.WriteLine(s); Report.Add(s); }
    static void Check(bool ok, string what) { if (!ok) Fails++; Log((ok ? "PASS  " : "FAIL  ") + what); }

    static string RunChild(string root, params string[] a)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath!)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            StandardOutputEncoding = System.Text.Encoding.UTF8
        };
        psi.ArgumentList.Add("child");
        foreach (var x in a) psi.ArgumentList.Add(x);
        psi.Environment["CERTAUTO_DATA_ROOT"] = root;
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries)) Log("    [" + Path.GetFileName(root) + "] " + line.TrimEnd());
        if (p.ExitCode != 0) { Fails++; Log($"FAIL  child '{string.Join(' ', a)}' exit code {p.ExitCode}"); }
        return output;
    }

    static void Junction(string link, string target, bool create)
    {
        var cmd = create ? $"/c mklink /J \"{link}\" \"{target}\"" : $"/c rmdir \"{link}\"";
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", cmd) { UseShellExecute = false, RedirectStandardOutput = true })!;
        p.WaitForExit();
        Log($"    junction {(create ? "created" : "removed")}: {link} (exit {p.ExitCode})");
    }

    public static int Run(string work, string reportFile)
    {
        Work = work;
        if (Directory.Exists(work)) Directory.Delete(work, true);
        Directory.CreateDirectory(work);
        var share = Path.Combine(work, "share");
        var linkA = Path.Combine(work, "linkA");
        var rootA = Path.Combine(work, "StationA");
        var rootB = Path.Combine(work, "StationB");
        var rootC = Path.Combine(work, "StationC");
        Directory.CreateDirectory(share);
        Junction(linkA, share, true);

        try
        {
            Log("== 0) ارتقای دیتابیس نسخهٔ قبلی (v4) به نسخهٔ جدید");
            RunChild(rootC, "init");
            DowngradeToV4(Path.Combine(rootC, "Data", "certdb.sqlite"));
            RunChild(rootC, "issue-manual", "1", "after-upgrade");
            RunChild(rootC, "onboarding-tricky", Path.Combine(work, "tricky-src"));
            RunChild(rootC, "kitchen", Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportFile))!, "kitchen"));
            RunChild(rootC, "mission", Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportFile))!, "mission"));
            using (var c = new SqliteConnection($"Data Source={Path.Combine(rootC, "Data", "certdb.sqlite")};Pooling=False"))
            {
                c.Open();
                Check(c.ExecuteScalar<long>("SELECT COUNT(*) FROM pragma_table_info('Letters') WHERE name='OfflineStation';") == 1
                      && c.ExecuteScalar<long>("SELECT Version FROM SchemaVersion;") == 7
                      && c.ExecuteScalar<long>("SELECT COUNT(*) FROM sqlite_master WHERE name IN ('Stations','OfflineSequences','SyncBatches');") == 3,
                    "دیتابیس v4 به v5 ارتقا یافت و صدور شماره کار می‌کند");
            }

            Log("== 1) سیستم الف مستقل: داده‌های اولیه + آزمون باگ شمارهٔ پیش‌نمایش");
            RunChild(rootA, "standalone-setup", Path.Combine(work, "templates-src"));

            Log("== 2) اتصال الف (اولین سیستم، انتقال داده) و ب (پیوستن)");
            RunChild(rootA, "connect", linkA, "سیستم الف");
            RunChild(rootB, "init");
            RunChild(rootB, "connect", share, "سیستم ب");

            Log("== 3) صدور هم‌زمان روی دو سیستم متصل");
            var pa = Task.Run(() => RunChild(rootA, "issue-manual", "4", "online-A"));
            var pb = Task.Run(() => RunChild(rootB, "issue-manual", "4", "online-B"));
            Task.WaitAll(pa, pb);

            Log("== 4) الف: افزودن فایل پذیرش (متصل) و ورود دستی به حالت قطع شبکه، سپس قطع واقعی");
            RunChild(rootA, "add-onboarding-file", Path.Combine(work, "templates-src"));
            RunChild(rootA, "enter-offline");
            Junction(linkA, share, false);

            Log("== 5) الف در حالت قطع شبکه: صدور، پذیرش با شمارهٔ رسمی، نامهٔ قالب‌دار، تغییر ممنوع");
            RunChild(rootA, "offline-work");
            RunChild(rootA, "mission-offline");

            Log("== 6) ب همچنان متصل: ادامهٔ شماره‌های عادی");
            RunChild(rootB, "issue-manual", "2", "online-B-during-outage");

            Log("== 7) وصل شدن دوباره و همگام‌سازی الف");
            Junction(linkA, share, true);
            RunChild(rootA, "sync");
            RunChild(rootA, "sync"); // بار دوم نباید چیزی را تکرار کند

            Log("== 8) قطع خودکار (بدون ورود دستی): شمارندهٔ اضطراری باید ادامه پیدا کند");
            Junction(linkA, share, false);
            RunChild(rootA, "auto-offline-issue");
            Junction(linkA, share, true);
            RunChild(rootA, "sync");

            Log("== 9) قطع وسط همگام‌سازی شبیه‌سازی: اجرای دوبارهٔ دسته‌ای که قبلاً ثبت شده");
            Junction(linkA, share, false);
            RunChild(rootA, "auto-offline-issue");
            Junction(linkA, share, true);
            RunChild(rootA, "sync-crash-after-db");   // ثبت در دیتابیس مشترک، سپس «خرابی» پیش از بستن جلسه
            RunChild(rootA, "sync");                  // اجرای دوباره: نباید تکراری ثبت شود

            Log("== 10) تازه‌سازی کپی محلی پس از همگام‌سازی ناموفق، و قطع دوباره بلافاصله");
            Junction(linkA, share, false);
            RunChild(rootA, "auto-offline-issue");
            RunChild(rootA, "kitchen-day", "1404/10/05", "11");   // آمار غذا در حالت قطع شبکه
            Junction(linkA, share, true);
            RunChild(rootB, "kitchen-day", "1404/10/06", "22");   // آمار غذا روی سیستم دیگر (وصل)
            RunChild(rootB, "issue-manual", "1", "diverge");   // شناسه‌ها در پوشهٔ مشترک و کپی محلی متفاوت شوند
            var staleOut = RunChild(rootA, "sync-no-refresh");
            var staleNumber = staleOut.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("STALE-NUMBER="))?.Substring(13) ?? "";
            Junction(linkA, share, false);
            RunChild(rootA, "stale-offline-print", staleNumber);
            Junction(linkA, share, true);
            RunChild(rootA, "sync");
            using (var c = new SqliteConnection($"Data Source={Path.Combine(share, "Data", "certdb.sqlite")};Pooling=False"))
            {
                c.Open();
                var printedRight = c.ExecuteScalar<long>("SELECT PrintCount FROM Letters WHERE LetterNumber = @n;", new { n = staleNumber });
                var wrongPrinted = c.ExecuteScalar<long>("SELECT COALESCE(SUM(PrintCount),0) FROM Letters WHERE Description LIKE 'diverge%';");
                Check(staleNumber.Length > 0 && printedRight == 1 && wrongPrinted == 0,
                    $"چاپ ثبت‌شده روی کپی محلیِ تازه‌نشده به نامهٔ درست رسید ({staleNumber}: {printedRight}؛ نامهٔ دیگر: {wrongPrinted})");
            }

            using (var c = new SqliteConnection($"Data Source={Path.Combine(share, "Data", "certdb.sqlite")};Pooling=False"))
            {
                c.Open();
                long Sum(string day) => c.ExecuteScalar<long>(
                    "SELECT COALESCE(SUM(k.Breakfast),0) FROM KitchenCounts k JOIN KitchenDays d ON d.Id = k.DayId WHERE d.Day = @day;", new { day });
                var n = c.ExecuteScalar<long>("SELECT COUNT(*) FROM KitchenWorkshops WHERE IsActive = 1;");
                Check(Sum("1404/10/05") == 11 * n && Sum("1404/10/06") == 22 * n,
                    $"آمار غذای ثبت‌شده در قطع شبکه منتقل شد و آمار سیستم دیگر هم ماند ({Sum("1404/10/05")} و {Sum("1404/10/06")})");
            }

            Log("== 10b) قطع شبکه وسط کار (برنامه باز است): رفتن فوری به حالت قطع شبکه، بدون هنگ");
            RunChild(rootA, "fast-failover", linkA);
            Junction(linkA, share, true);
            RunChild(rootA, "sync");

            Log("== 11) بررسی نهایی دیتابیس مشترک");
            Verify(Path.Combine(share, "Data", "certdb.sqlite"), share);
        }
        catch (Exception ex)
        {
            Fails++;
            Log("FAIL  exception: " + ex);
        }

        Log(Fails == 0 ? "RESULT: ALL PASSED" : $"RESULT: {Fails} FAILED");
        File.WriteAllLines(reportFile, Report);
        return Fails == 0 ? 0 : 1;
    }

    static void DowngradeToV4(string db)
    {
        using var c = new SqliteConnection($"Data Source={db};Pooling=False");
        c.Open();
        c.Execute("PRAGMA journal_mode=DELETE; ALTER TABLE Letters DROP COLUMN OfflineStation; DROP TABLE Stations; DROP TABLE OfflineSequences; DROP TABLE SyncBatches; UPDATE SchemaVersion SET Version = 4;");
        Log($"    downgraded to v4: version={c.ExecuteScalar<long>("SELECT Version FROM SchemaVersion;")}");
    }

    static void Verify(string db, string share)
    {
        using var c = new SqliteConnection($"Data Source={db};Pooling=False");
        c.Open();
        var rows = c.Query<(long Id, string LetterNumber, long Serial, long? OfflineStation, string SnapTemplateTitle)>(
            "SELECT Id, LetterNumber, Serial, OfflineStation, SnapTemplateTitle FROM Letters ORDER BY Id;").ToList();
        foreach (var r in rows) Log($"    letter #{r.Id}: {r.LetterNumber}  serial={r.Serial} offline={r.OfflineStation?.ToString() ?? "-"}  [{r.SnapTemplateTitle}]");

        var numbers = rows.Select(r => r.LetterNumber).ToList();
        Check(numbers.Distinct().Count() == numbers.Count, "هیچ شمارهٔ تکراری در دیتابیس مشترک نیست");

        var normal = rows.Where(r => r.OfflineStation is null).Select(r => r.Serial).OrderBy(x => x).ToList();
        Check(normal.SequenceEqual(Enumerable.Range(1, normal.Count).Select(x => (long)x)),
            $"شماره‌های عادی پیوسته و بدون فاصله‌اند (۱ تا {normal.Count})");

        var offline = rows.Where(r => r.OfflineStation is not null).ToList();
        Check(offline.Count == 11, $"همهٔ نامه‌های حالت قطع شبکه (با حکم مأموریت) منتقل شده‌اند ({offline.Count} از ۱۱)");
        Check(offline.All(r => r.LetterNumber.StartsWith("001-")), "همهٔ شماره‌های حالت قطع شبکهٔ الف پیش‌شمارهٔ 001- دارند");
        var seqs = offline.Select(r => int.Parse(r.LetterNumber.Split('/').Last())).OrderBy(x => x).ToList();
        Check(seqs.SequenceEqual(Enumerable.Range(1, offline.Count)), "شمارندهٔ اضطراری الف بین دو قطعی ادامه پیدا کرده (۱، ۲، ۳ ...)");

        var batches = c.ExecuteScalar<long>("SELECT COUNT(*) FROM SyncBatches;");
        Check(batches == 6, $"شش دستهٔ همگام‌سازی ثبت شده (واقعی: {batches})");
        var seq = c.ExecuteScalar<long>("SELECT LastSerial FROM OfflineSequences WHERE StationId = 1;");
        Check(seq == offline.Count, $"شمارندهٔ اضطراری الف در پوشهٔ مشترک ذخیره شده ({seq})");

        var stations = c.Query<(long Id, string Name)>("SELECT Id, Name FROM Stations ORDER BY Id;").ToList();
        Check(stations.Count == 2 && stations[0].Name == "سیستم الف" && stations[1].Name == "سیستم ب",
            "دو سیستم با شمارهٔ ۱ و ۲ ثبت شده‌اند");

        var onb = c.ExecuteScalar<long>("SELECT COUNT(*) FROM OnboardingRecords;");
        Check(onb == 1, $"سابقهٔ پذیرش حالت قطع شبکه منتقل شده ({onb})");
        var onbFolder = c.ExecuteScalar<string>("SELECT OutputFolder FROM OnboardingRecords LIMIT 1;");
        Check(onbFolder is not null && onbFolder.Contains(@"\Output\", StringComparison.OrdinalIgnoreCase)
              && !onbFolder.Contains("OfflineOutput", StringComparison.OrdinalIgnoreCase)
              && Directory.Exists(onbFolder), $"پوشهٔ پذیرش به خروجی مشترک منتقل شده و مسیرش اصلاح شده: {onbFolder}");

        var onbLetter = rows.FirstOrDefault(r => r.SnapTemplateTitle.StartsWith("پذیرش: "));
        Check(onbLetter.LetterNumber is not null, "فایل پذیرش دارای {{شماره_نامه}} شمارهٔ رسمی گرفته و در سوابق نامه‌ها ثبت شده");
        if (onbLetter.LetterNumber is not null && onbFolder is not null)
        {
            var docx = Directory.GetFiles(onbFolder, "*.docx").FirstOrDefault();
            var text = docx is null ? "" : Child.DocText(docx);
            Check(text.Contains(onbLetter.LetterNumber), $"شمارهٔ رسمی داخل خود فایل پذیرش نوشته شده ({onbLetter.LetterNumber})");
        }

        var tplLetter = rows.LastOrDefault(r => r.SnapTemplateTitle == "گواهی آزمایشی" && r.OfflineStation is not null);
        var pdfPath = c.ExecuteScalar<string?>("SELECT ArchivePdfPath FROM Letters WHERE Id = @id;", new { id = tplLetter.Id });
        Check(tplLetter.LetterNumber is not null, "نامهٔ قالب‌دار حالت قطع شبکه منتقل شده");
        var outFiles = Directory.GetFiles(Path.Combine(share, "Output"), "*.docx", SearchOption.AllDirectories);
        Check(outFiles.Any(f => Path.GetFileName(f).StartsWith("001-")), "فایل Word نامهٔ حالت قطع شبکه در خروجی مشترک کپی شده");

        var printed = c.ExecuteScalar<long>("SELECT PrintCount FROM Letters WHERE Id = @id;", new { id = tplLetter.Id });
        var jobs = c.ExecuteScalar<long>("SELECT COUNT(*) FROM PrintJobs WHERE LetterId = @id;", new { id = tplLetter.Id });
        Check(printed == 1 && jobs == 1, $"سابقهٔ چاپ حالت قطع شبکه به نامهٔ درست وصل شده (چاپ={printed}، سابقه={jobs})");

        var audit = c.ExecuteScalar<long>("SELECT COUNT(*) FROM AuditLog WHERE Details LIKE '%حالت قطع شبکه%';");
        Check(audit > 0, $"گزارش فعالیت‌های حالت قطع شبکه منتقل شده ({audit})");

        var missions = c.Query<(long LetterId, string LetterNumber, string DocPath)>("SELECT LetterId, LetterNumber, DocPath FROM Missions;").ToList();
        Check(missions.Count == 1, $"حکم مأموریت حالت قطع شبکه منتقل شد ({missions.Count})");
        if (missions.Count == 1)
        {
            var ms = missions[0];
            var ln = c.ExecuteScalar<string?>("SELECT LetterNumber FROM Letters WHERE Id = @id;", new { id = ms.LetterId });
            Check(ln == ms.LetterNumber && ms.LetterNumber.StartsWith("001-"), $"حکم مأموریت به نامهٔ درست وصل است ({ms.LetterNumber} / {ln})");
            Check(ms.DocPath.Contains(@"\Output\", StringComparison.OrdinalIgnoreCase) && !ms.DocPath.Contains("OfflineOutput", StringComparison.OrdinalIgnoreCase)
                  && File.Exists(ms.DocPath), $"فایل حکم به خروجی مشترک منتقل شد و مسیرش اصلاح شد: {ms.DocPath}");
        }

        var integrity = c.ExecuteScalar<string>("PRAGMA integrity_check;");
        Check(integrity == "ok", "سلامت فایل دیتابیس مشترک (integrity_check)");
        var journal = c.ExecuteScalar<string>("PRAGMA journal_mode;");
        Check(journal == "delete", $"حالت ژورنال دیتابیس مشترک برای شبکه مناسب است ({journal})");
    }
}

static class Child
{
    static IServiceProvider Sp = null!;
    public static IServiceProvider Services => Sp;
    static T Get<T>() where T : notnull => Sp.GetRequiredService<T>();

    static void Ok(bool cond, string what)
    {
        Console.WriteLine((cond ? "PASS  " : "FAIL  ") + what);
        if (!cond) Environment.ExitCode = 2;
    }

    static async Task Boot()
    {
        var services = new ServiceCollection();
        services.AddInfrastructure();
        Sp = services.BuildServiceProvider();
        var prep = Get<ISharedDataService>().PrepareAtStartup();
        if (prep.IsFailure) throw new Exception("PrepareAtStartup: " + prep.Error);
        var init = Get<DbInitializer>().Initialize();
        if (init.IsFailure) throw new Exception("Initialize: " + init.Error);
        await Get<ISettingsService>().LoadAsync();
        Console.WriteLine($"mode={DataLocation.Mode} station={DataLocation.StationId?.ToString() ?? "-"} db={DataLocation.CurrentDatabaseFile}");
    }

    public static async Task<int> Run(string[] a)
    {
        try
        {
            await Boot();
            switch (a[0])
            {
                case "init": break;
                case "standalone-setup": await StandaloneSetup(a[1]); break;
                case "connect":
                {
                    var r = await Get<ISharedDataService>().ConnectAsync(a[1], a[2]);
                    Ok(r.IsSuccess, "اتصال به پوشهٔ مشترک: " + (r.IsSuccess ? r.Value.Replace('\n', ' ') : r.Error));
                    break;
                }
                case "issue-manual":
                {
                    var n = int.Parse(a[1]);
                    for (var i = 0; i < n; i++)
                    {
                        var r = await Get<ILetterIssueService>().IssueManualNumberAsync(a[2] + "-" + i, "QA");
                        Ok(r.IsSuccess, "ثبت شماره: " + (r.IsSuccess ? r.Value.LetterNumber : r.Error));
                    }
                    break;
                }
                case "mission": await MissionTest.Run(a[1]); break;
                case "mission-offline": await MissionTest.Offline(); break;
                case "kitchen":
                {
                    await KitchenTest.Run(a[1]);
                    break;
                }
                case "kitchen-day":
                {
                    var k = Get<IKitchenService>();
                    var sheet = await k.GetDayAsync(a[1]);
                    var n = int.Parse(a[2]);
                    foreach (var r in sheet.Rows) { r.Breakfast = n; r.Lunch = n; r.Dinner = n; }
                    var r2 = await k.SaveDayAsync(sheet, "QA");
                    Ok(r2.IsSuccess, $"ثبت آمار غذای {a[1]} ({DataLocation.Mode}): " + (r2.IsSuccess ? "ok" : r2.Error));
                    break;
                }
                case "onboarding-tricky":
                {
                    await OnboardingTricky(a[1]);
                    break;
                }
                case "add-onboarding-file":
                {
                    var path = Path.Combine(a[1], "onboarding-form.docx");
                    MakeDocx(path, "فرم پذیرش — شماره: {{شماره_نامه}} — نام: {{نام}} {{نام_خانوادگی}} — تاریخ: {{تاریخ}}");
                    var r = await Get<IOnboardingService>().AddFileAsync(path);
                    Ok(r.IsSuccess && r.Value.File.IsFillable, "افزودن فایل پذیرش پرشدنی");
                    var groups = await Get<IOnboardingRepository>().GetGroupsAsync();
                    await Get<IOnboardingRepository>().AddFileToGroupAsync(groups[0].Id, r.Value.File.Id);
                    break;
                }
                case "enter-offline":
                {
                    var r = await Get<ISharedDataService>().EnterOfflineManuallyAsync();
                    Ok(r.IsSuccess && DataLocation.IsOffline, "ورود دستی به حالت قطع شبکه");
                    break;
                }
                case "offline-work": await OfflineWork(); break;
                case "auto-offline-issue":
                {
                    Ok(DataLocation.IsOffline, "با قطع پوشهٔ مشترک، برنامه خودکار در حالت قطع شبکه باز شد");
                    var r = await Get<ILetterIssueService>().IssueManualNumberAsync("auto-offline", "QA");
                    Ok(r.IsSuccess && r.Value.LetterNumber.StartsWith("001-"), "صدور در قطع خودکار: " + (r.IsSuccess ? r.Value.LetterNumber : r.Error));
                    break;
                }
                case "fast-failover":
                {
                    Ok(DataLocation.Mode == DataMode.SharedOnline, "برنامه در حالت وصل باز شد");
                    var before = await Get<ILetterIssueService>().IssueManualNumberAsync("before-cut", "QA");
                    Ok(before.IsSuccess && !before.Value.LetterNumber.Contains('-'), "شمارهٔ عادی پیش از قطع: " + (before.IsSuccess ? before.Value.LetterNumber : before.Error));

                    // قطع شبکه در حالی که برنامه باز است
                    using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c rmdir \"{a[1]}\"") { UseShellExecute = false })!)
                        p.WaitForExit();

                    var sw = Stopwatch.StartNew();
                    CertificateAutomation.Domain.Common.Result<ManualNumberResult>? r = null;
                    for (var attempt = 0; attempt < 3 && r is not { IsSuccess: true }; attempt++)
                    {
                        try { r = await Get<ILetterIssueService>().IssueManualNumberAsync("fast-failover", "QA"); }
                        catch (Exception ex) { Console.WriteLine("    تلاش " + (attempt + 1) + ": " + ex.Message.Split('\n')[0]); await Task.Delay(1000); }
                    }
                    sw.Stop();
                    Ok(r is { IsSuccess: true } && r.Value.LetterNumber.StartsWith("001-") && sw.Elapsed < TimeSpan.FromSeconds(15),
                        $"بلافاصله پس از قطع، کار ادامه پیدا کرد ({sw.Elapsed.TotalSeconds:0.0} ثانیه): " + (r is { IsSuccess: true } ? r.Value.LetterNumber : r?.Error));
                    Ok(DataLocation.IsOffline, "برنامه خودش به حالت قطع شبکه رفت");
                    break;
                }
                case "sync":
                {
                    var r = await Get<ISharedDataService>().SyncNowAsync();
                    Ok(r.IsSuccess, "همگام‌سازی: " + (r.IsSuccess
                        ? $"{r.Value.LetterCount} نامه، {r.Value.OnboardingCount} پذیرش، {r.Value.PrintCount} چاپ، {r.Value.FileCount} فایل؛ " +
                          string.Join("، ", r.Value.Numbers) + (r.Value.Warnings.Count > 0 ? " | هشدار: " + string.Join(" ", r.Value.Warnings) : "")
                        : r.Error));
                    Ok(!DataLocation.IsOffline, "پس از همگام‌سازی به حالت متصل برگشت");
                    // شمارهٔ عادی بعد از همگام‌سازی باید دوباره بدون پیش‌شماره باشد
                    var n = await Get<ILetterIssueService>().IssueManualNumberAsync("after-sync", "QA");
                    Ok(n.IsSuccess && !n.Value.LetterNumber.Contains('-'), "اولین شمارهٔ پس از اتصال، شمارهٔ عادی است: " + (n.IsSuccess ? n.Value.LetterNumber : n.Error));
                    break;
                }
                case "sync-crash-after-db":
                {
                    // شبیه‌سازی خرابی: دسته در دیتابیس مشترک ثبت شود ولی جلسه بسته نشود.
                    var session = DataLocation.ReadSession()!;
                    var engine = typeof(DataLocation).Assembly.GetType("CertificateAutomation.Infrastructure.Sharing.SyncEngine")!;
                    var shared = DataLocation.SharedDatabaseFile;
                    // اجرای کامل همگام‌سازی روی یک کپی از جلسه، سپس بازگرداندن فایل جلسه (یعنی «انگار» بستن جلسه انجام نشده)
                    var sessionJson = File.ReadAllText(DataLocation.SessionFile);
                    var r = await Get<ISharedDataService>().SyncNowAsync();
                    Ok(r.IsSuccess, "همگام‌سازی پیش از خرابی");
                    // بازگرداندن جلسه با DatabaseApplied=false تا اجرای بعدی مجبور به بررسی SyncBatches شود
                    File.WriteAllText(DataLocation.SessionFile, sessionJson);
                    Console.WriteLine("session restored to simulate crash before close");
                    break;
                }
                case "sync-no-refresh":
                {
                    // شبیه‌سازی: همگام‌سازی انجام شود ولی تازه‌سازی کپی محلی بعدش شکست بخورد
                    // (کپی محلی قدیمی + حصار پایان جلسه باقی بماند).
                    var session = DataLocation.ReadSession()!;
                    string number;
                    using (var db = SqliteConnectionFactory.Open(DataLocation.ReplicaDatabaseFile, wal: false, readOnly: true))
                        number = db.ExecuteScalar<string>("SELECT LetterNumber FROM Letters WHERE Id > @w ORDER BY Id DESC LIMIT 1;",
                            new { w = session.Watermarks["Letters"] });
                    var backup = DataLocation.ReplicaDatabaseFile + ".pre";
                    File.Copy(DataLocation.ReplicaDatabaseFile, backup, true);
                    var r = await Get<ISharedDataService>().SyncNowAsync();
                    Ok(r.IsSuccess, "همگام‌سازی: " + (r.IsSuccess ? string.Join("، ", r.Value.Numbers) : r.Error));
                    SqliteConnection.ClearAllPools();
                    File.Copy(backup, DataLocation.ReplicaDatabaseFile, true);
                    var rm = typeof(DataLocation).Assembly.GetType("CertificateAutomation.Infrastructure.Sharing.ReplicaManager")!;
                    var fence = (string)rm.GetMethod("FenceTriggersSql")!.Invoke(null, null)!;
                    using (var db = SqliteConnectionFactory.Open(DataLocation.ReplicaDatabaseFile, wal: false))
                        db.Execute(fence);
                    Console.WriteLine("STALE-NUMBER=" + number);
                    break;
                }
                case "stale-offline-print":
                {
                    Ok(DataLocation.IsOffline, "روی کپی محلیِ تازه‌نشده در حالت قطع شبکه باز شد");
                    var r = await Get<ILetterIssueService>().IssueManualNumberAsync("stale-offline", "QA");
                    Ok(r.IsSuccess && r.Value.LetterNumber.StartsWith("001-"),
                        "صدور روی کپی محلیِ تازه‌نشده (حصار قبلی برداشته شد): " + (r.IsSuccess ? r.Value.LetterNumber : r.Error));
                    long replicaId;
                    using (var db = SqliteConnectionFactory.Open(DataLocation.ReplicaDatabaseFile, wal: false, readOnly: true))
                        replicaId = db.ExecuteScalar<long>("SELECT Id FROM Letters WHERE LetterNumber = @n;", new { n = a[1] });
                    // ثبت چاپ با شناسهٔ کپی محلی (بدون شماره) تا تطبیق با «شماره» در همگام‌سازی آزموده شود
                    await Get<ILetterRepository>().RegisterPrintAsync(new CertificateAutomation.Domain.Entities.PrintJob
                    {
                        LetterId = replicaId, PrinterName = "QA", Copies = 1, PrintedAt = DateTime.UtcNow,
                        Status = CertificateAutomation.Domain.Enums.PrintStatus.Success
                    });
                    Console.WriteLine($"printed old letter {a[1]} (replica id {replicaId})");
                    break;
                }
                default: throw new Exception("unknown command " + a[0]);
            }
            return Environment.ExitCode;
        }
        catch (Exception ex)
        {
            Console.WriteLine("FAIL  exception: " + ex);
            return 3;
        }
    }

    static async Task StandaloneSetup(string srcFolder)
    {
        Directory.CreateDirectory(srcFolder);
        var settings = Get<ISettingsService>();
        var tplFolder = settings.Get(SettingKeys.TemplatesFolder);
        var tplPath = Path.Combine(tplFolder, "test-certificate.docx");
        MakeDocx(tplPath, "گواهی — شمارهٔ نامه: {{شماره_نامه}} — {{نام}} {{نام_خانوادگی}} — تاریخ: {{تاریخ}}");

        long empId, tplId;
        using (var db = SqliteConnectionFactory.Open(DataLocation.CurrentDatabaseFile, wal: true))
        {
            empId = db.ExecuteScalar<long>(@"INSERT INTO Employees (FirstName, LastName, NationalId, ImportedAt, IsActive)
VALUES ('مریم', 'اکبری', '0012345678', @now, 1); SELECT last_insert_rowid();", new { now = DateTime.UtcNow.ToString("o") });
            tplId = db.ExecuteScalar<long>(@"INSERT INTO LetterTemplates (Title, FileName, DefaultCopies, IsActive, CreatedAt)
VALUES ('گواهی آزمایشی', 'test-certificate.docx', 1, 1, @now); SELECT last_insert_rowid();", new { now = DateTime.UtcNow.ToString("o") });
            foreach (var k in new[] { "شماره_نامه", "نام", "نام_خانوادگی", "تاریخ" })
                db.Execute("INSERT INTO TemplatePlaceholders (TemplateId, PlaceholderKey, IsRequired) VALUES (@t, @k, 1);", new { t = tplId, k });
        }

        var svc = Get<ILetterIssueService>();
        var fields = await svc.BuildFieldsAsync(empId, tplId);
        var numField = fields.Value.First(f => f.Key == "شماره_نامه");
        Ok(numField.Value == "1405/00001" || numField.Value!.EndsWith("/00001"), "پیش‌نمایش شمارهٔ بعدی را نشان می‌دهد: " + numField.Value);
        Ok(numField.IsSystem, "فیلد شمارهٔ نامه سیستمی (غیرقابل ویرایش) است");

        // شبیه‌سازی رفتار صفحهٔ صدور: همهٔ مقادیر پیش‌نمایش (از جمله یک شمارهٔ اشتباه) فرستاده می‌شود
        var req = new IssueLetterRequest { EmployeeId = empId, TemplateId = tplId };
        foreach (var f in fields.Value) req.ManualValues[f.Key] = f.Value ?? "";
        req.ManualValues["شماره_نامه"] = "(هنگام صدور تعیین می‌شود)";
        var issued = await svc.IssueAsync(req);
        Ok(issued.IsSuccess, "صدور نامهٔ قالب‌دار: " + (issued.IsSuccess ? issued.Value.Letter.LetterNumber : issued.Error));
        var text = DocText(issued.Value.GeneratedDocxPath);
        Ok(text.Contains(issued.Value.Letter.LetterNumber) && !text.Contains("هنگام صدور"),
            "شمارهٔ واقعی داخل خود نامه نوشته شده (نه متن پیش‌نمایش): " + text);

        var manual = await svc.IssueManualNumberAsync("standalone", "QA");
        Ok(manual.IsSuccess && manual.Value.LetterNumber.EndsWith("/00002"), "ثبت دستی شماره در حالت مستقل: " + manual.Value.LetterNumber);
    }

    static async Task OfflineWork()
    {
        Ok(DataLocation.IsOffline, "در حالت قطع شبکه است");
        var svc = Get<ILetterIssueService>();
        var peek = await Get<INumberGenerator>().PeekNextAsync();
        Ok(peek.StartsWith("001-") && peek.EndsWith("/00001"), "پیش‌نمایش شمارهٔ حالت قطع شبکه: " + peek);

        for (var i = 0; i < 3; i++)
        {
            var r = await svc.IssueManualNumberAsync("offline-" + i, "QA");
            Ok(r.IsSuccess && r.Value.LetterNumber.StartsWith("001-"), "ثبت شماره در قطع شبکه: " + (r.IsSuccess ? r.Value.LetterNumber : r.Error));
        }

        // نامهٔ قالب‌دار (قالب از کپی محلی)
        long empId, tplId;
        using (var db = SqliteConnectionFactory.Open(DataLocation.CurrentDatabaseFile, wal: false, readOnly: true))
        {
            empId = db.ExecuteScalar<long>("SELECT Id FROM Employees LIMIT 1;");
            tplId = db.ExecuteScalar<long>("SELECT Id FROM LetterTemplates LIMIT 1;");
        }
        var req = new IssueLetterRequest { EmployeeId = empId, TemplateId = tplId };
        var issued = await svc.IssueAsync(req);
        Ok(issued.IsSuccess, "صدور نامهٔ قالب‌دار در قطع شبکه: " + (issued.IsSuccess ? issued.Value.Letter.LetterNumber : issued.Error));
        if (issued.IsSuccess)
        {
            var text = DocText(issued.Value.GeneratedDocxPath);
            Ok(text.Contains(issued.Value.Letter.LetterNumber), "شمارهٔ با پیش‌شماره داخل نامه نوشته شده: " + text);
            await Get<ILetterRepository>().RegisterPrintAsync(new CertificateAutomation.Domain.Entities.PrintJob
            {
                LetterId = issued.Value.Letter.Id, PrinterName = "QA", Copies = 1, PrintedAt = DateTime.UtcNow,
                Status = CertificateAutomation.Domain.Enums.PrintStatus.Success
            });
            Console.WriteLine("print job recorded offline");
        }

        // پذیرش با شمارهٔ رسمی
        var onb = Get<IOnboardingService>();
        var repo = Get<IOnboardingRepository>();
        var groups = await repo.GetGroupsAsync();
        var files = await repo.GetFilesForGroupAsync(groups[0].Id);
        var batch = await onb.GenerateAsync(new OnboardingRequest
        {
            GroupId = groups[0].Id, GroupName = groups[0].Name,
            Values = new Dictionary<string, string> { ["نام"] = "سارا", ["نام_خانوادگی"] = "رضایی", ["کد_ملی"] = "0011111111" },
            Files = files.ToList(), CreatedBy = "QA"
        });
        Ok(batch.IsSuccess && batch.Value.Files.Any(f => f.LetterNumber?.StartsWith("001-") == true),
            "پذیرش در قطع شبکه، فایل دارای شماره شمارهٔ اضطراری گرفت: " +
            (batch.IsSuccess ? string.Join(",", batch.Value.Files.Select(f => f.LetterNumber)) + " | " + string.Join(" ", batch.Value.Warnings) : batch.Error));

        // تغییرات ممنوع در حالت قطع شبکه
        try
        {
            await Get<ISettingsService>().SetAsync(SettingKeys.CompanyName, "تغییر ممنوع");
            Ok(false, "تغییر تنظیمات در قطع شبکه باید رد شود");
        }
        catch (Exception ex)
        {
            Ok(ex.Message.Contains("حالت اضطراری") || ex.Message.Contains("قطع شبکه"), "تغییر تنظیمات در قطع شبکه با پیام روشن رد شد");
        }

        var printerOk = true;
        try { await Get<ISettingsService>().SetAsync(SettingKeys.DefaultPrinter, "Local Printer"); }
        catch { printerOk = false; }
        Ok(printerOk && Get<ISettingsService>().Get(SettingKeys.DefaultPrinter) == "Local Printer",
            "چاپگر (تنظیم مخصوص همین سیستم) در قطع شبکه هم قابل تغییر است");

        var status = Get<ISharedDataService>().GetStatus();
        Ok(status.PendingCount >= 5, $"تعداد موارد منتظر انتقال نمایش داده می‌شود ({status.PendingCount})");
    }

    /// <summary>
    /// فایل Word «سخت»: فیلدها بین چند Run تقسیم شده‌اند، داخل پیوند، کنترل محتوا و تغییرات ردیابی‌شده‌اند،
    /// با نیم‌فاصله/فاصله/نویسهٔ نامرئی نوشته شده‌اند، و یکی در سربرگ است.
    /// </summary>
    static async Task OnboardingTricky(string dir)
    {
        Directory.CreateDirectory(dir);
        var tricky = Path.Combine(dir, "tricky.docx");
        using (var doc = WordprocessingDocument.Create(tricky, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            Run R(string t, bool bold = false)
            {
                var r = new Run(new Text(t) { Space = SpaceProcessingModeValues.Preserve });
                if (bold) r.PrependChild(new RunProperties(new Bold()));
                return r;
            }
            var body = new Body(
                new Paragraph(R("شماره: ", bold: true), R("{{شم"), R("اره_نا"), R("مه}}"), R(" پایان")),
                new Paragraph(R("تاریخ: "), new Hyperlink(R("{{تاریخ}}")) { Anchor = "x" }),
                new Paragraph(R("نام: "), new SdtRun(new SdtProperties(), new SdtContentRun(R("{{نام}}")))),
                new Paragraph(R("فامیل: "), new InsertedRun(R("{{نام_خانوادگی}}")) { Author = "qa", Id = "1" }),
                new Paragraph(R("ش۲: {{شماره\u200Cنامه}} ت۲: {{تاریخ نامه}} ت۳: {{\u200Fتاریخ_صدور}} ت۴: {{ تاریخ_امروز }}")));
            main.Document = new Document(body);
            var hp = main.AddNewPart<HeaderPart>();
            hp.Header = new Header(new Paragraph(R("سربرگ {{تاریخ}}")));
            var rid = main.GetIdOfPart(hp);
            body.Append(new SectionProperties(new HeaderReference { Type = HeaderFooterValues.Default, Id = rid }));
            main.Document.Save();
        }

        // فایل دوم: «بدون پر کردن» علامت خورده اما {{تاریخ}} دارد → باید باز هم پر شود.
        var staticDoc = Path.Combine(dir, "static-with-date.docx");
        MakeDocx(staticDoc, "فرم دستی — تاریخ: {{تاریخ}}");

        var onb = Get<IOnboardingService>();
        var repo = Get<IOnboardingRepository>();
        var groupId = await repo.AddGroupAsync("گروه آزمون");
        var f1 = await onb.AddFileAsync(tricky);
        var f2 = await onb.AddFileAsync(staticDoc);
        Ok(f1.IsSuccess && f2.IsSuccess, "افزودن فایل‌های آزمون");
        f2.Value.File.Kind = CertificateAutomation.Domain.Entities.OnboardingFile.KindStatic;
        await repo.UpdateFileAsync(f2.Value.File);
        await repo.AddFileToGroupAsync(groupId, f1.Value.File.Id);
        await repo.AddFileToGroupAsync(groupId, f2.Value.File.Id);

        var files = await repo.GetFilesForGroupAsync(groupId);
        var batch = await onb.GenerateAsync(new OnboardingRequest
        {
            GroupId = groupId, GroupName = "گروه آزمون",
            Values = new Dictionary<string, string> { ["نام"] = "مریم", ["نام_خانوادگی"] = "احمدی", ["تاریخ"] = "" },
            Files = files.ToList(), CreatedBy = "QA"
        });
        Ok(batch.IsSuccess, "ساخت پذیرش آزمون: " + (batch.IsSuccess ? string.Join(" ", batch.Value.Warnings) : batch.Error));

        var today = CertificateAutomation.Domain.Common.PersianDate.Today();
        var out1 = batch.Value.Files.First(f => f.SourceFileId == f1.Value.File.Id);
        var out2 = batch.Value.Files.First(f => f.SourceFileId == f2.Value.File.Id);
        var number = out1.LetterNumber ?? "";
        string body1, header1, boldText, rawBody;
        using (var d = WordprocessingDocument.Open(out1.Path, false))
        {
            body1 = d.MainDocumentPart!.Document.Body!.InnerText; rawBody = body1; body1 = body1.Replace("\u200E", "");
            header1 = d.MainDocumentPart.HeaderParts.First().Header.InnerText.Replace("\u200E", "");
            boldText = d.MainDocumentPart.Document.Body.Descendants<Run>().First(r => r.RunProperties?.Bold != null).InnerText;
        }
        Console.WriteLine("tricky body: " + body1);
        Console.WriteLine("tricky header: " + header1);
        Ok(number.Length > 0 && body1.Contains("شماره: " + number + " پایان"), $"شمارهٔ نامه در فیلد چند تکه‌ای نوشته شد ({number})");
        Ok(body1.Contains("تاریخ: " + today), "تاریخ داخل پیوند (Hyperlink) پر شد");
        Ok(body1.Contains("نام: مریم"), "فیلد داخل کنترل محتوا (Content Control) پر شد");
        Ok(body1.Contains("فامیل: احمدی"), "فیلد داخل تغییرات ردیابی‌شده پر شد");
        Ok(body1.Contains($"ش۲: {number} ت۲: {today} ت۳: {today} ت۴: {today}"), "نام‌های دیگر شماره و تاریخ (نیم‌فاصله، فاصله، نویسهٔ نامرئی) پر شدند");
        Ok(header1.Contains("سربرگ " + today), "تاریخ در سربرگ پر شد");
        Ok(!body1.Contains("{{") && !header1.Contains("{{"), "هیچ {{...}} پرنشده‌ای نماند");
        Ok(boldText == "شماره: ", "قالب‌بندی متن کنار فیلد (پررنگ) دست نخورد");
        Ok(rawBody.Contains("\u200E" + today.Substring(0, 4) + "\u200E/\u200E"),
            "تاریخ در فایل Word با نویسهٔ LRM محافظت شد (در متن فارسی برعکس نمی‌شود)");
        Ok(DocText(out2.Path).Contains("تاریخ: " + today) && out2.LetterNumber is null, "فایل «بدون پر کردن» که {{تاریخ}} دارد هم پر شد (بی‌شماره)");
    }

    public static void MakeDocx(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        main.Document = new Document(new Body(new Paragraph(new Run(new Text(text) { Space = SpaceProcessingModeValues.Preserve }))));
        main.Document.Save();
    }

    public static string DocText(string path)
    {
        using var doc = WordprocessingDocument.Open(path, false);
        return doc.MainDocumentPart!.Document.Body!.InnerText.Replace("\u200E", "");
    }
}
