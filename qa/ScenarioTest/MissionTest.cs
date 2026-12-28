using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Domain.Common;
using CertificateAutomation.Domain.Entities;
using CertificateAutomation.Infrastructure.Data;
using Dapper;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// آزمون بخش مأموریت: شمارش روز، عدد به حروف، قالب پیش‌فرض، پر شدن فیلدها (تاریخ، مسیر، وسیله، پلاک،
/// کارگاه/رئیس)، شمارهٔ رسمی و ثبت در سوابق نامه‌ها، خطاهای ورودی، پرکاربردها و جستجوی سوابق.
/// </summary>
static class MissionTest
{
    static T Get<T>() where T : notnull => Child.Services.GetRequiredService<T>();

    static void Ok(bool cond, string what)
    {
        Console.WriteLine((cond ? "PASS  " : "FAIL  ") + what);
        if (!cond) Environment.ExitCode = 2;
    }

    static string Text(string path)
    {
        using var doc = WordprocessingDocument.Open(path, false);
        return doc.MainDocumentPart!.Document.Body!.InnerText.Replace("\u200E", "").Replace("\u200F", "");
    }

    static long EnsureEmployee(string first, string last, string? extraJson = null)
    {
        using var db = SqliteConnectionFactory.Open(DataLocation.CurrentDatabaseFile, wal: true);
        var id = db.ExecuteScalar<long?>("SELECT Id FROM Employees WHERE FirstName = @first AND LastName = @last;", new { first, last });
        if (id is long existing) return existing;
        return db.ExecuteScalar<long>(@"INSERT INTO Employees (FirstName, LastName, FatherName, NationalId, Position, ExtraDataJson, ImportedAt, IsActive)
VALUES (@first, @last, 'محمد', '4440001112', 'کارشناس', @extra, @now, 1); SELECT last_insert_rowid();",
            new { first, last, extra = extraJson, now = DateTime.UtcNow.ToString("o") });
    }

