using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Http;
using Ghostman.Core.Models;

namespace Ghostman.ViewModels;

/// <summary>The Code dialog: the request as it would be sent, written as cURL, PowerShell, C# or fetch.</summary>
public partial class CodeViewModel : ObservableObject
{
    static string lastLanguage = CodeGenerator.Languages[0];   // the dialog opens on the language picked last time

    readonly RequestDef request;
    readonly EnvironmentSet? env;
    readonly RequestSettings? settings;

    [ObservableProperty]
    string notice = "";

    public CodeViewModel(RequestDef request, EnvironmentSet? env, RequestSettings? settings = null)
    {
        this.settings = settings;
        this.request = request.Clone();   // a snapshot: editing the tab meanwhile does not change the code shown
        this.env = env;
    }

    public static string[] Languages => CodeGenerator.Languages;

    public string Language
    {
        get => lastLanguage;
        set
        {
            if (value == null || value == lastLanguage) return;
            lastLanguage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Code));
            Notice = "";
        }
    }

    public string Code
    {
        get
        {
            try { return CodeGenerator.Generate(Language, request, env, settings); }
            catch (Exception e) when (e is FormatException or UriFormatException or InvalidOperationException or ArgumentException)
            {
                return "This request cannot be sent yet: " + e.Message;
            }
        }
    }

    /// <summary>Set by the view: puts text on the clipboard.</summary>
    public Action<string>? CopyToClipboard { get; set; }

    [RelayCommand]
    void Copy()
    {
        try { CopyToClipboard?.Invoke(Code); Notice = "Copied to clipboard."; }
        catch (ExternalException e) { Notice = $"Could not copy: {e.Message}"; }
    }
}
