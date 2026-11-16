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

    [Fact]
    public void Early_fast_path_bypasses_regex_for_static_strings()
    {
        var staticText = "https://api.example.com/v1/users?page=1";
        var env = Env(("page", "2", true));
        var result = VariableResolver.Resolve(staticText, env);
        Assert.Same(staticText, result);
    }

    [Fact]
    public void Handles_null_and_empty_text()
    {
        var env = Env(("k", "v", true));
        Assert.Null(VariableResolver.Resolve(null!, env));
        Assert.Equal("", VariableResolver.Resolve("", env));
    }

    [Fact]
    public void Returns_text_when_environment_has_empty_vars()
    {
        var env = new EnvironmentSet();
        Assert.Equal("{{any}}", VariableResolver.Resolve("{{any}}", env));
    }

    [Fact]
    public void First_enabled_variable_wins_when_duplicates_exist()
    {
        var env = Env(("k", "first", true), ("k", "second", true));
        Assert.Equal("first", VariableResolver.Resolve("{{k}}", env));
    }

    [Fact]
    public void Disabled_first_variable_falls_back_to_enabled_second_variable()
    {
        var env = Env(("k", "disabled", false), ("k", "active", true));
        Assert.Equal("active", VariableResolver.Resolve("{{k}}", env));
    }

    [Fact]
    public void Multiple_variables_resolved_and_unknowns_preserved()
    {
        var env = Env(("a", "1", true), ("b", "2", true));
        Assert.Equal("1 and 2 but {{c}}", VariableResolver.Resolve("{{a}} and {{ b }} but {{c}}", env));
    }
}
