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

/// <summary>
/// A {{variable}} in an environment, a collection or the globals (ADR 0024). A secret is masked on screen and left out of exports.
/// <see cref="KeyValue.Value"/> is the current value: what requests use and scripts write, and it stays on this device.
/// <see cref="Initial"/> is the only value exports and sync carry (ADR 0095).
/// </summary>
public class Variable : KeyValue
{
    bool secret;
    string initial = "";

    public bool Secret { get => secret; set => Set(ref secret, value); }

    /// <summary>The shared value. Empty unless set on purpose, so a value only a script wrote never leaves the device.</summary>
    public string Initial { get => initial; set => Set(ref initial, value); }

    /// <summary>The user typed a new initial value: the current value follows as long as it was not overridden.</summary>
    public void EditInitial(string text)
    {
        if (Value == Initial) Value = text;
        Initial = text;
    }
}

/// <summary>A multipart form-data field: either text, or a file whose path is in <see cref="KeyValue.Value"/>.</summary>
public class FormField : KeyValue
{
    bool isFile;

    public bool IsFile { get => isFile; set => Set(ref isFile, value); }
}
