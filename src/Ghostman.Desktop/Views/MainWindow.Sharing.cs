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
    DispatcherTimer? syncTimer;

    void WireSharing()
    {
        var sharing = vm.Sharing;
        sharing.DialogRequested += () => _ = new ShareDialog(sharing).ShowDialog(TopWindow());

        // Saving over a teammate's newer version asks first; the save runs again on Yes (ADR 0059, amendment 1).
        RequestTabViewModel? overwriteConfirmed = null;
        vm.ConfirmOverwriteNewer = tab =>
        {
            if (overwriteConfirmed == tab) { overwriteConfirmed = null; return true; }
            AskThen(async () => await MessageDialog.Show(TopWindow(),
                    $"\"{tab.Title}\" was changed by someone else after you opened it. Saving will replace their version with yours. Save anyway?", yesNo: true) ? tab : null,
                yes => { if (vm.Tabs.Selected != yes) return; overwriteConfirmed = yes; vm.SaveCommand.Execute(null); });
            return false;
        };

        InvitationList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is not Button { DataContext: Invitation invite } button) return;
            if (button.Name == "AcceptInviteButton") sharing.AcceptCommand.Execute(invite);
            else if (button.Name == "DeclineInviteButton") sharing.DeclineCommand.Execute(invite);
        });
        ConflictList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is not Button { DataContext: ConflictItem conflict } button) return;
            if (button.Name == "KeepMineButton") sharing.KeepMineCommand.Execute(conflict);
            else if (button.Name == "TakeTheirsButton") sharing.TakeTheirsCommand.Execute(conflict);
        });

        RecoverableList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button { Name: "RestoreVersionButton", DataContext: RecoverableVersion version }) sharing.RestoreVersion(version);
        });

        // Personal sync questions (ADRs 0056, 0057), already async in the view model; texts and mapping shared with WPF.
        sharing.AskFirstSyncAction = async () => SharingViewModel.FirstSyncAnswer(await MessageDialog.Ask(TopWindow(), SharingViewModel.FirstSyncQuestion));
        sharing.AskTokenLeakWarning = leaks => MessageDialog.Show(TopWindow(), SharingViewModel.TokenLeakMessage(leaks), yesNo: true);

        if (vm.Account is { } account) WireAccount(account, sharing);

        if (!sharing.IsConfigured) return; // without sharing.json nothing here makes a network call
        // Pull teammates' changes and push ours; the view model never throws, so the timer just keeps ticking.
        syncTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        syncTimer.Tick += async (_, _) => await sharing.SyncAsync();
        Opened += async (_, _) => { await sharing.SyncAsync(); syncTimer.Start(); };
        Closed += (_, _) => syncTimer.Stop();
    }

    void WireAccount(AccountViewModel account, SharingViewModel sharing)
    {
        var menu = (MenuFlyout)AccountButton.Flyout!;
        menu.Opening += (_, _) => FillAccountMenu(menu, account, sharing);
        FillAccountMenu(menu, account, sharing);

        // The account questions are async (ADR 0059, amendment 2): they come in the middle of a sign-in or sign-out.
        account.AskCopyLocal = () => MessageDialog.Ask(TopWindow(),
            "This account is new on this computer.\n\nYes: start it with a copy of your local collections and environments.\nNo: start it empty.\n\n"
            + "Your local data stays as it is either way, and is what you see again when you are signed out.");
        account.AskKeep = () => MessageDialog.Ask(TopWindow(),
            $"Sign out of {account.Current}?\n\nYes: keep this account's data on this computer. You see it again when you sign in to it.\n"
            + "No: remove this account's data from this computer.\n\nEither way Ghostman restarts on your local data.");
        account.ConfirmRemove = count => MessageDialog.Show(TopWindow(),
            $"{count} change(s) in shared collections have not reached the server yet and will be lost.\n\nRemove this account's data anyway?", yesNo: true);
        account.ShowMessage = text => _ = MessageDialog.Show(TopWindow(), text);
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
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Name = "TermsOfServiceMenuItem", Header = "Terms of Service", Command = sharing.OpenTermsCommand });
            menu.Items.Add(new MenuItem { Name = "PrivacyPolicyMenuItem", Header = "Privacy Policy", Command = sharing.OpenPrivacyCommand });
        }
    }
}
