using System.Windows;
using AT.App.ViewModels;
using AT.App.Services;
using Microsoft.Extensions.DependencyInjection;

namespace AT.App.Views;

public partial class BaselineManagerWindow : Window
{
    public BaselineManagerWindow()
    {
        InitializeComponent();
        var notifications = ((App)Application.Current).Services.GetRequiredService<INotificationService>();
        DataContext = new BaselineManagerViewModel(notifications);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
