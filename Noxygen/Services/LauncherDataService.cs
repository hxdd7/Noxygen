using Noxygen.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Noxygen.Services;

public class LauncherDataService
{
    // Changed from LocalApplicationData to ApplicationData (Roaming AppData)
    // so launcher caches persist across MSIX uninstalls and updates.
    private static readonly string FolderPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Noxygen");

    private static readonly string FilePath = Path.Combine(FolderPath, "launchers_cache.json");
    private static readonly SemaphoreSlim _saveLock = new(1, 1);

    public List<Launcher> LoadLaunchersSync()
    {
        try
        {
            if (!File.Exists(FilePath)) return new List<Launcher>();
            string json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<List<Launcher>>(json) ?? new List<Launcher>();
        }
        catch
        {
            return new List<Launcher>();
        }
    }

    public async Task SaveLaunchersAsync(List<Launcher> launchers)
    {
        await _saveLock.WaitAsync();
        try
        {
            if (!Directory.Exists(FolderPath)) Directory.CreateDirectory(FolderPath);
            string json = JsonSerializer.Serialize(launchers, new JsonSerializerOptions { WriteIndented = true });
            string tempFilePath = FilePath + ".tmp";
            await File.WriteAllTextAsync(tempFilePath, json);
            File.Move(tempFilePath, FilePath, overwrite: true);
        }
        catch { }
        finally
        {
            _saveLock.Release();
        }
    }
}