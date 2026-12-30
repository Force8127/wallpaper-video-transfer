using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WpfImage = System.Windows.Controls.Image;

namespace WallVault
{
    // One instance per preview layer. The caller starts and disposes it on the UI thread.
    internal sealed class GifPlayer : IDisposable
    {
        const int MaxBytes = 24 * 1024 * 1024;
        const int MaxPixels = 6 * 1024 * 1024;
        const int MaxFrames = 600;
        static readonly DependencyProperty PlayerProperty = DependencyProperty.RegisterAttached(
            "ActiveGifPlayer", typeof(GifPlayer), typeof(GifPlayer), new PropertyMetadata(null));

        readonly WpfImage target;
        readonly System.Windows.Media.ImageSource previous;
        readonly CancellationTokenSource stop = new CancellationTokenSource();
        readonly Task worker;
        BitmapSource last;
        int disposed;

        internal static GifPlayer Start(WpfImage target, string path)
        {
            if (target == null || string.IsNullOrWhiteSpace(path) || !target.Dispatcher.CheckAccess() ||
                target.Dispatcher.HasShutdownStarted) return null;
            var old = target.GetValue(PlayerProperty) as GifPlayer;
            if (old != null) old.Dispose();
            return new GifPlayer(target, path);
        }

        GifPlayer(WpfImage target, string path)
        {
            this.target = target;
            previous = target.Source;
            target.SetValue(PlayerProperty, this);
            worker = Task.Run(() => PlayAsync(path, stop.Token));
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            stop.Cancel();
            // The decoder owns the GDI+ objects; never dispose one while it is drawing.
            worker.ContinueWith(t => stop.Dispose(), TaskScheduler.Default);
            if (target.Dispatcher.CheckAccess()) Detach();
            else if (!target.Dispatcher.HasShutdownStarted)
                target.Dispatcher.BeginInvoke(new Action(Detach));
        }

        void Detach()
        {
            if (!ReferenceEquals(target.GetValue(PlayerProperty), this)) return;
            target.ClearValue(PlayerProperty);
            if (last != null && ReferenceEquals(target.Source, last))
                target.SetCurrentValue(WpfImage.SourceProperty, previous);
            last = null;
        }

        static byte[] ReadLocal(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\", StringComparison.Ordinal) ||
                new DriveInfo(Path.GetPathRoot(full)).DriveType == DriveType.Network ||
                (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) return null;
            using (var file = new FileStream(full, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan))
            {
                long n = file.Length;
                if (n < 14 || n > MaxBytes) return null;
                var bytes = new byte[(int)n];
                for (int p = 0; p < n; )
                {
                    token.ThrowIfCancellationRequested();
                    int got = file.Read(bytes, p, Math.Min(bytes.Length - p, 65536));
                    if (got == 0) return null;
                    p += got;
                }
                return bytes;
            }
        }

        // Check the logical canvas AND individual frame rectangles before invoking GDI+.
        static bool Valid(byte[] data, CancellationToken token)
        {
            if (data == null || data[0] != 'G' || data[1] != 'I' || data[2] != 'F' ||
                data[3] != '8' || (data[4] != '7' && data[4] != '9') || data[5] != 'a') return false;
            int w = BitConverter.ToUInt16(data, 6), h = BitConverter.ToUInt16(data, 8);
            if (w == 0 || h == 0 || w > 4096 || h > 4096 || w*h > MaxPixels) return false;
            int frames = 0, p = 13;
            if ((data[10] & 128) != 0) p += 6 << (data[10] & 7);
            while (p < data.Length)
            {
                token.ThrowIfCancellationRequested();
                int kind = data[p++];
                if (kind == 0x3B) return frames > 0;
                if (kind == 0x2C)
                {
                    if (p + 9 > data.Length || ++frames > MaxFrames ||
                        (long)frames * w * h > 320000000L) return false;
                    int fw = BitConverter.ToUInt16(data, p + 4), fh = BitConverter.ToUInt16(data, p + 6);
                    if (fw == 0 || fh == 0 || fw + BitConverter.ToUInt16(data, p) > w ||
                        fh + BitConverter.ToUInt16(data, p + 2) > h) return false;
                    int packed = data[p + 8];
                    p += 9;
                    if ((packed & 128) != 0) p += 6 << (packed & 7);
                    p++; // minimum LZW code size
                }
                else if (kind == 0x21) p++; // extension label
                else if (kind == 0) continue;
                else return false;
                while (p < data.Length)
                {
                    int length = data[p++];
                    if (length == 0) break;
                    p += length;
                }
            }
            return false;
        }

