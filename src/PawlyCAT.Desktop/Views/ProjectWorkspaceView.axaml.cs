using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Dock.Avalonia.Controls;
using Dock.Model.Core;
using PawlyCAT.Desktop.ViewModels;

namespace PawlyCAT.Desktop.Views;

public partial class ProjectWorkspaceView : UserControl
{
    private IDockable? _dragCandidate;
    private IDockable? _dragSourceOwner;
    private DocumentTabStrip? _dragSourceStrip;
    private Point _dragStartPoint;
    private bool _wasDraggingDock;

    public ProjectWorkspaceView()
    {
        InitializeComponent();
        AttachFloatOnOutsideRelease();
        AttachWorkspaceShortcuts();
    }

    private void AttachWorkspaceShortcuts()
    {
        AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (DataContext is not ProjectWorkspaceViewModel vm || !vm.HasSelectedDocument)
                return;

            var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            if (ctrl && e.Key == Key.F)
            {
                e.Handled = true;
                vm.FindReplace.OpenFind();
                return;
            }

            if (ctrl && e.Key == Key.H)
            {
                e.Handled = true;
                vm.FindReplace.OpenReplace();
                return;
            }

            if (e.Key == Key.F3 && vm.FindReplace.IsOpen)
            {
                e.Handled = true;
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
                    vm.FindReplace.FindPrevious();
                else
                    vm.FindReplace.FindNext();
                return;
            }

            if (e.Key == Key.Escape && vm.FindReplace.IsOpen)
            {
                e.Handled = true;
                vm.FindReplace.Close();
            }
        }, RoutingStrategies.Tunnel);
    }

    private void AttachFloatOnOutsideRelease()
    {
        WorkspaceDockControl.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            _dragCandidate = null;
            _dragSourceOwner = null;
            _dragSourceStrip = null;
            _wasDraggingDock = false;

            if (!e.GetCurrentPoint(WorkspaceDockControl).Properties.IsLeftButtonPressed)
                return;
            if (e.Source is not Visual source)
                return;
            if (source.FindAncestorOfType<Button>(true) is not null ||
                source.FindAncestorOfType<RepeatButton>(true) is not null)
                return;

            var tabItem = source.FindAncestorOfType<DocumentTabStripItem>(true);
            var tabStrip = tabItem?.FindAncestorOfType<DocumentTabStrip>(true);
            if (tabItem?.DataContext is IDockable dockable && dockable.CanFloat && tabStrip is not null)
            {
                _dragCandidate = dockable;
                _dragSourceOwner = dockable.Owner;
                _dragSourceStrip = tabStrip;
                _dragStartPoint = e.GetPosition(WorkspaceDockControl);
            }
        }, RoutingStrategies.Tunnel);

        WorkspaceDockControl.AddHandler(InputElement.PointerReleasedEvent, (_, _) =>
        {
            _wasDraggingDock = WorkspaceDockControl.IsDraggingDock;
        }, RoutingStrategies.Tunnel);

        WorkspaceDockControl.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
        {
            var dockable = _dragCandidate;
            var sourceOwner = _dragSourceOwner;
            var sourceStrip = _dragSourceStrip;
            var wasDragging = _wasDraggingDock;

            _dragCandidate = null;
            _dragSourceOwner = null;
            _dragSourceStrip = null;
            _wasDraggingDock = false;

            if (dockable is null || !dockable.CanFloat || sourceStrip is null)
                return;
            if (!wasDragging)
                return;
            if (WorkspaceDockControl.Factory is not { } factory)
                return;

            // If DockControl already docked or floated it, its Owner changed.
            if (!ReferenceEquals(dockable.Owner, sourceOwner))
                return;

            var pos = e.GetPosition(WorkspaceDockControl);
            if (Math.Abs(pos.X - _dragStartPoint.X) <= 6 &&
                Math.Abs(pos.Y - _dragStartPoint.Y) <= 6)
                return;

            // If released back inside the source tab strip (e.g. tab reorder), do not float.
            var posInStrip = e.GetPosition(sourceStrip);
            var stripToleranceBounds = new Rect(-4, -4, sourceStrip.Bounds.Width + 8, sourceStrip.Bounds.Height + 8);
            if (stripToleranceBounds.Contains(posInStrip))
                return;

            var screenPoint = WorkspaceDockControl.PointToScreen(pos);
            dockable.SetPointerScreenPosition(screenPoint.X, screenPoint.Y);
            factory.FloatDockable(dockable);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }
}
