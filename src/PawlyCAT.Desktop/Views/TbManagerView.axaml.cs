using Avalonia.Controls;
using Avalonia.Input;

namespace PawlyCAT.Desktop.Views;

public partial class TbManagerView : UserControl
{
    public TbManagerView() => InitializeComponent();

    private void OnLibraryCardDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is PawlyCAT.Desktop.ViewModels.TbManagerViewModel vm
            && sender is Control { DataContext: PawlyCAT.Desktop.ViewModels.TbLibraryViewModel library }
            && vm.EnterLibraryCommand.CanExecute(library))
        {
            _ = vm.EnterLibraryCommand.ExecuteAsync(library);
        }
    }
}
