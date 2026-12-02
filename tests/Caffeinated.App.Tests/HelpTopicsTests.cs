using Caffeinated.App;
using Caffeinated.App.Help;

namespace Caffeinated.App.Tests;

/// <summary>Roadmap A-8: F1 opens the guide at the tab's own topic — every tab gives the name of a topic that exists.</summary>
public class HelpTopicsTests
{
    [Fact]
    public void Every_tab_has_a_guide_topic_F1_can_open()
    {
        Assert.Equal(7, MainWindow.TabTopics.Length);
        foreach (var title in MainWindow.TabTopics)
            Assert.Contains(HelpContent.Topics, t => t.Title == title);
    }

    [Fact]
    public void Topic_titles_are_unique_so_a_title_names_one_page()
    {
        var dupes = HelpContent.Topics.GroupBy(t => t.Title).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.Empty(dupes);
    }

    [Fact]
    public void A_decimal_or_a_clause_number_at_the_start_of_a_line_is_not_a_list_item()
    {
        Assert.True(HelpMarkdown.IsNumbered("1. Choose the setup"));
        Assert.True(HelpMarkdown.IsNumbered("12. Close the record"));
        // the guide's own wrapped lines, which were cut off before as "1. 2 dB window…" and "3.1 needs…"
        Assert.False(HelpMarkdown.IsNumbered("0.2 dB window around the target"));
        Assert.False(HelpMarkdown.IsNumbered("6.3.1 needs the level set at 1.8 times the test level"));
        Assert.False(HelpMarkdown.IsNumbered("7.11.2 asks for the software to be validated"));
        Assert.False(HelpMarkdown.IsNumbered("1.8 times"));
        Assert.False(HelpMarkdown.IsNumbered("1."));
    }

    [Fact]
    public void No_guide_line_that_starts_with_a_number_is_mistaken_for_a_list_item()
    {
        // every line of every topic that starts with "digits." is a real numbered item ("1. …") or prose
        // ("0.2 dB …"). No line is permitted to start with a number-dot, have more digits after it AND be read as an item
        foreach (var topic in HelpContent.Topics)
            foreach (var line in topic.Body.Split('\n').Select(l => l.Trim()))
                if (line.Length > 2 && char.IsDigit(line[0]) && HelpMarkdown.IsNumbered(line))
                    Assert.Matches(@"^\d{1,3}\. \S", line);
    }
}
