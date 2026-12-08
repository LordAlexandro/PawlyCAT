using Avalonia.Controls;
using Avalonia.Input;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Views;

public partial class HomeView : UserControl
{
    public HomeView()
    {
        InitializeComponent();
    }

    private void OnProjectRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: ProjectCardViewModel card }
            && card.OpenCommand.CanExecute(card))
        {
            card.OpenCommand.Execute(card);
        }
    }
}
