using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Views;

public partial class CreateProjectDialog : UserControl
{
    private static readonly TimeSpan StepSlideDuration = TimeSpan.FromMilliseconds(180);

    private CreateProjectWizardViewModel? _boundViewModel;
    private int _lastStageIndex;
    private CancellationTokenSource? _stepAnimCts;

    public CreateProjectDialog()
    {
        InitializeComponent();

        AddHandler(DragDrop.DragEnterEvent, OnFileDragEnter);
        AddHandler(DragDrop.DragOverEvent, OnFileDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnFileDragLeave);
        AddHandler(DragDrop.DropEvent, OnFileDrop);

        KeyDown += OnDialogKeyDown;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_boundViewModel is not null)
            _boundViewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _boundViewModel = DataContext as CreateProjectWizardViewModel;
        if (_boundViewModel is not null)
        {
            _boundViewModel.PropertyChanged += OnViewModelPropertyChanged;
            if (_boundViewModel.IsOpen)
                InitializeOpenDialog(_boundViewModel);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_boundViewModel is null)
            return;

        if (string.Equals(e.PropertyName, nameof(CreateProjectWizardViewModel.IsOpen), StringComparison.Ordinal))
        {
            if (_boundViewModel.IsOpen)
            {
                InitializeOpenDialog(_boundViewModel);
            }
            else
            {
                CancelStepAnimation();
            }
        }
        else if (_boundViewModel.IsOpen &&
                 (string.Equals(e.PropertyName, nameof(CreateProjectWizardViewModel.CurrentStep), StringComparison.Ordinal) ||
                  string.Equals(e.PropertyName, nameof(CreateProjectWizardViewModel.AssetSubStep), StringComparison.Ordinal)))
        {
            var nextStage = GetStageIndex(_boundViewModel);
            if (nextStage != _lastStageIndex)
            {
                var direction = nextStage > _lastStageIndex ? 1.0 : -1.0;
                _lastStageIndex = nextStage;
                WizardContentScrollViewer.Offset = Vector.Zero;
                AnimateStepEntrance(GetStagePanel(nextStage), direction * 18.0);
            }
        }
        else if (string.Equals(e.PropertyName, nameof(CreateProjectWizardViewModel.IsLibraryPickerOpen), StringComparison.Ordinal) &&
                 _boundViewModel.IsLibraryPickerOpen)
        {
            Dispatcher.UIThread.Post(() => PickerSearchTextBox.Focus(), DispatcherPriority.Input);
        }
        else if (string.Equals(e.PropertyName, nameof(CreateProjectWizardViewModel.CreateDedicatedTm), StringComparison.Ordinal) &&
                 _boundViewModel.CreateDedicatedTm)
        {
            Dispatcher.UIThread.Post(() =>
            {
                DedicatedTmNameTextBox.Focus();
                DedicatedTmNameTextBox.SelectAll();
            }, DispatcherPriority.Input);
        }
        else if (string.Equals(e.PropertyName, nameof(CreateProjectWizardViewModel.CreateDedicatedTb), StringComparison.Ordinal) &&
                 _boundViewModel.CreateDedicatedTb)
        {
            Dispatcher.UIThread.Post(() =>
            {
                DedicatedTbNameTextBox.Focus();
                DedicatedTbNameTextBox.SelectAll();
            }, DispatcherPriority.Input);
        }
    }

    private void InitializeOpenDialog(CreateProjectWizardViewModel wizard)
    {
        _lastStageIndex = GetStageIndex(wizard);
        ResetAllStepPanels();
        WizardContentScrollViewer.Offset = Vector.Zero;
        Dispatcher.UIThread.Post(() =>
        {
            if (wizard.IsOpen && wizard.IsStep1 && IsEffectivelyVisible)
                ProjectNameTextBox.Focus();
        }, DispatcherPriority.Input);
    }

    private static int GetStageIndex(CreateProjectWizardViewModel vm) => vm.CurrentStep switch
    {
        1 => 0,
        2 => vm.AssetSubStep == 2 ? 2 : 1,
        _ => 3
    };

    private Control GetStagePanel(int stageIndex) => stageIndex switch
    {
        0 => Step1Panel,
        1 => Step2TmPanel,
        2 => Step2TbPanel,
        _ => Step3Panel
    };

    private void CancelStepAnimation()
    {
        _stepAnimCts?.Cancel();
        _stepAnimCts?.Dispose();
        _stepAnimCts = null;
    }

    private void ResetAllStepPanels()
    {
        CancelStepAnimation();
        ResetPanelTransform(Step1Panel);
        ResetPanelTransform(Step2TmPanel);
        ResetPanelTransform(Step2TbPanel);
        ResetPanelTransform(Step3Panel);
    }

    private static void ResetPanelTransform(Control panel)
    {
        panel.Transitions = null;
        panel.Opacity = 1.0;
        if (panel.RenderTransform is TranslateTransform tt)
        {
            tt.Transitions = null;
            tt.X = 0.0;
        }
    }

    private void AnimateStepEntrance(Control panel, double startOffsetX)
    {
        ResetAllStepPanels();

        var cts = new CancellationTokenSource();
        _stepAnimCts = cts;
        var token = cts.Token;

        var transform = panel.RenderTransform as TranslateTransform;
        if (transform is null)
        {
            transform = new TranslateTransform();
            panel.RenderTransform = transform;
        }

        panel.Transitions = null;
        transform.Transitions = null;
        panel.Opacity = 0.0;
        transform.X = startOffsetX;

        Dispatcher.UIThread.Post(() =>
        {
            if (token.IsCancellationRequested)
            {
                ResetPanelTransform(panel);
                return;
            }

            var ease = new CubicEaseOut();
            panel.Transitions = new Transitions
            {
                new DoubleTransition
                {
                    Property = OpacityProperty,
                    Duration = StepSlideDuration,
                    Easing = ease
                }
            };
            transform.Transitions = new Transitions
            {
                new DoubleTransition
                {
                    Property = TranslateTransform.XProperty,
                    Duration = StepSlideDuration,
                    Easing = ease
                }
            };

            panel.Opacity = 1.0;
            transform.X = 0.0;
        }, DispatcherPriority.Render);
    }

    private void OnBackdropPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, ModalBackdrop) &&
            _boundViewModel is { IsCreating: false, IsLibraryPickerOpen: false })
        {
            _boundViewModel.CloseCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnPickerBackdropPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, PickerBackdrop) &&
            _boundViewModel is { IsLibraryPickerOpen: true })
        {
            _boundViewModel.CloseLibraryPickerCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnDropZonePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_boundViewModel is not { IsStep1: true, IsCreating: false })
            return;

        if (!e.GetCurrentPoint(FileDropZone).Properties.IsLeftButtonPressed)
            return;

        if (e.Source is Visual source && source.FindAncestorOfType<Button>(true) is not null)
            return;

        _boundViewModel.PickFilesCommand.Execute(null);
        e.Handled = true;
    }

    private void OnPickerRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_boundViewModel is not { IsLibraryPickerOpen: true })
            return;

        if (sender is not Border { DataContext: LibraryPickerItemViewModel item } || !item.CanSelect)
            return;

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        // Let native CheckBox handle its own click without double-toggling.
        if (e.Source is Visual source && source.FindAncestorOfType<CheckBox>(true) is not null)
            return;

        if (e.ClickCount >= 2)
        {
            item.IsSelected = true;
            _boundViewModel.ConfirmLibraryPickerCommand.Execute(null);
            e.Handled = true;
            return;
        }

        item.IsSelected = !item.IsSelected;
        e.Handled = true;
    }

    private void OnDialogKeyDown(object? sender, KeyEventArgs e)
    {
        if (_boundViewModel is not { IsOpen: true })
            return;

        if (e.Key == Key.Escape)
        {
            if (_boundViewModel.IsLibraryPickerOpen)
            {
                _boundViewModel.CloseLibraryPickerCommand.Execute(null);
                e.Handled = true;
                return;
            }

            if (!_boundViewModel.IsCreating)
            {
                _boundViewModel.CloseCommand.Execute(null);
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.Enter &&
            _boundViewModel.IsLibraryPickerOpen &&
            _boundViewModel.CanConfirmLibraryPicker)
        {
            _boundViewModel.ConfirmLibraryPickerCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnProjectNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter &&
            _boundViewModel is { IsStep1: true, IsCreating: false })
        {
            _boundViewModel.GoNextCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnFileDragEnter(object? sender, DragEventArgs e)
    {
        if (_boundViewModel is not { IsStep1: true, IsCreating: false, IsLibraryPickerOpen: false })
            return;

        if (HasFiles(e))
        {
            _boundViewModel.IsDragOver = true;
            e.DragEffects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void OnFileDragOver(object? sender, DragEventArgs e)
    {
        if (_boundViewModel is not { IsStep1: true, IsCreating: false, IsLibraryPickerOpen: false })
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        if (HasFiles(e))
        {
            _boundViewModel.IsDragOver = true;
            e.DragEffects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
        }
    }

    private void OnFileDragLeave(object? sender, DragEventArgs e)
    {
        if (_boundViewModel is not null)
            _boundViewModel.IsDragOver = false;
    }

    private void OnFileDrop(object? sender, DragEventArgs e)
    {
        if (_boundViewModel is null)
            return;

        _boundViewModel.IsDragOver = false;
        if (!_boundViewModel.IsStep1 || _boundViewModel.IsCreating || _boundViewModel.IsLibraryPickerOpen)
            return;

        var files = e.DataTransfer.TryGetFiles();
        if (files is null)
            return;

        var localPaths = files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .ToList();

        if (localPaths.Count > 0)
        {
            _boundViewModel.AddPaths(localPaths);
            e.Handled = true;
        }
    }

    private static bool HasFiles(DragEventArgs e) => e.DataTransfer.Contains(DataFormat.File);
}
