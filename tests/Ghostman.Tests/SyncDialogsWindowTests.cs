using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;

namespace Ghostman.Tests;

/// <summary>The WPF window side of the personal-sync dialogs (RQ-4.1 to 4.3; ADRs 0056, 0057).</summary>
public class SyncDialogsWindowTests
{
    static IEnumerable<T> Descendants<T>(DependencyObject d) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var child = VisualTreeHelper.GetChild(d, i);
            if (child is T t) yield return t;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
    }

    [Fact]
    public void Window_answers_the_first_sync_question_and_the_token_warning() => UiHarness.InWindow((_, vm) =>
    {
        Assert.NotNull(vm.Sharing.AskFirstSyncAction);
        Assert.NotNull(vm.Sharing.AskTokenLeakWarning);
    });

    [Fact]
    public void Restore_in_the_list_adds_the_losing_version_back_and_takes_it_off_the_list() => UiHarness.InWindow((window, vm) =>
    {
        ((FrameworkElement)window.FindName("SharingPanel")).Visibility = Visibility.Visible; // shown only with a sharing server
        var env = new EnvironmentSet { Name = "Staging" };
        vm.Environments.Items.Add(env);
        vm.Sharing.RecoverableVersions.Add(new RecoverableVersion("Staging", "Accepted remote; local version preserved as backup", DateTime.UtcNow, env, null));
        UiHarness.Pump(window);

        var list = (ItemsControl)window.FindName("RecoverableList");
        var restore = Descendants<Button>(list).Single(b => (string)b.Content == "Restore");
        restore.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        Assert.Empty(vm.Sharing.RecoverableVersions);
        Assert.Contains(vm.Environments.Items, e => e.Name == "Staging (Restored)");
    });
}
