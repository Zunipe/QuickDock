using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WpfApp1.Models;

namespace WpfApp1.Services;

public static class IconHelper
{
    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;
    private const uint ShgfiSmallIcon = 0x000000001;
    private const uint ShgfiUseFileAttributes = 0x000000010;
    private const uint ShgfiSysIconIndex = 0x000004000;
    private const uint FileAttributeDirectory = 0x00000010;
    private const int IldTransparent = 0x00000001;
    private const int ShilJumbo = 4;
    private const int ShilExtraLarge = 2;
    private const int ShilLarge = 0;
    private const int HighResExtractSize = 256;
    private const int MaxIconCacheEntries = 256;
    private const int TrimIconCacheTarget = 192;
    private const int MaxConcurrentIconLoads = 4;

    private static readonly Guid ImageListGuid = new("46EB5926-582E-4017-9FEF-E26379B7160C");

    [StructLayout(LayoutKind.Sequential)]
    private struct IMAGELISTDRAWPARAMS
    {
        public int cbSize;
        public IntPtr himl;
        public int i;
        public IntPtr hdcDst;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public int xBitmap;
        public int yBitmap;
        public int rgbBk;
        public int rgbFg;
        public int fStyle;
        public int dwRop;
        public int fState;
        public int Frame;
        public int crEffect;
    }

    [ComImport]
    [Guid("46EB5926-582E-4017-9FEF-E26379B7160C")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IImageList
    {
        [PreserveSig]
        int Add(IntPtr hbmImage, IntPtr hbmMask, ref int pi);

        [PreserveSig]
        int ReplaceIcon(int i, IntPtr hicon, ref int pi);

        [PreserveSig]
        int SetOverlayImage(int iImage, int iOverlay);

        [PreserveSig]
        int Replace(int i, IntPtr hbmImage, IntPtr hbmMask);

        [PreserveSig]
        int AddMasked(IntPtr hbmImage, int crMask, ref int pi);

        [PreserveSig]
        int Draw(ref IMAGELISTDRAWPARAMS pimldp);

        [PreserveSig]
        int Remove(int i);

        [PreserveSig]
        int GetIcon(int i, int flags, out IntPtr picon);
    }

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
        ref SHFILEINFO psfi,
        uint cbFileInfo,
        uint uFlags);

