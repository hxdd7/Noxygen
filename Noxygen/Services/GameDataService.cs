using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Noxygen.Helpers;
using Noxygen.Models;

namespace Noxygen.Services;

public class GameDataService
{
    // Changed from LocalApplicationData to ApplicationData (Roaming AppData) 
    // so user libraries persist across MSIX uninstalls and updates.
    private static readonly string FolderPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Noxygen");

    private static readonly string ImageCacheFolder = Path.Combine(FolderPath, "ImageCache");
    private static readonly string FilePath = Path.Combine(FolderPath, "games_cache.json");
    private static readonly string BackupFilePath = Path.Combine(FolderPath, "games_cache.bak.json");

    private static readonly HttpClient _httpClient = new();
    private static readonly SemaphoreSlim _saveLock = new(1, 1);

    public GameDataService()
    {
        if (!Directory.Exists(FolderPath))
            Directory.CreateDirectory(FolderPath);

        if (!Directory.Exists(ImageCacheFolder))
            Directory.CreateDirectory(ImageCacheFolder);

        if (!_httpClient.DefaultRequestHeaders.Contains("User-Agent"))
        {
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36 NoxygenApp/1.0");
        }
    }

    /// <summary>
    /// Loads saved local games, scans for newly installed launcher games, 
    /// merges them without deleting manual entries, and saves back to cache.
    /// </summary>
    public async Task<List<Game>> LoadAndSyncGamesAsync()
    {
        // 1. Load existing saved games (including manual additions)
        var savedGames = await LoadGamesAsync();
        var savedMap = savedGames
            .Where(g => !string.IsNullOrWhiteSpace(g.Title))
            .GroupBy(g => g.Title.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        // 2. Scan system for launcher installations
        var scanner = new GameScanner();
        var scannedGames = await Task.Run(() => scanner.ScanAll()) ?? new List<Game>();

        // 3. Merge scanned games into saved games
        foreach (var scanned in scannedGames)
        {
            if (scanned == null || string.IsNullOrWhiteSpace(scanned.Title))
                continue;

            string normalizedTitle = scanned.Title.Trim();

            if (!savedMap.TryGetValue(normalizedTitle, out var existing))
            {
                // New game found on disk -> add to list
                savedGames.Add(scanned);
                savedMap[normalizedTitle] = scanned;
            }
            else
            {
                // Existing game -> update install/exe paths in case they moved, keep custom URLs
                if (!string.IsNullOrWhiteSpace(scanned.InstallPath))
                    existing.InstallPath = scanned.InstallPath;

                if (!string.IsNullOrWhiteSpace(scanned.ExecutablePath) &&
                    (string.IsNullOrWhiteSpace(existing.ExecutablePath) || !File.Exists(existing.ExecutablePath)))
                    existing.ExecutablePath = scanned.ExecutablePath;

                if (scanned.InstalledSizeGb > 0)
                    existing.InstalledSizeGb = scanned.InstalledSizeGb;

                if (!string.IsNullOrWhiteSpace(scanned.AppId))
                    existing.AppId = scanned.AppId;
                else if (string.IsNullOrWhiteSpace(existing.SteamId) && !string.IsNullOrWhiteSpace(scanned.SteamId))
                    existing.SteamId = scanned.SteamId;

                if (!string.IsNullOrWhiteSpace(scanned.Launcher) &&
                    (string.IsNullOrWhiteSpace(existing.Launcher) ||
                     string.Equals(existing.Launcher, "Custom", StringComparison.OrdinalIgnoreCase)))
                    existing.Launcher = scanned.Launcher;

                if (string.IsNullOrWhiteSpace(existing.Genre) && !string.IsNullOrWhiteSpace(scanned.Genre))
                    existing.Genre = scanned.Genre;
            }
        }

        // 4. Cache remote images & save merged list safely
        await SaveGamesAsync(savedGames, allowMassDrop: false);

        return savedGames;
    }

    public List<Game> LoadGamesSync()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                string json = File.ReadAllText(FilePath);
                var loaded = JsonSerializer.Deserialize<List<Game>>(json);
                if (loaded != null)
                {
                    return loaded.Where(g => g != null && !string.IsNullOrWhiteSpace(g.Title)).ToList();
                }
            }

