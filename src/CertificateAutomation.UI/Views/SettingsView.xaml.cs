using System.Windows.Controls;
using CertificateAutomation.Application.Abstractions;
using CertificateAutomation.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace CertificateAutomation.UI.Views;

/// <summary>نمای تنظیمات. دیالوگ ورود را به ViewModel تزریق می‌کند.</summary>
public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel dvm && dvm.ShowActivityLog is null)
        {
            dvm.ShowActivityLog = async () =>
            {
                var logVm = App.Services?.GetService<ActivityLogViewModel>();
                if (logVm is null) return;

                var window = new System.Windows.Window
                {
                    Title = "لاگ فعالیت‌ها",
                    Width = 1000,
                    Height = 700,
                    WindowStartupLocation = System.Windows.WindowStartupLocation.CenterOwner,
                    Owner = System.Windows.Window.GetWindow(this),
                    FlowDirection = System.Windows.FlowDirection.RightToLeft,
                    FontFamily = (System.Windows.Media.FontFamily)System.Windows.Application.Current.FindResource("AppFont"),
                    Background = (System.Windows.Media.Brush)System.Windows.Application.Current.FindResource("WindowBackground"),
                    Content = new System.Windows.Controls.Border
                    {
                        Padding = new System.Windows.Thickness(20),
                        Child = new ActivityLogView { DataContext = logVm }
                    }
                };
                window.Loaded += async (_, _) => await logVm.OnNavigatedToAsync();
                window.ShowDialog();
                await System.Threading.Tasks.Task.CompletedTask;
            };
        }

        if (DataContext is SettingsViewModel evm && evm.ShowDeveloperDialog is null)
        {
            evm.ShowDeveloperDialog = current =>
            {
                var dialog = new DeveloperDialog(current) { Owner = System.Windows.Window.GetWindow(this) };
                return dialog.ShowDialog() == true ? dialog.Names : null;
            };
        }

        if (DataContext is SettingsViewModel vm && vm.ShowLoginDialog is null)
        {
            // تابع نمایش دیالوگ ورود را فراهم می‌کنیم (View مسئول پنجره است، نه ViewModel).
            vm.ShowLoginDialog = () =>
            {
                var session = App.Services?.GetService<IUserSession>();
                if (session is null) return false;
                var dialog = new LoginDialog(session) { Owner = System.Windows.Window.GetWindow(this) };
                return dialog.ShowDialog() == true;
            };
        }
    }
}
