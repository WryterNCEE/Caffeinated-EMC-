namespace Caffeinated.Data;

/// <summary>
/// Session ids are accurate to the second (S-yyMMdd-HHmmss). Two runs that start in one second —
/// two bench PCs on one results share — must never use the same record
/// folder or the same journal. Thus an id that is in use gets a suffix (-2, -3 …) before the program writes
/// anything with that id.
/// </summary>
public static class SessionIds
{
    public static string Unique(string resultsRoot, string id)
    {
        if (!Taken(resultsRoot, id)) return id;
        for (var n = 2; n < 1000; n++)
            if (!Taken(resultsRoot, $"{id}-{n}")) return $"{id}-{n}";
        throw new IOException($"there is no session id available for {id} in {resultsRoot}");
    }

    private static bool Taken(string resultsRoot, string id) =>
        Directory.Exists(Path.Combine(resultsRoot, id)) ||
        File.Exists(Path.Combine(resultsRoot, id + ".journal.jsonl"));
}
