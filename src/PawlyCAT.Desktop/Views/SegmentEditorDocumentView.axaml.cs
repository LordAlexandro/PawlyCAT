using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PawlyCAT.Desktop.Controls;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Views;

public partial class SegmentEditorDocumentView : UserControl
{
    private ProjectWorkspaceViewModel? _subscribedWorkspace;

    public SegmentEditorDocumentView()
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
        if (DataContext is not SegmentEditorDocumentViewModel docVm)
        {
            return;
        }

        if (ReferenceEquals(_subscribedWorkspace, docVm.Workspace))
        {
            return;
        }

        DetachWorkspaceSubscription();
        _subscribedWorkspace = docVm.Workspace;
        _subscribedWorkspace.FocusSegmentRequested += OnFocusSegmentRequested;
        _subscribedWorkspace.TbHighlightInvalidated += OnTbHighlightInvalidated;
        _subscribedWorkspace.FindReplace.FocusSearchInputRequested += OnFocusSearchInputRequested;
    }

    private void DetachWorkspaceSubscription()
    {
        if (_subscribedWorkspace is null)
        {
            return;
        }

        _subscribedWorkspace.FocusSegmentRequested -= OnFocusSegmentRequested;
        _subscribedWorkspace.TbHighlightInvalidated -= OnTbHighlightInvalidated;
        _subscribedWorkspace.FindReplace.FocusSearchInputRequested -= OnFocusSearchInputRequested;
        _subscribedWorkspace = null;
    }

    private void OnFocusSegmentRequested(SegmentRowViewModel target)
        => SegmentsListBox.ScrollIntoView(target);

    private void OnFocusSearchInputRequested()
    {
        Dispatcher.UIThread.Post(() =>
        {
            FindSearchTextBox.Focus();
            FindSearchTextBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void OnFindSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not SegmentEditorDocumentViewModel docVm)
            return;

        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                docVm.Workspace.FindReplace.FindPrevious();
            else
                docVm.Workspace.FindReplace.FindNext();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            docVm.Workspace.FindReplace.Close();
        }
    }

    private void OnTbHighlightInvalidated()
    {
        if (_subscribedWorkspace is null)
        {
            return;
        }

        foreach (var sourceBlock in SegmentsListBox.GetVisualDescendants().OfType<TermHighlightedTextBlock>())
        {
            if (sourceBlock.DataContext is SegmentRowViewModel row)
            {
                _ = _subscribedWorkspace.EnsureSegmentTbMatchesAsync(row);
            }
        }
    }

    private void OnSourceTextBlockAttached(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is TermHighlightedTextBlock { DataContext: SegmentRowViewModel row }
            && DataContext is SegmentEditorDocumentViewModel docVm)
        {
            _ = docVm.Workspace.EnsureSegmentTbMatchesAsync(row);
        }
    }

    private void OnSourceTextBlockDataContextChanged(object? sender, EventArgs e)
    {
        if (sender is TermHighlightedTextBlock { DataContext: SegmentRowViewModel row }
            && DataContext is SegmentEditorDocumentViewModel docVm)
        {
            _ = docVm.Workspace.EnsureSegmentTbMatchesAsync(row);
        }
    }

    private void OnSourceTextBlockPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is TermHighlightedTextBlock { DataContext: SegmentRowViewModel row }
            && DataContext is SegmentEditorDocumentViewModel docVm)
        {
            docVm.Workspace.SelectedSegment = row;
        }
    }

    private void OnSourceTextBlockPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is TermHighlightedTextBlock { DataContext: SegmentRowViewModel row } sourceBlock
            && DataContext is SegmentEditorDocumentViewModel docVm)
        {
            docVm.Workspace.UpdateSelectedSourceSelection(row, sourceBlock.SelectedText);
        }
    }

    private void OnSourceTextBlockPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == SelectableTextBlock.SelectedTextProperty
            && sender is TermHighlightedTextBlock { DataContext: SegmentRowViewModel row } sourceBlock
            && DataContext is SegmentEditorDocumentViewModel docVm)
        {
            if (!string.IsNullOrEmpty(sourceBlock.SelectedText) || sourceBlock.IsFocused || sourceBlock.IsPointerOver)
            {
                docVm.Workspace.UpdateSelectedSourceSelection(row, sourceBlock.SelectedText);
            }
        }
    }

    private void OnSegmentRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: SegmentRowViewModel row }
            && DataContext is SegmentEditorDocumentViewModel docVm)
        {
            docVm.Workspace.RequestFocusInputEditor(row);
        }
    }

    private async void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not SegmentEditorDocumentViewModel docVm)
        {
            return;
        }

        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && docVm.Workspace.SelectedSegment is { } current)
        {
            e.Handled = true;
            docVm.Workspace.RequestFocusInputEditor(current);
            return;
        }

        if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control) && docVm.Workspace.SelectedSegment is { } confirmRow)
        {
            e.Handled = true;
            await confirmRow.ConfirmAndAdvanceAsync();
            return;
        }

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
        if (index is < 1 or > 5)
        {
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            await docVm.Workspace.TmMatches.ApplyShortcutAsync(index);
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            e.Handled = true;
            await docVm.Workspace.TbMatches.ApplyInsertShortcutAsync(index);
        }
    }
}
