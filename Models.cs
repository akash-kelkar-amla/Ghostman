using System.Collections.ObjectModel;

namespace Ghostman;

public class KeyValue { public string Key { get; set; } = ""; public string Value { get; set; } = ""; public bool Enabled { get; set; } = true; }

public class AuthDef
{
    public string Type { get; set; } = "None"; // None | Bearer | Basic | ApiKey
    public string Token { get; set; } = "";
    public string User { get; set; } = "";
    public string Pass { get; set; } = "";
    public string KeyName { get; set; } = "X-API-Key";
    public string KeyValue { get; set; } = "";
    public bool InQuery { get; set; }
}

public class RequestDef
{
    public string Name { get; set; } = "";
    public string Method { get; set; } = "GET";
    public string Url { get; set; } = "";
    public ObservableCollection<KeyValue> Params { get; set; } = new();
    public ObservableCollection<KeyValue> Headers { get; set; } = new();
    public string Body { get; set; } = "";
    public AuthDef Auth { get; set; } = new();
    public override string ToString() => string.IsNullOrEmpty(Name) ? $"{Method} {Url}" : Name;
}

public class Collection { public string Name { get; set; } = ""; public ObservableCollection<RequestDef> Requests { get; set; } = new(); public override string ToString() => Name; }

public class Env { public string Name { get; set; } = ""; public ObservableCollection<KeyValue> Vars { get; set; } = new(); public override string ToString() => Name; }

public class AppData
{
    public ObservableCollection<Collection> Collections { get; set; } = new();
    public ObservableCollection<Env> Envs { get; set; } = new();
    public ObservableCollection<RequestDef> History { get; set; } = new();
    public string ActiveEnv { get; set; } = "";
}
