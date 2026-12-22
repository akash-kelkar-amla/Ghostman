using System.Collections.ObjectModel;
using System.Net;
using System.Net.Mail;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Sharing;

namespace Ghostman.ViewModels;

/// <summary>
/// Manages teams, team membership, pending team invitations, and custom roles (ADRs 0071, 0073, 0074).
/// Capability flags come from the server's resolved <see cref="TeamInfo.Permissions"/>.
/// </summary>
public partial class TeamsViewModel : ObservableObject
{
    public const string PersonalScopeId = "personal";

    readonly ISharingClient? client;
    readonly ISignIn? signIn;
    readonly Func<Task> syncAsync;
    readonly Func<Exception, string> describeError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTeamSwitcher))]
    bool teamsEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveTeam))]
    [NotifyPropertyChangedFor(nameof(ActiveTeamLabel))]
    string? activeTeamId;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RenameTeamCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteTeamCommand))]
    [NotifyCanExecuteChangedFor(nameof(InviteMemberCommand))]
    [NotifyCanExecuteChangedFor(nameof(LeaveTeamCommand))]
    [NotifyCanExecuteChangedFor(nameof(UpsertRoleCommand))]
    TeamInfo? selectedTeam;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateTeamCommand))]
    string newTeamName = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RenameTeamCommand))]
    string renameTeamName = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InviteMemberCommand))]
    string newMemberEmail = "";

    [ObservableProperty]
    string newMemberRole = "member";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UpsertRoleCommand))]
    string newRoleName = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyMemberRoleCommand))]
    [NotifyCanExecuteChangedFor(nameof(TransferOwnershipCommand))]
    TeamMember? selectedMember;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTransferToTarget))]
    [NotifyCanExecuteChangedFor(nameof(TransferOwnershipToTargetCommand))]
    TeamMember? transferTargetMember;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyMemberRoleCommand))]
    string selectedMemberRole = "member";

    [ObservableProperty]
    string dialogMessage = "";

    [ObservableProperty]
    bool isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTeamDetail))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyTeamDetail))]
    bool isCreatingTeam;

    public TeamsViewModel(
        ISharingClient? client,
        ISignIn? signIn,
        Func<Task> syncAsync,
        Func<Exception, string> describeError)
    {
        this.client = client;
        this.signIn = signIn;
        this.syncAsync = syncAsync;
        this.describeError = describeError;
        teamsEnabled = client != null;

        SignInCommand = new(() => RunAsync(SignInHereAsync), () => ShowSignIn);
        RefreshCommand = new(() => RunAsync(RefreshCoreAsync));
        BeginCreateTeamCommand = new(() =>
        {
            NewTeamName = "";
            IsCreatingTeam = true;
        }, () => IsSignedIn);
        CancelCreateTeamCommand = new(() =>
        {
            IsCreatingTeam = false;
            NewTeamName = "";
        });
        CreateTeamCommand = new(() => RunAsync(CreateTeamAsync), () => IsSignedIn && !string.IsNullOrWhiteSpace(NewTeamName));
        RenameTeamCommand = new(() => RunAsync(RenameTeamAsync), () => CanRenameTeam && !string.IsNullOrWhiteSpace(RenameTeamName));
        DeleteTeamCommand = new(() => RunAsync(DeleteTeamAsync), () => CanDeleteTeam);
        InviteMemberCommand = new(() => RunAsync(InviteMemberAsync), () => CanInviteMember && !string.IsNullOrWhiteSpace(NewMemberEmail));
        ResendInviteCommand = new(m => RunAsync(() => ResendInviteAsync(m)), m => m is { IsInvited: true } && CanInviteMember);
        RemoveMemberCommand = new(m => RunAsync(() => RemoveMemberAsync(m)), m => m != null && CanRemoveMember);
        ApplyMemberRoleCommand = new(() => RunAsync(ApplyMemberRoleAsync), () => CanEditSelectedMemberRole);
        TransferOwnershipCommand = new(() => RunAsync(() => TransferOwnershipToAsync(SelectedMember)), () => CanTransferSelectedMember);
        TransferOwnershipToTargetCommand = new(() => RunAsync(() => TransferOwnershipToAsync(TransferTargetMember)), () => CanTransferToTarget);
        LeaveTeamCommand = new(() => RunAsync(LeaveTeamAsync), () => CanLeaveTeam);
        AcceptInvitationCommand = new(i => RunAsync(() => AnswerInvitationAsync(i, accept: true)), i => i != null);
        DeclineInvitationCommand = new(i => RunAsync(() => AnswerInvitationAsync(i, accept: false)), i => i != null);
        UpsertRoleCommand = new(() => RunAsync(UpsertRoleAsync), () => CanManageRoles && !string.IsNullOrWhiteSpace(NewRoleName));
        DeleteRoleCommand = new(r => RunAsync(() => DeleteRoleAsync(r)), r => r is { IsBuiltIn: false } && CanManageRoles);
        SwitchTeamCommand = new(SwitchTeamAsync);

        foreach (var p in AssignablePermissions)
            RolePermissionChoices.Add(new PermissionChoice(p));
    }

    public static IReadOnlyList<string> AssignablePermissions { get; } =
    [
        "team:read",
        "team:share",
        "member:invite",
        "member:remove_member",
        "role:manage_roles",
        "collection:share",
    ];

    public bool IsConfigured => client != null;
    public bool IsSignedIn => signIn?.Account != null;
    public bool ShowSignIn => IsConfigured && !IsSignedIn;
    public bool ShowTeamSwitcher => IsConfigured && TeamsEnabled && IsSignedIn;
    public TeamInfo? ActiveTeam => string.IsNullOrEmpty(ActiveTeamId) || ActiveTeamId == PersonalScopeId
        ? null
        : Teams.FirstOrDefault(t => t.Id == ActiveTeamId);
    public string ActiveTeamLabel => GetTeamLabel(ActiveTeamId);

    public string GetTeamLabel(string? teamId) => teamId switch
    {
        null or "" => "All workspaces",
        PersonalScopeId => "Personal",
        var id => Teams.FirstOrDefault(t => t.Id == id)?.Name ?? "All workspaces"
    };

    public ObservableCollection<TeamInfo> Teams { get; } = new();
    public ObservableCollection<TeamMember> Members { get; } = new();
    public ObservableCollection<TeamMember> TransferableMembers { get; } = new();
    public ObservableCollection<TeamInvitation> Invitations { get; } = new();
    public ObservableCollection<TeamRoleInfo> Roles { get; } = new();
    public ObservableCollection<string> AssignableMemberRoles { get; } = new(["admin", "member"]);
    public ObservableCollection<PermissionChoice> RolePermissionChoices { get; } = new();

    public Func<string, Task<bool>>? ConfirmAsync { get; set; }
    public Func<string?, Task<bool>>? BeforeSwitchTeamAsync { get; set; }

    public bool CanRenameTeam => HasPermission("team:share");
    public bool CanDeleteTeam => HasPermission("team:delete");
    public bool CanInviteMember => HasPermission("member:invite");
    public bool CanChooseInviteRole => CanInviteMember && (CanTransferOwnership || CanManageRoles);
    public bool CanRemoveMember => HasPermission("member:remove_member");
    public bool CanManageRoles => HasPermission("role:manage_roles");
    public bool CanTransferOwnership => string.Equals(SelectedTeam?.Role, "owner", StringComparison.OrdinalIgnoreCase);
    public bool CanEditSelectedMemberRole => SelectedTeam != null && SelectedMember != null
        && !string.Equals(SelectedMember.Role, "owner", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(SelectedMember.Role, "invited", StringComparison.OrdinalIgnoreCase)
        && (CanTransferOwnership || CanManageRoles)
        && !string.IsNullOrWhiteSpace(SelectedMemberRole);
    public bool CanTransferSelectedMember => CanTransferOwnership && SelectedMember != null
        && !string.Equals(SelectedMember.Role, "owner", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(SelectedMember.Role, "invited", StringComparison.OrdinalIgnoreCase);
    public bool HasTransferableMembers => TransferableMembers.Count > 0;
    public bool CanTransferToTarget => CanTransferOwnership && TransferTargetMember != null
        && !string.Equals(TransferTargetMember.Role, "owner", StringComparison.OrdinalIgnoreCase)
        && !string.Equals(TransferTargetMember.Role, "invited", StringComparison.OrdinalIgnoreCase);
    public bool CanLeaveTeam => SelectedTeam != null && !string.Equals(SelectedTeam.Role, "owner", StringComparison.OrdinalIgnoreCase);

    public bool ShowTeamDetail => !IsCreatingTeam && SelectedTeam != null;
    public bool ShowEmptyTeamDetail => !IsCreatingTeam && SelectedTeam == null;

    public AsyncRelayCommand SignInCommand { get; }
    public AsyncRelayCommand RefreshCommand { get; }
    public RelayCommand BeginCreateTeamCommand { get; }
    public RelayCommand CancelCreateTeamCommand { get; }
    public AsyncRelayCommand CreateTeamCommand { get; }
    public AsyncRelayCommand RenameTeamCommand { get; }
    public AsyncRelayCommand DeleteTeamCommand { get; }
    public AsyncRelayCommand InviteMemberCommand { get; }
    public AsyncRelayCommand<TeamMember?> ResendInviteCommand { get; }
    public AsyncRelayCommand<TeamMember?> RemoveMemberCommand { get; }
    public AsyncRelayCommand ApplyMemberRoleCommand { get; }
    public AsyncRelayCommand TransferOwnershipCommand { get; }
    public AsyncRelayCommand TransferOwnershipToTargetCommand { get; }
    public AsyncRelayCommand LeaveTeamCommand { get; }
    public AsyncRelayCommand<TeamInvitation?> AcceptInvitationCommand { get; }
    public AsyncRelayCommand<TeamInvitation?> DeclineInvitationCommand { get; }
    public AsyncRelayCommand UpsertRoleCommand { get; }
    public AsyncRelayCommand<TeamRoleInfo?> DeleteRoleCommand { get; }
    public AsyncRelayCommand<string?> SwitchTeamCommand { get; }

    async Task SwitchTeamAsync(string? id)
    {
        var next = string.IsNullOrWhiteSpace(id) ? null : id;
        if (next == ActiveTeamId) return;
        if (BeforeSwitchTeamAsync != null && !await BeforeSwitchTeamAsync(next)) return;
        ActiveTeamId = next;
    }

    bool HasPermission(string perm) =>
        SelectedTeam?.Permissions?.Contains(perm, StringComparer.OrdinalIgnoreCase) == true;

    partial void OnSelectedTeamChanged(TeamInfo? value)
    {
        if (value != null) IsCreatingTeam = false;
        OnPropertyChanged(nameof(ShowTeamDetail));
        OnPropertyChanged(nameof(ShowEmptyTeamDetail));
        RenameTeamName = value?.Name ?? "";
        RaiseCapabilities();
        if (value != null)
            _ = RunAsync(() => LoadSelectedTeamDetailsAsync(value.Id));
        else
        {
            Members.Clear();
            TransferableMembers.Clear();
            TransferTargetMember = null;
            Roles.Clear();
        }
    }

    partial void OnSelectedMemberChanged(TeamMember? value)
    {
        if (value != null && !string.Equals(value.Role, "owner", StringComparison.OrdinalIgnoreCase) && !string.Equals(value.Role, "invited", StringComparison.OrdinalIgnoreCase))
            SelectedMemberRole = value.Role;
        OnPropertyChanged(nameof(CanEditSelectedMemberRole));
        OnPropertyChanged(nameof(CanTransferSelectedMember));
        ApplyMemberRoleCommand.NotifyCanExecuteChanged();
        TransferOwnershipCommand.NotifyCanExecuteChanged();
    }

    public void NotifyAuthChanged()
    {
        OnPropertyChanged(nameof(IsSignedIn));
        OnPropertyChanged(nameof(ShowSignIn));
        OnPropertyChanged(nameof(ShowTeamSwitcher));
        OnPropertyChanged(nameof(ActiveTeam));
        OnPropertyChanged(nameof(ActiveTeamLabel));
        SignInCommand.NotifyCanExecuteChanged();
        BeginCreateTeamCommand.NotifyCanExecuteChanged();
        CreateTeamCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Profiles (ADR 0034): after a sign-in, true when the window is leaving for the account's profile or the user cancelled.</summary>
    public Func<Task<bool>>? SignedIn { get; set; }

    /// <summary>True while deciding whether to move to the account's profile, so background sync waits.</summary>
    public bool IsMoving { get; private set; }

    async Task SignInHereAsync()
    {
        if (signIn == null) return;
        await signIn.SignInAsync();
        if (SignedIn != null)
        {
            IsMoving = true; // the sync timer keeps ticking while the profiles ask "copy or start empty"
            try
            {
                if (await SignedIn()) return;
            }
            finally { IsMoving = false; }
        }
        NotifyAuthChanged();
        await RefreshStatusAndTeamsAsync();
        await syncAsync();
    }

    public async Task RefreshStatusAndTeamsAsync()
    {
        if (client == null || !IsSignedIn)
        {
            TeamsEnabled = client != null;
            Teams.Clear();
            Invitations.Clear();
            Members.Clear();
            TransferableMembers.Clear();
            TransferTargetMember = null;
            Roles.Clear();
            ActiveTeamId = null;
            return;
        }

        try
        {
            var status = await client.GetStatusAsync();
            TeamsEnabled = status.TeamsEnabled;
            if (!TeamsEnabled)
            {
                Teams.Clear();
                Invitations.Clear();
                ActiveTeamId = null;
                return;
            }
            await RefreshCoreAsync();
        }
        catch (Exception)
        {
            // Keep prior state on transient sync errors
        }
    }

    public async Task UpdateMemberRoleAsync(TeamMember? member, string role)
    {
        if (member == null || SelectedTeam == null || client == null) return;
        await RunAsync(async () =>
        {
            await client.UpdateTeamMemberRoleAsync(SelectedTeam.Id, member.Email, role);
            await RefreshCoreAsync();
        });
    }

    async Task RefreshCoreAsync()
    {
        if (client == null || !IsSignedIn) return;
        var selectedId = SelectedTeam?.Id;
        var list = await client.ListTeamsAsync();
        var invites = await client.TeamInvitationsAsync();

        SyncCollection(Teams, list, SameTeam);
        SyncCollection(Invitations, invites, (a, b) => a == b);

        if (!string.IsNullOrEmpty(ActiveTeamId) && ActiveTeamId != PersonalScopeId && Teams.All(t => t.Id != ActiveTeamId))
            ActiveTeamId = null;
        OnPropertyChanged(nameof(ActiveTeam));
        OnPropertyChanged(nameof(ActiveTeamLabel));

        var nextSelected = selectedId != null ? Teams.FirstOrDefault(t => t.Id == selectedId) : Teams.FirstOrDefault();
        nextSelected ??= Teams.FirstOrDefault();
        if (!SameTeam(SelectedTeam, nextSelected))
            SelectedTeam = nextSelected;
        else if (SelectedTeam != null)
            await LoadSelectedTeamDetailsAsync(SelectedTeam.Id);
    }

    async Task LoadSelectedTeamDetailsAsync(string teamId)
    {
        if (client == null) return;
        var members = await client.TeamMembersAsync(teamId);
        var roles = await client.TeamRolesAsync(teamId);
        if (SelectedTeam?.Id != teamId) return;

        var selectedEmail = SelectedMember?.Email;
        SyncCollection(Members, members, (a, b) => a == b);
        if (selectedEmail != null)
        {
            var match = Members.FirstOrDefault(m => string.Equals(m.Email, selectedEmail, StringComparison.OrdinalIgnoreCase));
            if (match != SelectedMember) SelectedMember = match;
        }

        var transferable = members
            .Where(m => !m.IsInvited && !string.Equals(m.Role, "owner", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var prevTargetEmail = TransferTargetMember?.Email;
        SyncCollection(TransferableMembers, transferable, (a, b) => a == b);
        TransferTargetMember = (prevTargetEmail != null
            ? TransferableMembers.FirstOrDefault(m => string.Equals(m.Email, prevTargetEmail, StringComparison.OrdinalIgnoreCase))
            : null) ?? TransferableMembers.FirstOrDefault();
        OnPropertyChanged(nameof(HasTransferableMembers));
        OnPropertyChanged(nameof(CanTransferToTarget));
        TransferOwnershipToTargetCommand.NotifyCanExecuteChanged();

        SyncCollection(Roles, roles, SameRole);

        var nextAssignable = new List<string>();
        if (CanTransferOwnership) nextAssignable.Add("admin");
        nextAssignable.Add("member");
        foreach (var r in roles)
        {
            if (!r.IsBuiltIn && !nextAssignable.Contains(r.Name, StringComparer.OrdinalIgnoreCase))
                nextAssignable.Add(r.Name);
        }
        SyncCollection(AssignableMemberRoles, nextAssignable, (a, b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase));
        if (!AssignableMemberRoles.Contains(NewMemberRole, StringComparer.OrdinalIgnoreCase))
            NewMemberRole = "member";
    }

    static bool SameTeam(TeamInfo? a, TeamInfo? b) =>
        a is null && b is null ||
        (a is not null && b is not null &&
         a.Id == b.Id &&
         a.Name == b.Name &&
         a.Role == b.Role &&
         a.CreatedBy == b.CreatedBy &&
         SeqEqual(a.Permissions, b.Permissions));

    static bool SameRole(TeamRoleInfo? a, TeamRoleInfo? b) =>
        a is null && b is null ||
        (a is not null && b is not null &&
         a.Name == b.Name &&
         a.IsBuiltIn == b.IsBuiltIn &&
         SeqEqual(a.Permissions, b.Permissions));

    static bool SeqEqual(IReadOnlyList<string>? a, IReadOnlyList<string>? b) =>
        ReferenceEquals(a, b) || (a != null && b != null && a.SequenceEqual(b));

    static void SyncCollection<T>(ObservableCollection<T> target, IReadOnlyList<T> incoming, Func<T, T, bool> same)
    {
        if (target.Count == incoming.Count)
        {
            var allSame = true;
            for (var i = 0; i < target.Count; i++)
            {
                if (!same(target[i], incoming[i])) { allSame = false; break; }
            }
            if (allSame) return;
        }

        // Update existing slots in place where possible, then add/remove tail to avoid clearing selection.
        var common = Math.Min(target.Count, incoming.Count);
        for (var i = 0; i < common; i++)
        {
            if (!same(target[i], incoming[i]))
                target[i] = incoming[i];
        }
        while (target.Count > incoming.Count)
            target.RemoveAt(target.Count - 1);
        for (var i = common; i < incoming.Count; i++)
            target.Add(incoming[i]);
    }

    async Task ApplyMemberRoleAsync()
    {
        if (SelectedTeam == null || SelectedMember == null || client == null) return;
        await client.UpdateTeamMemberRoleAsync(SelectedTeam.Id, SelectedMember.Email, SelectedMemberRole);
        await RefreshCoreAsync();
    }

    async Task TransferOwnershipToAsync(TeamMember? target)
    {
        if (SelectedTeam == null || target == null || client == null) return;
        if (ConfirmAsync != null && !await ConfirmAsync($"Transfer ownership of \"{SelectedTeam.Name}\" to {target.Email}? You will become an admin."))
            return;
        await client.TransferTeamOwnershipAsync(SelectedTeam.Id, target.Email);
        await RefreshCoreAsync();
    }

    async Task CreateTeamAsync()
    {
        var created = await client!.CreateTeamAsync(NewTeamName.Trim());
        NewTeamName = "";
        IsCreatingTeam = false;
        await RefreshCoreAsync();
        SelectedTeam = Teams.FirstOrDefault(t => t.Id == created.Id) ?? created;
    }

    async Task RenameTeamAsync()
    {
        if (SelectedTeam == null) return;
        await client!.RenameTeamAsync(SelectedTeam.Id, RenameTeamName.Trim());
        await RefreshCoreAsync();
    }

    async Task DeleteTeamAsync()
    {
        if (SelectedTeam == null) return;
        if (ConfirmAsync != null && !await ConfirmAsync($"Delete team \"{SelectedTeam.Name}\"? Members will lose team-shared collection access."))
            return;
        await client!.DeleteTeamAsync(SelectedTeam.Id);
        SelectedTeam = null;
        await RefreshCoreAsync();
        await syncAsync();
    }

    async Task InviteMemberAsync()
    {
        if (SelectedTeam == null) return;
        var email = NewMemberEmail.Trim();
        if (!IsValidEmail(email))
        {
            DialogMessage = "Enter a valid email address.";
            return;
        }
        var role = CanChooseInviteRole && !string.IsNullOrWhiteSpace(NewMemberRole) ? NewMemberRole : null;
        await client!.InviteTeamMemberAsync(SelectedTeam.Id, email, role);
        NewMemberEmail = "";
        NewMemberRole = "member";
        await LoadSelectedTeamDetailsAsync(SelectedTeam.Id);
    }

    internal static bool IsValidEmail(string email)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Length is < 3 or > 254)
            return false;
        if (!MailAddress.TryCreate(email, out var parsed) || !string.Equals(parsed.Address, email, StringComparison.Ordinal))
            return false;
        var at = email.IndexOf('@');
        var domain = email[(at + 1)..];
        return domain.Contains('.') && !domain.StartsWith('.') && !domain.EndsWith('.') && !domain.Contains("..");
    }

    async Task ResendInviteAsync(TeamMember? member)
    {
        if (SelectedTeam == null || member is not { IsInvited: true }) return;
        await client!.ResendTeamInviteAsync(SelectedTeam.Id, member.Email);
        DialogMessage = $"Invitation resent to {member.Email}.";
    }

    async Task RemoveMemberAsync(TeamMember? member)
    {
        if (SelectedTeam == null || member == null) return;
        await client!.RemoveTeamMemberAsync(SelectedTeam.Id, member.Email);
        await LoadSelectedTeamDetailsAsync(SelectedTeam.Id);
    }

    async Task LeaveTeamAsync()
    {
        if (SelectedTeam == null) return;
        if (ConfirmAsync != null && !await ConfirmAsync($"Leave team \"{SelectedTeam.Name}\"?"))
            return;
        await client!.RemoveTeamMemberAsync(SelectedTeam.Id, "me");
        SelectedTeam = null;
        await RefreshCoreAsync();
        await syncAsync();
    }

    async Task AnswerInvitationAsync(TeamInvitation? invite, bool accept)
    {
        if (invite == null || client == null) return;
        if (accept) await client.AcceptTeamInvitationAsync(invite.TeamId);
        else await client.DeclineTeamInvitationAsync(invite.TeamId);
        await RefreshCoreAsync();
        if (accept) await syncAsync();
    }

    async Task UpsertRoleAsync()
    {
        if (SelectedTeam == null) return;
        var selectedPerms = RolePermissionChoices.Where(c => c.IsSelected).Select(c => c.Name).ToList();
        await client!.UpsertTeamRoleAsync(SelectedTeam.Id, NewRoleName.Trim(), selectedPerms);
        NewRoleName = "";
        await LoadSelectedTeamDetailsAsync(SelectedTeam.Id);
    }

    async Task DeleteRoleAsync(TeamRoleInfo? role)
    {
        if (SelectedTeam == null || role == null || role.IsBuiltIn) return;
        await client!.DeleteTeamRoleAsync(SelectedTeam.Id, role.Name);
        await LoadSelectedTeamDetailsAsync(SelectedTeam.Id);
    }

    async Task RunAsync(Func<Task> action)
    {
        DialogMessage = "";
        IsBusy = true;
        try { await action(); }
        catch (Exception e)
        {
            DialogMessage = e switch
            {
                SharingException { Status: HttpStatusCode.NotFound } s when s.Message is "Not Found" or "" =>
                    "This sharing server does not support Teams yet (404). Run Ghostman.Server from this branch and point sharing.json to it.",
                SharingException { Status: not HttpStatusCode.Unauthorized, IsKillSwitchActive: false, IsClientOutdated: false } s => s.Message,
                _ => describeError(e),
            };
        }
        finally
        {
            IsBusy = false;
            RaiseCapabilities();
        }
    }

    void RaiseCapabilities()
    {
        OnPropertyChanged(nameof(CanRenameTeam));
        OnPropertyChanged(nameof(CanDeleteTeam));
        OnPropertyChanged(nameof(CanInviteMember));
        OnPropertyChanged(nameof(CanChooseInviteRole));
        OnPropertyChanged(nameof(CanRemoveMember));
        OnPropertyChanged(nameof(CanManageRoles));
        OnPropertyChanged(nameof(CanTransferOwnership));
        OnPropertyChanged(nameof(CanEditSelectedMemberRole));
        OnPropertyChanged(nameof(CanTransferSelectedMember));
        OnPropertyChanged(nameof(HasTransferableMembers));
        OnPropertyChanged(nameof(CanTransferToTarget));
        OnPropertyChanged(nameof(CanLeaveTeam));
        RenameTeamCommand.NotifyCanExecuteChanged();
        DeleteTeamCommand.NotifyCanExecuteChanged();
        InviteMemberCommand.NotifyCanExecuteChanged();
        ResendInviteCommand.NotifyCanExecuteChanged();
        RemoveMemberCommand.NotifyCanExecuteChanged();
        ApplyMemberRoleCommand.NotifyCanExecuteChanged();
        TransferOwnershipCommand.NotifyCanExecuteChanged();
        TransferOwnershipToTargetCommand.NotifyCanExecuteChanged();
        LeaveTeamCommand.NotifyCanExecuteChanged();
        UpsertRoleCommand.NotifyCanExecuteChanged();
        DeleteRoleCommand.NotifyCanExecuteChanged();
    }
}

public partial class PermissionChoice(string name) : ObservableObject
{
    public string Name { get; } = name;

    [ObservableProperty]
    bool isSelected;
}
