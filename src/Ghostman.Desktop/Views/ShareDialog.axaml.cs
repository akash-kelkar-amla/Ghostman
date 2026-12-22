using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Ghostman.Core.Sharing;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>Shares a collection, lists its members, invites and removes them (ADR 0020, 0033), as the WPF ShareDialog.</summary>
public partial class ShareDialog : DialogWindow
{
    public ShareDialog() : this(null!) { } // for the XAML loader and previewer

    public ShareDialog(SharingMembershipViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
        CloseButton.Click += (_, _) => Close();
        MemberList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button { Name: "RemoveMemberButton", DataContext: Member member }) vm.RemoveMemberCommand.Execute(member);
        });
        CollectionTeamList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button { Name: "UnshareTeamButton", DataContext: CollectionTeamShare share }) vm.UnshareTeamCommand.Execute(share);
        });
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        base.OnKeyDown(e);
    }
}
