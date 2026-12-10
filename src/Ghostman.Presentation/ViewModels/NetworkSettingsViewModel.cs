using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

/// <summary>
/// The Proxy and Certificates categories of Settings (ADR 0076). Lists are replaced, never changed in place, so a
/// request being sent meanwhile never sees one half edited.
/// </summary>
public partial class NetworkSettingsViewModel : ObservableObject
{
    readonly RequestSettings settings;

    public NetworkSettingsViewModel(RequestSettings settings)
    {
        this.settings = settings;
        Certificates = new(settings.ClientCertificates.Select(c => new ClientCertificateRow(c, this)));
    }

    /// <summary>Set by the view: asks for a file (the title says which), null when cancelled.</summary>
    public Func<string, Task<string?>>? AskCertificateFile { get; set; }

    public ProxySettings Proxy => settings.Proxy;

    public static IReadOnlyList<ProxyMode> ProxyModes { get; } = Enum.GetValues<ProxyMode>();

    public ProxyMode ProxyMode
    {
        get => settings.Proxy.Mode;
        set
        {
            if (settings.Proxy.Mode == value) return;
            settings.Proxy.Mode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsManualProxy));
        }
    }

    public bool IsManualProxy => ProxyMode == ProxyMode.Manual;

    /// <summary>Hosts that skip the manual proxy, one per line.</summary>
    public string ProxyBypassText
    {
        get => string.Join(Environment.NewLine, settings.Proxy.Bypass);
        set
        {
            settings.Proxy.Bypass = Lines(value);
            OnPropertyChanged();
        }
    }

    /// <summary>CA certificate files, one path per line.</summary>
    public string CaPathsText
    {
        get => string.Join(Environment.NewLine, settings.CaCertificatePaths);
        set
        {
            settings.CaCertificatePaths = Lines(value);
            OnPropertyChanged();
        }
    }

    public ObservableCollection<ClientCertificateRow> Certificates { get; }

    [RelayCommand]
    void AddCertificate()
    {
        Certificates.Add(new ClientCertificateRow(new ClientCertificate(), this));
        Commit();
    }

    [RelayCommand]
    void RemoveCertificate(ClientCertificateRow? row)
    {
        if (row != null && Certificates.Remove(row)) Commit();
    }

    [RelayCommand]
    async Task AddCaFile()
    {
        if (AskCertificateFile == null || await AskCertificateFile("Select a CA certificate (PEM)") is not { Length: > 0 } path) return;
        CaPathsText = string.Join(Environment.NewLine, settings.CaCertificatePaths.Append(path));
    }

    internal void Commit() => settings.ClientCertificates = [.. Certificates.Select(r => r.Model)];

    static List<string> Lines(string text) =>
        [.. text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];
}

/// <summary>One client certificate in Settings. Every edit makes a new model, swapped into the settings in one step.</summary>
public partial class ClientCertificateRow : ObservableObject
{
    readonly NetworkSettingsViewModel owner;

    internal ClientCertificateRow(ClientCertificate model, NetworkSettingsViewModel owner)
    {
        Model = model;
        this.owner = owner;
    }

    internal ClientCertificate Model { get; private set; }

    public string Host { get => Model.Host; set => Edit(c => c.Host = value.Trim()); }
    public string PfxPath { get => Model.PfxPath; set => Edit(c => c.PfxPath = value.Trim()); }
    public string CrtPath { get => Model.CrtPath; set => Edit(c => c.CrtPath = value.Trim()); }
    public string KeyPath { get => Model.KeyPath; set => Edit(c => c.KeyPath = value.Trim()); }
    public string Passphrase { get => Model.Passphrase; set => Edit(c => c.Passphrase = value); }

    void Edit(Action<ClientCertificate> change, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        var next = new ClientCertificate { Host = Model.Host, PfxPath = Model.PfxPath, CrtPath = Model.CrtPath, KeyPath = Model.KeyPath, Passphrase = Model.Passphrase };
        change(next);
        Model = next;
        owner.Commit();
        OnPropertyChanged(property);
    }

    [RelayCommand]
    void Remove() => owner.RemoveCertificateCommand.Execute(this);

    [RelayCommand]
    async Task BrowsePfx()
    {
        if (await Ask("Select a client certificate (PFX / P12)") is { } path) PfxPath = path;
    }

    [RelayCommand]
    async Task BrowseCrt()
    {
        if (await Ask("Select a client certificate (PEM)") is { } path) CrtPath = path;
    }

    [RelayCommand]
    async Task BrowseKey()
    {
        if (await Ask("Select the certificate's private key (PEM)") is { } path) KeyPath = path;
    }

    async Task<string?> Ask(string title) =>
        owner.AskCertificateFile == null ? null : await owner.AskCertificateFile(title) is { Length: > 0 } path ? path : null;
}
