using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using PawlyCAT.Desktop.Localization;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Views;

public partial class SegmentInputToolView : UserControl
{
    private ProjectWorkspaceViewModel? _subscribedWorkspace;

    public SegmentInputToolView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
        => AttachWorkspaceSubscription();

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
        => DetachWorkspaceSubscription();

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        DetachWorkspaceSubscription();
        AttachWorkspaceSubscription();
    }

    private void AttachWorkspaceSubscription()
    {
        if (DataContext is not SegmentInputDockableViewModel dockable)
        {
            return;
        }

        if (ReferenceEquals(_subscribedWorkspace, dockable.Workspace))
        {
            return;
        }

        DetachWorkspaceSubscription();
        _subscribedWorkspace = dockable.Workspace;
        _subscribedWorkspace.FocusInputRequested += OnFocusInputRequested;
        _subscribedWorkspace.TargetTextInserted += OnTargetTextInserted;
    }

    private void DetachWorkspaceSubscription()
    {
        if (_subscribedWorkspace is null)
        {
            return;
        }

        _subscribedWorkspace.FocusInputRequested -= OnFocusInputRequested;
        _subscribedWorkspace.TargetTextInserted -= OnTargetTextInserted;
        _subscribedWorkspace = null;
    }

    private void OnFocusInputRequested(SegmentRowViewModel target)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var len = target.EditorTargetText.Length;
            var caret = Math.Clamp(target.TargetCaretIndex ?? len, 0, len);
            RestoreEditorFocus(target, caret);
        }, DispatcherPriority.Loaded);
    }

    private void OnTargetTextInserted(SegmentRowViewModel target, int caretIndex)
    {
        if (!ReferenceEquals(_subscribedWorkspace?.SelectedSegment, target))
        {
            return;
        }

        Dispatcher.UIThread.Post(() => RestoreEditorFocus(target, caretIndex), DispatcherPriority.Loaded);
    }

    private void RestoreEditorFocus(SegmentRowViewModel row, int caret)
    {
        var clamped = Math.Clamp(caret, 0, row.EditorTargetText.Length);
        row.TargetCaretIndex = clamped;
        TargetTextBox.Focus();
        TargetTextBox.SelectionStart = clamped;
        TargetTextBox.SelectionEnd = clamped;
        TargetTextBox.CaretIndex = clamped;
    }

    private void OnTargetTextBoxPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (DataContext is not SegmentInputDockableViewModel dockable
            || dockable.Workspace.SelectedSegment is not { } row)
        {
            return;
        }

        if (e.Property == TextBox.CaretIndexProperty && TargetTextBox.IsFocused)
        {
            row.TargetCaretIndex = TargetTextBox.CaretIndex;
        }
        else if (e.Property == TextBox.TextProperty && TargetTextBox.IsFocused && !row.HasHiddenMappingConflict && row.NeedsPersistence)
        {
            dockable.Workspace.ScheduleAutoSave(row);
        }
    }

    private async void OnTargetTextBoxLostFocus(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SegmentInputDockableViewModel dockable
            && dockable.Workspace.SelectedSegment is { } row)
        {
            await row.CommitEditAsync();
        }
    }

    private async void OnTargetTextBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled
            || DataContext is not SegmentInputDockableViewModel dockable
            || dockable.Workspace.SelectedSegment is not { } row)
        {
            return;
        }

        if (e.Key != Key.Enter)
        {
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            await row.ConfirmAndAdvanceAsync();
            return;
        }

        if (e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            await row.CommitEditAsync();
        }
    }

    private async void OnPanelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is < Key.NumPad0 or > Key.NumPad9 && e.Key is < Key.D0 or > Key.D9)
        {
            return;
        }

        var index = e.Key switch
        {
            >= Key.D1 and <= Key.D5 => e.Key - Key.D0,
            >= Key.NumPad1 and <= Key.NumPad5 => e.Key - Key.NumPad0,
            _ => 0
        };

        if (index is < 1 or > 5 || DataContext is not SegmentInputDockableViewModel dockable)
        {
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            await dockable.Workspace.TmMatches.ApplyShortcutAsync(index);
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            e.Handled = true;
            await dockable.Workspace.TbMatches.ApplyInsertShortcutAsync(index);
        }
    }

    private void OnInsertTagClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: string tag }
            || DataContext is not SegmentInputDockableViewModel dockable
            || dockable.Workspace.SelectedSegment is not { } row)
        {
            return;
        }

        var index = Math.Clamp(row.TargetCaretIndex ?? row.TargetText.Length, 0, row.TargetText.Length);
        row.TargetText = row.TargetText.Insert(index, tag);
        dockable.Workspace.ScheduleAutoSave(row);
        RestoreEditorFocus(row, index + tag.Length);
    }

    private void OnFillSourceClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SegmentInputDockableViewModel dockable
            || dockable.Workspace.SelectedSegment is not { } row)
        {
            return;
        }

        row.TargetText = SegmentRowViewModel.NormalizeSingleLine(row.SourceText);
        dockable.Workspace.ScheduleAutoSave(row);
        RestoreEditorFocus(row, row.EditorTargetText.Length);
    }

    private async void OnCopySourceClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SegmentInputDockableViewModel dockable
            || dockable.Workspace.SelectedSegment is not { } row)
        {
            return;
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(row.VisibleSourceText);
            dockable.Workspace.NotifyStatus(Loc.F("Loc.Editor.CopiedSourceStatusFormat", row.Seq));
        }
    }

    private void OnSourceTextBlockPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (DataContext is SegmentInputDockableViewModel dockable
            && dockable.Workspace.SelectedSegment is { } row)
        {
            dockable.Workspace.UpdateSelectedSourceSelection(row, DetailSourceTextBlock.SelectedText);
        }
    }

    private void OnSourceTextBlockPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == SelectableTextBlock.SelectedTextProperty
            && DataContext is SegmentInputDockableViewModel dockable
            && dockable.Workspace.SelectedSegment is { } row)
        {
            if (!string.IsNullOrEmpty(DetailSourceTextBlock.SelectedText)
                || DetailSourceTextBlock.IsFocused
                || DetailSourceTextBlock.IsPointerOver)
            {
                dockable.Workspace.UpdateSelectedSourceSelection(row, DetailSourceTextBlock.SelectedText);
            }
        }
    }
}
