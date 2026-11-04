using System.Runtime.InteropServices;
using Ghostman.Core.Http;
using Ghostman.Core.Models;
using Ghostman.Mvvm;

namespace Ghostman.ViewModels;

/// <summary>The Code dialog: the request as it would be sent, written as cURL, PowerShell, C# or fetch.</summary>
public class CodeViewModel : ObservableObject
{
    static string lastLanguage = CodeGenerator.Languages[0];   // the dialog opens on the language picked last time

    readonly RequestDef request;
    readonly EnvironmentSet? env;
    string notice = "";

    public CodeViewModel(RequestDef request, EnvironmentSet? env)
    {
        this.request = request.Clone();   // a snapshot: editing the tab meanwhile does not change the code shown
        this.env = env;
        CopyCommand = new(Copy);
    }

    public static string[] Languages => CodeGenerator.Languages;

    public string Language
    {
        get => lastLanguage;
        set { if (value == null || value == lastLanguage) return; lastLanguage = value; Raise(); Raise(nameof(Code)); Notice = ""; }
    }

    public string Code
    {
        get
        {
            try { return CodeGenerator.Generate(Language, request, env); }
            catch (Exception e) when (e is FormatException or UriFormatException or InvalidOperationException or ArgumentException)
            {
                return "This request cannot be sent yet: " + e.Message;
            }
        }
    }

    public string Notice { get => notice; private set => Set(ref notice, value); }

    public RelayCommand CopyCommand { get; }

    /// <summary>Set by the view: puts text on the clipboard.</summary>
    public Action<string>? CopyToClipboard { get; set; }

    void Copy()
    {
        try { CopyToClipboard?.Invoke(Code); Notice = "Copied to clipboard."; }
        catch (ExternalException e) { Notice = $"Could not copy: {e.Message}"; }
    }
}
