using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Ghostman.Core.Models;

/// <summary>A key/value row (param, header, form field). Notifies so a value set from code, e.g. a picked file path, shows in grids.</summary>
public class KeyValue : INotifyPropertyChanged
{
    string key = "", value = "", description = "";
    bool enabled = true;

    public event PropertyChangedEventHandler? PropertyChanged;

    public KeyValue() { }
    public KeyValue(string key, string value, bool enabled = true, string description = "")
    {
        this.key = key;
        this.value = value;
        this.enabled = enabled;
        this.description = description;
    }

    public string Key { get => key; set => Set(ref key, value); }
    public string Value { get => value; set => Set(ref this.value, value); }
    public string Description { get => description; set => Set(ref description, value); }
    public bool Enabled { get => enabled; set => Set(ref enabled, value); }

    protected bool Set<T>(ref T field, T newValue, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, newValue)) return false;
        field = newValue;
        PropertyChanged?.Invoke(this, new(name));
        return true;
    }
}

/// <summary>A {{variable}} in an environment, a collection or the globals (ADR 0024). A secret is masked on screen and left out of exports.</summary>
public class Variable : KeyValue
{
    bool secret;

    public bool Secret { get => secret; set => Set(ref secret, value); }
}

/// <summary>A multipart form-data field: either text, or a file whose path is in <see cref="KeyValue.Value"/>.</summary>
public class FormField : KeyValue
{
    bool isFile;

    public bool IsFile { get => isFile; set => Set(ref isFile, value); }
}
