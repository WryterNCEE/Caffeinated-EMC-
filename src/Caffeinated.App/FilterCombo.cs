using System.Collections;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Caffeinated.App;

/// <summary>
/// Type-to-filter on an editable ComboBox: <c>local:FilterCombo.Enabled="True"</c>. While the operator types,
/// the list shows only the names that contain every typed word (any case, any order), and the list opens. The
/// text stays as typed. The limit and factor tables of the lab have hundreds of names
/// ("FCC Part 15 B Class A 3m QP…"), and the text search of WPF only matches a prefix.
/// </summary>
/// <remarks>
/// Each combo gets a view of its own on the bound list (not the shared default view of the list). Several
/// combos in the editor share one name list, and a filter on a shared view would clear the selections of the
/// other combos. A ComboBox clears its text if its selected item goes out of its view.
/// </remarks>
public static class FilterCombo
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(FilterCombo), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject d, bool value) => d.SetValue(EnabledProperty, value);

    private static readonly DependencyProperty HookedProperty = DependencyProperty.RegisterAttached(
        "Hooked", typeof(bool), typeof(FilterCombo), new PropertyMetadata(false));

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ComboBox cb || e.NewValue is not true) return;
        cb.IsTextSearchEnabled = false; // the prefix search would work against the filter (it writes the text again while the operator types)
        cb.StaysOpenOnEdit = true;
        if (cb.IsLoaded) Hook(cb);
        else cb.Loaded += (_, _) => Hook(cb);
    }

    /// <summary>True after the editable text box of the combo is connected (its template existed when Hook ran).</summary>
    public static bool IsHooked(ComboBox cb) => (bool)cb.GetValue(HookedProperty);

    /// <summary>Connects the combo after its template exists. It is safe to call this again.</summary>
    public static void Hook(ComboBox cb)
    {
        if ((bool)cb.GetValue(HookedProperty)) return;
        OwnView(cb);
        cb.ApplyTemplate();
        if (cb.Template?.FindName("PART_EditableTextBox", cb) is not TextBox tb) return; // not in a tree at this time: Loaded calls again
        cb.SetValue(HookedProperty, true);
        var busy = false;
        // only the text that the operator types filters. A band that loads its names into the box must not open
        // every list. Thus the text box must have the keyboard, or a key or text input must arm the next change
        var typed = false;
        var filtered = false;
        tb.PreviewTextInput += (_, _) => typed = true;
        tb.PreviewKeyDown += (_, e) => { if (e.Key is Key.Back or Key.Delete or Key.Space || Keyboard.Modifiers == ModifierKeys.Control) typed = true; };
        tb.LostKeyboardFocus += (_, _) => typed = false;
        tb.TextChanged += (_, _) => { if (!busy && (typed || tb.IsKeyboardFocusWithin)) OnTyped(); };
        cb.DropDownOpened += (_, _) =>
        {
            // the arrow opened it, or the text is a name that was selected before: show the full list, so that the
            // operator can select a different name
            if (!filtered || IsExact(cb, tb.Text)) ShowAll();
        };
        cb.DropDownClosed += (_, _) => ShowAll();

        void OnTyped()
        {
            typed = false;
            var text = tb.Text;
            var caret = tb.CaretIndex;
            busy = true;
            try
            {
                filtered = Words(text).Length > 0;
                Apply(cb, text);
                if (cb.Items.Count > 0 && !cb.IsDropDownOpen) cb.IsDropDownOpen = true;
                // it is possible that the filter removed the selected item from the view, and the text with it: put the typed text back
                if (tb.Text != text) tb.Text = text;
                tb.CaretIndex = Math.Min(caret, tb.Text.Length);
                tb.SelectionLength = 0;
            }
            finally { busy = false; }
        }

        void ShowAll()
        {
            var text = tb.Text;
            busy = true;
            try { filtered = false; Apply(cb, ""); if (tb.Text != text) tb.Text = text; }
            finally { busy = false; }
        }
    }

    /// <summary>The ItemsSource of the combo becomes a view of its own on the same list (the list of the binding stays the source).</summary>
    private static void OwnView(ComboBox cb)
    {
        if (cb.ItemsSource is IList list and not ICollectionView)
        {
            // a new source clears the text of an editable combo, and then the Text binding would write "" to the
            // view model (an editor that opens as dirty, a value written twice). This code removes the binding for
            // the change and puts it back afterwards. That reads the source into the box and does not write it
            var binding = BindingOperations.GetBindingBase(cb, ComboBox.TextProperty);
            var text = cb.Text;
            if (binding is not null) BindingOperations.ClearBinding(cb, ComboBox.TextProperty);
            // a Selector follows the CURRENT item of a collection view unless the code tells it not to, and the current
            // item of a new view is its first item. In an items row (the factors of a template, the limit lines of its
            // finals) every combo then became the first name in the list, and the Text binding wrote it into the row (the
            // conducted editor, 2026-11-05: three factors all "CE Cable Brown", the quasi-peak final compared with the
            // first limit line). This code clears the current item of the view and tells the combo to keep its own selection
            var view = new ListCollectionView(list);
            view.MoveCurrentTo(null);
            cb.IsSynchronizedWithCurrentItem = false;
            cb.ItemsSource = view;
            if (binding is not null) BindingOperations.SetBinding(cb, ComboBox.TextProperty, binding);
            else if (cb.Text != text) cb.Text = text;
        }
    }

    /// <summary>Filters the items of the combo to the items that match the text ("" = all).</summary>
    public static void Apply(ComboBox cb, string text)
    {
        if (cb.ItemsSource is not ICollectionView view || !view.CanFilter) return;
        var words = Words(text);
        Predicate<object>? filter = words.Length == 0 ? null : o => Matches(o?.ToString() ?? "", words);
        if (view.Filter is null && filter is null) return;
        view.Filter = filter;
    }

    private static bool IsExact(ComboBox cb, string text)
    {
        if (cb.ItemsSource is not ICollectionView view) return false;
        foreach (var item in view.SourceCollection)
            if (string.Equals(item?.ToString(), text, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>The typed words. A name must contain each of them (any case, any order).</summary>
    public static string[] Words(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static bool Matches(string name, string[] words)
    {
        foreach (var w in words)
            if (!name.Contains(w, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }
}
