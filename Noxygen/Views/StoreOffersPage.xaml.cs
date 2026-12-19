using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Noxygen.Models;
using Noxygen.ViewModels;

namespace Noxygen.Views;

public sealed partial class StoreOffersPage : Page
{
    public StoreOffersViewModel ViewModel { get; } = new();

    public StoreOffersPage()
    {
        this.InitializeComponent();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.InitializeAsync();
    }

    private void OpenOfferButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: StoreOffer offer })
        {
            ViewModel.OpenOfferCommand.Execute(offer);
        }
    }
}