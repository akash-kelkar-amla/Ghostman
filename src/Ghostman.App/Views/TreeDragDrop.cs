using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Views;

/// <summary>
/// Attached behavior enabling native drag-and-drop organization on the sidebar TreeView.
/// Supports moving requests into folders or collections, moving folders into other folders or root,
/// and reordering requests adjacent to other requests without external libraries.
/// </summary>
public static class TreeDragDrop
{
    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached("IsEnabled", typeof(bool), typeof(TreeDragDrop), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    static readonly DependencyProperty ControllerProperty =
        DependencyProperty.RegisterAttached("Controller", typeof(TreeDragDropController), typeof(TreeDragDrop), new PropertyMetadata(null));

    static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TreeView treeView) return;

        var existing = (TreeDragDropController?)treeView.GetValue(ControllerProperty);
        existing?.Detach();
        treeView.SetValue(ControllerProperty, null);

        if ((bool)e.NewValue)
        {
            var controller = new TreeDragDropController(treeView);
            treeView.SetValue(ControllerProperty, controller);
        }
    }
}

public class TreeDragDropController
{
    public const string DataFormat = "GhostmanItem";
    const double AutoScrollEdgeThreshold = 24.0;
    const double AutoScrollStep = 10.0;

    readonly TreeView treeView;
    Point dragStartPoint;
    TreeViewItem? dragSourceItem;
    bool isDragging;

    // Hover auto-expansion (600ms)
    DispatcherTimer? hoverExpandTimer;
    Folder? hoverTargetFolder;

    // Visual drop adorner
    TreeDropAdorner? currentAdorner;
    UIElement? currentAdornedVisual;

    public TreeDragDropController(TreeView treeView)
    {
        this.treeView = treeView;
        this.treeView.AllowDrop = true;

        treeView.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
        treeView.PreviewMouseMove += OnPreviewMouseMove;
        treeView.PreviewMouseLeftButtonUp += OnPreviewMouseLeftButtonUp;
        treeView.DragOver += OnDragOver;
        treeView.DragLeave += OnDragLeave;
        treeView.Drop += OnDrop;
        treeView.QueryContinueDrag += OnQueryContinueDrag;
    }

    public void Detach()
    {
        ResetDragState();
        ResetDragVisuals();

        treeView.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
        treeView.PreviewMouseMove -= OnPreviewMouseMove;
        treeView.PreviewMouseLeftButtonUp -= OnPreviewMouseLeftButtonUp;
        treeView.DragOver -= OnDragOver;
        treeView.DragLeave -= OnDragLeave;
        treeView.Drop -= OnDrop;
        treeView.QueryContinueDrag -= OnQueryContinueDrag;
    }

