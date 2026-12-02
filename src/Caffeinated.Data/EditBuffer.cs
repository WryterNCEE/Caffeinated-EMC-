using System.Reflection;
using System.Text.Json.Serialization;

namespace Caffeinated.Data;

/// <summary>
/// The working copy behind an editor (roadmap R-6). The form edits a deep copy. The object that the other
/// parts of Caffeinated EMC hold (runs, readiness, plans, the Explorer) changes only when the edit is committed,
/// after the save to disk was successful. It then changes in place, so every holder of it sees the saved
/// values and nothing else. Discard builds the copy again from the saved object.
/// </summary>
public sealed class EditBuffer<T> where T : class
{
    private string _saved;

    /// <summary>The object that all other code uses: the data that was last saved.</summary>
    public T Live { get; }

    /// <summary>The copy that the form edits.</summary>
    public T Copy { get; private set; }

    public EditBuffer(T live)
    {
        Live = live;
        Copy = ModelCopy.Clone(live);
        _saved = JsonStore.Serialize(Copy);
    }

    /// <summary>The copy is different from the saved data (the comparison uses the JSON that a save would write).</summary>
    public bool IsDirty => JsonStore.Serialize(Copy) != _saved;

    /// <summary>After a successful save of <see cref="Copy"/>: the live object gets the values of the copy, in place.</summary>
    public void Commit()
    {
        ModelCopy.Into(Copy, Live);
        _saved = JsonStore.Serialize(Copy);
    }

    /// <summary>Discards the edits: the copy is the saved object again.</summary>
    public void Discard()
    {
        Copy = ModelCopy.Clone(Live);
        _saved = JsonStore.Serialize(Copy);
    }

    /// <summary>
    /// Something other than this editor changed and saved the live object (the switch-path
    /// dialog saves the paths of a switch unit itself). The new state of the live object becomes the saved
    /// state. If no edits are pending, the copy follows it. If edits are pending, <paramref name="fold"/>
    /// puts the external change into the copy (live, copy), so neither side is lost.
    /// </summary>
    public void Rebase(Action<T, T> fold)
    {
        var wasDirty = IsDirty;
        _saved = JsonStore.Serialize(ModelCopy.Clone(Live));
        if (!wasDirty) Copy = ModelCopy.Clone(Live);
        else fold(Live, Copy);
    }
}

/// <summary>Deep copies of lab objects through their JSON form: a copy shares nothing with the original.</summary>
public static class ModelCopy
{
    public static T Clone<T>(T value) => JsonStore.Deserialize<T>(JsonStore.Serialize(value));

    /// <summary>
    /// Copies every value that the object saves (public, settable, not [JsonIgnore]) from a deep copy of
    /// <paramref name="source"/> into <paramref name="target"/>. The target keeps its identity.
    /// </summary>
    public static void Into<T>(T source, T target) where T : class
    {
        var fresh = Clone(source);
        foreach (var p in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!p.CanRead || p.SetMethod is not { IsPublic: true } || p.GetIndexParameters().Length > 0) continue;
            if (p.IsDefined(typeof(JsonIgnoreAttribute), inherit: true)) continue;
            p.SetValue(target, p.GetValue(fresh));
        }
    }
}