    [DllImport("shell32.dll", EntryPoint = "#727")]
    private static extern int SHGetImageList(int iImageList, ref Guid riid, out IImageList ppv);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint PrivateExtractIcons(
        string szFileName,
        int nIconIndex,
        int cxIcon,
        int cyIcon,
        IntPtr[] phicon,
        int[]? piconid,
        uint nIcons,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private static readonly ConcurrentDictionary<string, IconCacheEntry> IconCache = new();
    private static readonly SemaphoreSlim IconLoadGate = new(MaxConcurrentIconLoads);
    private static readonly Lazy<ImageSource> PlaceholderIcon = new(
        () => CreateDefaultIcon(64),
        LazyThreadSafetyMode.ExecutionAndPublication);

    private sealed class IconCacheEntry(ImageSource source)
    {
        private long _lastAccessUtcTicks = DateTime.UtcNow.Ticks;

        public ImageSource Source { get; } = source;

        public long LastAccessUtcTicks => Volatile.Read(ref _lastAccessUtcTicks);

        public void Touch()
        {
            Volatile.Write(ref _lastAccessUtcTicks, DateTime.UtcNow.Ticks);
        }
    }

    public static ImageSource GetIcon(LaunchItem item, int size = 256)
    {
        var preferredSize = Math.Max(size, HighResExtractSize);
        var customIcon = ResolveCustomIcon(item.CustomIconPath);
        var cacheKey = CreateCacheKey(item, preferredSize, customIcon);

        if (TryGetCachedIcon(cacheKey, out var cached))
        {
            return cached;
        }

        ImageSource image;
        try
        {
            image = customIcon != null
                ? LoadImage(customIcon, preferredSize)
                : GetSystemIcon(item.Path, item.ItemType, preferredSize);
        }
        catch
        {
            image = GetDefaultIcon(preferredSize);
        }

        var newEntry = new IconCacheEntry(image);
        var storedEntry = IconCache.AddOrUpdate(
            cacheKey,
            newEntry,
            (_, existing) =>
            {
                existing.Touch();
                return existing;
            });
        TrimIconCache();
        return storedEntry.Source;
    }

    public static ImageSource GetPlaceholderIcon()
    {
        return PlaceholderIcon.Value;
    }

    public static async Task<ImageSource> GetIconAsync(
        LaunchItem item,
        int size = 256,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var preferredSize = Math.Max(size, HighResExtractSize);
        var customIcon = ResolveCustomIcon(item.CustomIconPath);
        var cacheKey = CreateCacheKey(item, preferredSize, customIcon);

        if (TryGetCachedIcon(cacheKey, out var cached))
        {
            return cached;
        }

        return await Task.Run(async () =>
        {
            await IconLoadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (TryGetCachedIcon(cacheKey, out cached))
                {
                    return cached;
                }

                return GetIcon(item, size);
            }
            finally
            {
                IconLoadGate.Release();
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    public static ImageSource GetSystemIcon(string path, LaunchItemType type, int size = 256)
    {
        try
        {
            if (type == LaunchItemType.Folder)
            {
                return GetFolderIcon(path, size);
            }

            if (File.Exists(path))
            {
                return GetShellIcon(path, isDirectory: false, size);
            }
        }
        catch
        {
            // fall through to default
        }

        return type == LaunchItemType.Folder ? GetFolderIcon(path, size) : GetDefaultIcon(size);
    }

    private static ImageSource GetFolderIcon(string path, int size)
    {
        if (Directory.Exists(path))
        {
            var icon = TryGetShellFileIcon(path, isDirectory: true);
            if (icon != null)
            {
                return icon;
            }
        }

        var fallbackPath = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var fallbackIcon = TryGetShellFileIcon(fallbackPath, isDirectory: true);
        return fallbackIcon ?? GetDefaultIcon(size);
    }

    private static ImageSource GetShellIcon(string path, bool isDirectory, int size)
    {
        if (!isDirectory && ShouldPreferEmbeddedIcon(path))
        {
            var extractedIcon = TryExtractHighResIcon(path, size);
            if (extractedIcon != null)
            {
                return extractedIcon;
            }
        }

        var icon = TryGetShellFileIcon(path, isDirectory);
        if (icon != null)
        {
            return icon;
        }

        if (!isDirectory)
        {
            icon = TryExtractHighResIcon(path, size);
            if (icon != null)
            {
                return icon;
            }
        }

        return isDirectory ? GetFolderIcon(path, size) : GetDefaultIcon(size);
    }

    private static bool ShouldPreferEmbeddedIcon(string path)
    {
        var extension = Path.GetExtension(path);
        return extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".ico", StringComparison.OrdinalIgnoreCase);
    }

    private static ImageSource? TryGetShellFileIcon(string path, bool isDirectory)
    {
        var iconIndex = TryGetSystemIconIndex(path, isDirectory);
        if (iconIndex.HasValue)
        {
            foreach (var listId in new[] { ShilJumbo, ShilExtraLarge, ShilLarge })
            {
                var imageListIcon = TryGetIconFromImageList(iconIndex.Value, listId);
                if (imageListIcon != null)
                {
                    return imageListIcon;
                }
            }
        }

        return TryGetLegacyShellIcon(path, isDirectory);
    }

    private static int? TryGetSystemIconIndex(string path, bool isDirectory)
    {
        var shfi = new SHFILEINFO();
        var flags = ShgfiSysIconIndex;
        var attributes = 0u;

        if (isDirectory)
        {
            flags |= ShgfiUseFileAttributes;
            attributes = FileAttributeDirectory;
            path = string.IsNullOrWhiteSpace(path) ? "Folder" : path;
        }
        else if (!File.Exists(path))
        {
            return null;
        }

        return SHGetFileInfo(
            path,
            attributes,
            ref shfi,
            (uint)Marshal.SizeOf<SHFILEINFO>(),
            flags) != IntPtr.Zero
            ? shfi.iIcon
            : null;
    }

    private static ImageSource? TryGetIconFromImageList(int iconIndex, int imageListId)
    {
        var guid = ImageListGuid;
        if (SHGetImageList(imageListId, ref guid, out var imageList) != 0)
        {
            return null;
        }

        if (imageList.GetIcon(iconIndex, IldTransparent, out var hIcon) != 0 || hIcon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return ToImageSource(hIcon);
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static ImageSource? TryGetLegacyShellIcon(string path, bool isDirectory)
    {
        var shfi = new SHFILEINFO();
        var flags = ShgfiIcon | ShgfiLargeIcon;
        var attributes = 0u;

        if (isDirectory)
        {
            flags |= ShgfiUseFileAttributes;
            attributes = FileAttributeDirectory;
            path = string.IsNullOrWhiteSpace(path) ? "Folder" : path;
        }
        else if (!File.Exists(path))
        {
            return null;
        }

        var result = SHGetFileInfo(
            path,
            attributes,
            ref shfi,
            (uint)Marshal.SizeOf<SHFILEINFO>(),
            flags);

        if (result == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return ToImageSource(shfi.hIcon);
        }
        finally
        {
            DestroyIcon(shfi.hIcon);
        }
    }

    private static ImageSource? TryExtractHighResIcon(string path, int size)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".exe" or ".dll" or ".ico"))
        {
            return null;
        }

        IntPtr[] icons = [IntPtr.Zero];
        var count = PrivateExtractIcons(path, 0, HighResExtractSize, HighResExtractSize, icons, null, 1, 0);
        if (count == 0 || icons[0] == IntPtr.Zero)
        {
            count = PrivateExtractIcons(path, 0, 96, 96, icons, null, 1, 0);
        }

        if (count == 0 || icons[0] == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return ToImageSource(icons[0]);
        }
        finally
        {
            DestroyIcon(icons[0]);
        }
    }

    private static ImageSource LoadImage(string path, int size)
    {
        var decoder = BitmapDecoder.Create(
            new Uri(path, UriKind.Absolute),
            BitmapCreateOptions.IgnoreColorProfile,
            BitmapCacheOption.OnLoad);

        BitmapFrame? largest = null;
        BitmapFrame? smallestAboveTarget = null;
        var largestSize = 0;
        var smallestAboveTargetSize = int.MaxValue;

        foreach (var frame in decoder.Frames)
        {
            var frameSize = Math.Min(frame.PixelWidth, frame.PixelHeight);

            if (frameSize > largestSize)
            {
                largest = frame;
                largestSize = frameSize;
            }

            if (frameSize >= size && frameSize < smallestAboveTargetSize)
            {
                smallestAboveTarget = frame;
                smallestAboveTargetSize = frameSize;
            }
        }

        var selected = smallestAboveTarget ?? largest
            ?? throw new InvalidOperationException($"No image frame found in '{path}'.");

        if (selected.CanFreeze)
        {
            selected.Freeze();
        }

        return selected;
    }

    private static ImageSource ToImageSource(IntPtr hIcon)
    {
        var source = Imaging.CreateBitmapSourceFromHIcon(
            hIcon,
            Int32Rect.Empty,
            BitmapSizeOptions.FromEmptyOptions());
        source.Freeze();
        return source;
    }

    private static ImageSource GetDefaultIcon(int size)
    {
        return PlaceholderIcon.Value;
    }

    private static ImageSource CreateDefaultIcon(int size)
    {
        var drawingVisual = new DrawingVisual();
        using (var dc = drawingVisual.RenderOpen())
        {
            dc.DrawRectangle(
                new SolidColorBrush(System.Windows.Media.Color.FromRgb(99, 102, 241)),
                null,
                new Rect(0, 0, size, size));
            var text = new FormattedText(
                "?",
                System.Globalization.CultureInfo.CurrentCulture,
                System.Windows.FlowDirection.LeftToRight,
                new Typeface("Segoe UI"),
                size * 0.5,
                System.Windows.Media.Brushes.White,
                1.0);
            dc.DrawText(text, new System.Windows.Point((size - text.Width) / 2, (size - text.Height) / 2));
        }

        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(drawingVisual);
        rtb.Freeze();
        return rtb;
    }

    private static string? ResolveCustomIcon(string? path)
    {
        return !string.IsNullOrWhiteSpace(path) && File.Exists(path) ? path : null;
    }

    private static string CreateCacheKey(
        LaunchItem item,
        int size,
        string? customIconPath)
    {
        var itemPath = item.Path ?? string.Empty;
        var customPath = customIconPath ?? string.Empty;
        return string.Concat(
            ((int)item.ItemType).ToString(),
            "|",
            size.ToString(),
            "|",
            itemPath.Length.ToString(),
            ":",
            itemPath,
            "|",
            customPath.Length.ToString(),
            ":",
            customPath,
            "|",
            GetResourceVersion(itemPath),
            "|",
            customIconPath == null ? "none" : GetResourceVersion(customIconPath));
    }

    private static string GetResourceVersion(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var info = new FileInfo(path);
                return $"f:{info.Length}:{info.LastWriteTimeUtc.Ticks}";
            }

            if (Directory.Exists(path))
            {
                var info = new DirectoryInfo(path);
                return $"d:{info.LastWriteTimeUtc.Ticks}";
            }
        }
        catch
        {
            // A transient filesystem error should not prevent fallback icon rendering.
        }

        return "missing";
    }

