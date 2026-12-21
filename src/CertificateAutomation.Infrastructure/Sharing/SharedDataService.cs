using System.Globalization;
using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.Domain.Common;
using CertificateAutomation.Infrastructure.Data;
using Dapper;
using Microsoft.Data.Sqlite;

namespace CertificateAutomation.Infrastructure.Sharing;

/// <summary>
/// هماهنگ‌کنندهٔ کار چند سیستم روی پوشهٔ مشترک و حالت اضطراری.
/// هر ۱۵ ثانیه: بررسی دسترسی به پوشهٔ مشترک، اعلام «من روشنم» (برای فهرست سیستم‌ها)،
/// تازه‌سازی کپی محلی، شروع خودکار حالت اضطراری پس از دو بار عدم دسترسی، و همگام‌سازی خودکار
/// به‌محض برگشتن ارتباط. هم برنامهٔ اصلی و هم ابزار شناور این سرویس را اجرا می‌کنند؛
/// قفل بین‌پردازه‌ای تضمین می‌کند کارها هم‌زمان انجام نشوند.
/// </summary>
public class SharedDataService : ISharedDataService, IDisposable
{
    // هر ۵ ثانیه بررسی؛ دو بار پشت‌سرهم ناموفق (حدود ۱۰ تا ۱۵ ثانیه) یعنی قطع شبکه.
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(4);

    private readonly IAppLogger _logger;
    private readonly IPasswordHasher _hasher;
    private readonly IManualNumberLogService _excelLog;
    private readonly object _statusLock = new();

    private Timer? _timer;
    private int _ticking;
    private int _consecutiveFailures;
    private volatile bool _probeRunning;
    private SharingStatus _status = new();
    private string? _lastSyncText;
    private string? _lastError;
    private DateTime _lastHeartbeatUtc = DateTime.MinValue;

    public SharedDataService(IAppLogger logger, IPasswordHasher hasher, IManualNumberLogService excelLog)
    {
        _logger = logger;
        _hasher = hasher;
        _excelLog = excelLog;
        DataLocation.ModeChanged += _ => Task.Run(PublishStatus); // نه روی رشتهٔ رابط کاربری (ممکن است کپی محلی را بخواند)
        DataLocation.GoOfflineNow = GoOfflineNow;
    }

    /// <summary>
    /// رفتن فوری به حالت قطع شبکه وقتی باز کردن پوشهٔ مشترک شکست خورد. قفل کپی محلی فقط ۲ ثانیه
    /// منتظر می‌ماند تا رابط کاربری قفل نشود؛ اگر کار دیگری قفل را دارد، بررسی دوره‌ای کار را تمام می‌کند.
    /// </summary>
    private string? GoOfflineNow()
    {
        if (DataLocation.ReadSession() is not null) return null;
        if (!ReplicaManager.ReplicaExists)
            return "این سیستم هنوز کپی محلی از داده‌ها ندارد (هیچ‌وقت در حالت وصل باز نشده است).";

        var error = WithLock(TimeSpan.FromSeconds(2), () => ReplicaManager.BeginSession(manual: false, _logger));
        if (error is null)
        {
            _logger.Warn("پوشهٔ مشترک پاسخ نداد؛ برنامه به حالت قطع شبکه رفت.");
            Task.Run(PublishStatus);
        }
        return error;
    }

    public event EventHandler<SharingStatus>? StatusChanged;
    public event EventHandler<SyncReport>? Synced;

    // ================================================================== وضعیت

    public SharingStatus GetStatus()
    {
        lock (_statusLock) return BuildStatus();
    }

    private SharingStatus BuildStatus()
    {
        var mode = DataLocation.Mode;
        var session = mode == DataMode.Offline ? DataLocation.ReadSession() : null;
        return new SharingStatus
        {
            Mode = mode switch
            {
                DataMode.SharedOnline => SharingMode.Online,
                DataMode.Offline => SharingMode.Offline,
                _ => SharingMode.Standalone
            },
            SharedFolder = DataLocation.SharedFolder,
            StationId = DataLocation.StationId,
            StationName = DataLocation.Config.StationName,
            PendingCount = session is null ? 0 : ReplicaManager.CountPending(session),
            IsManualOffline = session?.Manual ?? false,
            LastSyncText = _lastSyncText,
            LastError = _lastError
        };
    }

