using System.Windows;
using System.Windows.Controls;
using Ghostman.Core.Models;

namespace Ghostman.Views;

/// <summary>Collections and folders can be expanded (their state is bound to the model); requests cannot.</summary>
public class NodeStyleSelector : StyleSelector
{
    public Style? Expandable { get; set; }
    public Style? Plain { get; set; }

    public override Style? SelectStyle(object item, DependencyObject container) => item is Folder or Collection ? Expandable : Plain;
}