    private static bool TryGetCachedIcon(string cacheKey, out ImageSource image)
    {
        if (IconCache.TryGetValue(cacheKey, out var entry))
        {
            entry.Touch();
            image = entry.Source;
            return true;
        }

        image = null!;
        return false;
    }

    private static void TrimIconCache()
    {
        if (IconCache.Count <= MaxIconCacheEntries)
        {
            return;
        }

        var removeCount = IconCache.Count - TrimIconCacheTarget;
        var oldestKeys = IconCache
            .OrderBy(pair => pair.Value.LastAccessUtcTicks)
            .Take(removeCount)
            .Select(pair => pair.Key)
            .ToArray();

        foreach (var key in oldestKeys)
        {
            IconCache.TryRemove(key, out _);
        }
    }

    public static LaunchItemType DetectType(string path)
    {
        if (Directory.Exists(path))
        {
            return LaunchItemType.Folder;
        }

        if (File.Exists(path))
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".exe" or ".bat" or ".cmd" or ".msi" or ".lnk")
            {
                return LaunchItemType.Application;
            }

            return LaunchItemType.File;
        }

        return LaunchItemType.Application;
    }

    public static string GetDisplayName(string path)
    {
        if (Directory.Exists(path))
        {
            return Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }

        if (File.Exists(path))
        {
            return Path.GetFileNameWithoutExtension(path);
        }

        return path;
    }
}
