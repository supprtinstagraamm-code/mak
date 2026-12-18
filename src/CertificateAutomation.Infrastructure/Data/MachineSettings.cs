using System.Text.Json;
using CertificateAutomation.Application.Abstractions;

namespace CertificateAutomation.Infrastructure.Data;

/// <summary>
/// تنظیماتی که مخصوص «همین سیستم» هستند و نباید بین سیستم‌های متصل به پوشهٔ مشترک
/// یکسان شوند (مثلاً هر سیستم چاپگر خودش را دارد). در فایل machine-settings.json کنار
/// داده‌های محلی برنامه نگه‌داری می‌شوند.
/// </summary>
public static class MachineSettings
{
    private static readonly object Sync = new();

    private static readonly HashSet<string> Keys = new(StringComparer.Ordinal)
    {
        SettingKeys.DefaultPrinter,
        SettingKeys.NumberStampPosX,
        SettingKeys.NumberStampPosY,
        // مسیر الگوی اکسل ماهانهٔ آشپزخانه روی همین سیستم
        "Kitchen.ExcelTemplate"
    };

    public static bool IsMachineKey(string key) => Keys.Contains(key);

    public static bool TryGet(string key, out string value)
    {
        lock (Sync)
        {
            var map = Load();
            if (map.TryGetValue(key, out var v) && v is not null)
            {
                value = v;
                return true;
            }
        }

        value = string.Empty;
        return false;
    }

    public static void Set(string key, string value)
    {
        lock (Sync)
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    var map = Load();
                    map[key] = value;
                    Directory.CreateDirectory(AppPaths.Root);
                    var tmp = AppPaths.MachineSettingsFile + "." + Environment.ProcessId + ".tmp";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true }));
                    if (File.Exists(AppPaths.MachineSettingsFile)) File.Replace(tmp, AppPaths.MachineSettingsFile, null);
                    else File.Move(tmp, AppPaths.MachineSettingsFile);
                    return;
                }
                catch (IOException)
                {
                    // برنامهٔ دیگر (مثلاً ابزار شناور) هم‌زمان در حال نوشتن است؛ کمی صبر و تلاش دوباره.
                    Thread.Sleep(60);
                }
            }
        }
    }

    private static Dictionary<string, string?> Load()
    {
        try
        {
            if (File.Exists(AppPaths.MachineSettingsFile))
                return JsonSerializer.Deserialize<Dictionary<string, string?>>(File.ReadAllText(AppPaths.MachineSettingsFile))
                       ?? new Dictionary<string, string?>(StringComparer.Ordinal);
        }
        catch
        {
            // فایل خراب یا در حال نوشتن: مقدار پیش‌فرض.
        }

        return new Dictionary<string, string?>(StringComparer.Ordinal);
    }
}