    void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsExpanderOrScrollbar(e.OriginalSource as DependencyObject))
        {
            ResetDragState();
            return;
        }

        dragStartPoint = e.GetPosition(treeView);
        dragSourceItem = FindTreeViewItem(e.OriginalSource as DependencyObject);
    }

    void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (isDragging || dragSourceItem == null || e.LeftButton != MouseButtonState.Pressed)
            return;

        var currentPoint = e.GetPosition(treeView);
        var diff = dragStartPoint - currentPoint;

        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var item = dragSourceItem.DataContext;
        if (item is not (RequestDef or Folder))
        {
            ResetDragState();
            return;
        }

        isDragging = true;
        try
        {
            var data = new DataObject(DataFormat, item);
            DragDrop.DoDragDrop(treeView, data, DragDropEffects.Move);
        }
        finally
        {
            ResetDragState();
            ResetDragVisuals();
        }
    }

    void OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        ResetDragState();
    }

    void ResetDragState()
    {
        isDragging = false;
        dragSourceItem = null;
    }

    void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormat))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            ResetDragVisuals();
            return;
        }

        var source = e.Data.GetData(DataFormat);
        var point = e.GetPosition(treeView);

        HandleAutoScroll(point);

        var hit = treeView.InputHitTest(point) as DependencyObject;
        var targetItem = FindTreeViewItem(hit);
        var target = targetItem?.DataContext;

        var vm = GetCollectionsViewModel(treeView);
        var canDrop = vm != null && target != null && vm.CanDrop(source, target);

        if (canDrop)
        {
            e.Effects = DragDropEffects.Move;
            ShowDropAdorner(targetItem!);
            HandleFolderHoverExpansion(target);
        }
        else
        {
            e.Effects = DragDropEffects.None;
            ResetDropAdorner();
            StopHoverTimer();
        }

        e.Handled = true;
    }

    void HandleAutoScroll(Point point)
    {
        var scroller = GetScrollViewer(treeView);
        if (scroller == null) return;

        if (point.Y >= 0 && point.Y < AutoScrollEdgeThreshold)
        {
            scroller.ScrollToVerticalOffset(Math.Max(0, scroller.VerticalOffset - AutoScrollStep));
        }
        else if (point.Y <= treeView.ActualHeight && point.Y > treeView.ActualHeight - AutoScrollEdgeThreshold)
        {
            scroller.ScrollToVerticalOffset(Math.Min(scroller.ScrollableHeight, scroller.VerticalOffset + AutoScrollStep));
        }
    }

    void HandleFolderHoverExpansion(object? target)
    {
        if (target is Folder folder && !folder.IsExpanded)
        {
            if (hoverTargetFolder != folder)
            {
                StopHoverTimer();
                hoverTargetFolder = folder;
                hoverExpandTimer = new DispatcherTimer(DispatcherPriority.Normal, treeView.Dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(600)
                };
                hoverExpandTimer.Tick += (_, _) =>
                {
                    StopHoverTimer();
                    if (hoverTargetFolder != null)
                    {
                        hoverTargetFolder.IsExpanded = true;
                    }
                };
                hoverExpandTimer.Start();
            }
        }
        else
        {
            StopHoverTimer();
        }
    }

    void StopHoverTimer()
    {
        if (hoverExpandTimer != null)
        {
            hoverExpandTimer.Stop();
            hoverExpandTimer = null;
        }
        hoverTargetFolder = null;
    }

    void ShowDropAdorner(TreeViewItem targetItem)
    {
        var visualTarget = targetItem.Template?.FindName("Row", targetItem) as UIElement ?? targetItem;
        if (currentAdornedVisual == visualTarget && currentAdorner != null)
            return;

        ResetDropAdorner();

        var layer = AdornerLayer.GetAdornerLayer(visualTarget);
        if (layer != null)
        {
            currentAdorner = new TreeDropAdorner(visualTarget);
            layer.Add(currentAdorner);
            currentAdornedVisual = visualTarget;
        }
    }

    void ResetDropAdorner()
    {
        if (currentAdorner != null && currentAdornedVisual != null)
        {
            var layer = AdornerLayer.GetAdornerLayer(currentAdornedVisual);
            layer?.Remove(currentAdorner);
            currentAdorner = null;
            currentAdornedVisual = null;
        }
    }

    void OnQueryContinueDrag(object sender, QueryContinueDragEventArgs e)
    {
        if (e.EscapePressed)
        {
            e.Action = DragAction.Cancel;
            ResetDragVisuals();
            e.Handled = true;
        }
    }

    void OnDragLeave(object sender, DragEventArgs e)
    {
        var pos = e.GetPosition(treeView);
        if (pos.X < 0 || pos.Y < 0 || pos.X >= treeView.ActualWidth || pos.Y >= treeView.ActualHeight)
        {
            ResetDragVisuals();
        }
    }

    void ResetDragVisuals()
    {
        ResetDropAdorner();
        StopHoverTimer();
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        ResetDragVisuals();

        if (!e.Data.GetDataPresent(DataFormat))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var source = e.Data.GetData(DataFormat);
        var point = e.GetPosition(treeView);
        var hit = treeView.InputHitTest(point) as DependencyObject;
        var targetItem = FindTreeViewItem(hit);
        var target = targetItem?.DataContext;

        var vm = GetCollectionsViewModel(treeView);
        if (vm != null && source != null && target != null)
        {
            if (vm.TryDrop(source, target))
            {
                e.Effects = DragDropEffects.Move;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    static TreeViewItem? FindTreeViewItem(DependencyObject? node)
    {
        while (node != null)
        {
            if (node is TreeViewItem item) return item;
            node = FindParent(node);
        }
        return null;
    }

    static DependencyObject? FindParent(DependencyObject? node)
    {
        if (node == null) return null;
        return node is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(node)
            : LogicalTreeHelper.GetParent(node);
    }

    static bool IsExpanderOrScrollbar(DependencyObject? node)
    {
        for (var cur = node; cur != null && cur is not TreeViewItem; cur = FindParent(cur))
        {
            if (cur is ToggleButton || cur is ScrollBar || cur is Thumb)
                return true;
        }
        return false;
    }

    static ScrollViewer? GetScrollViewer(DependencyObject dep)
    {
        if (dep is ScrollViewer s) return s;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(dep); i++)
        {
            var child = VisualTreeHelper.GetChild(dep, i);
            var result = GetScrollViewer(child);
            if (result != null) return result;
        }
        return null;
    }

    static CollectionsViewModel? GetCollectionsViewModel(TreeView tree)
    {
        if (tree.DataContext is MainViewModel main) return main.Collections;
        if (tree.DataContext is CollectionsViewModel col) return col;
        return null;
    }
}

sealed class TreeDropAdorner : Adorner
{
    readonly Pen pen;
    readonly Brush fillBrush;

    public TreeDropAdorner(UIElement adornedElement) : base(adornedElement)
    {
        IsHitTestVisible = false;
        var accent = ((adornedElement as FrameworkElement)?.TryFindResource("AccentBrush") as Brush) ?? Application.Current?.TryFindResource("AccentBrush") as Brush ?? Brushes.CornflowerBlue;
        pen = new Pen(accent, 1.5);
        if (accent is SolidColorBrush scb)
        {
            fillBrush = new SolidColorBrush(Color.FromArgb(36, scb.Color.R, scb.Color.G, scb.Color.B));
        }
        else
        {
            fillBrush = new SolidColorBrush(Color.FromArgb(36, 63, 203, 178));
        }
        pen.Freeze();
        fillBrush.Freeze();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = AdornedElement.RenderSize;
        if (size.Width <= 0 || size.Height <= 0) return;
        var rect = new Rect(1, 1, Math.Max(0, size.Width - 2), Math.Max(0, size.Height - 2));
        dc.DrawRoundedRectangle(fillBrush, pen, rect, 3, 3);
    }
}
