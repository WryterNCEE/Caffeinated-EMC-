using System.Windows;

namespace Caffeinated.App;

public partial class UpdateWindow : Window
{
    public UpdateWindow(UpdateViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
