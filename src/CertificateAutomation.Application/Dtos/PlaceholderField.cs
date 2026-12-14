using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace CertificateAutomation.Application.Dtos;

/// <summary>
/// یک فیلد قابل‌نمایش در پیش‌نمایش نامه. INotifyPropertyChanged دارد تا وقتی مقدار از کد
/// عوض می‌شود (مثلاً شمارهٔ نامه با دکمهٔ + یا −)، جدول پیش‌نمایش هم بلافاصله به‌روز شود.
/// </summary>
public class PlaceholderField : INotifyPropertyChanged
{
    private string? _value;

    public string Key { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;

    public string? Value
    {
        get => _value;
        set
        {
            if (_value == value) return;
            _value = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsMissing));
        }
    }

    /// <summary>منبع مقدار: سیستمی، اطلاعات فرد، ستون اضافی یا ورودی دستی.</summary>
    public string Source { get; set; } = string.Empty;

    public bool IsRequired { get; set; } = true;
    public bool IsMissing => IsRequired && string.IsNullOrWhiteSpace(Value);

    /// <summary>
    /// فیلدهای سیستمی (شمارهٔ نامه، تاریخ، ساعت) را خود برنامه هنگام صدور تعیین می‌کند
    /// و ویرایش دستی آن‌ها در پیش‌نمایش اثری ندارد؛ برای همین فقط‌خواندنی نمایش داده می‌شوند.
    /// </summary>
    public bool IsSystem { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
