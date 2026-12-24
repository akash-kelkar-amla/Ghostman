using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Core.Sharing;
using Ghostman.Core.Storage;
using Ghostman.Desktop.Views;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Tests;

/// <summary>Sharing and account in the shown window (step 5.3, RQ-5.3.8.1, 8.2, 8.4).</summary>
public class SharingAccountTests
{
    /// <summary>An in-memory sharing server: what the window calls, and invites it hands out.</summary>
    sealed class FakeServer : ISharingClient
    {
        long revision;
        public readonly List<Invitation> Invites = new();
        public readonly List<string> Accepted = new(), Created = new();
        public readonly List<Member> MemberList = new();
        public Task<string> CreateAsync(string name) { Created.Add(name); MemberList.Add(new("me@x.com", "owner")); return Task.FromResult("shared-" + Created.Count); }
        public Task<IReadOnlyList<SharedCollectionInfo>> ListAsync() =>
            Task.FromResult<IReadOnlyList<SharedCollectionInfo>>(Created.Select((n, i) => new SharedCollectionInfo("shared-" + (i + 1), n, "owner")).ToList());
        public Task InviteAsync(string collectionId, string email) { MemberList.Add(new(email, "invited")); return Task.CompletedTask; }
        public Task<IReadOnlyList<Member>> MembersAsync(string collectionId) => Task.FromResult<IReadOnlyList<Member>>(MemberList.ToList());
        public Task RemoveMemberAsync(string collectionId, string email) { MemberList.RemoveAll(m => m.Email == email); return Task.CompletedTask; }
        public Task DeleteAsync(string collectionId) => Task.CompletedTask;
        public Task<IReadOnlyList<Invitation>> InvitationsAsync() => Task.FromResult<IReadOnlyList<Invitation>>(Invites.ToList());
        public Task AcceptAsync(string collectionId) { Accepted.Add(collectionId); Invites.RemoveAll(i => i.Id == collectionId); return Task.CompletedTask; }
        public Task DeclineAsync(string collectionId) { Invites.RemoveAll(i => i.Id == collectionId); return Task.CompletedTask; }
        public Task<ChangeSet> PullAsync(string collectionId, long since) => Task.FromResult(new ChangeSet(revision, []));
        public Task<PushResult> PushAsync(string collectionId, IReadOnlyList<ItemChange> changes, string key)
        {
            var accepted = changes.Select(c => new RemoteItem(c.Id, ++revision, c.Request, c.Folder, null, c.Collection, c.Environment, c.Globals)).ToList();
            return Task.FromResult(new PushResult(revision, accepted, []));
        }
        public Task<PushResult?> ReceiptAsync(string collectionId, string key) => Task.FromResult<PushResult?>(null);
    }

    sealed class FakeSignIn(string? account) : ISignIn
    {
        public string? Account { get; private set; } = account;
        public string Issuer => "https://login.example/";
        public string? Subject { get; private set; } = account == null ? null : "auth0|1";
        public Task SignInAsync() { Account ??= "me@x.com"; Subject ??= "auth0|1"; return Task.CompletedTask; }
        public Task<string> TokenAsync() => Account == null ? throw new NotSignedInException() : Task.FromResult("token");
        public void Remember(string sessionPath, IDeviceKeyStore keys) { }
        public void SignOut() => (Account, Subject) = (null, null);
        public Task SignOutAsync() { SignOut(); return Task.CompletedTask; }
    }

    static (MainWindow Window, MainViewModel Vm) Shown(FakeServer server, FakeSignIn signIn, AccountViewModel? account = null)
    {
        var store = new JsonAppDataStore(TestShell.ScratchDataPath(), TestShell.Key);
        var vm = new MainViewModel(store, new RequestExecutor(), server, signIn, account, TestShell.NoUpdates.Instance);
        var window = new MainWindow(vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, vm);
    }

