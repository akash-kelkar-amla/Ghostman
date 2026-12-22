using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Ghostman.Core.Sharing;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>
/// Sharing and account (step 5.3; ADRs 0020, 0033, 0034): sync every 5 s, the account menu, invites, conflicts, the
/// changed-by notice, the Share dialog and the questions sharing and the account menu ask.
/// </summary>
public partial class MainWindow
{
    void WireSharing()
    {
        var sharing = vm.Sharing;
        sharing.DialogRequested += () => _ = new ShareDialog(sharing.Membership).ShowDialog(TopWindow());
        sharing.Teams.ConfirmAsync = message => MessageDialog.Show(TopWindow(), message, yesNo: true);

        if (TeamSwitcherButton.Flyout is MenuFlyout teamMenu)
        {
            teamMenu.Opening += (_, _) => FillTeamSwitcherMenu(teamMenu, sharing.Teams, OpenTeamsTab);
            FillTeamSwitcherMenu(teamMenu, sharing.Teams, OpenTeamsTab);
        }

        if (vm.Account != null || sharing.IsConfigured) WireAccount(vm.Account, sharing);

        if (!sharing.IsConfigured) return; // without sharing.json nothing here makes a network call
        // Pull teammates' changes and push ours; SharingViewModel owns the periodic timer and backoff.
        Opened += (_, _) => _ = StartSyncAsync(sharing);
        Closed += (_, _) => sharing.StopPeriodicSync();
    }

    static async Task StartSyncAsync(SharingViewModel sharing)
    {
        try
        {
            await sharing.SyncAsync();
            sharing.StartPeriodicSync();
        }
        catch (Exception) { }
    }

    void WireAccount(AccountViewModel? account, SharingViewModel sharing)
    {
        var menu = (MenuFlyout)AccountButton.Flyout!;
        menu.Opening += (_, _) => FillAccountMenu(menu, account, sharing);
        FillAccountMenu(menu, account, sharing);
    }

    void OpenTeamsTab()
    {
        vm.Tabs.OpenTeams();
        _ = vm.Sharing.Teams.RefreshStatusAndTeamsAsync();
    }

