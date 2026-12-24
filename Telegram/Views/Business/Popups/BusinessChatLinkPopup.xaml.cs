//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Drawers;
using Telegram.Controls.Media;
using Telegram.Td.Api;
using Telegram.ViewModels.Drawers;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;

namespace Telegram.Views.Business.Popups
{
    public sealed partial class BusinessChatLinkPopup : ModalPopup
    {
        private readonly BusinessChatLinksView _view;
        private readonly BusinessChatLink _chatLink;

        public BusinessChatLinkPopup(BusinessChatLinksView view, BusinessChatLink chatLink)
        {
            InitializeComponent();

            _view = view;
            _chatLink = chatLink;

            Title = string.IsNullOrEmpty(chatLink.Title)
                ? Strings.BusinessLink
                : chatLink.Title;
            Subtitle.Text = chatLink.Link.Replace("https://", string.Empty);

            BackgroundControl.Update(view.ClientService, view.Aggregator);

            LinkButton.Text = chatLink.Link.Replace("https://", string.Empty);

            EmojiPanel.DataContext = EmojiDrawerViewModel.Create(view.Session);
            CaptionInput.DataContext = view;
            CaptionInput.SetText(chatLink.Text);
        }

        private void Emoji_Click(object sender, RoutedEventArgs e)
        {
            // We don't want to unfocus the text are when the context menu gets opened
            EmojiPanel.ViewModel.Update();
            EmojiFlyout.ShowAt(CaptionPanel, FlyoutPlacementMode.Top, FlyoutShowMode.Transient, source: EmojiButton);
        }

        private void Emoji_ItemClick(object sender, EmojiDrawerItemClickEventArgs e)
        {
            if (e.ClickedItem is EmojiData emoji)
            {
                CaptionInput.InsertText(emoji.Value);
                CaptionInput.FocusInput(FocusState.Programmatic);
            }
            else if (e.ClickedItem is StickerViewModel sticker)
            {
                CaptionInput.InsertEmoji(sticker);
                CaptionInput.FocusInput(FocusState.Programmatic);
            }
        }

        private void Link_Click(object sender, RoutedEventArgs e)
        {
            MessageHelper.CopyLink(XamlRoot, _chatLink.Link);
        }

        private void More_Click(object sender, RoutedEventArgs e)
        {
            var flyout = new MenuFlyout();

            flyout.CreateFlyoutItem(_view.Copy, _chatLink, Strings.Copy, Icons.Copy);
            flyout.CreateFlyoutItem(_view.Rename, _chatLink, Strings.Rename, Icons.Edit);
            flyout.CreateFlyoutItem(_view.Delete, _chatLink, Strings.Delete, Icons.Delete, destructive: true);

            flyout.ShowAt(sender as UIElement, FlyoutPlacementMode.BottomEdgeAlignedRight);
        }

        private void Edit_Click(object sender, RoutedEventArgs e)
        {
            ToastPopup.Show(XamlRoot, Strings.BusinessLinkSaved, ToastPopupIcon.Success);

            _view.Edit(_chatLink, CaptionInput.GetFormattedText(), _chatLink.Title);
        }
    }
}
