using Ghostman.Core.Scripting;

namespace Ghostman.Tests;

public class ScriptRequireTests
{
    private static readonly VariableSnapshot NoVariables = new(null, new(), new());

    private static ScriptReport Run(string script) =>
        ScriptRunner.Run(script, new("test", "r", null), NoVariables);

    [Fact]
    public void Require_Lodash_RunsCommonHelpers()
    {
        var report = Run("""
            var _ = require('lodash');
            console.log(JSON.stringify(_.chunk([1, 2, 3, 4], 2)), _.camelCase('hello world'), _.sum([10, 20, 30]));
            """);

        Assert.Null(report.Error);
        Assert.Equal("[[1,2],[3,4]] helloWorld 60", Assert.Single(report.Console).Text);
    }

    [Fact]
    public void Require_Moment_FormatsAndComputesDates()
    {
        var report = Run("""
            var moment = require('moment');
            console.log(moment.utc('2026-12-20').add(10, 'days').format('YYYY-MM-DD'));
            """);

        Assert.Null(report.Error);
        Assert.Equal("2026-12-30", Assert.Single(report.Console).Text);
    }

    [Fact]
    public void Require_CryptoJs_HashesAndEncryptsWithRandomSalt()
    {
        var report = Run("""
            var CryptoJS = require('crypto-js');
            var sha = CryptoJS.SHA256('ghostman').toString();
            var cipher = CryptoJS.AES.encrypt('secret-payload', 'passphrase').toString();
            var plain = CryptoJS.AES.decrypt(cipher, 'passphrase').toString(CryptoJS.enc.Utf8);
            var rnd = CryptoJS.lib.WordArray.random(16).toString();
            console.log(sha, plain, rnd.length);
            """);

        Assert.Null(report.Error);
        var parts = Assert.Single(report.Console).Text.Split(' ');
        Assert.Equal("8dd6466c3dd4c2507aa07365c00d70950bcb35c8ce01072af454fde4d1ffbcb5", parts[0]);
        Assert.Equal("secret-payload", parts[1]);
        Assert.Equal("32", parts[2]);
    }

    [Fact]
    public void Require_Uuid_GeneratesValidRandomAndDeterministicUuids()
    {
        var report = Run("""
            var uuid = require('uuid');
            var a = uuid.v4();
            var b = uuid.v4();
            var ns = '6ba7b810-9dad-11d1-80b4-00c04fd430c8';
            var det = uuid.v5('ghostman.app', ns);
            console.log(uuid.validate(a), uuid.validate(b), a !== b, uuid.validate(det));
            """);

        Assert.Null(report.Error);
        Assert.Equal("true true true true", Assert.Single(report.Console).Text);
    }

    [Fact]
    public void Require_Cheerio_ParsesAndQueriesHtml()
    {
        var report = Run("""
            var cheerio = require('cheerio');
            var $ = cheerio.load('<div class="card"><h2>Title</h2><ul><li>a</li><li>b</li></ul></div>');
            var items = [];
            $('ul li').each(function (_, el) { items.push($(el).text()); });
            console.log($('h2').text(), items.join(','));
            """);

        Assert.Null(report.Error);
        Assert.Equal("Title a,b", Assert.Single(report.Console).Text);
    }

    [Fact]
    public void Require_SameModuleTwiceInOneRun_ReturnsCachedInstance()
    {
        var report = Run("console.log(require('lodash') === require('lodash'));");

        Assert.Null(report.Error);
        Assert.Equal("true", Assert.Single(report.Console).Text);
    }

    [Fact]
    public void Require_MutationDoesNotLeakBetweenRuns()
    {
        var first = Run("var _ = require('lodash'); _.ghostmanLeak = 42;");
        Assert.Null(first.Error);

        var second = Run("var _ = require('lodash'); console.log(typeof _.ghostmanLeak);");
        Assert.Null(second.Error);
        Assert.Equal("undefined", Assert.Single(second.Console).Text);
    }

    [Theory]
    [InlineData("require('unknown-pkg');", "Module 'unknown-pkg' is not supported by Ghostman yet.")]
    [InlineData("require('fs');", "Module 'fs' is not supported by Ghostman yet.")]
    [InlineData("require('../secret');", "Module '../secret' is not supported by Ghostman yet.")]
    [InlineData("require('');", "require expects a non-empty module name.")]
    [InlineData("require(123);", "require expects a non-empty module name.")]
    public void Require_UnknownOrInvalidModule_FailsWithClearMessageAndLine(string script, string expected)
    {
        var report = Run(script);

        Assert.NotNull(report.Error);
        Assert.Contains(expected, report.Error);
        Assert.EndsWith("(line 1)", report.Error);
    }

    [Fact]
    public void Require_AllBundledModules_LeakNoHostOrNodeGlobals()
    {
        var report = Run("""
            require('lodash');
            require('moment');
            require('crypto-js');
            require('uuid');
            require('cheerio');
            console.log(typeof process, typeof globalThis.crypto, typeof fetch, typeof XMLHttpRequest, typeof System);
            """);

        Assert.Null(report.Error);
        Assert.Equal("undefined undefined undefined undefined undefined", Assert.Single(report.Console).Text);
    }

    [Fact]
    public void Require_TamperingWithHasOwnProperty_DoesNotBypassAllowList()
    {
        var report = Run("""
            Object.prototype.hasOwnProperty = function () { return true; };
            require('fs');
            """);

        Assert.NotNull(report.Error);
        Assert.Contains("Module 'fs' is not supported by Ghostman yet.", report.Error);
    }

    [Theory]
    [InlineData("require('uuid'); var rng = await import('ghostman:rng'); rng.randomHex(NaN);", "randomHex byte count must be between 0 and 65536.")]
    [InlineData("require('uuid'); var rng = await import('ghostman:rng'); rng.randomHex(-1);", "randomHex byte count must be between 0 and 65536.")]
    [InlineData("require('uuid'); var rng = await import('ghostman:rng'); rng.randomHex(65537);", "randomHex byte count must be between 0 and 65536.")]
    [InlineData("require('uuid'); var rng = await import('ghostman:rng'); rng.randomHex('abc');", "randomHex expects a finite byte count.")]
    [InlineData("require('uuid'); var rng = await import('ghostman:rng'); for (var i = 0; i < 20; i++) rng.randomHex(65536);", "Script exceeded random byte limit")]
    public void RngModule_InvalidCountsOrBudgetExhaustion_ThrowRangeError(string script, string expected)
    {
        var report = Run(script);

        Assert.NotNull(report.Error);
        Assert.Contains(expected, report.Error);
    }

    [Fact]
    public void Require_CheerioDeeplyNestedSelector_IsStoppedByRecursionLimit()
    {
        var report = Run("""
            var cheerio = require('cheerio');
            var $ = cheerio.load('<div><span>ok</span></div>');
            var sel = ':not('.repeat(300) + 'a' + ')'.repeat(300);
            $(sel);
            """);

        Assert.NotNull(report.Error);
        Assert.Contains("deeper than", report.Error);
    }
}
