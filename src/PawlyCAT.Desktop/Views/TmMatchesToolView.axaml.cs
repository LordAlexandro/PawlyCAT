using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace PawlyCAT.Desktop.Views;

public partial class TmMatchesToolView : UserControl
{
    public TmMatchesToolView() => InitializeComponent();

    private void OnMatchDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not PawlyCAT.Desktop.ViewModels.TmMatchesDockableViewModel dockable
            || sender is not Control { DataContext: PawlyCAT.Desktop.ViewModels.TmMatchViewModel match })
        {
            return;
        }

        if (dockable.Workspace.TmMatches.ApplyMatchCommand.CanExecute(match))
        {
            _ = dockable.Workspace.TmMatches.ApplyMatchCommand.ExecuteAsync(match);
        }
    }
}
