using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace CertificateAutomation.UI.Views;

public partial class KitchenView : UserControl
{
    public KitchenView()
    {
        InitializeComponent();

        // ورود سریع آمار: با رفتن به هر خانه، عددش انتخاب می‌شود و Enter مثل Tab به خانهٔ بعد می‌رود.
        RowsList.AddHandler(GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) =>
        {
            if (e.NewFocus is TextBox tb) tb.SelectAll();
        }), true);

        RowsList.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.OriginalSource is not TextBox tb) return;
            tb.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            e.Handled = true;
        };

        // Enter در خانهٔ تاریخ: همان لحظه آن روز باز شود.
        DateBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            DateBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            DateBox.SelectAll();
            e.Handled = true;
        };

        // کلیک موس روی خانه‌ای که فوکوس ندارد هم کل عدد را انتخاب کند.
        RowsList.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && FindTextBox(d) is { IsKeyboardFocusWithin: false } tb)
            {
                tb.Focus();
                e.Handled = true;
            }
        }), true);
    }

    private static TextBox? FindTextBox(DependencyObject? d)
    {
        while (d is not null && d is not TextBox)
            d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        return d as TextBox;
    }
}
