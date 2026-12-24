using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FocusTray.UI
{
    internal sealed class IconCache
    {
        private const uint SHGFI_ICON = 0x000000100u;
        private const uint SHGFI_LARGEICON = 0x000000000u;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SHFILEINFOW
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
        private static extern IntPtr SHGetFileInfoW(
            string pszPath,
            uint dwFileAttributes,
            ref SHFILEINFOW psfi,
            uint cbFileInfo,
            uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private readonly ConcurrentDictionary<string, ImageSource> _cache =
            new ConcurrentDictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        private readonly ConcurrentDictionary<string, byte> _inFlight =
            new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        private readonly ImageSource _fallbackIcon;

        public IconCache()
        {
            _fallbackIcon = BuildFallbackIcon();
        }

        public ImageSource GetOrLoad(string exePath, Dispatcher dispatcher, Action<ImageSource> onLoaded)
        {
            if (string.IsNullOrWhiteSpace(exePath))
            {
                return _fallbackIcon;
            }

            ImageSource cached;
            if (_cache.TryGetValue(exePath, out cached))
            {
                return cached;
            }

            if (_inFlight.TryAdd(exePath, 0))
            {
                Task.Run(() =>
                {
                    ImageSource extracted = ExtractIconFrozen(exePath);
                    if (extracted != null)
                    {
                        _cache[exePath] = extracted;
                        if (dispatcher != null && onLoaded != null)
                        {
                            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => onLoaded(extracted)));
                        }
                    }
                    else
                    {
                        _cache[exePath] = _fallbackIcon;
                    }

                    byte dummy;
                    _inFlight.TryRemove(exePath, out dummy);
                });
            }

            return _fallbackIcon;
        }

        private static ImageSource ExtractIconFrozen(string exePath)
        {
            if (!File.Exists(exePath)) return null;

            var shfi = new SHFILEINFOW();
            IntPtr res = SHGetFileInfoW(
                exePath,
                0u,
                ref shfi,
                (uint)Marshal.SizeOf(typeof(SHFILEINFOW)),
                SHGFI_ICON | SHGFI_LARGEICON);

            if (res == IntPtr.Zero || shfi.hIcon == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                BitmapSource src = Imaging.CreateBitmapSourceFromHIcon(
                    shfi.hIcon,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromWidthAndHeight(32, 32));
                src.Freeze();
                return src;
            }
            catch
            {
                return null;
            }
            finally
            {
                DestroyIcon(shfi.hIcon);
            }
        }

        private static ImageSource BuildFallbackIcon()
        {
            var dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen())
            {
                var bg = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x36));
                var stroke = new Pen(new SolidColorBrush(Color.FromRgb(0x52, 0x52, 0x64)), 1.5);
                dc.DrawRoundedRectangle(bg, stroke, new Rect(2, 2, 20, 20), 5, 5);
                var dot = new SolidColorBrush(Color.FromRgb(0x9E, 0x9E, 0xAE));
                dc.DrawEllipse(dot, null, new Point(12, 12), 3.5, 3.5);
            }
            var rtb = new RenderTargetBitmap(24, 24, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }
    }
}
