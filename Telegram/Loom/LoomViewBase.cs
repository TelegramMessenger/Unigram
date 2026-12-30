//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using Loom;
using System;
using System.Collections.Generic;
using Telegram.Controls;
using Telegram.Controls.Messages;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Drawers;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;

namespace Telegram.Views
{
    // A Loom page of the app's, which gets the shared components by their names: chat:<id>, user:<id>,
    // community:<id>, asset:<path> for an animation in the package, given:<key> for a picture the page
    // has at hand, stickerset:<id> for the picture of a sticker set GetStickerSet answers, and
    // sticker:<file id> for a sticker GetSticker answers, which plays always, or as many times as a
    // number after it says, as in sticker:<file id>:1. The page makes anything else itself, and is
    // asked first.
    //
    // A chat wallpaper is wallpaper:default, the account's for the theme in force, which follows the
    // account and the theme, or wallpaper:given:<key>, which GetGivenWallpaper answers for either
    // theme and RefreshGivenWallpaper shows again. Either is the size the page gives it, and is
    // rounded by the page's .clip(). A gift theme's symbol and model are left out.
    //
    // A 3D figure is scene:<model>, such as scene:Deal, or scene:<model>:<palette>. The Figure component
    // shows it and tells of the pointer, and the page gives it FigureFailed.
    //
    // thumbnail:given:<key> is a photo that covers a view of any shape, which GetGivenThumbnail answers.
    //
    // ring is the storage and network ring, one in a page, whose sectors GetRingItems answers. The StorageRing
    // component shows it and tells of the pointer.
    //
    // Pages override the methods below and never implement ILoomContents themselves: an interface
    // implemented again in a derived class replaces this one.
    public abstract unsafe class LoomViewBase : LoomView, ILoomContents
    {
        private LoomPictureHost? _pictures;
        private LoomWallpaperHost? _wallpapers;
        private LoomSceneHost? _scenes;
        private LoomThumbnailHost? _thumbnails;
        private LoomRingHost? _ring;

        public abstract IClientService ClientService { get; }

        protected sealed override ILoomContents Contents => this;

        // 0 for a name that is not the page's.
        protected virtual nint MakeContent(LoomItem* item) => 0;

        protected virtual bool ChangeContent(LoomItem* item) => false;

        protected virtual void DropContent(ulong item)
        {
        }

        protected virtual bool MeasureContent(LoomMeasure* what, out LoomTextSize size)
        {
            size = default;
            return false;
        }

        protected virtual ProfilePictureSource? GetGivenPicture(long key) => null;

        protected virtual StickerSetInfo? GetStickerSet(long id) => null;

        protected virtual Sticker? GetSticker(long fileId) => null;

        // Nothing is shown while the background is null.
        protected virtual LoomWallpaper GetGivenWallpaper(long key, bool dark) => default;

        protected virtual LoomThumbnail GetGivenThumbnail(long key) => default;

        // Null while they are loading. RefreshRing shows them again.
        protected virtual IList<StorageChartItem>? GetRingItems() => null;

        // Under the view with .id(id), as a XAML menu opens under its button. A view has no element of
        // its own, so the menu can't morph out of it the way MenuFlyoutHelper's do.
        protected bool ShowMenuUnder(MenuFlyout? flyout, ReadOnlySpan<byte> id)
        {
            if (flyout == null || flyout.Items.Count == 0 || Presenter is not LoomPresenter presenter || !Bounds(id, out var bounds))
            {
                return false;
            }

            try
            {
                flyout.ShowAt(presenter.Element, new FlyoutShowOptions
                {
                    Position = new Point((float)bounds.X, (float)(bounds.Y + bounds.Height)),
                    Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft
                });

                return true;
            }
            catch
            {
                return false;
            }
        }

        // The drawer to choose an emoji from, at the view with .id(id), as it opens at an element of a XAML page.
        protected EmojiMenuFlyout? ShowEmojiAt(EmojiDrawerMode mode, ReadOnlySpan<byte> id, EmojiFlyoutAlignment alignment, EmojiDrawerViewModel? viewModel = null)
        {
            if (Presenter is not LoomPresenter presenter || !Bounds(id, out var bounds))
            {
                return null;
            }

            return EmojiMenuFlyout.ShowAt(ClientService, mode, presenter.Element, alignment, viewModel, bounds: new Rect((float)bounds.X, (float)bounds.Y, (float)bounds.Width, (float)bounds.Height));
        }

        // A given picture is drawn again when its source is no longer the one it was drawn from.
        public void RefreshGivenPicture(long key)
        {
            _pictures?.Changed(new LoomPictureKey(LoomPictureOwner.Given, key));
        }

        public void RefreshStickerSet(long id)
        {
            _pictures?.Changed(new LoomPictureKey(LoomPictureOwner.StickerSet, id));
        }

        // The initials in pictures are the app's own drawing, which the engine doesn't renew with its texts.
        internal void RefreshPictureFont()
        {
            _pictures?.UpdateFontFamily();
        }

        public void RefreshGivenWallpaper(long key)
        {
            _wallpapers?.Refresh(key);
        }

