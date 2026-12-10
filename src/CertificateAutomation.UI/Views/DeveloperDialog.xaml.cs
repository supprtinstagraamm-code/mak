using System;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Input;

namespace CertificateAutomation.UI.Views;

/// <summary>
/// ویرایش نام توسعه‌دهندگان؛ فقط با رمز توسعه‌دهنده. فقط هش رمز در کد نگه‌داری می‌شود.
/// </summary>
public partial class DeveloperDialog : Window
{
    // SHA-256 رمز توسعه‌دهنده.
    private const string PasswordSha256 = "9aed74a7a926fb952e8874ed0f9a744c12c5a91687e8f3e630934bd40a2d5045";

    public string Names { get; private set; }

    public DeveloperDialog(string currentNames)
    {
        InitializeComponent();
        Names = currentNames ?? string.Empty;
        NamesBox.Text = Names;
        Loaded += (_, _) => PasswordBox.Focus();
    }

    private static string Hash(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private void PasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Check_Click(sender, e);
    }

    private void Check_Click(object sender, RoutedEventArgs e)
    {
        if (Hash(PasswordBox.Password) == PasswordSha256)
        {
            PasswordPanel.Visibility = Visibility.Collapsed;
            EditPanel.Visibility = Visibility.Visible;
            NamesBox.Focus();
        }
        else
        {
            ErrorText.Visibility = Visibility.Visible;
            PasswordBox.Clear();
            PasswordBox.Focus();
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        Names = NamesBox.Text.Trim();
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
