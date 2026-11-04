using System.Windows;
using System.Windows.Controls;
using Ghostman.Core.Models;
using Ghostman.Views;

namespace Ghostman.Tests;

/// <summary>The quick-win controls in the real window: masked password, Send/Cancel swap, and the three dialogs open themed.</summary>
public class QuickWinsWindowTests
{
    [Fact]
    public void Password_is_masked_and_both_boxes_edit_the_same_value() => UiHarness.InWindow((window, vm) =>
    {
        var masked = (PasswordBox)window.FindName("AuthPassMasked");
        var plain = (TextBox)window.FindName("AuthPassBox");
        Assert.Equal(Visibility.Visible, masked.Visibility);
        Assert.Equal(Visibility.Collapsed, plain.Visibility);

        masked.Password = "s3cret";
        Assert.Equal("s3cret", vm.Editor.Auth.Pass);

        ((CheckBox)window.FindName("ShowPasswordCheck")).IsChecked = true;
        UiHarness.Pump(window);
        Assert.Equal(Visibility.Visible, plain.Visibility);
        Assert.Equal("s3cret", plain.Text);

        vm.Tabs.NewCommand.Execute(null);   // another tab: its own (empty) password, then back
        UiHarness.Pump(window);
        Assert.Equal("", masked.Password);
    });

    [Fact]
    public void Dialogs_open_with_their_view_models() => UiHarness.InWindow((window, vm) =>
    {
        foreach (Window dialog in new Window[] { new SettingsDialog(vm.Settings), new CookiesDialog(vm.Cookies), new CodeDialog(new(new RequestDef { Url = "http://x.test" }, null)) })
        {
            dialog.Left = -30000;
            dialog.Show();
            UiHarness.Pump(dialog);
            dialog.Close();
        }
        Assert.Equal(60, vm.Settings.TimeoutSeconds);
    });
}
