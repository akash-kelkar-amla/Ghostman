using System.Windows.Controls;
using Ghostman.Views;

namespace Ghostman.Tests;

public class DeleteConfirmationUiTests
{
    [Fact]
    public void Delete_button_starts_disabled() => UiHarness.OnSta(() =>
    {
        var dialog = new DeleteCollectionDialog("Billing API");
        var deleteButton = (Button)dialog.FindName("DeleteButton");

        Assert.False(deleteButton.IsEnabled);
    });

    [Fact]
    public void Delete_button_remains_disabled_when_text_does_not_match() => UiHarness.OnSta(() =>
    {
        var dialog = new DeleteCollectionDialog("Billing API");
        var input = (TextBox)dialog.FindName("Input");
        var deleteButton = (Button)dialog.FindName("DeleteButton");

        string[] mismatches = ["Billing", "billing api", "Billing API ", " Billing API", "Other API", ""];
        foreach (var text in mismatches)
        {
            input.Text = text;
            Assert.False(deleteButton.IsEnabled);
        }
    });

    [Fact]
    public void Delete_button_enables_when_text_matches_expected_name_exactly() => UiHarness.OnSta(() =>
    {
        var dialog = new DeleteCollectionDialog("Billing API");
        var input = (TextBox)dialog.FindName("Input");
        var deleteButton = (Button)dialog.FindName("DeleteButton");

        input.Text = "Billing API";
        Assert.True(deleteButton.IsEnabled);
    });

    [Fact]
    public void Clearing_text_after_matching_disables_Delete_button() => UiHarness.OnSta(() =>
    {
        var dialog = new DeleteCollectionDialog("Billing API");
        var input = (TextBox)dialog.FindName("Input");
        var deleteButton = (Button)dialog.FindName("DeleteButton");

        input.Text = "Billing API";
        Assert.True(deleteButton.IsEnabled);

        input.Text = "Billing API modified";
        Assert.False(deleteButton.IsEnabled);

        input.Text = "";
        Assert.False(deleteButton.IsEnabled);
    });

    [Fact]
    public void MessageText_displays_collection_name_in_warning() => UiHarness.OnSta(() =>
    {
        var dialog = new DeleteCollectionDialog("Billing API");
        var message = (TextBlock)dialog.FindName("MessageText");

        Assert.Contains("Billing API", message.Text);
        Assert.Contains("permanently delete", message.Text);
    });

    [Fact]
    public void Cancel_button_has_IsCancel_property_set() => UiHarness.OnSta(() =>
    {
        var dialog = new DeleteCollectionDialog("Billing API");
        var stack = (StackPanel)dialog.Content;
        var buttonPanel = (StackPanel)stack.Children[3];
        var cancelButton = (Button)buttonPanel.Children[1];

        Assert.Equal("Cancel", cancelButton.Content);
        Assert.True(cancelButton.IsCancel);
    });
}
