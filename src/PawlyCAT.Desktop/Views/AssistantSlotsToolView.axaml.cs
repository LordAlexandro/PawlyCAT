using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Views;

public partial class AssistantSlotsToolView : UserControl
{
    private AgentSlotToolViewModel? _boundViewModel;
    private bool _scrollPending;

    public AssistantSlotsToolView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        PropertyChanged += OnControlPropertyChanged;
        PromptInputBox.AddHandler(KeyDownEvent, OnPromptInputKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void OnControlPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if ((e.Property == IsVisibleProperty || e.Property == BoundsProperty) &&
            IsEffectivelyVisible &&
            _boundViewModel?.HasOutput == true)
        {
            if (e.Property == IsVisibleProperty)
                ScheduleScrollToBottom();
        }
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_boundViewModel is not null)
        {
            _boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _boundViewModel.ScrollToBottomRequested -= OnScrollToBottomRequested;
        }

        _boundViewModel = DataContext as AgentSlotToolViewModel;
        if (_boundViewModel is not null)
        {
            _boundViewModel.PropertyChanged += OnViewModelPropertyChanged;
            _boundViewModel.ScrollToBottomRequested += OnScrollToBottomRequested;
            if (_boundViewModel.HasOutput)
                ScheduleScrollToBottom();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AgentSlotToolViewModel.StreamingOutput))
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

    private void OnPromptInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Return))
            return;

        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            return;

        if (e.KeyModifiers != KeyModifiers.None && !e.KeyModifiers.HasFlag(KeyModifiers.Control))
            return;

        if (_boundViewModel?.SendPromptCommand.CanExecute(null) == true)
        {
            e.Handled = true;
            _boundViewModel.SendPromptCommand.Execute(null);
        }
    }
}
