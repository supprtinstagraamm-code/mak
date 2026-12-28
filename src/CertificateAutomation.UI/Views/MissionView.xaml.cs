using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CertificateAutomation.UI.ViewModels;

namespace CertificateAutomation.UI.Views;

public partial class MissionView : UserControl
{
    public MissionView()
    {
        InitializeComponent();

        // پلاک: با پر شدن هر بخش، مکان‌نما خودکار به بخش بعد می‌رود.
        PlateFrame.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, e) =>
        {
            if (e.OriginalSource is TextBox tb && tb.IsKeyboardFocusWithin && tb.MaxLength > 0 && tb.Text.Length >= tb.MaxLength)
                tb.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        }));
        PlateFrame.AddHandler(GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) =>
        {
            if (e.NewFocus is TextBox tb) tb.SelectAll();
        }), true);
    }

    private void HistoryGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is MissionViewModel vm && vm.SelectedHistory is not null)
            vm.OpenHistoryDocCommand.Execute(vm.SelectedHistory);
    }
}