        static int[] Delays(Image gif, int count)
        {
            byte[] ticks = null;
            if (Array.IndexOf(gif.PropertyIdList, 0x5100) >= 0)
                ticks = gif.GetPropertyItem(0x5100).Value;
            var times = new int[count];
            for (int i = 0; i < count; i++)
            {
                int cs = ticks != null && (i+1)*4 <= ticks.Length ? BitConverter.ToInt32(ticks, i*4) : 0;
                times[i] = cs <= 1 ? 100 : Math.Min(6000, cs) * 10;
            }
            return times;
        }

        static BitmapSource Render(Image gif, int index, Bitmap canvas, Graphics g)
        {
            gif.SelectActiveFrame(FrameDimension.Time, index);
            var rect = new Rectangle(0, 0, canvas.Width, canvas.Height);
            g.Clear(Color.Transparent);
            g.DrawImage(gif, rect, 0, 0, gif.Width, gif.Height, GraphicsUnit.Pixel);
            g.Flush();
            var bits = canvas.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            try
            {
                var frame = BitmapSource.Create(rect.Width, rect.Height, 96, 96,
                    System.Windows.Media.PixelFormats.Pbgra32, null, bits.Scan0, bits.Stride*rect.Height, bits.Stride);
                frame.Freeze();
                return frame;
            }
            finally { canvas.UnlockBits(bits); }
        }

        async Task PlayAsync(string path, CancellationToken token)
        {
            try
            {
                byte[] bytes = ReadLocal(path, token);
                if (!Valid(bytes, token)) return;
                using (var stream = new MemoryStream(bytes, false))
                using (var gif = Image.FromStream(stream, false, false))
                {
                    int count = gif.GetFrameCount(FrameDimension.Time);
                    if (count < 1 || count > MaxFrames) return;
                    int[] delays = Delays(gif, count);
                    double ratio = Math.Min(1.0, 960.0 / Math.Max(gif.Width, gif.Height));
                    int w = Math.Max(1, (int)Math.Round(gif.Width*ratio));
                    int h = Math.Max(1, (int)Math.Round(gif.Height*ratio));
                    using (var canvas = new Bitmap(w, h, PixelFormat.Format32bppPArgb))
                    using (var g = Graphics.FromImage(canvas))
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.InterpolationMode = InterpolationMode.Bilinear;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        var clock = Stopwatch.StartNew();
                        long next = 0;
                        for (int i = 0; !token.IsCancellationRequested; i = (i+1)%count)
                        {
                            BitmapSource frame = Render(gif, i, canvas, g);
                            int wait = (int)(next - clock.ElapsedMilliseconds);
                            if (wait > 0) await Task.Delay(wait, token).ConfigureAwait(false);
                            token.ThrowIfCancellationRequested();
                            if (target.Dispatcher.HasShutdownStarted) return;
                            // Await presentation for back pressure: never queue a full sequence of frames.
                            await target.Dispatcher.InvokeAsync(new Action(() => {
                                if (token.IsCancellationRequested || !ReferenceEquals(target.GetValue(PlayerProperty), this)) return;
                                last = frame;
                                target.SetCurrentValue(WpfImage.SourceProperty, frame);
                            }), DispatcherPriority.Background, token).Task.ConfigureAwait(false);
                            if (count == 1) return;
                            next = clock.ElapsedMilliseconds + delays[i];
                        }
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception) { /* Unavailable or corrupt previews keep the static fallback. */ }
        }
    }
}
