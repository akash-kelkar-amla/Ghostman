using Avalonia.Controls;
using Avalonia.Input;
using Ghostman.Core.Sharing;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>Manages teams, team invitations, members, and custom roles (ADRs 0071-0074).</summary>
public partial class TeamsDialog : Window
{
    public TeamsDialog() : this(null!) { }

    public TeamsDialog(TeamsViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
        CloseButton.Click += (_, _) => Close();
        TeamInvitationList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button { Name: "AcceptTeamInviteButton", DataContext: TeamInvitation accept })
                vm.AcceptInvitationCommand.Execute(accept);
            else if (e.Source is Button { Name: "DeclineTeamInviteButton", DataContext: TeamInvitation decline })
                vm.DeclineInvitationCommand.Execute(decline);
        });
        TeamMemberList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button { Name: "RemoveTeamMemberButton", DataContext: TeamMember member })
                vm.RemoveMemberCommand.Execute(member);
            else if (e.Source is Button { Name: "ResendTeamInviteButton", DataContext: TeamMember invite })
                vm.ResendInviteCommand.Execute(invite);
        });
        TeamRoleList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button { Name: "DeleteTeamRoleButton", DataContext: TeamRoleInfo role })
                vm.DeleteRoleCommand.Execute(role);
        });
        if (vm != null)
            _ = vm.RefreshStatusAndTeamsAsync();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        base.OnKeyDown(e);
    }
}
