using Avalonia.Controls;
using Avalonia.Input;

namespace PawlyCAT.Desktop.Views;

public partial class TbMatchesToolView : UserControl
{
    public TbMatchesToolView() => InitializeComponent();

    private void OnMatchDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not PawlyCAT.Desktop.ViewModels.TbMatchesDockableViewModel dockable
            || sender is not Control { DataContext: PawlyCAT.Desktop.ViewModels.TbMatchViewModel match }
            || match.IsEditing)
        {
            return;
        }

        if (dockable.Workspace.TbMatches.InsertTermCommand.CanExecute(match))
        {
            _ = dockable.Workspace.TbMatches.InsertTermCommand.ExecuteAsync(match);
        }
    }
}
