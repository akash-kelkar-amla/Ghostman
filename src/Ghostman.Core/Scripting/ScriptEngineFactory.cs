using System.Text;
using Jint;
using Jint.Native;
using Jint.Runtime.Modules;

namespace Ghostman.Core.Scripting;

/// <summary>
/// Creates sandboxed Jint <see cref="Engine"/> instances with the embedded Chai assertion module loaded (ADR 0035, ADR 0047).
/// </summary>
internal static class ScriptEngineFactory
{
    /// <summary>Chai 5.3.3 module AST prepared once per process (ADR 0047).</summary>
    private static readonly Lazy<Prepared<Acornima.Ast.Module>> PreparedChai = new(() =>
    {
        using var stream = typeof(ScriptEngineFactory).Assembly.GetManifestResourceStream("Ghostman.Core.Scripting.Vendor.chai.js")
            ?? throw new InvalidOperationException("Embedded resource 'Ghostman.Core.Scripting.Vendor.chai.js' not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Engine.PrepareModule(reader.ReadToEnd(), "chai.js");
    });

    internal readonly record struct CreatedEngine(Engine Engine, JsValue ChaiExpect, JsValue ChaiUse);

    public static CreatedEngine Create(TimeSpan timeLimit, long memoryLimitBytes, int depthLimit, CancellationToken ct)
    {
        var engine = new Engine(o => o
            .TimeoutInterval(timeLimit)
            .LimitMemory(memoryLimitBytes)
            .LimitRecursion(depthLimit)
            .CancellationToken(ct));   // AllowClr is never called: scripts cannot reach .NET types (ADR 0035, point 2)

        engine.Modules.Add("chai", builder => builder.AddModule(PreparedChai.Value));
        var chai = engine.Modules.Import("chai");
        return new CreatedEngine(engine, chai.Get("expect"), chai.Get("use"));
    }
}
