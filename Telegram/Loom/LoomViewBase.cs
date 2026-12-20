//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using System;
using Telegram.Controls;
using Telegram.Services;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;

namespace Telegram.Views
{
    // A Loom page of the app's, which gets the shared components by their names: chat:<id>, user:<id>,
    // community:<id>, asset:<path> for an animation in the package, and given:<key> for a picture the
    // page has at hand. The page makes anything
    // else itself, and is asked first.
    //
    // Pages override the methods below and never implement ILoomContents themselves: an interface
    // implemented again in a derived class replaces this one.
    public abstract unsafe class LoomViewBase : LoomView, ILoomContents
    {
        private LoomPictureHost _pictures;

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

        protected virtual ProfilePictureSource GetGivenPicture(long key) => null;

        // Under the view with .id(id), as a XAML menu opens under its button. A view has no element of
        // its own, so the menu can't morph out of it the way MenuFlyoutHelper's do.
        protected bool ShowMenuUnder(MenuFlyout flyout, ReadOnlySpan<byte> id)
        {
            if (flyout == null || flyout.Items.Count == 0 || !Bounds(id, out var bounds))
            {
                return false;
            }

            try
            {
                flyout.ShowAt(Presenter.Element, new FlyoutShowOptions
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

        protected override void Release()
        {
            base.Release();
            _pictures?.Dispose();
        }

        nint ILoomContents.Make(LoomView view, LoomItem* item)
        {
            var made = MakeContent(item);
            if (made != 0)
            {
                return made;
            }

            var content = item->Content;
            if (content == null || !LoomPictureHost.TryParse(content->Name.Span, out var key))
            {
                return 0;
            }

            if (_pictures == null || _pictures.IsClosed)
            {
                _pictures = new LoomPictureHost(ClientService, Presenter.Element, GetGivenPicture);
            }

            return _pictures.Make(item, key);
        }

        bool ILoomContents.Change(LoomView view, LoomItem* item)
        {
            if (_pictures != null && _pictures.Has(item->Id))
            {
                return _pictures.Change(item);
            }

            return ChangeContent(item);
        }

        void ILoomContents.Drop(LoomView view, ulong item)
        {
            if (_pictures == null || !_pictures.Drop(item))
            {
                DropContent(item);
            }
        }

        void ILoomContents.Playable(LoomView view, ulong item, bool playable)
        {
            _pictures?.Playable(item, playable);
        }

        // A picture is the size the page gives it.
        bool ILoomContents.Measure(LoomMeasure* what, out LoomPoint size)
        {
            if (what->Kind == LoomItemKind.Content && LoomPictureHost.TryParse(((LoomContent*)what->As)->Name.Span, out _))
            {
                size = default;
                return false;
            }

            return MeasureContent(what, out size);
        }
    }
}
