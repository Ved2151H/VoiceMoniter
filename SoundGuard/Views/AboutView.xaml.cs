using System.Windows;
using System.Windows.Controls;
using SoundGuard.ViewModels;

namespace SoundGuard.Views;

public partial class AboutView : UserControl
{
    public AboutView()
    {
        InitializeComponent();
    }

    private async void OfflineAction_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            await vm.RunOfflineActionAsync();
        }
    }
}
