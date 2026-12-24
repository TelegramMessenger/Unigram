//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using Loom;
using System;
using Telegram.Controls;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;

namespace Telegram.Views
{
    // A Loom page of the app's, which gets the shared components by their names: chat:<id>, user:<id>,
    // community:<id>, asset:<path> for an animation in the package, given:<key> for a picture the page
    // has at hand, and stickerset:<id> for the picture of a sticker set GetStickerSet answers. The page
    // makes anything else itself, and is asked first.
    //
    // A chat wallpaper is wallpaper:default, the account's for the theme in force, which follows the
    // account and the theme, or wallpaper:given:<key>, which GetGivenWallpaper answers for either
    // theme and RefreshGivenWallpaper shows again. Either is the size the page gives it, and is
    // rounded by the page's .clip(). A gift theme's symbol and model are left out.
    //
    // Pages override the methods below and never implement ILoomContents themselves: an interface
    // implemented again in a derived class replaces this one.
    public abstract unsafe class LoomViewBase : LoomView, ILoomContents
    {
        private LoomPictureHost? _pictures;
        private LoomWallpaperHost? _wallpapers;

        public abstract IClientService ClientService { get; }

        protected sealed override ILoomContents Contents => this;

        // 0 for a name that is not the page's.
        protected virtual nint MakeContent(LoomItem* item) => 0;

        protected virtual bool ChangeContent(LoomItem* item) => false;

        protected virtual void DropContent(ulong item)
        {
        }

        protected virtual bool MeasureContent(LoomMeasure* what, out LoomPoint size)
        {
            size = default;
            return false;
        }

        protected virtual ProfilePictureSource? GetGivenPicture(long key) => null;

        protected virtual StickerSetInfo? GetStickerSet(long id) => null;

        // Nothing is shown while the background is null.
        protected virtual LoomWallpaper GetGivenWallpaper(long key, bool dark) => default;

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

        // A given picture is drawn again when its source is no longer the one it was drawn from.
        public void RefreshGivenPicture(long key)
        {
            _pictures?.Changed(new LoomPictureKey(LoomPictureOwner.Given, key));
        }

        public void RefreshStickerSet(long id)
        {
            _pictures?.Changed(new LoomPictureKey(LoomPictureOwner.StickerSet, id));
        }

        public void RefreshGivenWallpaper(long key)
        {
            _wallpapers?.Refresh(key);
        }

        protected override void OnUpdateFailed(LoomStatus status, string error) => Logger.Error(error);

        protected override void Release()
        {
            base.Release();
            _pictures?.Dispose();
            _wallpapers?.Dispose();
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

            if (!LoomPictureHost.TryParse(content->Name.Span, out var key))
            {
                return 0;
            }

            if (_pictures == null || _pictures.IsClosed)
            {
                _pictures = new LoomPictureHost(ClientService, Presenter!.Element, GetGivenPicture, GetStickerSet);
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

            return ChangeContent(item);
        }

        void ILoomContents.Drop(LoomView view, ulong item)
        {
            if ((_pictures == null || !_pictures.Drop(item)) && (_wallpapers == null || !_wallpapers.Drop(item)))
            {
                DropContent(item);
            }
        }

        void ILoomContents.Playable(LoomView view, ulong item, bool playable)
        {
            _pictures?.Playable(item, playable);
        }

        // A picture or a wallpaper is the size the page gives it.
        bool ILoomContents.Measure(LoomMeasure* what, out LoomPoint size)
        {
            if (what->Kind == LoomItemKind.Content && (LoomPictureHost.TryParse(((LoomContent*)what->As)->Name.Span, out _) || LoomWallpaperHost.TryParse(((LoomContent*)what->As)->Name.Span, out _, out _)))
            {
                size = default;
                return false;
            }

            return MeasureContent(what, out size);
        }
    }
}
