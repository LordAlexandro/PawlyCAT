using Avalonia.Controls;
using Avalonia.Input;

namespace PawlyCAT.Desktop.Views;

public partial class TmManagerView : UserControl
{
    public TmManagerView() => InitializeComponent();

    private void OnLibraryCardDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is PawlyCAT.Desktop.ViewModels.TmManagerViewModel vm
            && sender is Control { DataContext: PawlyCAT.Desktop.ViewModels.TmLibraryViewModel library }
            && vm.EnterLibraryCommand.CanExecute(library))
        {
            _ = vm.EnterLibraryCommand.ExecuteAsync(library);
        }
    }
}