        public void RefreshGivenThumbnail(long key)
        {
            _thumbnails?.Refresh(key);
        }

        protected void RefreshRing()
        {
            _ring?.Refresh();
        }

        // The event of the StorageRing component, which only a page that has one gets.
        protected void HoverRing(bool inside, double x, double y) => _ring?.Hover(inside, x, y);

        // Whether this PC can't draw the page's figure, which then shows a glyph.
        public bool FigureFailed { get; private set; }

        protected virtual void OnFigureFailed() => FigureFailed = true;

        // The events of the Figure component, which only a page that has one gets.
        protected void PressFigure(string scene, bool down, double x, double y) => _scenes?.Press(scene, down, x, y);

        protected void TurnFigure(double x, double y) => _scenes?.Turn(x, y);

        protected override void OnUpdateFailed(LoomStatus status, string error) => Logger.Error(error);

        protected override void Release()
        {
            base.Release();
            _pictures?.Dispose();
            _wallpapers?.Dispose();
            _scenes?.Dispose();
            _thumbnails?.Dispose();
            _ring?.Dispose();
        }

        nint ILoomContents.Make(LoomView view, LoomItem* item)
        {
            var made = MakeContent(item);
            if (made != 0)
            {
                return made;
            }

            var content = item->Content;
            if (content == null)
            {
                return 0;
            }

            if (LoomWallpaperHost.TryParse(content->Name.Span, out bool given, out long wallpaper))
            {
                if (_wallpapers == null || _wallpapers.IsClosed)
                {
                    _wallpapers = new LoomWallpaperHost(ClientService, Presenter!.Element, GetGivenWallpaper);
                }

                return _wallpapers.Make(item, given, wallpaper);
            }

            if (LoomSceneHost.TryParse(content->Name.Span, out var model, out var palette))
            {
                if (_scenes == null || _scenes.IsClosed)
                {
                    _scenes = new LoomSceneHost(Presenter!.Element, OnFigureFailed);
                }

                return _scenes.Make(item, model, palette);
            }

            if (LoomThumbnailHost.TryParse(content->Name.Span, out long thumbnail))
            {
                if (_thumbnails == null || _thumbnails.IsClosed)
                {
                    _thumbnails = new LoomThumbnailHost(ClientService, Presenter!.Element, GetGivenThumbnail);
                }

                return _thumbnails.Make(item, thumbnail);
            }

            if (LoomRingHost.Is(content->Name.Span))
            {
                if (_ring == null || _ring.IsClosed)
                {
                    _ring = new LoomRingHost(Presenter!.Element, GetRingItems);
                }

                return _ring.Make(item);
            }

            if (!LoomPictureHost.TryParse(content->Name.Span, out var key))
            {
                return 0;
            }

            if (_pictures == null || _pictures.IsClosed)
            {
                _pictures = new LoomPictureHost(ClientService, Presenter!.Element, GetGivenPicture, GetStickerSet, GetSticker);
            }

            return _pictures.Make(item, key);
        }

        bool ILoomContents.Change(LoomView view, LoomItem* item)
        {
            if (_pictures != null && _pictures.Has(item->Id))
            {
                return _pictures.Change(item);
            }

            if (_wallpapers != null && _wallpapers.Has(item->Id))
            {
                return _wallpapers.Change(item);
            }

            if (_scenes != null && _scenes.Has(item->Id))
            {
                return _scenes.Change(item);
            }

            if (_thumbnails != null && _thumbnails.Has(item->Id))
            {
                return _thumbnails.Change(item);
            }

            if (_ring != null && _ring.Has(item->Id))
            {
                return _ring.Change(item);
            }

            return ChangeContent(item);
        }

        void ILoomContents.Drop(LoomView view, ulong item)
        {
            if ((_pictures == null || !_pictures.Drop(item)) && (_wallpapers == null || !_wallpapers.Drop(item)) && (_scenes == null || !_scenes.Drop(item)) && (_thumbnails == null || !_thumbnails.Drop(item)) && (_ring == null || !_ring.Drop(item)))
            {
                DropContent(item);
            }
        }

        void ILoomContents.Playable(LoomView view, ulong item, bool playable)
        {
            _pictures?.Playable(item, playable);
            _scenes?.Playable(item, playable);
            _thumbnails?.Playable(item, playable);
            _ring?.Playable(item, playable);
        }

        // A picture, a wallpaper, a figure, a thumbnail or the ring is the size the page gives it.
        bool ILoomContents.Measure(LoomMeasure* what, out LoomTextSize size)
        {
            if (what->Kind == LoomItemKind.Content && (LoomPictureHost.TryParse(((LoomContent*)what->As)->Name.Span, out _) || LoomWallpaperHost.TryParse(((LoomContent*)what->As)->Name.Span, out _, out _) || LoomSceneHost.TryParse(((LoomContent*)what->As)->Name.Span, out _, out _) || LoomThumbnailHost.TryParse(((LoomContent*)what->As)->Name.Span, out _) || LoomRingHost.Is(((LoomContent*)what->As)->Name.Span)))
            {
                size = default;
                return false;
            }

            return MeasureContent(what, out size);
        }
    }
}
