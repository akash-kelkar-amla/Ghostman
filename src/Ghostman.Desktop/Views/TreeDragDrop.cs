using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Attached behavior enabling drag-and-drop organization on the sidebar Collections TreeView (ADR 0062).
/// Supports moving requests into folders or collections, moving folders, and reordering.
/// </summary>
public static class TreeDragDrop
{
    public const string DataFormat = "GhostmanItem";

    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<TreeView, bool>("IsEnabled", typeof(TreeDragDrop), false);

    public static bool GetIsEnabled(TreeView tree) => tree.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(TreeView tree, bool value) => tree.SetValue(IsEnabledProperty, value);

    static TreeDragDrop()
    {
        IsEnabledProperty.Changed.AddClassHandler<TreeView>((tree, e) =>
        {
            if (e.NewValue is true)
                Attach(tree);
        });
    }

    static void Attach(TreeView tree)
    {
        DragDrop.SetAllowDrop(tree, true);

        Point startPoint = default;
        TreeViewItem? dragItem = null;
        bool isDragging = false;

        tree.AddHandler(InputElement.PointerPressedEvent, (s, e) =>
        {
            if (e.GetCurrentPoint(tree).Properties.IsLeftButtonPressed)
            {
                dragItem = FindItem(e.Source as Visual);
                startPoint = e.GetPosition(tree);
                isDragging = false;
            }
        }, RoutingStrategies.Tunnel);

        tree.AddHandler(InputElement.PointerReleasedEvent, (s, e) =>
        {
            dragItem = null;
            isDragging = false;
        }, RoutingStrategies.Tunnel);

        tree.AddHandler(InputElement.PointerMovedEvent, async (s, e) =>
        {
            if (dragItem != null && !isDragging && e.GetCurrentPoint(tree).Properties.IsLeftButtonPressed)
            {
                var current = e.GetPosition(tree);
                var diff = startPoint - current;
                if (Math.Abs(diff.X) > 4 || Math.Abs(diff.Y) > 4)
                {
                    isDragging = true;
                    var data = new DataObject();
                    if (dragItem.DataContext != null)
                    {
                        data.Set(DataFormat, dragItem.DataContext);
                        try
                        {
                            await DragDrop.DoDragDrop(e, data, DragDropEffects.Move);
                        }
                        finally
                        {
                            isDragging = false;
                            dragItem = null;
                        }
                    }
                }
            }
        }, RoutingStrategies.Tunnel);

        tree.AddHandler(DragDrop.DragOverEvent, (s, e) =>
        {
            var source = e.Data.Get(DataFormat);
            var targetItem = FindItem(e.Source as Visual);
            var target = targetItem?.DataContext;
            var vm = GetCollectionsViewModel(tree);

            if (vm != null && source != null && target != null && vm.CanDrop(source, target))
            {
                e.DragEffects = DragDropEffects.Move;
            }
            else
            {
                e.DragEffects = DragDropEffects.None;
            }
            e.Handled = true;
        });

        tree.AddHandler(DragDrop.DropEvent, (s, e) =>
        {
            var source = e.Data.Get(DataFormat);
            var targetItem = FindItem(e.Source as Visual);
            var target = targetItem?.DataContext;
            var vm = GetCollectionsViewModel(tree);

            if (vm != null && source != null && target != null && vm.TryDrop(source, target))
            {
                e.DragEffects = DragDropEffects.Move;
                e.Handled = true;
            }
        });
    }

    public static CollectionsViewModel? GetCollectionsViewModel(TreeView tree) =>
        tree.DataContext switch
        {
            MainViewModel mvm => mvm.Collections,
            CollectionsViewModel cvm => cvm,
            _ => null,
        };

    public static TreeViewItem? FindItem(Visual? visual)
    {
        while (visual != null)
        {
            if (visual is TreeViewItem tvi) return tvi;
            visual = visual.GetVisualParent();
        }
        return null;
    }
}
