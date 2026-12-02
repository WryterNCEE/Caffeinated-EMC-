using System.Globalization;

namespace Caffeinated.Core;

/// <summary>
/// Caffeinated EMC writes the numbers in its records in one way on each PC (roadmap R-4). A Windows
/// with a German locale writes 3,5 for 3.5 and reads "3.0" as 30. A record, a hash or a report must
/// not change with the region settings of the bench PC. Each executable pins the invariant culture
/// as its first act (<see cref="PinProcess"/>). The entry points of the library that make records —
/// the plan, the runners, the report, the descriptions that go into records — run in it with any
/// culture of the caller. Thus a tool or a test that forgets the pin still writes the same record.
/// </summary>
public static class Invariant
{
    /// <summary>For the first line of an executable: each thread of the process, now and later.</summary>
    public static void PinProcess()
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
    }

    /// <summary>Runs <paramref name="f"/> in the invariant culture on this thread and restores the culture of the caller.</summary>
    public static T Run<T>(Func<T> f)
    {
        var previous = CultureInfo.CurrentCulture;
        if (ReferenceEquals(previous, CultureInfo.InvariantCulture)) return f();
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try { return f(); }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    /// <summary>
    /// For the first line of an async method: the invariant culture for the remaining flow of that
    /// method. The culture is async-local, and an async method restores the context of its caller
    /// when it returns or first yields. Thus the change never gets to the caller.
    /// </summary>
    public static void ForThisFlow() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
}
