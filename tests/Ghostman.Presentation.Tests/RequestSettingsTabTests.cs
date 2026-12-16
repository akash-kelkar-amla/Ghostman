using Ghostman.Core.Models;
using Ghostman.ViewModels;

namespace Ghostman.Tests;

/// <summary>The request's Settings tab: its overrides of the global timeout, redirects and TLS (ADR 0086, #241).</summary>
public class RequestSettingsTabTests
{
    static RequestTabViewModel Tab(RequestDef? request = null) =>
        new((_, _) => Task.CompletedTask, _ => Task.CompletedTask, request, request);

    [Fact]
    public void NewRequest_UsesEveryGlobalValue()
    {
        var editor = Tab().Editor;

        Assert.Equal((0, 0, (decimal?)null, false), (editor.FollowRedirectsChoice, editor.VerifyTlsChoice, editor.TimeoutSeconds, editor.HasSettings));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void PickingOnOrOff_OverridesTheRequest_MarksTheTabUnsaved_AndShowsTheDot(int choice, bool expected)
    {
        var tab = Tab(new RequestDef { Url = "http://x.test" });
        var raised = new List<string?>();
        tab.Editor.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        tab.Editor.VerifyTlsChoice = choice;

        Assert.Equal(expected, tab.Editor.Request.VerifyTls);
        Assert.True(tab.IsDirty);
        Assert.True(tab.Editor.HasSettings);
        Assert.Contains(nameof(RequestEditorViewModel.HasSettings), raised);
    }

    [Fact]
    public void PickingUseGlobal_ClearsTheOverride_AndTheUnsavedMark()
    {
        var tab = Tab(new RequestDef { Url = "http://x.test" });

        tab.Editor.FollowRedirectsChoice = 2;
        tab.Editor.FollowRedirectsChoice = 0;

        Assert.Null(tab.Editor.Request.FollowRedirects);
        Assert.False(tab.IsDirty);
        Assert.False(tab.Editor.HasSettings);
    }

    [Fact]
    public void Timeout_EmptyMeansGlobal_AndANegativeValueIsClampedToZero()
    {
        var editor = Tab().Editor;

        editor.TimeoutSeconds = 7.6m;
        Assert.Equal(7, editor.Request.TimeoutSeconds);

        editor.TimeoutSeconds = -3;
        Assert.Equal(0, editor.Request.TimeoutSeconds);

        editor.TimeoutSeconds = null;
        Assert.Null(editor.Request.TimeoutSeconds);
    }

    [Fact]
    public void StoredOverrides_ShowWhenTheRequestOpens()
    {
        var editor = Tab(new RequestDef { TimeoutSeconds = 5, FollowRedirects = true, VerifyTls = false }).Editor;

        Assert.Equal((5m, 1, 2, true), (editor.TimeoutSeconds, editor.FollowRedirectsChoice, editor.VerifyTlsChoice, editor.HasSettings));
    }

    [Fact]
    public void GlobalCaptions_FollowTheAppsSettings()
    {
        var global = new RequestSettings { TimeoutSeconds = 30, FollowRedirects = false, VerifyTls = true };
        var editor = Tab().Editor;
        editor.GlobalSettings = () => global;

        Assert.Equal(("Global: 30 s", "Global: off", "Global: on"), (editor.TimeoutWatermark, editor.FollowRedirectsGlobal, editor.VerifyTlsGlobal));

        global.TimeoutSeconds = 0;
        var raised = new List<string?>();
        editor.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        editor.RefreshGlobals();

        Assert.Equal("Global: no limit", editor.TimeoutWatermark);
        Assert.Contains(nameof(RequestEditorViewModel.TimeoutWatermark), raised);
    }
}
