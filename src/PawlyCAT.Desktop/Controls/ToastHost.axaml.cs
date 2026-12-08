using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using PawlyCAT.Desktop.Services;

namespace PawlyCAT.Desktop.Controls;

public partial class ToastHost : UserControl
{
    public ObservableCollection<ToastItemViewModel> Toasts => AppToastService.Instance.Toasts;

    public ToastHost()
    {
        InitializeComponent();
    }

    private void OnToastPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Border { DataContext: ToastItemViewModel item })
            item.CancelAutoDismiss();
    }
}
