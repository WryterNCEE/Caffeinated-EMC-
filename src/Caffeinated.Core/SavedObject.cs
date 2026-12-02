using System.ComponentModel;

namespace Caffeinated.Core;

/// <summary>
/// A lab object that an editor saves in place (device profiles, hardware setups, test templates). The
/// objects are plain data. This class only lets a list that shows an object redraw it after a save
/// changed it, and the list does not replace the object. Examples of such a list are a name in the
/// Device List and the template box of the Run toolbar. (Roadmap R-6: each holder of the object keeps
/// it and sees the saved values.)
/// </summary>
public abstract class SavedObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>It is possible that each value changed: each item that shows this object reads it again.</summary>
    public void NotifySaved() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}
