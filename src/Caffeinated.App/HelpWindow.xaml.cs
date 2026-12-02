using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Caffeinated.App.Help;

namespace Caffeinated.App;

public partial class HelpWindow : Window
{
    private readonly ListCollectionView _view;

    public HelpWindow(string? startTopic = null)
    {
        InitializeComponent();

        _view = new ListCollectionView(HelpContent.Topics.ToList());
        _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(HelpTopic.Section)));
        TopicList.ItemsSource = _view;
        TopicList.SelectionChanged += OnSelected;

        var start = startTopic is null
            ? HelpContent.Topics[0]
            : HelpContent.Topics.FirstOrDefault(t => t.Title == startTopic) ?? HelpContent.Topics[0];
        TopicList.SelectedItem = start;
        // If the code sets a selection before the list loads, the list highlights the item but does not
        // raise SelectionChanged. (The bench build showed this: the guide opened on a blank page until
        // the operator clicked a topic.) Thus this code renders the start topic itself.
        Show(start);
    }

    /// <summary>Goes to a topic by its title (F1 on a tab, A-8). An unknown title does not change the page.</summary>
    public void ShowTopic(string title)
    {
        if (HelpContent.Topics.FirstOrDefault(t => t.Title == title) is not { } topic) return;
        if (_view.Filter is not null) FilterBox.Text = "";   // a filter could hide the topic
        TopicList.SelectedItem = topic;
        TopicList.ScrollIntoView(topic);
        Show(topic);
    }

    private void OnSelected(object sender, SelectionChangedEventArgs e)
    {
        if (TopicList.SelectedItem is HelpTopic t) Show(t);
    }

    private void Show(HelpTopic t) => DocView.Document = HelpMarkdown.Render(t.Body);

    private void Filter_TextChanged(object sender, TextChangedEventArgs e)
    {
        var q = FilterBox.Text.Trim();
        _view.Filter = q.Length == 0
            ? null
            : o => o is HelpTopic t &&
                   (t.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    t.Body.Contains(q, StringComparison.OrdinalIgnoreCase));
        if (TopicList.SelectedItem is null && !_view.IsEmpty)
            TopicList.SelectedItem = _view.GetItemAt(0);
    }
}