    /// <summary>Account details and sync status, then Sign in (when signed out), Switch to (with Add account at the bottom), legal links, and Sign out at the bottom: rebuilt each time, as the profiles change.</summary>
    internal static void FillAccountMenu(MenuFlyout menu, AccountViewModel? account, SharingViewModel? sharing = null)
    {
        menu.Items.Clear();
        var details = new StackPanel { Spacing = 2, MaxWidth = 220 };
        var accountName = account?.Current ?? sharing?.Membership.Account ?? "Local only";
        details.Children.Add(new TextBlock { Name = "AccountName", Text = accountName, FontWeight = Avalonia.Media.FontWeight.SemiBold, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
        if (sharing is { IsConfigured: true })
            details.Children.Add(new TextBlock { Name = "SharingStatus", Text = sharing.Status, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "muted" } });
        menu.Items.Add(new MenuItem { Icon = Views.Icon.Named("UserIcon"), Header = details, IsEnabled = false });
        menu.Items.Add(new Separator());
        var hasAccountInSwitchTo = account != null && account.Choices.Any(c => c.Key != null);
        var showSwitchTo = account != null && (account.IsAccount || hasAccountInSwitchTo);
        if (sharing is { Membership.ShowSignIn: true } && !hasAccountInSwitchTo)
        {
            var signInItem = new MenuItem
            {
                Name = "SignInMenuItem",
                Icon = Views.Icon.Named("SignInIcon"),
                Header = "Sign in",
                Command = sharing.Membership.SignInCommand,
            };
            ToolTip.SetTip(signInItem, "Sign in to sync (by signing in you agree to the Terms of Service and Privacy Policy)");
            menu.Items.Add(signInItem);
            if (showSwitchTo)
                menu.Items.Add(new Separator());
        }
        if (showSwitchTo && account != null)
        {
            var switchTo = new MenuItem { Name = "SwitchAccountMenuItem", Icon = Views.Icon.Named("SwitchIcon"), Header = "Switch to" };
            foreach (var choice in account.Choices)
            {
                if (choice.Key == null)
                {
                    switchTo.Items.Add(new MenuItem { Icon = Views.Icon.Named("ComputerIcon"), Header = choice.Label, Command = account.SwitchCommand, CommandParameter = choice });
                    continue;
                }
                var row = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                };
                var switchButton = new Button
                {
                    Name = "SwitchAccountButton",
                    Content = choice.Label,
                    Classes = { "account-switch" },
                    Command = account.SwitchCommand,
                    CommandParameter = choice,
                };
                switchButton.Click += (_, _) => menu.Hide();
                row.Children.Add(switchButton);
                var remove = new Button
                {
                    Name = "RemoveAccountButton",
                    Content = "×",
                    FontSize = 15,
                    Padding = new Avalonia.Thickness(8, 2),
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
                    VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
                    Classes = { "quiet", "danger" },
                    Command = account.RemoveAccountCommand,
                    CommandParameter = choice,
                };
                ToolTip.SetTip(remove, $"Remove {choice.Label}");
                Avalonia.Automation.AutomationProperties.SetName(remove, $"Remove {choice.Label}");
                remove.Click += (_, _) => menu.Hide();
                var removeSection = new Border
                {
                    BorderThickness = new Avalonia.Thickness(1, 0, 0, 0),
                    Margin = new Avalonia.Thickness(4, 2, 0, 2),
                    Padding = new Avalonia.Thickness(2, 0, 0, 0),
                    Classes = { "account-remove-section" },
                    Child = remove,
                };
                Grid.SetColumn(removeSection, 1);
                row.Children.Add(removeSection);
                switchTo.Items.Add(new MenuItem
                {
                    Icon = Views.Icon.Named("UserIcon"),
                    Header = row,
                    Classes = { "account-row" },
                    Command = account.SwitchCommand,
                    CommandParameter = choice,
                });
            }
            if (switchTo.Items.Count > 0)
                switchTo.Items.Add(new Separator());
            switchTo.Items.Add(new MenuItem { Name = "AddAccountMenuItem", Icon = Views.Icon.Named("UserPlusIcon"), Header = "Add account", Command = account.AddAccountCommand });
            menu.Items.Add(switchTo);
        }
        if (sharing is { IsConfigured: true })
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Name = "TermsOfServiceMenuItem", Icon = Views.Icon.Named("DocumentIcon"), Header = "Terms of Service", Command = sharing.Membership.OpenTermsCommand });
            menu.Items.Add(new MenuItem { Name = "PrivacyPolicyMenuItem", Icon = Views.Icon.Named("ShieldIcon"), Header = "Privacy Policy", Command = sharing.Membership.OpenPrivacyCommand });
        }
        if (account is { IsAccount: true })
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Name = "SignOutMenuItem", Icon = Views.Icon.Named("SignOutIcon"), Header = "Sign out", Command = account.SignOutCommand });
        }
    }

    /// <summary>Rebuilds the live in-app team switcher menu (ADR 0089).</summary>
    internal static void FillTeamSwitcherMenu(MenuFlyout menu, TeamsViewModel teams, Action? openTeams = null)
    {
        menu.Items.Clear();
        var active = teams.ActiveTeamId;
        menu.Items.Add(TeamSwitchItem("GridIcon", "AllTeamsMenuItem", "All workspaces", string.IsNullOrEmpty(active), null, teams));
        menu.Items.Add(TeamSwitchItem("UserIcon", "PersonalTeamMenuItem", "Personal", active == TeamsViewModel.PersonalScopeId, TeamsViewModel.PersonalScopeId, teams));

        if (teams.Teams.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var team in teams.Teams)
                menu.Items.Add(TeamSwitchItem("UsersIcon", null, team.Name, active == team.Id, team.Id, teams));
        }

        if (openTeams != null)
        {
            menu.Items.Add(new Separator());
            var manage = new MenuItem { Name = "ManageTeamsMenuItem", Icon = Views.Icon.Named("GearIcon"), Header = "Manage teams" };
            manage.Click += (_, _) => openTeams();
            menu.Items.Add(manage);
        }
    }

    static MenuItem TeamSwitchItem(string icon, string? name, string label, bool isActive, string? targetId, TeamsViewModel teams)
    {
        var item = new MenuItem
        {
            Icon = Views.Icon.Named(icon),
            Header = isActive ? $"✓ {label}" : label,
            Command = teams.SwitchTeamCommand,
            CommandParameter = targetId,
        };
        if (name != null) item.Name = name;
        return item;
    }
}
