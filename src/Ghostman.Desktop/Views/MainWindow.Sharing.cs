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
        sharing.Teams.ConfirmAsync = async message => await new MessageDialog(message, yesNo: true).ShowDialog<bool?>(TopWindow()) == true;

        if (vm.Account is { } account) WireAccount(account, sharing);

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

    void WireAccount(AccountViewModel account, SharingViewModel sharing)
    {
        var menu = (MenuFlyout)AccountButton.Flyout!;
        menu.Opening += (_, _) => FillAccountMenu(menu, account, sharing);
        FillAccountMenu(menu, account, sharing);
    }

    /// <summary>Account details and sync status, then Switch to, Add account, Sign out: rebuilt each time, as the profiles change.</summary>
    internal static void FillAccountMenu(MenuFlyout menu, AccountViewModel account, SharingViewModel? sharing = null)
    {
        menu.Items.Clear();
        var details = new StackPanel { Spacing = 2, MaxWidth = 220 };
        details.Children.Add(new TextBlock { Name = "AccountName", Text = account.Current, FontWeight = Avalonia.Media.FontWeight.SemiBold, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
        if (sharing is { IsConfigured: true })
            details.Children.Add(new TextBlock { Name = "SharingStatus", Text = sharing.Status, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Classes = { "muted" } });
        menu.Items.Add(new MenuItem { Header = details, IsEnabled = false });
        menu.Items.Add(new Separator());
        var switchTo = new MenuItem { Name = "SwitchAccountMenuItem", Header = "Switch to" };
        foreach (var choice in account.Choices)
            switchTo.Items.Add(new MenuItem { Header = choice.Label, Command = account.SwitchCommand, CommandParameter = choice });
        switchTo.IsEnabled = switchTo.Items.Count > 0;
        menu.Items.Add(switchTo);
        menu.Items.Add(new MenuItem { Name = "AddAccountMenuItem", Header = "Add account...", Command = account.AddAccountCommand });
        if (account.IsAccount)
            menu.Items.Add(new MenuItem { Name = "SignOutMenuItem", Header = "Sign out...", Command = account.SignOutCommand });
        if (sharing is { IsConfigured: true })
        {
            var teamsItem = new MenuItem { Name = "TeamsMenuItem", Header = "Teams..." };
            teamsItem.Click += (_, _) =>
            {
                var owner = TopLevel.GetTopLevel(menu.Target) as Window
                    ?? (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
                if (owner != null) _ = new TeamsDialog(sharing.Teams).ShowDialog(owner);
            };
            menu.Items.Add(teamsItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Name = "TermsOfServiceMenuItem", Header = "Terms of Service", Command = sharing.Membership.OpenTermsCommand });
            menu.Items.Add(new MenuItem { Name = "PrivacyPolicyMenuItem", Header = "Privacy Policy", Command = sharing.Membership.OpenPrivacyCommand });
        }
    }
}
