using Avalonia.Controls;
using Avalonia.Input;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Views;

public partial class FormatPreferencesModalView : UserControl
{
    public FormatPreferencesModalView()
    {
        InitializeComponent();
    }

    private void OnBackdropPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is FormatPreferenceModalViewModel vm && vm.IsOpen)
        {
            vm.Cancel();
            e.Handled = true;
        }
    }
}
