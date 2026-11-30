using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

/// <summary>
/// The auth and scripts of a collection or folder, which the requests inside inherit (ADR 0036), and for a
/// collection its variables. Auth and scripts are a working copy, written back by <see cref="Apply"/>;
/// variables are edited in place, as before (ADR 0024).
/// </summary>
public partial class ParentSettingsViewModel : ObservableObject
{
    readonly IRequestParent target;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreRequestScriptColoured))]
    string preRequestScript;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PostResponseScriptColoured))]
    string postResponseScript;

    /// <param name="scope">Gives the {{variable}} and script-completion names of the collection the target is in.</param>
    public ParentSettingsViewModel(IRequestParent target, VariablesViewModel scope)
    {
        this.target = target;
        Scope = scope;
        Auth = target.Auth?.Clone() ?? new AuthDef { Type = NotSet };
        preRequestScript = target.PreRequestScript ?? "";
        postResponseScript = target.PostResponseScript ?? "";
        if (target is INotifyPropertyChanged npc) npc.PropertyChanged += OnTargetPropertyChanged;
    }

    public IRequestParent Target => target;
    public string Name => target.Name;
    public bool IsCollection => target is Collection;
    public string Title => RequestParents.Label(target);
    public VariablesViewModel Scope { get; }

    void OnTargetPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IRequestParent.Name) or "" or null)
        {
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(Title));
        }
    }

    public void Unhook()
    {
        if (target is INotifyPropertyChanged npc) npc.PropertyChanged -= OnTargetPropertyChanged;
    }

    /// <summary>A collection's own variables; null for a folder, which has none.</summary>
    public ObservableCollection<Variable>? Variables => (target as Collection)?.Variables;

    /// <summary>A collection has nothing above it to inherit from.</summary>
    public AuthType[] AuthTypes => IsCollection ? [.. RequestEditorViewModel.AuthTypes.Where(t => t != AuthType.Inherit)] : RequestEditorViewModel.AuthTypes;

    public AuthDef Auth { get; }

    public ColouredText? PreRequestScriptColoured => RequestEditorViewModel.ScriptColoured(PreRequestScript);
    public ColouredText? PostResponseScriptColoured => RequestEditorViewModel.ScriptColoured(PostResponseScript);

    // What "not set" reads as: a collection sends none, a folder inherits.
    AuthType NotSet => IsCollection ? AuthType.None : AuthType.Inherit;

    /// <summary>Writes the working copy back. An auth left at "not set" is stored as none at all, so an untouched folder does not look edited to sync.</summary>
    public void Apply()
    {
        target.Auth = Auth.Type == NotSet ? null : Auth.Clone();
        target.PreRequestScript = PreRequestScript;
        target.PostResponseScript = PostResponseScript;
    }
}
