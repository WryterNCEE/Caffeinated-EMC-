using System.Windows;
using System.Windows.Controls;

namespace Caffeinated.App;

public partial class ScanWindow : Window
{
    public ScanWindow(MainViewModel owner)
    {
        InitializeComponent();
        DataContext = new ScanViewModel(owner);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Console_TextChanged(object sender, TextChangedEventArgs e) =>
        ((TextBox)sender).ScrollToEnd();
}
