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
using Telegram.Common;
using Telegram.Controls;
using Telegram.Native;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace Telegram.Views
{
    // The profile pictures of one open page, each a visual whose contents change while Loom places it:
    // what to show is ProfilePictureSource's, as for the XAML control, and the drawing PictureLoader's.
    public sealed unsafe class LoomPictureHost
    {
        // TDLib's priorities: an on-screen picture goes ahead of the ones built in advance.
        private const int Priority = 1;
        private const int OnScreenPriority = 2;

        private readonly IClientService _clientService;
        private readonly ILoomPictures _service;
        private readonly Func<long, ProfilePictureSource> _given;
        private readonly FrameworkElement _element;
        private readonly DispatcherQueue _dispatcherQueue;
        private readonly PictureLoader _loader;

        private readonly Dictionary<ulong, Picture> _pictures = new();

        // From here to _posted is under the lock, and read on TDLib's thread.
        private readonly object _lock = new();
        private readonly Dictionary<LoomPictureKey, int> _shown = new();
        private HashSet<LoomPictureKey> _changed = new();
        private HashSet<LoomPictureKey> _changing = new();
        private bool _posted;
        private bool _closed;

        private XamlRoot _xamlRoot;

        // Without a session, only the given pictures are shown.
        public LoomPictureHost(IClientService clientService, FrameworkElement element, Func<long, ProfilePictureSource> given)
        {
            _clientService = clientService;
            _service = clientService?.Session.Resolve<ILoomPictures>();
            _given = given;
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
            LoomPictureOwner owner;
            int length;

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
            if (content == null || !TryParse(content->Name.Span, out var key))
            {
                return false;
            }

            var size = SizeOf(item);
            if (key == picture.Key && size == picture.Size)
            {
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

            if (!_closed && !picture.Completed && picture.Source is ProfilePictureSourcePhoto photo && photo.Photo.Local.CanBeDownloaded)
            {
                photo.ClientService.DownloadFile(photo.Photo.Id, playable ? OnScreenPriority : Priority);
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
            }

            if (_xamlRoot != null)
            {
                _xamlRoot.Changed -= OnXamlRootChanged;
                _xamlRoot = null;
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
                Apply(picture, true);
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

            private void UpdateFile(File file) => Host.Changed(this);
        }
    }
}
