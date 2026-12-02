using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace Caffeinated.App;

/// <summary>A table, read-only (roadmap A-4): its summary and every point, with a CSV copy.</summary>
public partial class TableViewWindow : Window
{
    private readonly TableView _view;

    public TableViewWindow(TableView view)
    {
        InitializeComponent();
        _view = view;
        Title = view.Title;
        Heading.Text = view.Title;
        SummaryList.ItemsSource = view.Summary.Select(s => Tuple.Create(s.Label, s.Value)).ToList();
        for (var i = 0; i < view.Columns.Count; i++)
            PointsGrid.Columns.Add(new GridViewColumn
            {
                Header = view.Columns[i],
                DisplayMemberBinding = new Binding($"[{i}]"),
                Width = Math.Max(i == 0 ? 110 : 90, 9 * view.Columns[i].Length + 24)   // the header font is monospaced
            });
        PointsList.ItemsSource = view.Rows;
        CountText.Text = $"{view.Rows.Count} point{(view.Rows.Count == 1 ? "" : "s")}";
    }

    // the window is modeless (several tables can be open at the same time), so Close and Esc close it themselves:
    // IsCancel does that only for a window that ShowDialog opened
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Escape) return;
        e.Handled = true;
        Close();
    }

    private void CopyCsv_Click(object sender, RoutedEventArgs e)
    {
        if (Shell.Copy(_view.ToCsv())) CountText.Text = $"{_view.Rows.Count} points — copied as CSV";
    }
}
