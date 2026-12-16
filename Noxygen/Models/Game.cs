using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Globalization;

namespace Noxygen.Models;

public partial class Game : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PinMenuText))]
    [NotifyPropertyChangedFor(nameof(PinMenuGlyph))]
    private bool _isPinned;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RunAsAdminMenuText))]
    private bool _runAsAdmin;

    public bool HasCustomMetadata { get; set; }

    public string Title { get; set; } = string.Empty;
    public string InstallPath { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string SteamId { get; set; } = string.Empty;
    public string AppId
    {
        get => SteamId;
        set => SteamId = value;
    }
    public double InstalledSizeGb { get; set; }

    public string DisplaySize
    {
        get
        {
            if (InstalledSizeGb <= 0)
            {
                return "0 MB";
            }

            if (InstalledSizeGb < 1.0)
            {
                double sizeMb = Math.Round(InstalledSizeGb * 1024.0);
                return $"{sizeMb.ToString("0", CultureInfo.CurrentCulture)} MB";
            }

            return $"{InstalledSizeGb.ToString("F1", CultureInfo.CurrentCulture)} GB";
        }
    }

    public string Launcher { get; set; } = "Custom";

    public string Company { get; set; } = string.Empty;
    public string Genre { get; set; } = string.Empty;
    public string BackgroundUrl { get; set; } = string.Empty;
    public string CoverArtUrl { get; set; } = string.Empty;
    public string IconUrl { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;

    public string PinMenuText => IsPinned ? "Unpin from Sidebar" : "Pin to Sidebar";
    public string PinMenuGlyph => IsPinned ? "\uE77A" : "\uE718";

    public string RunAsAdminMenuText => RunAsAdmin ? "Disable Run as Administrator" : "Run as Administrator";
}