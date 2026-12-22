using Ghostman.Core.Models;

namespace Ghostman.Core.Http;

/// <summary>
/// A request uploads a local file only when the user chose that file with a file picker on this machine (ADR 0084).
/// A path that arrived in an imported or pulled collection, or that a script wrote, is not chosen, so it is not read.
/// The list lives in <see cref="RequestSettings.ChosenFiles"/>, which is saved locally and never synced.
/// </summary>
public static class ChosenFiles
{
    static readonly StringComparer Same = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    static string Full(string path)
    {
        try { return Path.GetFullPath(path); }
        catch (Exception x) when (x is ArgumentException or NotSupportedException or PathTooLongException) { return path; }
    }

    /// <summary>Records files the user just picked, so requests may upload them.</summary>
    public static void Allow(RequestSettings settings, IEnumerable<string> paths)
    {
        var list = settings.ChosenFiles;
        lock (list)
            foreach (var path in paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Full))
                if (!list.Contains(path, Same)) list.Add(path);
    }

    /// <summary>True when the user picked this file on this machine.</summary>
    public static bool IsChosen(string path, RequestSettings settings)
    {
        var list = settings.ChosenFiles;
        lock (list) return list.Contains(Full(path), Same);
    }

    /// <summary>The first file the request would upload that the user has not chosen on this machine; null when none.</summary>
    public static string? FirstNotChosen(RequestDef request, EnvironmentSet? env, RequestSettings settings)
    {
        if (request.BodyType is not (BodyType.Binary or BodyType.FormData) && !(request.IsGraphQL && request.GraphQLFiles.Count > 0)) return null;
        var plan = RequestBuilder.Resolve(request, env);
        var files = (plan.Form ?? []).Where(f => f.IsFile).Select(f => f.Value).Append(plan.BinaryFile ?? "")
            .Where(p => !string.IsNullOrWhiteSpace(p));   // an empty file field is reported by the builder
        return files.FirstOrDefault(p => !IsChosen(p, settings));
    }
}
