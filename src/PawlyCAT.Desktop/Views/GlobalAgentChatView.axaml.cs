using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Views;

public partial class GlobalAgentChatView : UserControl
{
    private GlobalAgentChatViewModel? _viewModel;
    private bool _scrollPending;

    public GlobalAgentChatView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        PromptInputBox.AddHandler(KeyDownEvent, OnPromptKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnViewKeyDown, RoutingStrategies.Bubble);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.ScrollToBottomRequested -= OnScrollToBottomRequested;
        }

        _viewModel = DataContext as GlobalAgentChatViewModel;
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.ScrollToBottomRequested += OnScrollToBottomRequested;
            if (_viewModel.HasOutput)
                ScheduleScrollToBottom();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GlobalAgentChatViewModel.StreamingOutput))
            ScheduleScrollToBottom();
    }

    private void OnScrollToBottomRequested(object? sender, EventArgs e) =>
        ScheduleScrollToBottom();

    private void ScheduleScrollToBottom()
    {
        if (_scrollPending)
            return;

        _scrollPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _scrollPending = false;
            OutputScrollViewer.UpdateLayout();
            OutputScrollViewer.ScrollToEnd();
        }, DispatcherPriority.Background);
    }

    private void OnModalBackdropPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_viewModel?.IsModelConfigOpen != true)
            return;

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        e.Handled = true;
        _viewModel.CloseModelConfig();
    }

    private void OnViewKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _viewModel?.IsModelConfigOpen != true)
            return;

        e.Handled = true;
        _viewModel.CloseModelConfig();
    }

    private void OnPromptKeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel?.IsModelConfigOpen == true)
            return;
        if (e.Key is not (Key.Enter or Key.Return) || e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            return;
        if (e.KeyModifiers != KeyModifiers.None && e.KeyModifiers != KeyModifiers.Control)
            return;
        if (_viewModel?.SendPromptCommand.CanExecute(null) == true)
        {
            e.Handled = true;
            _viewModel.SendPromptCommand.Execute(null);
        }
    }
}
