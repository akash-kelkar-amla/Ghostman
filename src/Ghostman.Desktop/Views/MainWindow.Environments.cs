using Avalonia.Controls;
using Ghostman.Core.Models;

namespace Ghostman.Desktop.Views;

/// <summary>Environments and variables (step 5.3, charter area 8): picker, Quick Look, Environments and Variables dialogs.</summary>
public partial class MainWindow
{
    void WireEnvironments()
    {
        vm.Environments.EditRequested = () => vm.Tabs.OpenEnvironments();
        vm.Variables.EditRequested = (title, list) => _ = new VariablesDialog(title, list).ShowDialog(TopWindow());
    }

    /// <summary>The window a new dialog belongs to: the innermost open dialog, or this window.</summary>
    internal Window TopWindow()
    {
        Window top = this;
        while (top.OwnedWindows.LastOrDefault() is { } owned) top = owned;
        return top;
    }
}
