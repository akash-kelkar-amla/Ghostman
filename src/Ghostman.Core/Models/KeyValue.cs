using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Ghostman.Core.Models;

/// <summary>A key/value row (param, header, form field). Notifies so a value set from code, e.g. a picked file path, shows in grids.</summary>
public class KeyValue : INotifyPropertyChanged
{
    string key = "", value = "";
    bool enabled = true;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Key { get => key; set => Set(ref key, value); }
    public string Value { get => value; set => Set(ref this.value, value); }
    public bool Enabled { get => enabled; set => Set(ref enabled, value); }

    protected bool Set<T>(ref T field, T newValue, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, newValue)) return false;
        field = newValue;
        PropertyChanged?.Invoke(this, new(name));
        return true;
    }
}

/// <summary>A multipart form-data field: either text, or a file whose path is in <see cref="KeyValue.Value"/>.</summary>
public class FormField : KeyValue
{
    bool isFile;

    public bool IsFile { get => isFile; set => Set(ref isFile, value); }
}
