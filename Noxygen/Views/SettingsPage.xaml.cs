using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Noxygen.ViewModels;
using System;
using System.IO;

namespace Noxygen.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; } = new();

    public SettingsPage()
    {
        this.InitializeComponent();
        LoadAboutIcon();
    }

    private void LoadAboutIcon()
    {
        try
        {
            string iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Noxygen.png");
            if (File.Exists(iconPath))
            {
                AboutIconImage.Source = new BitmapImage(new Uri(Path.GetFullPath(iconPath)));
            }
        }
        catch
        {
            // Ignore missing icon file
        }
    }
}