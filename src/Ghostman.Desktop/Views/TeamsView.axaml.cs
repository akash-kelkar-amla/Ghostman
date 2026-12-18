using Avalonia.Controls;
using Ghostman.Core.Sharing;
using Ghostman.ViewModels;

namespace Ghostman.Desktop.Views;

/// <summary>Manages teams, team invitations, members, and custom roles inside a workspace tab (ADRs 0071-0074).</summary>
public partial class TeamsView : UserControl
{
    public TeamsView()
    {
        InitializeComponent();
        TeamInvitationList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (DataContext is not TeamsViewModel vm) return;
            if (e.Source is Button { Name: "AcceptTeamInviteButton", DataContext: TeamInvitation accept })
                vm.AcceptInvitationCommand.Execute(accept);
            else if (e.Source is Button { Name: "DeclineTeamInviteButton", DataContext: TeamInvitation decline })
                vm.DeclineInvitationCommand.Execute(decline);
        });
        TeamMemberList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (DataContext is not TeamsViewModel vm) return;
            if (e.Source is Button { Name: "RemoveTeamMemberButton", DataContext: TeamMember member })
                vm.RemoveMemberCommand.Execute(member);
            else if (e.Source is Button { Name: "ResendTeamInviteButton", DataContext: TeamMember invite })
                vm.ResendInviteCommand.Execute(invite);
        });
        TeamRoleList.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (DataContext is not TeamsViewModel vm) return;
            if (e.Source is Button { Name: "DeleteTeamRoleButton", DataContext: TeamRoleInfo role })
                vm.DeleteRoleCommand.Execute(role);
        });
    }
}
