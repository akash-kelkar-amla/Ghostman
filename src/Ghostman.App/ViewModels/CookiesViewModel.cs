using System.Collections.ObjectModel;
using System.Net;
using Ghostman.Mvvm;

namespace Ghostman.ViewModels;

/// <summary>Shows and deletes the cookies the executor keeps between requests (ADR 0023). The jar is in memory only.</summary>
public class CookiesViewModel : ObservableObject
{
    readonly CookieContainer jar;

    public CookiesViewModel(CookieContainer jar)
    {
        this.jar = jar;
        OpenCommand = new(() => { Refresh(); DialogRequested?.Invoke(); });
        DeleteCommand = new(row => { Expire(row.Cookie); Refresh(); });
        ClearCommand = new(() => { foreach (Cookie c in jar.GetAllCookies()) Expire(c); Refresh(); });
    }

    public ObservableCollection<CookieRow> Items { get; } = new();
    public RelayCommand OpenCommand { get; }
    public RelayCommand<CookieRow> DeleteCommand { get; }
    public RelayCommand ClearCommand { get; }

    /// <summary>Raised by <see cref="OpenCommand"/>; the view shows the dialog.</summary>
    public event Action? DialogRequested;

    public void Refresh()
    {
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
