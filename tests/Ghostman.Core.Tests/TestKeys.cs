using Ghostman.Core.Storage;

namespace Ghostman.Tests;

/// <summary>A device key for tests: always the same, so a file written by one test run (the corpus) opens in the next.</summary>
public sealed class TestKeys(byte[]? key) : IDeviceKeyStore
{
    /// <summary>The key every test store uses unless the test is about keys.</summary>
    public static readonly TestKeys Fixed = new(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());

    /// <summary>Another device or user: cannot read what <see cref="Fixed"/> wrote.</summary>
    public static readonly TestKeys Other = new(Enumerable.Range(101, 32).Select(i => (byte)i).ToArray());

    public byte[]? Key() => key;
}
