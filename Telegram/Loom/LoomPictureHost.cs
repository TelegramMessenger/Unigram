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
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Native;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace Telegram.Views
{
    // A given picture that is the small preview of a message's media, round for a video message.
    public sealed record LoomThumbnailSource(MinithumbnailId Thumbnail) : ProfilePictureSource(ProfilePictureShape.None);

    // The profile pictures of one open page, each a visual whose contents change while Loom places it:
    // what to show is ProfilePictureSource's, as for the XAML control, and the drawing PictureLoader's.
    public sealed unsafe class LoomPictureHost
    {
        // TDLib's priorities: an on-screen picture goes ahead of the ones built in advance.
        private const int Priority = 1;
        private const int OnScreenPriority = 2;
        private const int StickerPriority = 15;
        private const int OnScreenStickerPriority = 16;

        private const double ThumbnailRadius = 2;

        private readonly IClientService _clientService;
        private readonly ILoomPictures _service;
        private readonly Func<long, ProfilePictureSource> _given;
        private readonly Func<long, StickerSetInfo> _stickerSets;
        private readonly Func<long, Sticker> _stickers;
        private readonly FrameworkElement _element;
        private readonly DispatcherQueue _dispatcherQueue;
        private readonly PictureLoader _loader;

        private readonly Dictionary<ulong, Picture> _pictures = new();

        // A key holds a number, so an asset's path is numbered once for the whole app.
        private static readonly object _assetsLock = new();
        private static readonly Dictionary<string, long> _assetIds = new();
        private static readonly List<string> _assets = new();

        // From here to _posted is under the lock, and read on TDLib's thread.
        private readonly object _lock = new();
        private readonly Dictionary<LoomPictureKey, int> _shown = new();
        private HashSet<LoomPictureKey> _changed = new();
        private HashSet<LoomPictureKey> _changing = new();
        private bool _posted;
        private bool _closed;

        private XamlRoot _xamlRoot;
        private WindowContext _window;
        private bool _inPopup;

        // Without a session, only the given pictures are shown.
        public LoomPictureHost(IClientService clientService, FrameworkElement element, Func<long, ProfilePictureSource> given, Func<long, StickerSetInfo> stickerSets = null, Func<long, Sticker> stickers = null)
        {
            _clientService = clientService;
            _service = clientService?.Session.Resolve<ILoomPictures>();
            _given = given;
            _stickerSets = stickerSets;
            _stickers = stickers;
            _element = element;
            _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

            var loader = Direct2D.Current.CreatePictureLoader(element);
            if (loader?.IsSupported is true)
            {
                _loader = loader;
                _loader.FontFamily = GetFontFamily();
            }
            else
            {
                loader?.Dispose();
            }

            _service?.Add(this);
        }

        public bool IsClosed => _closed;

        public static bool TryParse(ReadOnlySpan<byte> name, out LoomPictureKey key)
        {
            return TryParse(name, out key, out _, out _);
        }

        // An emoji's or a sticker's name may end in how many times it plays, as in emoji:5:3. Without it, always.
        // pattern:5 is the emoji many times over, as behind a gift, and plays once.
        public static bool TryParse(ReadOnlySpan<byte> name, out LoomPictureKey key, out int plays, out bool pattern)
        {
            LoomPictureOwner owner;
            int length;

            plays = 0;
            pattern = false;

            if (name.StartsWith("chat:"u8))
            {
                owner = LoomPictureOwner.Chat;
                length = 5;
            }
            else if (name.StartsWith("user:"u8))
            {
                owner = LoomPictureOwner.User;
                length = 5;
            }
            else if (name.StartsWith("community:"u8))
            {
                owner = LoomPictureOwner.Community;
                length = 10;
            }
            else if (name.StartsWith("given:"u8))
            {
                owner = LoomPictureOwner.Given;
                length = 6;
            }
            else if (name.StartsWith("stickerset:"u8))
            {
                owner = LoomPictureOwner.StickerSet;
                length = 11;
            }
            else if (name.StartsWith("pattern:"u8))
            {
                owner = LoomPictureOwner.Emoji;
                length = 8;
                plays = 1;
                pattern = true;
            }
            else if (name.StartsWith("particles:"u8))
            {
                owner = LoomPictureOwner.Particles;
                length = 10;
            }
            else if (name.StartsWith("asset:"u8))
            {
                // A path has no colon, so one ends it and says how many times it plays.
                var path = name.Slice(6);
                var options = path.IndexOf((byte)':');
                if (options >= 0)
                {
                    var count = path.Slice(options + 1);
                    if (!Utf8Parser.TryParse(count, out plays, out int read) || read != count.Length || plays < 0)
                    {
                        key = default;
                        return false;
                    }

                    path = path.Slice(0, options);
                }

                if (path.IsEmpty)
                {
                    key = default;
                    return false;
                }

#if NET9_0_OR_GREATER
                var asset = System.Text.Encoding.UTF8.GetString(path);
#else
                string asset;
                fixed (byte* bytes = path)
                {
                    asset = System.Text.Encoding.UTF8.GetString(bytes, path.Length);
                }
#endif

                key = new LoomPictureKey(LoomPictureOwner.Asset, AssetOf(asset));
                return true;
            }
            else if (name.StartsWith("emoji:"u8) || name.StartsWith("sticker:"u8))
            {
                var emoji = name[0] == (byte)'e';
                owner = emoji ? LoomPictureOwner.Emoji : LoomPictureOwner.Sticker;
                length = emoji ? 6 : 8;

                var options = name.Slice(length).IndexOf((byte)':');
                if (options >= 0)
                {
                    var count = name.Slice(length + options + 1);
                    if (!Utf8Parser.TryParse(count, out plays, out int read) || read != count.Length || plays < 0)
                    {
                        key = default;
                        return false;
                    }

                    name = name.Slice(0, length + options);
                }
            }
            else
            {
                key = default;
                return false;
            }

            if (Utf8Parser.TryParse(name.Slice(length), out long id, out int consumed) && consumed == name.Length - length)
            {
                key = new LoomPictureKey(owner, id);
                return true;
            }

            key = default;
            return false;
        }

        private static long AssetOf(string path)
        {
            lock (_assetsLock)
            {
                if (!_assetIds.TryGetValue(path, out long id))
                {
                    id = _assets.Count;
                    _assets.Add(path);
                    _assetIds.Add(path, id);
                }

                return id;
            }
        }

        private static string AssetPath(long id)
        {
            lock (_assetsLock)
            {
                return _assets[(int)id];
            }
        }

        public bool Has(ulong item) => _pictures.ContainsKey(item);

        public nint Make(LoomItem* item, LoomPictureKey key)
        {
            if (_closed || _loader == null)
            {
                return 0;
            }

            Watch();

            var visual = (nint)_loader.Create(item->Id);
            if (visual == 0)
            {
                return 0;
            }

            var picture = new Picture(this, item->Id, SizeOf(item));
            _pictures[item->Id] = picture;

            if (item->Content != null && TryParse(item->Content->Name.Span, out _, out int plays, out bool pattern))
            {
                picture.Plays = plays;
                picture.Tint = item->Content->Tint;

                if (pattern)
                {
                    picture.Pattern = new Pattern(visual, _loader.RasterizationScale);
                    picture.Size = Pattern.EmojiSize;
                    visual = LoomView.ToNative(picture.Pattern.Visual);
                }
            }

            var follows = FollowsOf(key);

            lock (_lock)
            {
                Show(key, follows);
                picture.Key = key;
                picture.Follows = follows;
            }

            Apply(picture, true);
            return visual;
        }

        // False when the item is not a picture any more, and Loom then drops it and asks again.
        public bool Change(LoomItem* item)
        {
            if (!_pictures.TryGetValue(item->Id, out var picture))
            {
                return false;
            }

            var content = item->Content;
            if (content == null || !TryParse(content->Name.Span, out var key, out int plays, out bool pattern) || pattern != (picture.Pattern != null))
            {
                return false;
            }

            var size = pattern ? Pattern.EmojiSize : SizeOf(item);
            if (key == picture.Key && size == picture.Size && plays == picture.Plays)
            {
                if (content->Tint != picture.Tint)
                {
                    picture.Tint = content->Tint;
                    Apply(picture, false);
                }

                return true;
            }

            if (key != picture.Key)
            {
                var follows = FollowsOf(key);

                lock (_lock)
                {
                    Hide(picture.Key, picture.Follows);
                    Show(key, follows);
                    picture.Key = key;
                    picture.Follows = follows;
                }
            }

            picture.Size = size;
            picture.Plays = plays;
            picture.Tint = content->Tint;
            Apply(picture, true);
            return true;
        }

        public bool Drop(ulong item)
        {
            if (!_pictures.Remove(item, out var picture))
            {
                return false;
            }

            UpdateManager.Unsubscribe(picture, ref picture.FileToken);

            lock (_lock)
            {
                Hide(picture.Key, picture.Follows);
            }

            picture.Pattern?.Dispose();

            if (!_closed)
            {
                _loader?.Remove(item);
            }

            return true;
        }

        // A photo that is still downloading goes ahead of those off screen, and one whose download
        // failed is tried again.
        public bool Playable(ulong item, bool playable)
        {
            if (!_pictures.TryGetValue(item, out var picture))
            {
                return false;
            }

            picture.Playable = playable;

            if (!_closed)
            {
                _loader.SetPlayable(item, playable);
            }

            if (_closed || picture.Completed)
            {
                return true;
            }

            if (picture.Source is ProfilePictureSourcePhoto photo && photo.Photo.Local.CanBeDownloaded)
            {
                photo.ClientService.DownloadFile(photo.Photo.Id, playable ? OnScreenPriority : Priority);
            }
            else if (picture.Emoji?.Sticker.StickerValue is { Local.CanBeDownloaded: true } file)
            {
                _clientService.DownloadFile(file.Id, playable ? OnScreenStickerPriority : StickerPriority);
            }
            else if (picture.StickerSetFile is { Local.CanBeDownloaded: true } stickerSetFile)
            {
                _clientService.DownloadFile(stickerSetFile.Id, playable ? OnScreenStickerPriority : StickerPriority);
            }

            return true;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _closed = true;
                _shown.Clear();
                _changed.Clear();
            }

            _service?.Remove(this);

            foreach (var picture in _pictures.Values)
            {
                UpdateManager.Unsubscribe(picture, ref picture.FileToken);
                picture.Pattern?.Dispose();
            }

            if (_xamlRoot != null)
            {
                _xamlRoot.Changed -= OnXamlRootChanged;
                _xamlRoot = null;
            }

            if (_window != null)
            {
                _window.Activated -= OnWindowActivated;
                _window.PopupActivated -= OnPopupActivated;
                _window = null;
            }

            _loader?.Dispose();
        }

        // Any thread.
        public void Changed(LoomPictureKey key)
        {
            lock (_lock)
            {
                if (_closed || !_shown.ContainsKey(key) || !_changed.Add(key) || _posted)
                {
                    return;
                }

                _posted = true;
            }

            _dispatcherQueue.TryEnqueue(Flush);
        }

        private void Changed(Picture picture)
        {
            LoomPictureKey key;

            lock (_lock)
            {
                key = picture.Key;
            }

            Changed(key);
        }

        private void Flush()
        {
            HashSet<LoomPictureKey> changed;

            lock (_lock)
            {
                changed = _changed;
                _changed = _changing;
                _changing = changed;
                _posted = false;
            }

            if (!_closed)
            {
                foreach (var picture in _pictures.Values)
                {
                    if (changed.Contains(picture.Key) || picture.Follows is { } follows && changed.Contains(follows))
                    {
                        Apply(picture, false);
                    }
                }
            }

            changed.Clear();
        }

        // A chat's type never changes, so what it follows is found once.
        private LoomPictureKey? FollowsOf(LoomPictureKey key)
        {
            if (key.Owner == LoomPictureOwner.Chat && _clientService != null && _clientService.TryGetChat(key.Id, out Chat chat) && chat.Type is ChatTypeSupergroup supergroup)
            {
                return new LoomPictureKey(LoomPictureOwner.Supergroup, supergroup.SupergroupId);
            }

            return null;
        }

        private void Show(LoomPictureKey key, LoomPictureKey? follows)
        {
            Show(key);

            if (follows is { } other)
            {
                Show(other);
            }
        }

        private void Hide(LoomPictureKey key, LoomPictureKey? follows)
        {
            Hide(key);

            if (follows is { } other)
            {
                Hide(other);
            }
        }

        private void Show(LoomPictureKey key)
        {
            _shown[key] = _shown.TryGetValue(key, out int count) ? count + 1 : 1;
        }

        private void Hide(LoomPictureKey key)
        {
            if (_shown.TryGetValue(key, out int count))
            {
                if (count > 1)
                {
                    _shown[key] = count - 1;
                }
                else
                {
                    _shown.Remove(key);
                }
            }
        }

        // Only a real difference is drawn: a chat's update that leaves its picture as it was costs
        // a comparison.
        private void Apply(Picture picture, bool force)
        {
            if (picture.Key.Owner == LoomPictureOwner.Emoji)
            {
                ApplyEmoji(picture, force);
                return;
            }
            else if (picture.Key.Owner is LoomPictureOwner.StickerSet or LoomPictureOwner.Sticker)
            {
                ApplyStickerSet(picture, force);
                return;
            }
            else if (picture.Key.Owner == LoomPictureOwner.Particles)
            {
                if (force)
                {
                    _loader.SetParticles(picture.Item, ColorOf((uint)picture.Key.Id), picture.Size);
                }

                return;
            }
            else if (picture.Key.Owner == LoomPictureOwner.Asset)
            {
                if (force)
                {
                    var path = AssetPath(picture.Key.Id);
                    _loader.SetSticker(picture.Item, System.IO.Path.Combine(AppPaths.InstalledPath, path), FormatOf(path), picture.Size, picture.Plays);
                }

                _loader.SetColor(picture.Item, ColorOf(picture.Tint));
                return;
            }

            var source = Resolve(picture.Key);
            var photo = source as ProfilePictureSourcePhoto;
            var completed = photo != null && photo.Photo.Local.IsDownloadingCompleted;

            if (!force && completed == picture.Completed && Equals(source, picture.Source))
            {
                return;
            }

            picture.Source = source;
            picture.Completed = completed;

            if (source == null)
            {
                UpdateManager.Unsubscribe(picture, ref picture.FileToken);
                _loader.Clear(picture.Item);
                return;
            }

            if (source is LoomThumbnailSource { Thumbnail: var thumbnail })
            {
                UpdateManager.Unsubscribe(picture, ref picture.FileToken);
                _loader.SetThumbnail(picture.Item, thumbnail.Id, thumbnail.Data, PictureShape.Rounded, thumbnail.IsVideoNote ? picture.Size / 2d : ThumbnailRadius, picture.Size);
                return;
            }

            var shape = source.Shape == ProfilePictureShape.Tail ? PictureShape.Tail : PictureShape.Rounded;
            var radius = ProfilePictureSource.GetCornerRadius(source.Shape, picture.Size);

            if (photo != null)
            {
                if (completed)
                {
                    UpdateManager.Unsubscribe(picture, ref picture.FileToken);
                    _loader.SetPhoto(picture.Item, photo.Photo.Local.Path, shape, radius, picture.Size);
                    return;
                }

                if (photo.Photo.Local.CanBeDownloaded && !photo.Photo.Local.IsDownloadingActive)
                {
                    photo.ClientService.DownloadFile(photo.Photo.Id, picture.Playable ? OnScreenPriority : Priority);
                }

                UpdateManager.Subscribe(picture, photo.ClientService, photo.Photo, ref picture.FileToken, picture.Handler, true);

                if (photo.Minithumbnail != null)
                {
                    _loader.SetThumbnail(picture.Item, photo.Photo.Id, photo.Minithumbnail.Data, shape, radius, picture.Size);
                    return;
                }

                source = photo.Text;
            }
            else
            {
                UpdateManager.Unsubscribe(picture, ref picture.FileToken);
            }

            if (source is ProfilePictureSourceText text)
            {
                var fontSize = ProfilePictureSourceText.GetFontSize(picture.Size, text.IsGlyph);
                _loader.SetText(picture.Item, text.Initials, fontSize, text.FontWeight, text.MarginTop, text.MarginBottom, text.TopColor, text.BottomColor, shape, radius, picture.Size);
            }
            else
            {
                _loader.Clear(picture.Item);
            }
        }

        // Nothing while it is looked up, its outline while it downloads, and then the sticker, in the
        // text's color if it is drawn in one.
        private void ApplyEmoji(Picture picture, bool force)
        {
            var emoji = _service?.GetEmoji(picture.Key.Id, _dispatcherQueue);
            var file = emoji?.Sticker.StickerValue;
            var completed = file != null && file.Local.IsDownloadingCompleted;
            var tint = emoji?.Sticker.FullType is StickerFullTypeCustomEmoji { NeedsRepainting: true } ? picture.Tint : 0;

            if (!force && emoji == picture.Emoji && completed == picture.Completed && tint == picture.AppliedTint)
            {
                return;
            }

            picture.Emoji = emoji;
            picture.Completed = completed;
            picture.AppliedTint = tint;

            if (emoji == null)
            {
                UpdateManager.Unsubscribe(picture, ref picture.FileToken);
                _loader.Clear(picture.Item);
                return;
            }

            var sticker = emoji.Sticker;

            if (completed)
            {
                UpdateManager.Unsubscribe(picture, ref picture.FileToken);
                _loader.SetSticker(picture.Item, file.Local.Path, FormatOf(sticker.Format), picture.Size, picture.Plays);
                _loader.SetColor(picture.Item, ColorOf(tint));
                return;
            }

            if (file.Local.CanBeDownloaded && !file.Local.IsDownloadingActive)
            {
                _clientService.DownloadFile(file.Id, picture.Playable ? OnScreenStickerPriority : StickerPriority);
            }

            UpdateManager.Subscribe(picture, _clientService, file, ref picture.FileToken, picture.Handler, true);

            if (emoji.Outline != null)
            {
                _loader.SetOutline(picture.Item, file.Id, emoji.Outline, sticker.Width, sticker.Height, picture.Size);
            }
            else
            {
                _loader.Clear(picture.Item);
                _service.RequestOutline(picture.Key.Id);
            }
        }

        // The set's own thumbnail, or its first cover, in the text's color if the set is drawn in one.
        // A sticker by itself is drawn as a cover is.
        private void ApplyStickerSet(Picture picture, bool force)
        {
            var single = picture.Key.Owner == LoomPictureOwner.Sticker;
            var stickerSet = single ? null : _stickerSets?.Invoke(picture.Key.Id);
            var thumbnail = stickerSet?.Thumbnail;
            var cover = thumbnail == null && stickerSet?.Covers?.Count > 0 ? stickerSet.Covers[0] : null;

            if (single)
            {
                cover = _stickers?.Invoke(picture.Key.Id);
            }

            var file = thumbnail?.File ?? cover?.StickerValue;
            var completed = file != null && file.Local.IsDownloadingCompleted;
            var repaints = thumbnail != null ? stickerSet.NeedsRepainting : cover?.FullType is StickerFullTypeCustomEmoji { NeedsRepainting: true };
            var tint = repaints ? picture.Tint : 0;

            if (!force && file?.Id == picture.StickerSetFile?.Id && completed == picture.Completed && tint == picture.AppliedTint)
            {
                return;
            }

            picture.StickerSetFile = file;
            picture.Completed = completed;
            picture.AppliedTint = tint;

            if (file == null)
            {
                UpdateManager.Unsubscribe(picture, ref picture.FileToken);
                _loader.Clear(picture.Item);
                return;
            }

            if (completed)
            {
                UpdateManager.Unsubscribe(picture, ref picture.FileToken);
                _loader.SetSticker(picture.Item, file.Local.Path, thumbnail != null ? FormatOf(thumbnail.Format) : FormatOf(cover.Format), picture.Size, picture.Plays);
                _loader.SetColor(picture.Item, ColorOf(tint));
                return;
            }

            if (file.Local.CanBeDownloaded && !file.Local.IsDownloadingActive)
            {
                _clientService.DownloadFile(file.Id, picture.Playable ? OnScreenStickerPriority : StickerPriority);
            }

            UpdateManager.Subscribe(picture, _clientService, file, ref picture.FileToken, picture.Handler, true);
            _loader.Clear(picture.Item);

            if (cover != null)
            {
                RequestOutline(picture, cover);
            }
            else if (stickerSet.ThumbnailOutline?.Paths.Count > 0)
            {
                // The outline of an animated thumbnail is in the animation's own box.
                var animated = thumbnail.Format is ThumbnailFormatTgs;
                ShowOutline(picture, file, SvgPathOf(stickerSet.ThumbnailOutline), animated ? 512 : thumbnail.Width, animated ? 512 : thumbnail.Height);
            }
        }

        private void RequestOutline(Picture picture, Sticker cover)
        {
            _clientService.Send(new GetStickerOutlineSvgPath(cover.StickerValue.Id, false, false), response =>
            {
                if (response is Text { TextValue.Length: > 0 } text)
                {
                    _dispatcherQueue.TryEnqueue(() => ShowOutline(picture, cover.StickerValue, text.TextValue, cover.Width, cover.Height));
                }
            });
        }

        private void ShowOutline(Picture picture, File file, string svgPath, int width, int height)
        {
            if (!_closed && !picture.Completed && picture.StickerSetFile?.Id == file.Id && _pictures.TryGetValue(picture.Item, out var current) && current == picture)
            {
                _loader.SetOutline(picture.Item, file.Id, svgPath, width, height, picture.Size);
            }
        }

        // A path starts where its last command ends.
        private static string SvgPathOf(Outline outline)
        {
            var builder = new System.Text.StringBuilder();

            void Append(char command, Td.Api.Point point)
            {
                builder.Append(command);
                builder.Append(point.X.ToString(CultureInfo.InvariantCulture));
                builder.Append(' ');
                builder.Append(point.Y.ToString(CultureInfo.InvariantCulture));
            }

            foreach (var path in outline.Paths)
            {
                if (path.Commands.Count == 0)
                {
                    continue;
                }

                Append('M', path.Commands[path.Commands.Count - 1] switch
                {
                    VectorPathCommandLine line => line.EndPoint,
                    VectorPathCommandCubicBezierCurve curve => curve.EndPoint,
                    _ => new Td.Api.Point()
                });

                foreach (var command in path.Commands)
                {
                    if (command is VectorPathCommandLine line)
                    {
                        Append('L', line.EndPoint);
                    }
                    else if (command is VectorPathCommandCubicBezierCurve curve)
                    {
                        Append('C', curve.StartControlPoint);
                        Append(' ', curve.EndControlPoint);
                        Append(' ', curve.EndPoint);
                    }
                }

                builder.Append('Z');
            }

            return builder.ToString();
        }

        private static PictureFormat FormatOf(ThumbnailFormat format)
        {
            return format switch
            {
                ThumbnailFormatWebm => PictureFormat.Video,
                ThumbnailFormatTgs => PictureFormat.Lottie,
                _ => PictureFormat.WebP
            };
        }

        private static PictureFormat FormatOf(StickerFormat format)
        {
            return format switch
            {
                StickerFormatWebm => PictureFormat.Video,
                StickerFormatWebp => PictureFormat.WebP,
                _ => PictureFormat.Lottie
            };
        }

        private static PictureFormat FormatOf(string path)
        {
            if (path.EndsWith(".webm", StringComparison.OrdinalIgnoreCase))
            {
                return PictureFormat.Video;
            }
            else if (path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
            {
                return PictureFormat.WebP;
            }

            return PictureFormat.Lottie;
        }

        private static Windows.UI.Color ColorOf(uint argb)
        {
            return Windows.UI.Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        }

        private ProfilePictureSource Resolve(LoomPictureKey key)
        {
            if (key.Owner == LoomPictureOwner.Given)
            {
                return _given?.Invoke(key.Id);
            }
            else if (_clientService == null)
            {
                return null;
            }

            switch (key.Owner)
            {
                case LoomPictureOwner.Chat:
                    return _clientService.TryGetChat(key.Id, out Chat chat) ? ProfilePictureSource.Chat(_clientService, chat) : null;
                case LoomPictureOwner.User:
                    return _clientService.TryGetUser(key.Id, out User user) ? ProfilePictureSource.User(_clientService, user) : null;
                case LoomPictureOwner.Community:
                    return _clientService.TryGetCommunity(key.Id, out Community community) ? ProfilePictureSource.Community(_clientService, community) : null;
                default:
                    return null;
            }
        }

        // The page has a window by the time it builds its first item.
        private void Watch()
        {
            if (_xamlRoot != null || _element.XamlRoot == null)
            {
                return;
            }

            _xamlRoot = _element.XamlRoot;
            _xamlRoot.Changed += OnXamlRootChanged;
            OnXamlRootChanged(_xamlRoot, null);

            _window = WindowContext.ForXamlRoot(_xamlRoot);
            _inPopup = VisualUtilities.IsInPopupTree(_element);

            if (_window != null)
            {
                _window.Activated += OnWindowActivated;
                _window.PopupActivated += OnPopupActivated;
                UpdatePaused();
            }
        }

        private void OnWindowActivated(object sender, WindowActivatedEventArgs args) => UpdatePaused();

        private void OnPopupActivated(object sender, PopupActivatedEventArgs args) => UpdatePaused();

        // A page in a popup pauses only with its window, and any other page also while a popup is above it.
        private void UpdatePaused()
        {
            if (_closed || _window == null)
            {
                return;
            }

            _loader.IsPaused = !_window.IsActive || (!_inPopup && _window.IsPopupOpened);
        }

        private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
        {
            if (_closed || sender.RasterizationScale == _loader.RasterizationScale)
            {
                return;
            }

            _loader.RasterizationScale = sender.RasterizationScale;

            foreach (var picture in _pictures.Values)
            {
                picture.Pattern?.Arrange(_loader.RasterizationScale);
                Apply(picture, true);
            }
        }

        public void UpdateFontFamily()
        {
            if (_closed || _loader == null)
            {
                return;
            }

            var family = GetFontFamily();
            if (_loader.FontFamily == family)
            {
                return;
            }

            _loader.FontFamily = family;

            foreach (var picture in _pictures.Values)
            {
                // Emoji and stickers have no source, and no text.
                if (picture.Source != null)
                {
                    Apply(picture, true);
                }
            }
        }

        // The control's own family, as its template names it.
        private static string GetFontFamily()
        {
            if (Theme.Current.TryGetValue("EmojiThemeFontFamilyWithRounded", out object value) && value is FontFamily family)
            {
                return family.Source;
            }

            return "Segoe UI";
        }

        private static int SizeOf(LoomItem* item)
        {
            return (int)Math.Round(Math.Min(item->Frame.Width, item->Frame.Height));
        }

        // One picture shown where ProfilePatternCover places its own around a picture of 88, from the middle of the
        // item's top edge. They share its surface, as there.
        private sealed class Pattern
        {
            public const int EmojiSize = 20;

            private static readonly (float X, float Y, float Scale, float Opacity)[] _places =
            {
                (-0.8f, 3.6f, 0.8f, 0.246f),
                (42.9f, 28.0f, 0.6f, 0.246f),
                (44.9f, 82.8f, 0.8f, 0.246f),
                (-2.3f, 107.7f, 0.65f, 0.246f),
                (-46.0f, 83.3f, 0.85f, 0.246f),
                (-47.0f, 29.5f, 0.75f, 0.246f),
                (71.6f, 54.9f, 0.65f, 0.185f),
                (34.7f, 118.9f, 0.65f, 0.185f),
                (-37.8f, 120.4f, 0.8f, 0.185f),
                (-76.7f, 54.4f, 0.6f, 0.185f),
                (79.5f, 6.9f, 0.6f, 0.123f),
                (80.0f, 102.4f, 0.65f, 0.123f),
                (-83.6f, 103.4f, 0.75f, 0.123f),
                (-85.1f, 6.9f, 0.6f, 0.123f),
                (115.4f, 56.4f, 0.8f, 0.062f),
                (-117.5f, 55.9f, 0.75f, 0.062f)
            };

            private readonly SpriteVisual _emoji;
            private readonly CompositionVisualSurface _surface;
            private readonly CompositionSurfaceBrush _brush;

            // Takes the reference to the emoji's visual.
            public Pattern(nint emoji, double scale)
            {
                _emoji = (SpriteVisual)FromNative(emoji);

                var compositor = BootStrapper.Current.Compositor;

                _surface = compositor.CreateVisualSurface();
                _surface.SourceVisual = _emoji;

                _brush = compositor.CreateSurfaceBrush(_surface);
                _brush.Stretch = CompositionStretch.Fill;

                Visual = compositor.CreateContainerVisual();

                foreach (var place in _places)
                {
                    var size = EmojiSize * place.Scale;

                    var sprite = compositor.CreateSpriteVisual();
                    sprite.Brush = _brush;
                    sprite.Size = new Vector2(size);
                    sprite.Offset = new Vector3(place.X - size / 2, place.Y - size / 2, 0);
                    sprite.RelativeOffsetAdjustment = new Vector3(0.5f, 0, 0);
                    sprite.Opacity = place.Opacity;

                    Visual.Children.InsertAtTop(sprite);
                }

                Arrange(scale);
            }

            public ContainerVisual Visual { get; }

            // In pixels, as the emoji is drawn, for nothing scales what is outside the tree.
            public void Arrange(double scale)
            {
                var side = new Vector2((float)Math.Round(EmojiSize * scale));

                _emoji.Size = side;
                _surface.SourceSize = side;
            }

            public void Dispose()
            {
                _brush.Dispose();
                _surface.Dispose();
            }

            private static object FromNative(nint value)
            {
                try
                {
#if WINUI3
                    return LoomNative.ToManaged(value);
#else
                    return Marshal.GetObjectForIUnknown(value);
#endif
                }
                finally
                {
                    Marshal.Release(value);
                }
            }
        }

        private sealed class Picture
        {
            public Picture(LoomPictureHost host, ulong item, int size)
            {
                Host = host;
                Item = item;
                Size = size;
                Handler = UpdateFile;
            }

            public LoomPictureHost Host { get; }

            public ulong Item { get; }

            public UpdateHandler<File> Handler { get; }

            // Written under the host's lock, which is how TDLib's thread reads it.
            public LoomPictureKey Key;

            public LoomPictureKey? Follows;

            public int Size;

            public ProfilePictureSource Source;

            public bool Completed;

            public bool Playable;

            public long FileToken;

            public LoomEmoji Emoji;

            public File StickerSetFile;

            public int Plays;

            public Pattern Pattern;

            // The page's, and what was given to the loader, which is none for an emoji in its own colors.
            public uint Tint;

            public uint AppliedTint;

            private void UpdateFile(File file) => Host.Changed(this);
        }
    }
}
