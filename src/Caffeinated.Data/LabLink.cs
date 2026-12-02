using System.Reflection;

namespace Caffeinated.Data;

/// <summary>
/// The link to the lab's management platform (its equipment database, its projects, its reports). The program gets to
/// it through a module that is not part of every build: <see cref="LabLinkLoader"/> loads <c>Caffeinated.Link.dll</c> if
/// the file is beside the program. A build without the module shows no Lab tab and links nothing
/// (docs/toolbox-integration.md §4, the removable module). This is all that the program knows about the module: the
/// module knows the platform. Nothing here waits for the network: a link that is not available never holds a run.
/// </summary>
public interface ILabLink
{
    /// <summary>The name that the module itself gives to the thing that it links to, for the screen ("Toolbox link").</summary>
    string Name { get; }

    /// <summary>One line for the screen: the module, its version, and where it points.</summary>
    string Describe();

    /// <summary>The location of the settings (<c>lab-link.json</c> in the data folder), for the audit line that logs a change.</summary>
    string SettingsPath { get; }

    /// <summary>The settings as loaded, as a copy to edit. <see cref="Save"/> writes them back.</summary>
    LabLinkSettings Settings { get; }

    /// <summary>Writes the settings fully or not at all. The secret of the station is never in this file.</summary>
    void Save(LabLinkSettings settings);

    /// <summary>Tells if a secret is stored for this Windows account on this PC.</summary>
    bool HasSecret { get; }

    /// <summary>Stores the secret of the station for this Windows account, outside the data folder (so the snapshot of a record never contains it).</summary>
    void StoreSecret(string secret);

    /// <summary>Removes the stored secret.</summary>
    void ForgetSecret();

    /// <summary>
    /// Asks the platform if it is there and if it accepts this station, with <paramref name="settings"/> as typed (not
    /// saved yet) and the stored secret. Never throws: a platform that is not available is a line of the result.
    /// </summary>
    LabLinkCheck TestConnection(LabLinkSettings settings, CancellationToken cancel);
}

/// <summary>The settings of the link: addresses, never the secret. They are in <c>lab-link.json</c> in the data folder, so the snapshot of a record can contain them.</summary>
public sealed class LabLinkSettings
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;

    /// <summary>The application of the platform, for example <c>http://192.0.2.10:3000</c> (its endpoints are under <c>/api/</c>). Empty = not linked.</summary>
    public string ServiceUrl { get; set; } = "";

    /// <summary>The database of the platform, for example <c>http://192.0.2.10:8090</c>. The program never reads it (decision 2026-10-21); the link does a check that it is there.</summary>
    public string DatabaseUrl { get; set; } = "";

    /// <summary>A folder on the share that receives a closed record, which the platform then ingests (phase 1 of the roadmap; not used until then).</summary>
    public string OutboxFolder { get; set; } = "";

    public LabLinkSettings Clone() => (LabLinkSettings)MemberwiseClone();

    /// <summary>An absolute http or https address, or empty; any other value is refused with the reason.</summary>
    public static string? Problem(string label, string url)
    {
        if (url.Length == 0) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return $"{label}: '{url}' is not an http:// or https:// address.";
        return null;
    }
}

/// <summary>The results of a connection test, one line for each question.</summary>
public sealed record LabLinkCheck(bool Ok, IReadOnlyList<string> Lines)
{
    public string Text => string.Join(Environment.NewLine, Lines);
}

/// <summary>
/// Finds and loads the link module. The program knows only <see cref="ILabLink"/> and this about the module: one
/// reflection load, from <c>Caffeinated.Link.dll</c> beside the program (or the file that <c>CAFFEINATED_LINK</c> names,
/// for a development PC). The load is refused if the version of the module is not the version of this build.
/// No file = no link, and no message is given.
/// </summary>
public static class LabLinkLoader
{
    public const string FileName = "Caffeinated.Link.dll";
    public const string EnvVar = "CAFFEINATED_LINK";

    /// <summary>The file of the module: the file from the environment variable, or, if that is not set, the file beside the program.</summary>
    public static string PathFor(string appBaseDirectory) =>
        Environment.GetEnvironmentVariable(EnvVar) is { Length: > 0 } env ? env : Path.Combine(appBaseDirectory, FileName);

    /// <summary>
    /// The loaded link, or null. <paramref name="note"/> is "" if there is no module to load. If there is a module that
    /// did not load, it tells the cause (for the Lab tab, so that an incorrect file beside the program is seen).
    /// </summary>
    public static ILabLink? Load(string appBaseDirectory, CaffeinatedDataLayout data, out string note) =>
        LoadFile(PathFor(appBaseDirectory), data, out note);

    public static ILabLink? LoadFile(string path, CaffeinatedDataLayout data, out string note)
    {
        note = "";
        if (!File.Exists(path))
        {
            if (Environment.GetEnvironmentVariable(EnvVar) is { Length: > 0 }) note = $"{EnvVar} gives '{path}', but that file does not exist: there is no lab link.";
            return null;
        }
        try
        {
            var assembly = Assembly.LoadFrom(path);
            var mine = typeof(LabLinkLoader).Assembly.GetName().Version;
            var theirs = assembly.GetName().Version;
            if (theirs != mine)
            {
                note = $"'{Path.GetFileName(path)}' is version {theirs}, but this build is {mine}: the program did not load it. The module comes with the build that it was made with.";
                return null;
            }
            var type = assembly.GetExportedTypes().FirstOrDefault(t => !t.IsAbstract && typeof(ILabLink).IsAssignableFrom(t));
            if (type is null) { note = $"'{Path.GetFileName(path)}' contains no lab link: the program did not load it."; return null; }
            var ctor = type.GetConstructor(new[] { typeof(CaffeinatedDataLayout) });
            if (ctor is null) { note = $"'{type.Name}' in '{Path.GetFileName(path)}' does not accept a data folder: the program did not load it."; return null; }
            return (ILabLink)ctor.Invoke(new object[] { data });
        }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or IOException or UnauthorizedAccessException
                                   or TargetInvocationException or ReflectionTypeLoadException or TypeLoadException)
        {
            var inner = ex is TargetInvocationException { InnerException: { } i } ? i : ex;
            note = $"'{Path.GetFileName(path)}' did not load: {inner.Message}";
            return null;
        }
    }
}
