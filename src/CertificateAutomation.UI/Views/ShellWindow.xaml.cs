using System.Windows;
using CertificateAutomation.UI.ViewModels;

namespace CertificateAutomation.UI.Views;

/// <summary>پنجره اصلی برنامه. تمام منطق در ShellViewModel است.</summary>
public partial class ShellWindow : Window
{
    private readonly ShellViewModel _viewModel;

    /// <summary>
    /// اگر false باشد (پیش‌فرض)، زدن ضربدر پنجره را می‌بندد نه برنامه را — پنجره مخفی و
    /// برنامه در سینی سیستم باقی می‌ماند تا یادآورها همچنان بررسی شوند. برای خروج واقعی
    /// (از دکمهٔ «خروج» یا منوی سینی)، این مقدار پیش از فراخوانی Close/Shutdown، true می‌شود.
    /// </summary>
    public bool AllowClose { get; set; }

    public ShellWindow(ShellViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        // دکمهٔ «خروج» در نوار بالا، از طریق این callback واقعاً برنامه را می‌بندد.
        _viewModel.RequestExit = () =>
        {
            AllowClose = true;
            Close();
        };

        // نوار عنوان سفارشی: وقتی پنجره Maximize است، باید حاشیهٔ تغییر اندازه را جبران کنیم
        // وگرنه محتوا چند پیکسل از لبهٔ صفحه بیرون می‌زند.
        StateChanged += (_, _) => UpdateWindowStateVisuals();
        UpdateWindowStateVisuals();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>بستن پنجره؛ رفتار سینی سیستم (مخفی‌شدن به‌جای بسته‌شدن) توسط TrayNotificationService اعمال می‌شود.</summary>
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void UpdateWindowStateVisuals()
    {
        var maximized = WindowState == WindowState.Maximized;

        MaxIcon.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        RestoreIcon.Visibility = maximized ? Visibility.Visible : Visibility.Collapsed;

        RootGrid.Margin = maximized
            ? new Thickness(
                SystemParameters.WindowResizeBorderThickness.Left,
                SystemParameters.WindowResizeBorderThickness.Top,
                SystemParameters.WindowResizeBorderThickness.Right,
                SystemParameters.WindowResizeBorderThickness.Bottom)
            : new Thickness(0);
    }
}
