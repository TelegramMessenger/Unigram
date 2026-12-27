//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace Telegram.Views
{
    // A page's answer for thumbnail:given:<key>, from the best to the first there is. Width and Height
    // are Image's, and only save memory: without them it is decoded whole.
    public readonly record struct LoomThumbnail(File Image, int Width, int Height, File Thumbnail, Minithumbnail Minithumbnail);

    // The photos of one open page that cover a view of any shape, where LoomPictureHost draws squares.
    // Loom only holds the rows near the screen, and a row it drops stops asking for its files.
    public sealed class LoomThumbnailHost
    {
        // TDLib's priorities, as LoomPictureHost's.
        private const int Priority = 1;
        private const int OnScreenPriority = 2;

        private readonly IClientService _clientService;
        private readonly Func<long, LoomThumbnail> _given;
        private readonly FrameworkElement _element;
        private readonly DispatcherQueue _dispatcherQueue;

        private readonly Dictionary<ulong, Thumbnail> _thumbnails = new();

        private XamlRoot _xamlRoot;
        private double _scale = 1;
        private bool _closed;

        public LoomThumbnailHost(IClientService clientService, FrameworkElement element, Func<long, LoomThumbnail> given)
        {
            _clientService = clientService;
            _given = given;
            _element = element;
            _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        }

        public bool IsClosed => _closed;

        public static bool TryParse(ReadOnlySpan<byte> name, out long key)
        {
            key = 0;
            return name.StartsWith("thumbnail:given:"u8)
                && Utf8Parser.TryParse(name.Slice(16), out key, out int consumed)
                && consumed == name.Length - 16;
        }

        public bool Has(ulong item) => _thumbnails.ContainsKey(item);

        public unsafe nint Make(LoomItem* item, long key)
        {
            if (_closed || item->Content == null)
            {
                return 0;
            }

            if (_xamlRoot == null && _element.XamlRoot != null)
            {
                _xamlRoot = _element.XamlRoot;
                _xamlRoot.Changed += OnXamlRootChanged;
                _scale = _xamlRoot.RasterizationScale;
            }

            var thumbnail = new Thumbnail(this);
            _thumbnails[item->Id] = thumbnail;

            var bounds = item->Content->Bounds;
            thumbnail.Arrange((float)bounds.Width, (float)bounds.Height);
            thumbnail.Show(key, _given(key));

            return LoomView.ToNative(thumbnail.Visual);
        }

        // False when the item is not a thumbnail any more, and Loom then drops it and asks again.
        public unsafe bool Change(LoomItem* item)
        {
            if (!_thumbnails.TryGetValue(item->Id, out var thumbnail))
            {
                return false;
            }

            var content = item->Content;
            if (content == null || !TryParse(content->Name.Span, out long key))
            {
                return false;
            }

            thumbnail.Arrange((float)content->Bounds.Width, (float)content->Bounds.Height);

            if (key != thumbnail.Key)
            {
                thumbnail.Show(key, _given(key));
            }

            return true;
        }

        public bool Drop(ulong item)
        {
            if (!_thumbnails.Remove(item, out var thumbnail))
            {
                return false;
            }

            thumbnail.Close(true);
            return true;
        }

        public void Playable(ulong item, bool playable)
        {
            if (!_closed && _thumbnails.TryGetValue(item, out var thumbnail))
            {
                thumbnail.SetPlayable(playable);
            }
        }

        // A given photo is shown again when the page's answer for it has other files.
        public void Refresh(long key)
        {
            if (_closed)
            {
                return;
            }

            foreach (var thumbnail in _thumbnails.Values)
            {
                if (thumbnail.Key == key)
                {
                    thumbnail.Refresh(_given(key));
                }
            }
        }

        // Downloads go on here: the page shown next often wants the same files.
        public void Dispose()
        {
            _closed = true;

            if (_xamlRoot != null)
            {
                _xamlRoot.Changed -= OnXamlRootChanged;
                _xamlRoot = null;
            }

            foreach (var thumbnail in _thumbnails.Values)
            {
                thumbnail.Close(false);
            }

            _thumbnails.Clear();
        }

        private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
        {
            if (_closed || sender.RasterizationScale == _scale)
            {
                return;
            }

            _scale = sender.RasterizationScale;

            foreach (var thumbnail in _thumbnails.Values)
            {
                thumbnail.Load();
            }
        }

        private sealed class Thumbnail
        {
            private enum Stage
            {
                None,
                Blurred,
                Thumbnail,
                Image
            }

            private readonly LoomThumbnailHost _host;
            private readonly CompositionSurfaceBrush _brush;
            private readonly UpdateHandler<File> _updated;
            private readonly DispatcherQueueHandler _posted;

            public readonly SpriteVisual Visual;

            private LoomThumbnail _source;
            private float _width;
            private float _height;
            private bool _playable;
            private bool _closed;

            private long _imageToken;
            private long _thumbnailToken;

            // What is on screen, and what replaces it once it is decoded.
            private LoadedImageSurface _surface;
            private LoadedImageSurface _next;
            private IRandomAccessStream _stream;

            // The best stage asked for, and the best one still worth asking for: a file that can't be
            // read lowers it.
            private Stage _stage;
            private Stage _best;
            private Stage _shown;
            private float _decoded;
            private int _generation;

            public long Key { get; private set; }

            public Thumbnail(LoomThumbnailHost host)
            {
                _host = host;
                _updated = OnUpdated;
                _posted = Load;

                var compositor = BootStrapper.Current.Compositor;

                _brush = compositor.CreateSurfaceBrush();
                _brush.Stretch = CompositionStretch.UniformToFill;

                Visual = compositor.CreateSpriteVisual();
                Visual.Brush = _brush;
            }

            public void Arrange(float width, float height)
            {
                if (width != _width || height != _height)
                {
                    _width = width;
                    _height = height;
                    Load();
                }
            }

            public void Show(long key, LoomThumbnail source)
            {
                Reset(true);

                Key = key;
                _source = source;
                _best = Stage.Image;

                Download();
                Load();
            }

            // The client service keeps one File for each id.
            public void Refresh(LoomThumbnail source)
            {
                if (source.Image != _source.Image || source.Thumbnail != _source.Thumbnail)
                {
                    Show(Key, source);
                }
            }

            public void SetPlayable(bool playable)
            {
                if (_playable != playable)
                {
                    _playable = playable;

                    if (playable)
                    {
                        Download();
                    }
                }
            }

            public void Close(bool cancel)
            {
                _closed = true;
                Reset(cancel);

                _brush.Dispose();
            }

            private void Reset(bool cancel)
            {
                Release(_source.Image, ref _imageToken, cancel);
                Release(_source.Thumbnail, ref _thumbnailToken, cancel);

                _generation++;
                _stage = Stage.None;
                _shown = Stage.None;
                _decoded = 0;

                CancelNext();

                _brush.Surface = null;
                _surface?.Dispose();
                _surface = null;
            }

            private void Download()
            {
                Download(_source.Thumbnail, ref _thumbnailToken);
                Download(_source.Image, ref _imageToken);
            }

            // Asked again when it comes on screen, to go ahead of the ones built in advance.
            private void Download(File file, ref long token)
            {
                if (file == null || file.Local.IsDownloadingCompleted)
                {
                    return;
                }

                UpdateManager.Subscribe(this, _host._clientService, file, ref token, _updated, true);

                if (file.Local.CanBeDownloaded && (_playable || !file.Local.IsDownloadingActive))
                {
                    _host._clientService.DownloadFile(file.Id, _playable ? OnScreenPriority : Priority);
                }
            }

            // Not while somebody else waits for it: TDLib cancels a file for everyone.
            // Sent as is: the client service's CancelDownloadFile is for one the user cancels, which it
            // then doesn't download by itself again.
            private void Release(File file, ref long token, bool cancel)
            {
                if (token == 0)
                {
                    return;
                }

                UpdateManager.Unsubscribe(this, ref token);

                if (cancel && !file.Local.IsDownloadingCompleted && !UpdateManager.HasSubscribers(_host._clientService.SessionId, file))
                {
                    _host._clientService.Send(new CancelDownloadFile(file.Id, true));
                }
            }

            // Not an element, so UpdateManager calls it on TDLib's thread.
            private void OnUpdated(File file)
            {
                _host._dispatcherQueue.TryEnqueue(_posted);
            }

            // Shows the best there is by now, unless it is already asked for.
            public void Load()
            {
                if (_closed || _width <= 0 || _height <= 0)
                {
                    return;
                }

                if (_best >= Stage.Image && IsReady(_source.Image))
                {
                    LoadImage();
                }
                else if (_best >= Stage.Thumbnail && IsReady(_source.Thumbnail))
                {
                    if (_stage < Stage.Thumbnail)
                    {
                        _stage = Stage.Thumbnail;
                        Start(_source.Thumbnail, default);
                    }
                }
                else if (_best >= Stage.Blurred && _source.Minithumbnail != null && _stage < Stage.Blurred)
                {
                    _stage = Stage.Blurred;
                    Blur(_source.Minithumbnail.Data);
                }
            }

            private static bool IsReady(File file)
            {
                return file != null && file.Local.IsDownloadingCompleted;
            }

            // A photo can be many times the size of its view. It is decoded to cover the view's width
            // rounded up to 100, so that a window being resized doesn't decode it at every step.
            private void LoadImage()
            {
                var width = MathF.Ceiling(_width / 100) * 100;
                var height = _height * width / _width;

                var decoded = width * (float)_host._scale;
                if (_stage == Stage.Image && decoded <= _decoded)
                {
                    return;
                }

                _stage = Stage.Image;
                _decoded = decoded;

#if WINUI3
                // XAML multiplies the size by a scale that in WinUI 3 is always 1.
                width *= (float)_host._scale;
                height *= (float)_host._scale;
#endif

                // The size is a maximum on both sides, so only the side that ends flush is given.
                var size = _source.Width <= 0 || _source.Height <= 0
                    ? default
                    : _source.Width * height > _source.Height * width
                    ? new Size(0, height)
                    : new Size(width, 0);

                Start(_source.Image, size);
            }

            private void Start(File file, Size size)
            {
                _generation++;
                CancelNext();

                try
                {
                    Await(LoadedImageSurface.StartLoadFromUri(UriEx.ToLocal(file.Local.Path), size));
                }
                catch (Exception ex)
                {
                    Logger.Error(ex);
                }
            }

            private async void Blur(byte[] data)
            {
                var generation = ++_generation;
                CancelNext();

                IRandomAccessStream stream = null;

                try
                {
                    // Checked again there: a row can be gone before its turn, and drawing holds a device others share.
                    stream = await Task.Run(() => generation == _generation ? EncodeBlurredAsync(data) : Task.FromResult<IRandomAccessStream>(null));

                    if (stream != null && generation == _generation)
                    {
                        Await(LoadedImageSurface.StartLoadFromStream(stream));

                        _stream = stream;
                        stream = null;
                    }
                }
                catch (Exception ex)
                {
                    Logger.Error(ex);
                }

                stream?.Dispose();
            }

            // A surface can't be made from a bitmap, only from a file or a stream of one.
            private static async Task<IRandomAccessStream> EncodeBlurredAsync(byte[] data)
            {
                using var bitmap = Direct2D.Shared.DrawBlurred(data, 3);
                if (bitmap == null)
                {
                    return null;
                }

                var stream = new InMemoryRandomAccessStream();

                try
                {
                    var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.BmpEncoderId, stream);
                    encoder.SetSoftwareBitmap(bitmap);

                    await encoder.FlushAsync();

                    stream.Seek(0);
                    return stream;
                }
                catch
                {
                    stream.Dispose();
                    throw;
                }
            }

            private void Await(LoadedImageSurface surface)
            {
                _next = surface;
                _next.LoadCompleted += OnLoadCompleted;
            }

            private void CancelNext()
            {
                _next?.Dispose();
                _next = null;

                _stream?.Dispose();
                _stream = null;
            }

            // The handler is never removed: CsWinRT 3 throws when the last one is, while it is raised.
            private void OnLoadCompleted(LoadedImageSurface sender, LoadedImageSourceLoadCompletedEventArgs args)
            {
                if (_closed || sender != _next)
                {
                    return;
                }

                if (args.Status == LoadedImageSourceLoadStatus.Success)
                {
                    var previous = _surface;

                    _surface = _next;
                    _shown = _stage;
                    _next = null;
                    _brush.Surface = _surface;

                    previous?.Dispose();

                    _stream?.Dispose();
                    _stream = null;
                }
                else
                {
                    CancelNext();

                    _best = _stage - 1;
                    _stage = _shown;
                    Load();
                }
            }
        }
    }
}
