using Avalonia.Controls;
using Ghostman.Core.Sharing;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>Settings (ADR 0026) hosted in a tab or SettingsDialog.</summary>
public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => WirePaneLayout();
        TeamRoleList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (DataContext is not MainViewModel vm) return;
            if (e.Source is Button { Name: "DeleteTeamRoleButton", DataContext: TeamRoleInfo role })
                vm.Sharing.Teams.DeleteRoleCommand.Execute(role);
        });
        Categories.SelectionChanged += (_, _) =>
        {
            if (Categories.SelectedItem == RolesCategory
                && DataContext is MainViewModel vm
                && vm.Sharing.Teams is { IsConfigured: true, IsSignedIn: true, Teams.Count: 0 } teams)
                _ = teams.RefreshStatusAndTeamsAsync();
        };
    }

    void WirePaneLayout()
    {
        if (DataContext is not MainViewModel vm) return;
        PaneLayoutPicker.SelectedIndex = vm.IsSideBySide ? 1 : 0;
        PaneLayoutPicker.SelectionChanged += (_, _) =>
        {
            if (PaneLayoutPicker.SelectedItem is string layout) vm.PaneLayout = layout;
        };
    }

    public void FocusDefault() => TimeoutBox.Focus();
}