    private void PublishStatus()
    {
        SharingStatus status;
        lock (_statusLock)
        {
            status = BuildStatus();
            _status = status;
        }

        try { StatusChanged?.Invoke(this, status); } catch { /* ignore */ }
    }

    // ================================================================== شروع

    public Result PrepareAtStartup()
    {
        if (!DataLocation.IsSharedConfigured) return Result.Success();

        try
        {
            Directory.CreateDirectory(AppPaths.Root);

            if (File.Exists(DataLocation.SessionFile))
            {
                if (!ReplicaManager.ReplicaExists)
                {
                    // جلسهٔ بدون کپی محلی معنا ندارد (مثلاً فایل‌ها دستی پاک شده‌اند).
                    DataLocation.DeleteSession();
                }
                else
                {
                    _logger.Info("برنامه در حالت اضطراری باز شد (کارهای قبلی منتظر همگام‌سازی‌اند).");
                    return Result.Success();
                }
            }

            if (Probe())
            {
                if (!File.Exists(DataLocation.SharedDatabaseFile))
                    return Result.Failure(
                        $"پوشهٔ مشترک در دسترس است اما فایل داده‌ها در آن پیدا نشد:\n{DataLocation.SharedDatabaseFile}\n\n" +
                        "اگر پوشه جابه‌جا شده، مسیر را در تنظیمات اصلاح کنید.");
                return Result.Success();
            }

            // پوشه در دسترس است ولی فایل داده‌ها نیست (مثلاً پوشه جابه‌جا شده): حالت اضطراری شروع نمی‌شود.
            var folder = DataLocation.SharedFolder!;
            var check = Task.Run(() => Directory.Exists(folder) && !File.Exists(DataLocation.SharedDatabaseFile));
            if (check.Wait(ProbeTimeout) && check.Result)
                return Result.Failure(
                    $"پوشهٔ مشترک در دسترس است اما فایل داده‌ها در آن پیدا نشد:\n{DataLocation.SharedDatabaseFile}\n\n" +
                    "اگر پوشه جابه‌جا شده، مسیر را در تنظیمات اصلاح کنید.");

            var error = WithLock(TimeSpan.FromSeconds(30), () => ReplicaManager.BeginSession(manual: false, _logger));
            if (error is not null)
                return Result.Failure($"پوشهٔ مشترک در دسترس نیست:\n{DataLocation.SharedFolder}\n\n{error}");

            return Result.Success();
        }
        catch (Exception ex)
        {
            _logger.Error("آماده‌سازی اتصال به پوشهٔ مشترک ناموفق بود.", ex);
            return Result.Failure($"آماده‌سازی اتصال به پوشهٔ مشترک ناموفق بود: {ex.Message}");
        }
    }