            if (File.Exists(BackupFilePath))
            {
                string backupJson = File.ReadAllText(BackupFilePath);
                var backupLoaded = JsonSerializer.Deserialize<List<Game>>(backupJson);
                if (backupLoaded != null && backupLoaded.Count > 0)
                {
                    Debug.WriteLine("[LibraryGuard] Primary cache missing/unreadable; restored from backup.");
                    return backupLoaded.Where(g => g != null && !string.IsNullOrWhiteSpace(g.Title)).ToList();
                }
            }

            return new List<Game>();
        }
        catch
        {
            return new List<Game>();
        }
    }

    public async Task<List<Game>> LoadGamesAsync()
    {
        return await Task.Run(LoadGamesSync);
    }

    public async Task<bool> SaveGamesAsync(List<Game>? games, bool allowMassDrop = false)
    {
        if (games == null)
        {
            Debug.WriteLine("[LibraryGuard] Aborted save: candidate list is null.");
            return false;
        }

        await _saveLock.WaitAsync();
        try
        {
            if (!Directory.Exists(FolderPath)) Directory.CreateDirectory(FolderPath);
            if (!Directory.Exists(ImageCacheFolder)) Directory.CreateDirectory(ImageCacheFolder);

            var sanitized = games
                .Where(g => g != null && !string.IsNullOrWhiteSpace(g.Title))
                .ToList();

            List<Game> existingGames = LoadGamesSync();

            // Hard stop if a non-empty library would be erased or suddenly collapsed without explicit approval
            if (existingGames.Count > 0)
            {
                if (sanitized.Count == 0)
                {
                    Debug.WriteLine($"[LibraryGuard] Blocked full library wipe ({existingGames.Count} existing games -> 0).");
                    return false;
                }

                bool suspiciousDrop = !allowMassDrop &&
                                      existingGames.Count >= 3 &&
                                      sanitized.Count < (int)Math.Ceiling(existingGames.Count * 0.2);

                if (suspiciousDrop)
                {
                    Debug.WriteLine($"[LibraryGuard] Blocked suspicious game count drop ({existingGames.Count} -> {sanitized.Count}).");
                    return false;
                }

                // Write a safety backup before modifying the primary library file
                if (File.Exists(FilePath))
                {
                    File.Copy(FilePath, BackupFilePath, overwrite: true);
                }
            }

            foreach (var game in sanitized)
            {
                game.CoverArtUrl = await CacheImageAsync(game.CoverArtUrl, $"{game.Title}_cover");
                game.BackgroundUrl = await CacheImageAsync(game.BackgroundUrl, $"{game.Title}_bg");
                game.IconUrl = await ResolveAndCacheIconAsync(game);
            }

            string json = JsonSerializer.Serialize(sanitized, new JsonSerializerOptions { WriteIndented = true });
            string tempFilePath = FilePath + ".tmp";
            await File.WriteAllTextAsync(tempFilePath, json);
            File.Move(tempFilePath, FilePath, overwrite: true);

            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[LibraryGuard] Save failed without erasing library: {ex.Message}");
            return false;
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private async Task<string> ResolveAndCacheIconAsync(Game game)
    {
        // Keep existing valid cached icon if present
        if (!string.IsNullOrWhiteSpace(game.IconUrl) && File.Exists(game.IconUrl))
        {
            return game.IconUrl;
        }

        // If IconUrl is a remote URL, cache it like other metadata images
        if (!string.IsNullOrWhiteSpace(game.IconUrl) &&
            (game.IconUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
             game.IconUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            return await CacheImageAsync(game.IconUrl, $"{game.Title}_icon");
        }

        // Extract directly from the game's .exe and save as a local PNG in ImageCache
        if (!string.IsNullOrWhiteSpace(game.ExecutablePath) && File.Exists(game.ExecutablePath))
        {
            string? extractedPath = await Task.Run(() => ExtractExeIconToCache(game.ExecutablePath, $"{game.Title}_icon"));
            if (!string.IsNullOrWhiteSpace(extractedPath) && File.Exists(extractedPath))
            {
                return extractedPath;
            }
        }

        return game.IconUrl ?? string.Empty;
    }

    private string? ExtractExeIconToCache(string exePath, string filePrefix)
    {
        IntPtr hIconLarge = IntPtr.Zero;
        IntPtr hIconSmall = IntPtr.Zero;
        IntPtr hScreenDc = IntPtr.Zero;
        ICONINFO iconInfo = default;

        try
        {
            string safePrefix = string.Join("_", filePrefix.Split(Path.GetInvalidFileNameChars()));
            string exeHash = GetMd5Hash(exePath.ToLowerInvariant());
            string localFilePath = Path.Combine(ImageCacheFolder, $"{safePrefix}_{exeHash}.png");

            if (File.Exists(localFilePath))
            {
                return localFilePath;
            }

            uint iconCount = ExtractIconEx(exePath, 0, out hIconLarge, out hIconSmall, 1);
            IntPtr selectedIcon = hIconLarge != IntPtr.Zero ? hIconLarge : hIconSmall;
            if (iconCount == 0 || selectedIcon == IntPtr.Zero)
            {
                return null;
            }

            if (!GetIconInfo(selectedIcon, out iconInfo) || iconInfo.hbmColor == IntPtr.Zero)
            {
                return null;
            }

            if (GetObject(iconInfo.hbmColor, Marshal.SizeOf<BITMAP>(), out BITMAP bmp) == 0 ||
                bmp.bmWidth <= 0 || bmp.bmHeight <= 0)
            {
                return null;
            }

            int width = bmp.bmWidth;
            int height = bmp.bmHeight;

            hScreenDc = GetDC(IntPtr.Zero);
            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // Top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0 // BI_RGB
                }
            };

            byte[] bgraPixels = new byte[width * height * 4];
            int scanLines = GetDIBits(hScreenDc, iconInfo.hbmColor, 0, (uint)height, bgraPixels, ref bmi, 0);
            if (scanLines == 0)
            {
                return null;
            }

            // Convert BGRA to RGBA and preserve alpha channel
            byte[] rgbaPixels = new byte[bgraPixels.Length];
            bool hasNonZeroAlpha = false;
            for (int i = 0; i < bgraPixels.Length; i += 4)
            {
                byte b = bgraPixels[i];
                byte g = bgraPixels[i + 1];
                byte r = bgraPixels[i + 2];
                byte a = bgraPixels[i + 3];

                if (a > 0) hasNonZeroAlpha = true;

                rgbaPixels[i] = r;
                rgbaPixels[i + 1] = g;
                rgbaPixels[i + 2] = b;
                rgbaPixels[i + 3] = a;
            }

            if (!hasNonZeroAlpha)
            {
                for (int i = 3; i < rgbaPixels.Length; i += 4)
                {
                    rgbaPixels[i] = 255;
                }
            }

            byte[] pngBytes = EncodeRgbaToPng(rgbaPixels, width, height);
            File.WriteAllBytes(localFilePath, pngBytes);

            return localFilePath;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[IconExtraction] Failed for '{exePath}': {ex.Message}");
            return null;
        }
        finally
        {
            if (hScreenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hScreenDc);
            if (iconInfo.hbmColor != IntPtr.Zero) DeleteObject(iconInfo.hbmColor);
            if (iconInfo.hbmMask != IntPtr.Zero) DeleteObject(iconInfo.hbmMask);
            if (hIconLarge != IntPtr.Zero) DestroyIcon(hIconLarge);
            if (hIconSmall != IntPtr.Zero) DestroyIcon(hIconSmall);
        }
    }

    private static byte[] EncodeRgbaToPng(byte[] rgbaPixels, int width, int height)
    {
        int stride = width * 4;
        byte[] rawScanlines = new byte[height * (1 + stride)];

        for (int y = 0; y < height; y++)
        {
            int dstRowStart = y * (1 + stride);
            rawScanlines[dstRowStart] = 0; // Filter type 0 (None)
            Buffer.BlockCopy(rgbaPixels, y * stride, rawScanlines, dstRowStart + 1, stride);
        }

        byte[] compressedData;
        using (var ms = new MemoryStream())
        {
            using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(rawScanlines, 0, rawScanlines.Length);
            }
            compressedData = ms.ToArray();
        }

        byte[] ihdrData = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdrData.AsSpan(0, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdrData.AsSpan(4, 4), (uint)height);
        ihdrData[8] = 8; // Bit depth
        ihdrData[9] = 6; // Color type: RGBA
        ihdrData[10] = 0; // Compression method
        ihdrData[11] = 0; // Filter method
        ihdrData[12] = 0; // Interlace method

        using var pngStream = new MemoryStream();
        // PNG signature
        pngStream.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        WritePngChunk(pngStream, "IHDR", ihdrData);
        WritePngChunk(pngStream, "IDAT", compressedData);
        WritePngChunk(pngStream, "IEND", Array.Empty<byte>());

        return pngStream.ToArray();
    }

    private static void WritePngChunk(Stream output, string chunkType, byte[] data)
    {
        byte[] typeBytes = Encoding.ASCII.GetBytes(chunkType);
        byte[] lengthBytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lengthBytes, (uint)data.Length);

        output.Write(lengthBytes, 0, 4);
        output.Write(typeBytes, 0, 4);
        if (data.Length > 0)
        {
            output.Write(data, 0, data.Length);
        }

        uint crc = ComputePngCrc32(typeBytes, data);
        byte[] crcBytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes, 0, 4);
    }

    private static uint ComputePngCrc32(byte[] typeBytes, byte[] data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in typeBytes)
        {
            crc = UpdateCrc32(crc, b);
        }
        foreach (byte b in data)
        {
            crc = UpdateCrc32(crc, b);
        }
        return crc ^ 0xFFFFFFFFu;
    }

    private static uint UpdateCrc32(uint crc, byte b)
    {
        crc ^= b;
        for (int i = 0; i < 8; i++)
        {
            uint mask = (uint)-(int)(crc & 1u);
            crc = (crc >> 1) ^ (0xEDB88320u & mask);
        }
        return crc;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        public bool fIcon;
        public int xHotspot;
        public int yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(
        string lpszFile,
        int nIconIndex,
        out IntPtr phiconLarge,
        out IntPtr phiconSmall,
        uint nIcons);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetObject(IntPtr hObject, int nCount, out BITMAP lpObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int GetDIBits(
        IntPtr hdc,
        IntPtr hbmp,
        uint uStartScan,
        uint cScanLines,
        [Out] byte[] lpvBits,
        ref BITMAPINFO lpbi,
        uint uUsage);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    private async Task<string> CacheImageAsync(string rawUrl, string filePrefix)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return string.Empty;

        if (!rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return rawUrl;
        }

        try
        {
            string safePrefix = string.Join("_", filePrefix.Split(Path.GetInvalidFileNameChars()));
            string urlHash = GetMd5Hash(rawUrl);
            string extension = GetImageExtension(rawUrl);
            string localFilePath = Path.Combine(ImageCacheFolder, $"{safePrefix}_{urlHash}{extension}");

            if (File.Exists(localFilePath))
            {
                return localFilePath;
            }

            byte[] imageBytes = await _httpClient.GetByteArrayAsync(rawUrl);
            await File.WriteAllBytesAsync(localFilePath, imageBytes);

            return localFilePath;
        }
        catch
        {
            return rawUrl;
        }
    }

    private string GetImageExtension(string url)
    {
        string cleanUrl = url.Split('?')[0].Split('#')[0];
        if (cleanUrl.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return ".png";
        if (cleanUrl.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)) return ".webp";
        if (cleanUrl.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)) return ".gif";
        if (cleanUrl.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)) return ".jpeg";
        return ".jpg";
    }

    private string GetMd5Hash(string input)
    {
        byte[] inputBytes = Encoding.UTF8.GetBytes(input);
        byte[] hashBytes = MD5.HashData(inputBytes);
        return Convert.ToHexString(hashBytes)[..8];
    }
}