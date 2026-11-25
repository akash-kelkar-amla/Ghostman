using System.Reflection;

namespace Ghostman.Core.Updates;

/// <summary>Reads the running Ghostman version and parses/compares semantic versions (ADR 0066).</summary>
public static class AppVersion
{
    /// <summary>Current application version without build metadata (e.g. "1.0.0" or "1.2.0-beta.1").</summary>
    public static string Current => FromAssembly(typeof(AppVersion).Assembly);

    public static string FromAssembly(Assembly assembly)
    {
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plus = info.IndexOf('+');
            return (plus >= 0 ? info[..plus] : info).Trim();
        }
        return assembly.GetName().Version?.ToString(3) ?? "1.0.0";
    }
}

/// <summary>Semantic version (major.minor.patch[-prerelease]) with standard precedence comparison.</summary>
public readonly record struct SemVer(int Major, int Minor, int Patch, string PreRelease = "") : IComparable<SemVer>
{
    public static bool TryParse(string? raw, out SemVer version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];

        var plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];

        var pre = "";
        var dash = s.IndexOf('-');
        if (dash >= 0)
        {
            pre = s[(dash + 1)..];
            if (string.IsNullOrWhiteSpace(pre)) return false;
            s = s[..dash];
        }

        var parts = s.Split('.');
        if (parts.Length is < 2 or > 4) return false;
        if (!int.TryParse(parts[0], out var major) || major < 0) return false;
        if (!int.TryParse(parts[1], out var minor) || minor < 0) return false;
        var patch = 0;
        if (parts.Length >= 3 && (!int.TryParse(parts[2], out patch) || patch < 0)) return false;

        version = new SemVer(major, minor, patch, pre);
        return true;
    }

    public int CompareTo(SemVer other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;

        // A normal version has higher precedence than a pre-release version (SemVer 2.0 §11.3).
        var hasPre = !string.IsNullOrEmpty(PreRelease);
        var otherHasPre = !string.IsNullOrEmpty(other.PreRelease);
        if (!hasPre && !otherHasPre) return 0;
        if (!hasPre) return 1;
        if (!otherHasPre) return -1;

        var a = PreRelease.Split('.');
        var b = other.PreRelease.Split('.');
        var len = Math.Min(a.Length, b.Length);
        for (var i = 0; i < len; i++)
        {
            var aNum = int.TryParse(a[i], out var ai);
            var bNum = int.TryParse(b[i], out var bi);
            c = (aNum, bNum) switch
            {
                (true, true) => ai.CompareTo(bi),
                (true, false) => -1, // numeric identifiers always have lower precedence than non-numeric
                (false, true) => 1,
                _ => string.CompareOrdinal(a[i], b[i]),
            };
            if (c != 0) return c;
        }
        return a.Length.CompareTo(b.Length);
    }

    public override string ToString() =>
        string.IsNullOrEmpty(PreRelease) ? $"{Major}.{Minor}.{Patch}" : $"{Major}.{Minor}.{Patch}-{PreRelease}";
}