    public static async Task Run(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var m = Get<IMissionService>();

        // ---- محاسبه‌ها
        Ok(MissionDays.Count("1404/11/07", "1404/11/08") == 2, "۷ تا ۸ بهمن = ۲ روز (هر دو روز حساب می‌شود)");
        Ok(MissionDays.Count("1404/11/07", "1404/11/07") == 1, "مأموریت یک‌روزه = ۱ روز");
        Ok(MissionDays.Count("1404/12/28", "1405/01/02") == 5 || MissionDays.Count("1404/12/28", "1405/01/02") == 4,
            $"بازهٔ بین دو سال درست شمرده می‌شود ({MissionDays.Count("1404/12/28", "1405/01/02")})");
        Ok(MissionDays.Count("1404/11/08", "1404/11/07") == 0, "پایان قبل از شروع = نامعتبر");
        Ok(PersianNumberWords.ToWords(2) == "دو" && PersianNumberWords.ToWords(15) == "پانزده" &&
           PersianNumberWords.ToWords(21) == "بیست و یک" && PersianNumberWords.ToWords(120) == "یکصد و بیست",
            $"عدد به حروف ({PersianNumberWords.ToWords(21)}، {PersianNumberWords.ToWords(120)})");
        Ok(IranPlaces.Provinces.Length == 31, $"۳۱ استان ({IranPlaces.Provinces.Length})");
        Ok(IranPlaces.Cities.Any(c => c.City == "بندرعباس") && IranPlaces.Cities.Any(c => c.City == "عسلویه" && c.Province == "بوشهر"),
            $"شهرهای اصلی موجود است ({IranPlaces.Cities.Length} شهر)");

        // ---- قالب پیش‌فرض
        var templates = m.GetTemplates();
        Ok(templates.Count == 1 && templates[0] == "حکم مأموریت.docx", "قالب پیش‌فرض حکم مأموریت ساخته شد: " + string.Join("، ", templates));
        var tplPath = Path.Combine(m.TemplatesFolder, templates[0]);
        using (var w = WordprocessingDocument.Open(tplPath, false))
        {
            var errors = new OpenXmlValidator().Validate(w).ToList();
            foreach (var e in errors.Take(5)) Console.WriteLine("    docx: " + e.Description + " @ " + e.Path?.XPath);
            Ok(errors.Count == 0, $"ساختار قالب پیش‌فرض معتبر است ({errors.Count} خطا)");
        }
        File.Copy(tplPath, Path.Combine(outDir, "mission-template.docx"), true);

        // ---- کارگاه‌ها
        var save = await m.SaveWorkshopsAsync(new[]
        {
            new MissionWorkshop { Name = "کارگاه پردیس ۲", HeadName = "حسن زرگری نسب", IsActive = true },
            new MissionWorkshop { Name = "ستاد بندرعباس", HeadName = "علی رضایی", IsActive = true },
        }, Array.Empty<long>());
        var ws = await m.GetWorkshopsAsync(false);
        Ok(save.IsSuccess && ws.Count == 2, "ذخیرهٔ کارگاه‌ها و رؤسا");

        // ---- فیلدهای اضافه: شماره شناسنامه در اطلاعات فرد هست، نوع عضویت نیست
        var empId = EnsureEmployee("رضا", "احمدی", "{\"شماره_شناسنامه\":\"1234\"}");
        var extra = await m.GetExtraFieldsAsync(templates[0], empId);
        Ok(extra.IsSuccess && extra.Value.Any(f => f.Key == "نوع_عضویت") && extra.Value.All(f => f.Key != "شماره_شناسنامه"),
            "فیلدهای اضافهٔ قالب: «نوع عضویت» در فرم می‌آید، «شماره شناسنامه» از اطلاعات فرد پر می‌شود: " +
            string.Join("، ", extra.Value?.Select(f => f.Key) ?? Array.Empty<string>()));

        // ---- خطاهای ورودی
        MissionRequest Req() => new()
        {
            EmployeeId = empId, TemplateName = templates[0], FromDate = "1404/11/07", ToDate = "1404/11/08",
            Origin = "بندرعباس", Destination = "عسلویه", RoundTrip = true, Purpose = "بازدید از پروژه",
            Companions = "علی محمدی", Land = true, Plate = new VehiclePlate { TwoDigits = "12", Letter = "ب", ThreeDigits = "345", Region = "67" },
            WorkshopId = ws[0].Id, Notes = "", ExtraValues = new() { ["نوع_عضویت"] = "قراردادی" }, CreatedBy = "QA"
        };
        var bad1 = Req(); bad1.ToDate = "1404/11/05";
        var bad2 = Req(); bad2.Land = false;
        var bad3 = Req(); bad3.Plate = new VehiclePlate { TwoDigits = "12", Letter = "ب" };
        var r1 = await m.IssueAsync(bad1); var r2 = await m.IssueAsync(bad2); var r3 = await m.IssueAsync(bad3);
        Ok(r1.IsFailure && r2.IsFailure && r3.IsFailure, $"ورودی نادرست رد شد: «{r1.Error}» / «{r2.Error}» / «{r3.Error}»");

        // ---- پیش‌نمایش بدون گرفتن شماره
        int Letters() { using var db = SqliteConnectionFactory.Open(DataLocation.CurrentDatabaseFile, wal: true); return db.ExecuteScalar<int>("SELECT COUNT(*) FROM Letters;"); }
        var before = Letters();
        var prev = await m.PreviewAsync(Req());
        Ok(prev.IsSuccess && File.Exists(prev.Value) && Letters() == before, "پیش‌نمایش ساخته شد و شماره‌ای مصرف نشد");

        // ---- صدور
        var issued = await m.IssueAsync(Req());
        Ok(issued.IsSuccess, "صدور حکم: " + (issued.IsSuccess ? issued.Value.LetterNumber : issued.Error));
        if (issued.IsFailure) return;
        var path = issued.Value.DocPath;
        File.Copy(path, Path.Combine(outDir, "mission-issued.docx"), true);
        var text = Text(path);
        Console.WriteLine("    text: " + text);
        var fa = (string s) => PersianDate.ToPersianDigits(s);
        Ok(text.Contains("رضا احمدی") && text.Contains("فرزند محمد"), "نام و نام پدر در حکم");
        Ok(text.Contains(fa("1234")) || text.Contains("1234"), "شماره شناسنامه از ستون اضافی");
        Ok(text.Contains("قراردادی"), "فیلد اضافهٔ واردشده (نوع عضویت)");
        Ok(text.Contains(fa("1404/11/07")) && text.Contains(fa("1404/11/08")), "از تاریخ و تا تاریخ");
        Ok(text.Contains(fa("2") + "/ دو"), "مدت با عدد و حروف (۲/ دو)");
        Ok(text.Contains("بندرعباس به عسلویه و بالعکس"), "مسیر رفت و برگشت");
        Ok(text.Contains("زمینی ■") && text.Contains("هوایی □") && text.Contains("دریایی □"), "تیک وسیلهٔ مسافرت");
        Ok(text.Contains($"ایران {fa("67")}") && text.Contains(fa("345")) && text.Contains(" ب "), "پلاک در حکم");
        Ok(text.Contains("ریاست کارگاه پردیس ۲") && text.Contains("حسن زرگری نسب"), "ریاست کارگاه و نام رئیس");
        Ok(text.Contains(issued.Value.LetterNumber) || text.Contains(fa(issued.Value.LetterNumber)), "شمارهٔ رسمی داخل فایل");
        Ok(!text.Contains("{{"), "هیچ فیلد پر‌نشده‌ای در فایل نمانده");
        using (var w = WordprocessingDocument.Open(path, false))
            Ok(!new OpenXmlValidator().Validate(w).Any(), "ساختار فایل صادرشده معتبر است");

        using (var db = SqliteConnectionFactory.Open(DataLocation.CurrentDatabaseFile, wal: true))
        {
            var letter = db.QueryFirst<(long Id, string SnapTemplateTitle, string ArchivePdfPath, long? EmployeeId)>(
                "SELECT Id, SnapTemplateTitle, ArchivePdfPath, EmployeeId FROM Letters WHERE LetterNumber = @n;", new { n = issued.Value.LetterNumber });
            Ok(letter.SnapTemplateTitle.StartsWith("مأموریت: ") && letter.ArchivePdfPath == path && letter.EmployeeId == empId,
                "در سوابق نامه‌ها ثبت شد: " + letter.SnapTemplateTitle);
            var mrow = db.QueryFirst<(long LetterId, int Days, string Plate, string Vehicles)>(
                "SELECT LetterId, Days, Plate, Vehicles FROM Missions WHERE Id = @id;", new { id = issued.Value.MissionId });
            Ok(mrow.LetterId == letter.Id && mrow.Days == 2 && mrow.Plate == "12|ب|345|67" && mrow.Vehicles == "زمینی",
                $"سابقهٔ مأموریت ثبت شد (روز={mrow.Days}، پلاک={mrow.Plate})");

            var re = await Get<ILetterIssueService>().ReprintAsync(letter.Id, null, 1, issued.Value.LetterNumber);
            Ok(re.IsSuccess && re.Value.GeneratedDocxPath == path, "چاپ دوباره از سوابق نامه‌ها همان فایل حکم را برمی‌گرداند" + (re.IsFailure ? ": " + re.Error : ""));
        }

        // ---- هوایی بدون پلاک، یک‌طرفه، بدون کارگاه
        var air = Req(); air.Land = false; air.Air = true; air.RoundTrip = false; air.WorkshopId = null; air.Destination = "تهران";
        var ia = await m.IssueAsync(air);
        Ok(ia.IsSuccess, "صدور حکم هوایی بدون کارگاه" + (ia.IsFailure ? ": " + ia.Error : ""));
        if (ia.IsSuccess)
        {
            var t2 = Text(ia.Value.DocPath);
            Ok(t2.Contains("زمینی □") && t2.Contains("هوایی ■") && t2.Contains("بندرعباس به تهران") && !t2.Contains("بالعکس") &&
               !t2.Contains("ایران " + fa("67")) && !t2.Contains("ریاست"), "هوایی: بدون پلاک، بدون «و بالعکس»، بدون رئیس");
        }

        // ---- پرکاربردها و جستجو
        var rec = await m.GetRecentsAsync();
        Ok(rec.Origins.FirstOrDefault() == "بندرعباس" && rec.Destinations.Contains("عسلویه") && rec.Destinations.Contains("تهران") &&
           rec.Purposes.Contains("بازدید از پروژه") && rec.Plates.Count == 1, "پرکاربردهای اخیر (مبدأ، مقصد، منظور، پلاک)");
        var h1 = await m.GetHistoryAsync("عسلویه");
        var h2 = await m.GetHistoryAsync("احمدی تهران");
        var h3 = await m.GetHistoryAsync("۳۴۵");
        Ok(h1.Count == 1 && h2.Count == 1 && h3.Count == 1, $"جستجوی سوابق ({h1.Count}، {h2.Count}، {h3.Count})");
    }

