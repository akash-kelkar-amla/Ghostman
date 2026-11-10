using Ghostman.Core.Models;
using Ghostman.Core.Variables;

namespace Ghostman.Tests;

public class VariableResolverTests
{
    static EnvironmentSet Env(params (string key, string value, bool enabled)[] vars)
    {
        var env = new EnvironmentSet();
        foreach (var (k, v, e) in vars) env.Vars.Add(new Variable { Key = k, Value = v, Enabled = e });
        return env;
    }

    [Fact]
    public void Replaces_known_variable() =>
        Assert.Equal("http://x/a", VariableResolver.Resolve("{{base}}/a", Env(("base", "http://x", true))));

    [Fact]
    public void Tolerates_spaces_inside_braces() =>
        Assert.Equal("v", VariableResolver.Resolve("{{ k }}", Env(("k", "v", true))));

    [Fact]
    public void Leaves_unknown_variable_untouched() =>
        Assert.Equal("{{nope}}", VariableResolver.Resolve("{{nope}}", Env(("k", "v", true))));

    [Fact]
    public void Ignores_disabled_variable() =>
        Assert.Equal("{{k}}", VariableResolver.Resolve("{{k}}", Env(("k", "v", false))));

    [Fact]
    public void Returns_text_unchanged_without_environment() =>
        Assert.Equal("{{k}}", VariableResolver.Resolve("{{k}}", null));
}
