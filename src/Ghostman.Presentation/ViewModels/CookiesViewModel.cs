using System.Collections.ObjectModel;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Ghostman.Core.Http;

namespace Ghostman.ViewModels;

/// <summary>
/// Shows, adds, edits and deletes the cookies the executor keeps between requests (ADR 0023), in the response's Cookies tab (ADR 0026).
/// The jar is kept between runs when Settings says so (ADR 0077); the list is refreshed after every send.
/// </summary>
public partial class CookiesViewModel : ObservableObject
{
    readonly CookieContainer jar;
    readonly Func<bool> kept;

    public CookiesViewModel(CookieContainer jar, Func<bool>? kept = null)
    {
        this.jar = jar;
        this.kept = kept ?? (() => false);
        DeleteCommand = new(o => { if (o is CookieRow row) { Expire(row.Cookie); Refresh(); } }, o => o is CookieRow);
        EditCommand = new(o => { if (o is CookieRow row) Open(row.Cookie.Domain, ManualCookies.Format(jar, row.Cookie), row.Cookie); }, o => o is CookieRow);
        Items.CollectionChanged += (_, _) => OnPropertyChanged(nameof(Header));
    }

    public ObservableCollection<CookieRow> Items { get; } = new();
    public RelayCommand<object?> DeleteCommand { get; }
    public RelayCommand<object?> EditCommand { get; }

    // The cookie editor (#244): a domain and the cookie as a Set-Cookie line, as in Postman.
    Cookie? editing;
    [ObservableProperty] bool isEditing;
    [ObservableProperty] string editDomain = "";
    [ObservableProperty] string editText = "";
    [ObservableProperty] string? editError;

    /// <summary>Opens the editor for a new cookie, on the selected cookie's domain when one is selected.</summary>
    [RelayCommand]
    void Add(object? selected) => Open((selected as CookieRow)?.Cookie.Domain ?? "", "name=value; Path=/", null);

    void Open(string domain, string text, Cookie? cookie)
    {
        (editing, EditDomain, EditText, EditError, IsEditing) = (cookie, domain.TrimStart('.'), text, null, true);
    }

    [RelayCommand]
    void SaveEdit()
    {
        EditError = ManualCookies.Set(jar, EditDomain, EditText, editing);
        if (EditError != null) return;
        (editing, IsEditing) = (null, false);
        Refresh();
    }

    [RelayCommand]
    void CancelEdit() => (editing, EditError, IsEditing) = (null, null, false);

    [RelayCommand]
    void Clear()
    {
        foreach (Cookie c in jar.GetAllCookies()) Expire(c);
        Refresh();
    }

    /// <summary>The tab's header: "Cookies", with the count once there are any.</summary>
    public string Header => Items.Count == 0 ? "Cookies" : $"Cookies ({Items.Count})";

    /// <summary>What happens to the jar when Ghostman closes, for the tab's caption.</summary>
    public string Lifetime => "Kept from responses and sent with later requests to the same site. "
        + (kept() ? "Kept between runs." : "Cleared when Ghostman closes.");

    public void Refresh()
    {
        OnPropertyChanged(nameof(Lifetime));
        Items.Clear();
        foreach (var c in jar.GetAllCookies().Where(c => !c.Expired).OrderBy(c => c.Domain).ThenBy(c => c.Name)) Items.Add(new(c));
    }

    // CookieContainer has no Remove. GetAllCookies hands out the stored instances, and the jar drops expired ones.
    // (Adding an expired copy does not work: a copy with an explicit Domain is keyed apart from a host-only cookie.)
    static void Expire(Cookie c) => c.Expired = true;
}

/// <summary>One cookie as the dialog shows it; a session cookie has no expiry date.</summary>
public record CookieRow(Cookie Cookie)
{
    public string Domain => Cookie.Domain;
    public string Name => Cookie.Name;
    public string Value => Cookie.Value;
    public string Path => Cookie.Path;
    public string Expires => Cookie.Expires == DateTime.MinValue ? "Session" : Cookie.Expires.ToString("g");
    public bool Secure => Cookie.Secure;
    public bool HttpOnly => Cookie.HttpOnly;
}
