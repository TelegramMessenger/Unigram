//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using System.Collections.Generic;
using System.ComponentModel;
using Telegram.ViewModels.Settings;
using Telegram.Views.Settings;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Telegram.Views
{
    [LoomPage("SettingsNotifications.loom")]
    public sealed unsafe partial class SettingsNotificationsLoom : LoomViewBase<SettingsNotificationsViewModel>
    {
        private SettingsNotificationsPreview _preview;
        private StackPanel _previewHost;
        private double _previewHeight;
        private ulong _previewItem;

        // An observable collection would be a long list, read a row at a time while scrolling.
        private IReadOnlyList<SettingsNotificationsScope> Scopes => ViewModel.Scopes;

        private void OpenExceptions(int index) => ViewModel.Scopes[index].Exceptions();

        protected override nint MakeContent(LoomItem* item)
        {
            if (!item->Content->Name.Is("preview"u8))
            {
                return 0;
            }

            EnsurePreview();
            _previewItem = item->Id;

            return ToNative(_previewHost);
        }

        protected override void DropContent(ulong item)
        {
            if (item == _previewItem)
            {
                _previewItem = 0;
            }
        }

        // Asked for the page's check boxes too, which have a size of their own unless one is given here.
        protected override bool MeasureContent(LoomMeasure* what, out LoomPoint size)
        {
            if (what->Kind != LoomItemKind.Content)
            {
                size = default;
                return false;
            }

            EnsurePreview();
            _preview.Measure(new Size((float)what->MaxWidth, float.PositiveInfinity));
            _previewHeight = _preview.DesiredSize.Height;

            size = new LoomPoint { X = _preview.DesiredSize.Width, Y = _previewHeight };
            return true;
        }

        // The page gives what it places a fixed size, so the preview is in a panel that lets it have
        // the height it wants: that is how it is seen to grow.
        private void EnsurePreview()
        {
            if (_preview != null)
            {
                return;
            }

            _preview = new SettingsNotificationsPreview();
            _preview.Update(ViewModel);
            _preview.SizeChanged += OnPreviewSizeChanged;

            _previewHost = new StackPanel();
            _previewHost.Children.Add(_preview);
        }

        private void OnPreviewSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_previewItem != 0 && e.NewSize.Height != _previewHeight)
            {
                SizeChanged(_previewItem);
            }
        }

        protected override void OnOpened()
        {
            foreach (var scope in ViewModel.Scopes)
            {
                scope.PropertyChanged += OnScopeChanged;
            }
        }

        protected override void OnClosing()
        {
            if (_preview != null)
            {
                _preview.SizeChanged -= OnPreviewSizeChanged;
            }

            foreach (var scope in ViewModel.Scopes)
            {
                scope.PropertyChanged -= OnScopeChanged;
            }
        }

        // The page hears the view model and not its items, and the counts arrive after it has opened.
        private void OnScopeChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SettingsNotificationsScope.ExceptionsCount))
            {
                Update(nameof(Scopes));
            }
        }
    }
}