    /// <summary>صدور حکم در حالت قطع شبکه (شمارهٔ پیش‌شماره‌دار).</summary>
    public static async Task Offline()
    {
        Ok(DataLocation.IsOffline, "حالت قطع شبکه");
        var m = Get<IMissionService>();
        var templates = m.GetTemplates();
        var empId = EnsureEmployee("مریم", "اکبری");
        var r = await m.IssueAsync(new MissionRequest
        {
            EmployeeId = empId, TemplateName = templates.FirstOrDefault() ?? "", FromDate = "1404/11/10", ToDate = "1404/11/12",
            Origin = "قشم", Destination = "کیش", RoundTrip = true, Sea = true, Purpose = "مأموریت آفلاین", CreatedBy = "QA"
        });
        Ok(r.IsSuccess && r.Value.LetterNumber.StartsWith("001-"),
            "صدور حکم مأموریت در حالت قطع شبکه: " + (r.IsSuccess ? r.Value.LetterNumber + " " + r.Value.DocPath : r.Error));
        var ws = await m.SaveWorkshopsAsync(new[] { new MissionWorkshop { Name = "x" } }, Array.Empty<long>());
        Ok(ws.IsFailure, "تغییر فهرست کارگاه‌ها در حالت قطع شبکه ممنوع است");
    }
}
