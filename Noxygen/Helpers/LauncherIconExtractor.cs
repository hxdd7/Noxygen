using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Noxygen.Helpers;

public static class LauncherIconExtractor
{
    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;
    private const uint SHGFI_SMALLICON = 0x000000001;

    private static readonly string CacheFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Noxygen",
        "LauncherIcons");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(
        string pszPath,
        uint dwFileAttributes,
        out SHFILEINFO psfi,
        uint cbFileInfo,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static string ExtractAndCacheIcon(string? exePath, string launcherName, bool useLargeIcon = true)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return string.Empty;
        }

        try
        {
            Directory.CreateDirectory(CacheFolder);

            string safeKey = ComputeCacheKey(exePath, launcherName, useLargeIcon);
            string cachedPngPath = Path.Combine(CacheFolder, $"{safeKey}.png");

            if (File.Exists(cachedPngPath))
            {
                return cachedPngPath;
            }

            uint flags = SHGFI_ICON | (useLargeIcon ? SHGFI_LARGEICON : SHGFI_SMALLICON);
            IntPtr result = SHGetFileInfo(exePath, 0, out SHFILEINFO shinfo, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);

            if (result == IntPtr.Zero || shinfo.hIcon == IntPtr.Zero)
            {
                return string.Empty;
            }

            try
            {
                using Icon icon = Icon.FromHandle(shinfo.hIcon);
                using Bitmap bitmap = icon.ToBitmap();
                bitmap.Save(cachedPngPath, ImageFormat.Png);
                return cachedPngPath;
            }
            finally
            {
                DestroyIcon(shinfo.hIcon);
            }
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string ComputeCacheKey(string exePath, string launcherName, bool useLargeIcon)
    {
        string fullPath = Path.GetFullPath(exePath).ToLowerInvariant();
        string raw = $"{launcherName}|{fullPath}|{(useLargeIcon ? "lg" : "sm")}";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }
}