    public void Start()
    {
        if (_timer is not null) return;
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(2), TickInterval);
        PublishStatus();
    }

    public void Dispose() => _timer?.Dispose();

    // ================================================================== چرخهٔ دوره‌ای

    private void Tick()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            if (!DataLocation.IsSharedConfigured) return;

            var session = DataLocation.ReadSession();
            if (session is not null)
            {
                if (!session.Manual && Probe())
                {
                    DataLocation.ShareDown = false;
                    TrySync();
                }
            }
            else if (Probe())
            {
                _consecutiveFailures = 0;
                DataLocation.ShareDown = false;
                if (DateTime.UtcNow - _lastHeartbeatUtc > TimeSpan.FromSeconds(55) || DataLocation.StationId is null)
                    Heartbeat();
                WithLock(TimeSpan.FromSeconds(5), () => { ReplicaManager.Refresh(force: false, _logger); return null; });
                SyncEngine.FlushPendingExcel(_excelLog, _logger);
            }
            else if (++_consecutiveFailures >= 2 || DataLocation.ShareDown)
            {
                var error = WithLock(TimeSpan.FromSeconds(30), () => ReplicaManager.BeginSession(manual: false, _logger));
                _lastError = error;
            }

            PublishStatus();
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            _logger.Warn($"بررسی دوره‌ای پوشهٔ مشترک: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    /// <summary>آیا پوشهٔ مشترک و فایل داده در دسترس است؟ با سقف زمانی، تا شبکهٔ کند برنامه را قفل نکند.</summary>
    private bool Probe()
    {
        var folder = DataLocation.SharedFolder;
        if (folder is null) return false;
        if (_probeRunning) return false; // بررسی قبلی هنوز گیر است: یعنی شبکه مشکل دارد.

        _probeRunning = true;
        var task = Task.Run(() =>
        {
            try { return Directory.Exists(folder) && File.Exists(Path.Combine(folder, "Data", "certdb.sqlite")); }
            finally { _probeRunning = false; }
        });

        try
        {
            return task.Wait(ProbeTimeout) && task.Result;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>ثبت یا به‌روزرسانی این سیستم در جدول Stations (برای شمارهٔ سیستم و فهرست سیستم‌های روشن).</summary>
    private void Heartbeat()
    {
        try
        {
            using var db = OpenShared(DataLocation.SharedDatabaseFile);
            RegisterStation(db);
            _lastHeartbeatUtc = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            _logger.Debug($"اعلام حضور در پوشهٔ مشترک ناموفق بود: {ex.Message}");
        }
    }

    private void RegisterStation(SqliteConnection db, string? name = null)
    {
        var config = AppPaths.LoadConfig();
        var changed = false;
        if (string.IsNullOrWhiteSpace(config.StationKey))
        {
            config.StationKey = Guid.NewGuid().ToString("N");
            changed = true;
        }

        var stationName = name ?? config.StationName;
        if (string.IsNullOrWhiteSpace(stationName)) stationName = Environment.MachineName;

        var now = DateTime.UtcNow.ToString("o");
        db.Execute(@"
INSERT INTO Stations (StationKey, Name, MachineName, LastSeenUtc, AppVersion, CreatedAt)
VALUES (@key, @name, @machine, @now, @ver, @now)
ON CONFLICT(StationKey) DO UPDATE SET
    MachineName = @machine, LastSeenUtc = @now, AppVersion = @ver,
    Name = CASE WHEN @rename = 1 THEN @name ELSE Name END;",
            new
            {
                key = config.StationKey,
                name = stationName,
                machine = Environment.MachineName,
                now,
                ver = typeof(SharedDataService).Assembly.GetName().Version?.ToString() ?? "",
                rename = name is null ? 0 : 1
            });

        var row = db.QuerySingle<(long Id, string? Name)>("SELECT Id, Name FROM Stations WHERE StationKey = @key;",
            new { key = config.StationKey });

        if (config.StationId != (int)row.Id || config.StationName != row.Name)
        {
            config.StationId = (int)row.Id;
            config.StationName = row.Name;
            changed = true;
        }

        if (changed) AppPaths.SaveConfig(config);
    }

    // ================================================================== همگام‌سازی

    private SyncReport? TrySync()
    {
        SyncReport? report = null;
        Exception? failure = null;

        var locked = DataLocation.WithReplicaLock(TimeSpan.FromSeconds(60), () =>
        {
            var session = DataLocation.ReadSession();
            if (session is null) return;

            try
            {
                report = SyncEngine.Run(session, OpenShared, EnsureSharedSchema, _logger);
            }
            catch (Exception ex)
            {
                failure = ex;
                return;
            }

            // همگام‌سازی انجام شده؛ اگر تازه‌سازی کپی محلی الان ممکن نشد، دفعهٔ بعد حتماً انجام می‌شود.
            try
            {
                ReplicaManager.Refresh(force: true, _logger);
            }
            catch (Exception ex)
            {
                ReplicaManager.MarkStale();
                _logger.Warn($"تازه‌سازی کپی محلی پس از همگام‌سازی فعلاً ممکن نشد (دوباره تلاش می‌شود): {ex.Message}");
            }
        });

        if (!locked) return null;

        if (failure is not null)
        {
            _lastError = "همگام‌سازی ناموفق بود؛ دوباره تلاش می‌شود: " + failure.Message;
            _logger.Error("همگام‌سازی حالت اضطراری ناموفق بود (داده‌ها روی همین سیستم محفوظ‌اند).", failure);
            PublishStatus();
            return null;
        }

        if (report is null) return null;

        _consecutiveFailures = 0;
        _lastError = null;
        _lastSyncText = $"{PersianDate.Today()} ساعت {PersianDate.CurrentTime()}";
        Heartbeat();
        SyncEngine.FlushPendingExcel(_excelLog, _logger);
        PublishStatus();

        try { Synced?.Invoke(this, report); } catch { /* ignore */ }
        return report;
    }

    public Task<Result<SyncReport>> SyncNowAsync() => Task.Run(() =>
    {
        if (!DataLocation.IsSharedConfigured)
            return Result.Failure<SyncReport>("این سیستم به پوشهٔ مشترک متصل نیست.");

        if (!Probe())
            return Result.Failure<SyncReport>("پوشهٔ مشترک هنوز در دسترس نیست. اتصال شبکه را بررسی کنید.");

        if (!File.Exists(DataLocation.SessionFile))
        {
            PublishStatus();
            return Result.Success(new SyncReport());
        }

        // جلوگیری از هم‌زمانی با چرخهٔ دوره‌ای
        while (Interlocked.Exchange(ref _ticking, 1) == 1) Thread.Sleep(100);
        try
        {
            var report = TrySync();
            return report is null
                ? Result.Failure<SyncReport>(_lastError ?? "همگام‌سازی انجام نشد؛ کمی بعد دوباره تلاش کنید.")
                : Result.Success(report);
        }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
        }
    });

    public Task<Result> EnterOfflineManuallyAsync() => Task.Run(() =>
    {
        if (!DataLocation.IsSharedConfigured)
            return Result.Failure("این سیستم به پوشهٔ مشترک متصل نیست.");
        if (File.Exists(DataLocation.SessionFile))
            return Result.Success();

        // تا جای ممکن کپی محلی تازه باشد
        if (Probe())
            WithLock(TimeSpan.FromSeconds(30), () => { ReplicaManager.Refresh(force: true, _logger); return null; });

        var error = WithLock(TimeSpan.FromSeconds(30), () => ReplicaManager.BeginSession(manual: true, _logger));
        PublishStatus();
        return error is null ? Result.Success() : Result.Failure(error);
    });

    // ================================================================== اتصال / قطع اتصال

    public Task<FolderTestResult> TestFolderAsync(string folder) => Task.Run(() => TestFolder(folder));

    private FolderTestResult TestFolder(string folder)
    {
        var result = new FolderTestResult();
        if (string.IsNullOrWhiteSpace(folder))
        {
            result.Message = "مسیر پوشه را وارد کنید.";
            return result;
        }

        folder = folder.Trim();
        var probe = Task.Run(() => Directory.Exists(folder));
        if (!probe.Wait(TimeSpan.FromSeconds(8)) || !probe.Result)
        {
            result.Message = "این پوشه پیدا نشد یا در دسترس نیست. مسیر را بررسی کنید (مثلاً \\\\نام-سیستم\\پوشه).";
            return result;
        }

        var testDir = Path.Combine(folder, ".certauto-test-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            // ۱) نوشتن و خواندن فایل
            Directory.CreateDirectory(testDir);
            var file = Path.Combine(testDir, "test.txt");
            File.WriteAllText(file, "ok");
            if (File.ReadAllText(file) != "ok") throw new IOException("خواندن فایل آزمایشی ناموفق بود.");

            // ۲) قفل‌گذاری دیتابیس روی همین پوشه: اتصال دوم نباید هم‌زمان بتواند بنویسد.
            var dbPath = Path.Combine(testDir, "lock-test.sqlite");
            using (var a = SqliteConnectionFactory.Open(dbPath, wal: false))
            {
                a.Execute("CREATE TABLE T (X INTEGER);");
                using var txA = a.BeginTransaction();
                a.Execute("INSERT INTO T VALUES (1);", transaction: txA);

                var lockWorks = false;
                using (var b = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString()))
                {
                    b.Open();
                    b.Execute("PRAGMA busy_timeout = 300;");
                    try
                    {
                        using var txB = b.BeginTransaction();
                        b.Execute("INSERT INTO T VALUES (2);", transaction: txB);
                        txB.Commit();
                    }
                    catch (SqliteException)
                    {
                        lockWorks = true; // درست: وقتی اولی در حال نوشتن است، دومی باید منتظر بماند/رد شود.
                    }
                }

                txA.Commit();
                if (!lockWorks)
                {
                    result.Message = "این پوشه قفل‌گذاری فایل را درست پشتیبانی نمی‌کند و استفادهٔ هم‌زمان چند سیستم از آن خطرناک است. " +
                                     "لطفاً از یک پوشهٔ اشتراکی معمولی ویندوز (روی یکی از سیستم‌ها یا سرور) استفاده کنید.";
                    return result;
                }
            }

            result.Success = true;
            var localPathHint = folder.StartsWith(@"\\", StringComparison.Ordinal)
                ? string.Empty
                : "\n\nتوجه: این مسیر یک مسیر محلی است. اگر این همان سیستمی است که پوشه روی آن قرار دارد، اشکالی ندارد؛ " +
                  "روی سیستم‌های دیگر حتماً مسیر شبکه (مثلاً \\\\نام-این-سیستم\\نام-پوشه) را وارد کنید.";
            var existing = Path.Combine(folder, "Data", "certdb.sqlite");
            result.HasExistingData = File.Exists(existing);
            result.Message = result.HasExistingData
                ? "پوشه سالم است و قفل‌گذاری فایل درست کار می‌کند. در این پوشه از قبل داده‌های برنامه وجود دارد؛ " +
                  "با اتصال، این سیستم به همان داده‌ها وصل می‌شود."
                : "پوشه سالم است و قفل‌گذاری فایل درست کار می‌کند. این پوشه هنوز خالی است؛ با اتصال، داده‌های همین سیستم " +
                  "به آن منتقل می‌شود و سیستم‌های دیگر به همین داده‌ها وصل می‌شوند.";
            result.Message += localPathHint;
            return result;
        }
        catch (UnauthorizedAccessException)
        {
            result.Message = "اجازهٔ نوشتن در این پوشه وجود ندارد. در تنظیمات اشتراک ویندوز، به کاربران این سیستم‌ها اجازهٔ «خواندن و نوشتن» بدهید.";
            return result;
        }
        catch (Exception ex)
        {
            result.Message = "آزمایش پوشه ناموفق بود: " + ex.Message;
            return result;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(testDir)) Directory.Delete(testDir, true); } catch { /* ignore */ }
        }
    }

    public Task<Result<string>> ConnectAsync(string folder, string stationName) => Task.Run(() =>
    {
        try
        {
            if (DataLocation.IsSharedConfigured)
                return Result.Failure<string>("این سیستم الان به یک پوشهٔ مشترک وصل است. اول «قطع اتصال» را بزنید.");

            var test = TestFolder(folder);
            if (!test.Success) return Result.Failure<string>(test.Message);

            folder = folder.Trim();
            var dataDir = Path.Combine(folder, "Data");
            var sharedDb = Path.Combine(dataDir, "certdb.sqlite");
            var templatesDir = Path.Combine(folder, "Templates");
            var onboardingDir = Path.Combine(folder, "OnboardingFiles");
            var outputDir = Path.Combine(folder, "Output");
            string message;

            // تنظیمات مخصوص همین سیستم (مثل چاپگر) پیش از تغییر دیتابیس در فایل محلی نگه داشته می‌شوند.
            using (var local = SqliteConnectionFactory.Open(AppPaths.LocalDatabaseFile, wal: true))
            {
                foreach (var key in new[] { SettingKeys.DefaultPrinter, SettingKeys.NumberStampPosX, SettingKeys.NumberStampPosY })
                {
                    if (MachineSettings.TryGet(key, out _)) continue;
                    var v = local.ExecuteScalar<string?>("SELECT Value FROM Settings WHERE Key = @key;", new { key });
                    if (!string.IsNullOrEmpty(v)) MachineSettings.Set(key, v);
                }

                if (File.Exists(sharedDb))
                {
                    message = "این سیستم به داده‌های موجود در پوشهٔ مشترک وصل شد.\n" +
                              "داده‌های قبلی همین سیستم دست‌نخورده روی خودش باقی می‌ماند (با «قطع اتصال» دوباره قابل استفاده است).";
                }
                else
                {
                    // اولین سیستم: داده‌های همین سیستم به پوشهٔ مشترک منتقل می‌شوند.
                    Directory.CreateDirectory(dataDir);
                    Directory.CreateDirectory(templatesDir);
                    Directory.CreateDirectory(onboardingDir);
                    Directory.CreateDirectory(outputDir);

                    var tmp = sharedDb + ".tmp";
                    if (File.Exists(tmp)) File.Delete(tmp);
                    using (var dst = SqliteConnectionFactory.Open(tmp, wal: false))
                    {
                        local.BackupDatabase(dst);
                        dst.Execute("PRAGMA journal_mode = DELETE;");
                    }
                    SqliteConnection.ClearAllPools();
                    File.Move(tmp, sharedDb);

                    var localTemplates = local.ExecuteScalar<string?>("SELECT Value FROM Settings WHERE Key = @k;",
                        new { k = SettingKeys.TemplatesFolder });
                    var copiedTemplates = FileTree.CopyNewer(
                        !string.IsNullOrWhiteSpace(localTemplates) ? localTemplates! : AppPaths.DefaultTemplatesFolder, templatesDir);
                    var copiedOnboarding = FileTree.CopyNewer(AppPaths.LocalOnboardingFilesFolder, onboardingDir);
                    if (File.Exists(AppPaths.LocalManualNumbersExcelFile) && !File.Exists(Path.Combine(folder, "ManualNumbers.xlsx")))
                        File.Copy(AppPaths.LocalManualNumbersExcelFile, Path.Combine(folder, "ManualNumbers.xlsx"));

                    using (var sh = SqliteConnectionFactory.Open(sharedDb, wal: false, create: false))
                    {
                        var now = DateTime.UtcNow.ToString("o");
                        foreach (var (key, value) in new[]
                                 {
                                     (SettingKeys.TemplatesFolder, DataLocation.SharedToken + "\\Templates"),
                                     (SettingKeys.OutputFolder, DataLocation.SharedToken + "\\Output")
                                 })
                        {
                            sh.Execute(@"
INSERT INTO Settings (Key, Value, UpdatedAt) VALUES (@key, @value, @now)
ON CONFLICT(Key) DO UPDATE SET Value = @value, UpdatedAt = @now;", new { key, value, now });
                        }
                    }

                    message = "داده‌های این سیستم به پوشهٔ مشترک منتقل شد " +
                              $"({copiedTemplates} قالب و {copiedOnboarding} فایل پذیرش).\n" +
                              "حالا سیستم‌های دیگر را هم از همین بخش به همین پوشه وصل کنید.";
                }
            }

            // اسکیما هماهنگ و این سیستم ثبت شود
            EnsureSchema(sharedDb);
            using (var sh = SqliteConnectionFactory.Open(sharedDb, wal: false, create: false))
                RegisterStation(sh, string.IsNullOrWhiteSpace(stationName) ? null : stationName.Trim());

            var config = AppPaths.LoadConfig();
            config.SharedFolder = folder;
            AppPaths.SaveConfig(config);

            // کپی محلی برای حالت اضطراری از همین الان ساخته شود
            WithLock(TimeSpan.FromSeconds(30), () => { ReplicaManager.Refresh(force: true, _logger); return null; });

            _logger.Info($"این سیستم به پوشهٔ مشترک وصل شد: {folder} (سیستم {config.StationId:000})");
            return Result.Success(message + $"\n\nشمارهٔ این سیستم: {config.StationId:000}");
        }
        catch (Exception ex)
        {
            _logger.Error("اتصال به پوشهٔ مشترک ناموفق بود.", ex);
            return Result.Failure<string>($"اتصال به پوشهٔ مشترک ناموفق بود: {ex.Message}");
        }
    });

    public Task<Result<string>> DisconnectAsync() => Task.Run(() =>
    {
        try
        {
            if (!DataLocation.IsSharedConfigured)
                return Result.Failure<string>("این سیستم به پوشهٔ مشترک متصل نیست.");

            if (File.Exists(DataLocation.SessionFile))
                return Result.Failure<string>(
                    "هنوز کارهایی از حالت قطع شبکه منتظر انتقال به پوشهٔ مشترک‌اند. " +
                    "اول ارتباط را برقرار و «همگام‌سازی» را انجام دهید، سپس قطع اتصال کنید.");

            if (!Probe())
                return Result.Failure<string>("پوشهٔ مشترک در دسترس نیست؛ برای قطع اتصال، آخرین داده‌ها باید از آن کپی شوند.");

            // نسخهٔ ایمنی از دیتابیس محلی قبلی
            if (File.Exists(AppPaths.LocalDatabaseFile))
            {
                Directory.CreateDirectory(AppPaths.DefaultBackupFolder);
                File.Copy(AppPaths.LocalDatabaseFile,
                    Path.Combine(AppPaths.DefaultBackupFolder, $"before-disconnect-{DateTime.Now:yyyyMMdd-HHmmss}.sqlite"), true);
            }

            // آخرین داده‌های مشترک روی همین سیستم
            using (var src = SqliteConnectionFactory.Open(DataLocation.SharedDatabaseFile, wal: false, create: false))
            using (var dst = SqliteConnectionFactory.Open(AppPaths.LocalDatabaseFile, wal: true))
            {
                src.BackupDatabase(dst);
                dst.Execute("PRAGMA journal_mode = WAL;");

                var tplSource = src.ExecuteScalar<string?>("SELECT Value FROM Settings WHERE Key = @k;",
                    new { k = SettingKeys.TemplatesFolder });
                tplSource = DataLocation.Expand(tplSource);
                FileTree.CopyNewer(!string.IsNullOrWhiteSpace(tplSource) && Directory.Exists(tplSource) ? tplSource! : DataLocation.SharedTemplatesFolder,
                    AppPaths.DefaultTemplatesFolder);
                FileTree.CopyNewer(DataLocation.SharedOnboardingFolder, AppPaths.LocalOnboardingFilesFolder);

                var now = DateTime.UtcNow.ToString("o");
                foreach (var (key, value) in new[]
                         {
                             (SettingKeys.TemplatesFolder, AppPaths.DefaultTemplatesFolder),
                             (SettingKeys.OutputFolder, AppPaths.DefaultOutputFolder)
                         })
                {
                    dst.Execute("UPDATE Settings SET Value = @value, UpdatedAt = @now WHERE Key = @key;", new { key, value, now });
                }

                // بقیهٔ مسیرهایی که نسبت به پوشهٔ مشترک ذخیره شده‌اند (مثل لوگو یا پوشهٔ پشتیبان)
                // به مسیر کامل تبدیل می‌شوند تا پس از قطع اتصال هم معتبر بمانند.
                foreach (var (key, value) in dst.Query<(string Key, string Value)>(
                             "SELECT Key, Value FROM Settings WHERE Value LIKE @p;", new { p = DataLocation.SharedToken + "%" }).ToList())
                {
                    dst.Execute("UPDATE Settings SET Value = @v, UpdatedAt = @now WHERE Key = @key;",
                        new { v = DataLocation.Expand(value), now, key });
                }
            }

            var config = AppPaths.LoadConfig();
            var old = config.SharedFolder;
            config.SharedFolder = null;
            AppPaths.SaveConfig(config);

            _logger.Info($"اتصال این سیستم به پوشهٔ مشترک قطع شد: {old}");
            return Result.Success(
                "اتصال قطع شد و آخرین داده‌های پوشهٔ مشترک روی همین سیستم کپی شد. از این به بعد این سیستم مستقل کار می‌کند.");
        }
        catch (Exception ex)
        {
            _logger.Error("قطع اتصال از پوشهٔ مشترک ناموفق بود.", ex);
            return Result.Failure<string>($"قطع اتصال ناموفق بود: {ex.Message}");
        }
    });

    // ================================================================== فهرست سیستم‌ها

    public Task<IReadOnlyList<StationInfo>> GetStationsAsync() => Task.Run<IReadOnlyList<StationInfo>>(() =>
    {
        var list = new List<StationInfo>();
        if (!DataLocation.IsSharedConfigured) return list;

        try
        {
            var path = DataLocation.IsOffline ? DataLocation.ReplicaDatabaseFile : DataLocation.SharedDatabaseFile;
            using var db = SqliteConnectionFactory.Open(path, wal: false, readOnly: true);
            var rows = db.Query<(long Id, string? Name, string? MachineName, string? LastSeenUtc)>(
                "SELECT Id, Name, MachineName, LastSeenUtc FROM Stations ORDER BY Id;");

            foreach (var r in rows)
            {
                DateTime? seen = DateTime.TryParse(r.LastSeenUtc, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var d) ? d : null;
                list.Add(new StationInfo
                {
                    Id = (int)r.Id,
                    Name = string.IsNullOrWhiteSpace(r.Name) ? (r.MachineName ?? $"سیستم {r.Id}") : r.Name!,
                    MachineName = r.MachineName,
                    IsOnline = !DataLocation.IsOffline && seen is not null && DateTime.UtcNow - seen.Value < TimeSpan.FromMinutes(2),
                    LastSeenText = seen is null ? "—" : seen.Value.ToLocalTime().ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture),
                    IsThisStation = r.Id == DataLocation.StationId
                });
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"خواندن فهرست سیستم‌ها ناموفق بود: {ex.Message}");
        }

        return list;
    });

    public Task<Result> RenameStationAsync(string name) => Task.Run(() =>
    {
        if (string.IsNullOrWhiteSpace(name)) return Result.Failure("نام سیستم را وارد کنید.");
        if (DataLocation.Mode != DataMode.SharedOnline)
            return Result.Failure("تغییر نام سیستم فقط وقتی به پوشهٔ مشترک وصل هستید ممکن است.");

        try
        {
            using var db = OpenShared(DataLocation.SharedDatabaseFile);
            RegisterStation(db, name.Trim());
            PublishStatus();
            return Result.Success();
        }
        catch (Exception ex)
        {
            return Result.Failure("تغییر نام ناموفق بود: " + ex.Message);
        }
    });

    // ================================================================== کمکی

    private static SqliteConnection OpenShared(string path) => SqliteConnectionFactory.Open(path, wal: false, create: false);

    private void EnsureSharedSchema() => EnsureSchema(DataLocation.SharedDatabaseFile);

    private void EnsureSchema(string dbPath)
    {
        var init = new DbInitializer(new SqliteConnectionFactory(dbPath), _hasher, _logger).Initialize();
        if (init.IsFailure) throw new InvalidOperationException(init.Error);
    }

    private static string? WithLock(TimeSpan timeout, Func<string?> action)
    {
        string? result = null;
        var ok = DataLocation.WithReplicaLock(timeout, () => result = action());
        return ok ? result : "عملیات دیگری روی کپی محلی در حال انجام است؛ کمی بعد دوباره تلاش کنید.";
    }
}