    static T Named<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    static void Click(Button button)
    {
        if (button.Command is { } command) command.Execute(button.CommandParameter);
        else button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Without_a_sharing_server_the_account_region_stays_hidden()
    {
        var window = TestShell.NewWindow(out _);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.FindControl<StackPanel>("AccountRegion")!.IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Signed_out_shows_Sign_in_and_signing_in_syncs_and_lists_invites_to_accept()
    {
        var server = new FakeServer();
        server.Invites.Add(new Invitation("shared-9", "Team API", "ann@x.com"));
        var (window, vm) = Shown(server, new FakeSignIn(null));
        Assert.Null(window.FindControl<Button>("SignInButton"));
        var accountButton = window.FindControl<Button>("AccountButton")!;
        Assert.True(accountButton.IsVisible);
        var menu = (MenuFlyout)accountButton.Flyout!;
        MainWindow.FillAccountMenu(menu, vm.Account, vm.Sharing);
        MenuIconTests.AllHaveIcons(menu.Items);
        var signInItem = menu.Items.OfType<MenuItem>().Single(i => i.Name == "SignInMenuItem");
        Assert.Equal("Sign in", signInItem.Header);
        Assert.True(window.FindControl<StackPanel>("AccountRegion")!.IsVisible);
        Assert.Equal("Sign in to sync shared collections.", vm.Sharing.Status);

        await vm.Sharing.Membership.SignInCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        MainWindow.FillAccountMenu(menu, vm.Account, vm.Sharing);
        MenuIconTests.AllHaveIcons(menu.Items);
        Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), i => i.Name == "SignInMenuItem");
        var invites = window.FindControl<ItemsControl>("InvitationList")!;
        var row = invites.ContainerFromIndex(0)!;
        Assert.Contains(row.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Team API");
        Assert.Contains(row.GetVisualDescendants().OfType<TextBlock>(), t => t.Text!.StartsWith("ann@x.com invited you"));

        Click(Named<Button>(row, "AcceptInviteButton"));
        await Task.Delay(50); // the accept and the sync after it are awaited by the view model, not the click
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["shared-9"], server.Accepted);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Share_dialog_shares_a_collection_lists_members_invites_and_Esc_closes()
    {
        var server = new FakeServer();
        var (window, vm) = Shown(server, new FakeSignIn("me@x.com"));
        var collection = new Collection { Name = "Shop" };
        vm.Collections.Items.Add(collection);
        vm.Collections.Selected = collection;

        vm.Collections.ShareCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        var dialog = window.OwnedWindows.OfType<ShareDialog>().Single();
        Assert.Equal("Shop", dialog.FindControl<TextBlock>("ShareTitle")!.Text);
        Assert.True(dialog.FindControl<StackPanel>("NotSharedPanel")!.IsVisible);

        await vm.Sharing.Membership.ShareCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["Shop"], server.Created);
        Assert.True(dialog.FindControl<StackPanel>("SharedPanel")!.IsVisible);
        Assert.False(dialog.FindControl<StackPanel>("NotSharedPanel")!.IsVisible);

        foreach (var (email, message) in new[] { (" ", "Email address is required."), ("bob", "Enter a valid email address.") })
        {
            dialog.FindControl<TextBox>("InviteBox")!.Text = email;
            Assert.True(dialog.FindControl<Button>("InviteButton")!.IsEffectivelyEnabled);
            await vm.Sharing.Membership.InviteCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(message, dialog.FindControl<TextBlock>("ShareMessage")!.Text);
            Assert.Single(dialog.FindControl<ListBox>("MemberList")!.Items);
        }

        dialog.FindControl<TextBox>("InviteBox")!.Text = "bob@x.com";
        await vm.Sharing.Membership.InviteCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["me@x.com", "bob@x.com"], dialog.FindControl<ListBox>("MemberList")!.Items.Cast<Member>().Select(m => m.Email));

        dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(window.OwnedWindows);
        window.Close();
    }

    [AvaloniaFact]
    public void Changed_by_notice_shows_for_a_teammates_change_until_dismissed()
    {
        var (window, vm) = Shown(new FakeServer(), new FakeSignIn("me@x.com"));
        var stored = new RequestDef { Name = "users", Url = "https://x.test/users", ChangedBy = "ann@x.com" };
        vm.Collections.Items.Add(new Collection { Name = "Shop", Requests = [stored] });
        vm.Tabs.Open(stored, stored);
        Dispatcher.UIThread.RunJobs();
        var bar = window.FindControl<Border>("ChangedByBar")!;
        Assert.True(bar.IsVisible);
        Assert.Contains(window.FindControl<TextBlock>("ChangedByText")!.Inlines!.OfType<Avalonia.Controls.Documents.Run>(), r => r.Text == "ann@x.com");

        Click(window.FindControl<Button>("DismissChangeButton")!);
        Assert.Null(stored.ChangedBy);
        Assert.False(bar.IsVisible);
        window.Close();
    }

    /// <summary>An unset prompt silently counts as Cancel, so every one must come from the window.</summary>
    [AvaloniaFact]
    public void Window_sets_every_prompt_of_the_view_models()
    {
        var root = Path.Combine(Path.GetTempPath(), "ghostman-desktop-tests", Guid.NewGuid().ToString("N"));
        var signIn = new FakeSignIn(null);
        var (window, vm) = Shown(new FakeServer(), signIn, new AccountViewModel(new Profiles(root), null, signIn, () => new FakeSignIn(null), _ => TestShell.Key));

        object[] owners = [vm, vm.Network, vm.Tabs, vm.Environments, vm.Collections, vm.Sharing, vm.Sharing.Teams, vm.Account!];
        var unset = from owner in owners
                    from p in owner.GetType().GetProperties()
                    where p.CanWrite && p.PropertyType.IsAssignableTo(typeof(Delegate)) && (p.Name.StartsWith("Ask") || p.Name.StartsWith("Confirm") || p.Name.StartsWith("Show") || p.Name == "SetClipboardText")
                    where (p.GetValue(owner) as Delegate)?.Method.Module.Assembly != typeof(MainWindow).Assembly
                    select $"{owner.GetType().Name}.{p.Name}";

        // No button exports or deletes the account yet, the form-data grid opens its own picker, and a large response is saved without asking.
        Assert.Equal(["AccountViewModel.AskExportAccountPath", "AccountViewModel.ConfirmDeleteAccount", "MainViewModel.AskFilePaths", "MainViewModel.AskSaveLargeResponse"], unset.Order());
        window.Close();
    }

    [AvaloniaFact]
    public async Task Account_menu_offers_switch_add_and_sign_out_and_sign_out_asks_keep_remove_or_cancel()
    {
        var root = Path.Combine(Path.GetTempPath(), "ghostman-desktop-tests", Guid.NewGuid().ToString("N"));
        var profiles = new Profiles(root);
        var signIn = new FakeSignIn("me@x.com");
        var key = Profiles.Key(signIn.Issuer, "auth0|1");
        profiles.Enter(new(key, signIn.Issuer, "me@x.com"), copyLocal: false);
        var restarts = 0;
        var account = new AccountViewModel(profiles, key, signIn, () => new FakeSignIn(null), _ => TestShell.Key) { Restart = () => restarts++ };
        var (window, vm) = Shown(new FakeServer(), signIn, account);

        var menu = (MenuFlyout)window.FindControl<Button>("AccountButton")!.Flyout!;
        MainWindow.FillAccountMenu(menu, account, vm.Sharing);
        MenuIconTests.AllHaveIcons(menu.Items);
        var header = (StackPanel)menu.Items.OfType<MenuItem>().First().Header!;
        Assert.Equal("me@x.com", header.Children.OfType<TextBlock>().First(t => t.Name == "AccountName").Text);
        Assert.Equal(vm.Sharing.Status, header.Children.OfType<TextBlock>().First(t => t.Name == "SharingStatus").Text);
        var items = menu.Items.OfType<MenuItem>().Where(i => i.IsEnabled).ToArray();
        Assert.Equal(["Switch to", "Terms of Service", "Privacy Policy", "Sign out"], items.Select(i => (string)i.Header!));
        Assert.Equal(["Local only", "Add account"], items[0].Items.OfType<MenuItem>().Select(i => (string)i.Header!));
        Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), i => i.Name == "SignInMenuItem");

        var signingOut = account.SignOutCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        var question = window.OwnedWindows.OfType<MessageDialog>().Single();
        Assert.Contains("Sign out of me@x.com?", question.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text);
        Click(Named<Button>(question, "CancelButton"));
        await signingOut;
        Assert.Equal(0, restarts);
        Assert.Equal("me@x.com", signIn.Account);

        signingOut = account.SignOutCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Click(Named<Button>(window.OwnedWindows.OfType<MessageDialog>().Single(), "YesButton"));
        await signingOut;
        Assert.Equal(1, restarts);
        Assert.Null(signIn.Account);
        window.Close();
    }

    [AvaloniaFact]
    public void Local_only_profile_shows_Sign_in_in_account_menu_and_never_as_separate_button()
    {
        var root = Path.Combine(Path.GetTempPath(), "ghostman-desktop-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var profiles = new Profiles(root);
            var signIn = new FakeSignIn(null);
            var account = new AccountViewModel(profiles, null, signIn, () => new FakeSignIn(null), _ => TestShell.Key);
            var (window, vm) = Shown(new FakeServer(), signIn, account);

            Assert.Null(window.FindControl<Button>("SignInButton"));
            var accountButton = window.FindControl<Button>("AccountButton")!;
            Assert.True(accountButton.IsVisible);

            var menu = (MenuFlyout)accountButton.Flyout!;
            MainWindow.FillAccountMenu(menu, account, vm.Sharing);
            MenuIconTests.AllHaveIcons(menu.Items);
            var header = (StackPanel)menu.Items.OfType<MenuItem>().First().Header!;
            Assert.Equal("Local only", header.Children.OfType<TextBlock>().First(t => t.Name == "AccountName").Text);
            var items = menu.Items.OfType<MenuItem>().Where(i => i.IsEnabled).ToArray();
            Assert.Equal(["Sign in", "Terms of Service", "Privacy Policy"], items.Select(i => (string)i.Header!));
            Assert.Equal(vm.Sharing.Membership.SignInCommand, items[0].Command);
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), i => i.Name == "SwitchAccountMenuItem");
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), i => i.Name == "SignOutMenuItem");
            window.Close();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public void Local_only_profile_hides_Sign_in_when_another_account_is_in_Switch_to()
    {
        var root = Path.Combine(Path.GetTempPath(), "ghostman-desktop-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var profiles = new Profiles(root);
            var signIn = new FakeSignIn(null);
            var bobKey = Profiles.Key(signIn.Issuer, "auth0|2");
            profiles.Enter(new(bobKey, signIn.Issuer, "bob@x.com"), copyLocal: false);
            profiles.Select(null);
            var account = new AccountViewModel(profiles, null, signIn, () => new FakeSignIn(null), _ => TestShell.Key);
            var (window, vm) = Shown(new FakeServer(), signIn, account);

            var menu = (MenuFlyout)window.FindControl<Button>("AccountButton")!.Flyout!;
            MainWindow.FillAccountMenu(menu, account, vm.Sharing);
            MenuIconTests.AllHaveIcons(menu.Items);
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), i => i.Name == "SignInMenuItem");
            var switchTo = menu.Items.OfType<MenuItem>().Single(i => i.Name == "SwitchAccountMenuItem");
            Assert.Contains(switchTo.Items.OfType<MenuItem>(), i => i.Classes.Contains("account-row"));
            window.Close();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task Account_menu_offers_remove_account_for_other_accounts_and_removes_only_on_Yes()
    {
        var root = Path.Combine(Path.GetTempPath(), "ghostman-desktop-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var profiles = new Profiles(root);
            var signIn = new FakeSignIn("me@x.com");
            var annKey = Profiles.Key(signIn.Issuer, "auth0|1");
            var bobKey = Profiles.Key(signIn.Issuer, "auth0|2");
            profiles.Enter(new(annKey, signIn.Issuer, "me@x.com"), copyLocal: false);
            profiles.Enter(new(bobKey, signIn.Issuer, "bob@x.com"), copyLocal: false);
            profiles.Select(annKey);
            var account = new AccountViewModel(profiles, annKey, signIn, () => new FakeSignIn(null), _ => TestShell.Key);
            var (window, vm) = Shown(new FakeServer(), signIn, account);

            var menu = (MenuFlyout)window.FindControl<Button>("AccountButton")!.Flyout!;
            MainWindow.FillAccountMenu(menu, account, vm.Sharing);
            MenuIconTests.AllHaveIcons(menu.Items);
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), i => i.Name == "RemoveAccountMenuItem");
            var switchTo = menu.Items.OfType<MenuItem>().Single(i => i.Name == "SwitchAccountMenuItem");
            var rowItem = switchTo.Items.OfType<MenuItem>().Single(i => i.Classes.Contains("account-row"));
            var row = (Grid)rowItem.Header!;
            var switchButton = row.Children.OfType<Button>().Single(b => b.Name == "SwitchAccountButton");
            Assert.Equal("bob@x.com (signed out)", switchButton.Content);
            var removeSection = row.Children.OfType<Border>().Single();
            var removeButton = (Button)removeSection.Child!;
            Assert.Equal("RemoveAccountButton", removeButton.Name);
            Assert.Equal(1, Grid.GetColumn(removeSection));

            var removing = account.RemoveAccountCommand.ExecuteAsync(removeButton.CommandParameter);
            Dispatcher.UIThread.RunJobs();
            var question = window.OwnedWindows.OfType<MessageDialog>().Single();
            Assert.Contains("Remove bob@x.com from this computer?", question.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text);
            Click(Named<Button>(question, "NoButton"));
            await removing;
            Assert.True(profiles.Exists(bobKey));

            removing = account.RemoveAccountCommand.ExecuteAsync(removeButton.CommandParameter);
            Dispatcher.UIThread.RunJobs();
            Click(Named<Button>(window.OwnedWindows.OfType<MessageDialog>().Single(), "YesButton"));
            await removing;
            Assert.False(profiles.Exists(bobKey));
            Assert.True(profiles.Exists(annKey));

            MainWindow.FillAccountMenu(menu, account, vm.Sharing);
            MenuIconTests.AllHaveIcons(menu.Items);
            switchTo = menu.Items.OfType<MenuItem>().Single(i => i.Name == "SwitchAccountMenuItem");
            Assert.DoesNotContain(switchTo.Items.OfType<MenuItem>(), i => i.Classes.Contains("account-row"));
            window.Close();
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [AvaloniaFact]
    public async Task First_sync_question_offers_merge_replace_or_keep_local()
    {
        var (window, vm) = Shown(new FakeServer(), new FakeSignIn("me@x.com"));
        foreach (var (button, expected) in new[] { ("YesButton", FirstSyncAction.MergeAndUpload), ("NoButton", FirstSyncAction.ReplaceWithCloud), ("CancelButton", FirstSyncAction.KeepLocalOnly) })
        {
            var asking = vm.Sharing.AskFirstSyncAction!();
            Dispatcher.UIThread.RunJobs();
            var question = window.OwnedWindows.OfType<MessageDialog>().Single();
            Assert.Equal(SharingViewModel.FirstSyncQuestion, question.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text);
            Click(Named<Button>(question, button));
            Assert.Equal(expected, await asking);
        }
        window.Close();
    }

    [AvaloniaFact]
    public async Task Token_warning_lists_masked_values_and_uploads_only_on_Yes()
    {
        var (window, vm) = Shown(new FakeServer(), new FakeSignIn("me@x.com"));
        IReadOnlyList<Ghostman.Core.Security.TokenScanMatch> leaks = [new("Create Charge", "Header 'Authorization'", "sk_l…cdef", "Stripe live secret key")];
        foreach (var (button, upload) in new[] { ("NoButton", false), ("YesButton", true) })
        {
            var asking = vm.Sharing.AskTokenLeakWarning!(leaks);
            Dispatcher.UIThread.RunJobs();
            var warning = window.OwnedWindows.OfType<MessageDialog>().Single();
            var text = warning.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text!;
            Assert.Contains("Create Charge, Header 'Authorization': Stripe live secret key (sk_l…cdef)", text);
            Click(Named<Button>(warning, button));
            Assert.Equal(upload, await asking);
        }
        window.Close();
    }

    [AvaloniaFact]
    public void Restore_in_the_list_adds_the_losing_version_back_and_takes_it_off_the_list()
    {
        var (window, vm) = Shown(new FakeServer(), new FakeSignIn("me@x.com"));
        var env = new EnvironmentSet { Name = "Staging" };
        vm.Environments.Items.Add(env);
        vm.Sharing.ConflictResolution.RecoverableVersions.Add(new RecoverableVersion("Staging", "Accepted remote; local version preserved as backup", DateTime.UtcNow, env, null));
        Dispatcher.UIThread.RunJobs();

        var row = window.FindControl<ItemsControl>("RecoverableList")!.ContainerFromIndex(0)!;
        Assert.Contains(row.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Accepted remote; local version preserved as backup");
        Click(Named<Button>(row, "RestoreVersionButton"));

        Assert.Empty(vm.Sharing.ConflictResolution.RecoverableVersions);
        Assert.Contains(vm.Environments.Items, e => e.Name == "Staging (Restored)");
        window.Close();
    }
}
