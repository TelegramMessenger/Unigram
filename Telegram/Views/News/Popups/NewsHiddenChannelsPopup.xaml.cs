//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Cells;
using Telegram.Controls.Media;
using Telegram.Td.Api;
using Telegram.ViewModels.News;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace Telegram.Views.News.Popups
{
    /// <summary>
    /// The channels hidden from For you. Unhiding one is sent at once.
    /// </summary>
    public sealed partial class NewsHiddenChannelsPopup : ModalPopup
    {
        public NewsHiddenChannelsViewModel ViewModel => DataContext as NewsHiddenChannelsViewModel;

        public NewsHiddenChannelsPopup()
        {
            InitializeComponent();

            Title = Strings.NewsSettingsHidden;
        }

        /// <summary>
        /// The channel to open, if one was picked: whoever opened the popup does it, since News
        /// Settings has to close first.
        /// </summary>
        public Chat SelectedChat { get; private set; }

        public override void OnNavigatedTo(object parameter)
        {
            ViewModel.Emptied += OnEmptied;
        }

        public override void OnNavigatedFrom()
        {
            ViewModel.Emptied -= OnEmptied;
        }

        private void OnEmptied(object sender, EventArgs e)
        {
            Hide();
        }

        private void SearchField_TextChanged(object sender, TextChangedEventArgs e)
        {
            ViewModel.Search(SearchField.Text.Trim());
        }

        private void OnChoosingItemContainer(ListViewBase sender, ChoosingItemContainerEventArgs args)
        {
            if (args.ItemContainer == null)
            {
                args.ItemContainer = new TextListViewItem();
                args.ItemContainer.Style = sender.ItemContainerStyle;
                args.ItemContainer.ContentTemplate = sender.ItemTemplate;
                args.ItemContainer.ContextRequested += OnContextRequested;
            }

            args.IsContainerPrepared = true;
        }

        private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.InRecycleQueue)
            {
                return;
            }
            else if (args.ItemContainer.ContentTemplateRoot is ProfileCell content)
            {
                content.UpdateSimilarChannel(ViewModel.ClientService, args, OnContainerContentChanging);
            }
        }

        private void OnContextRequested(UIElement sender, ContextRequestedEventArgs args)
        {
            if (ScrollingHost.ItemFromContainer(sender) is not Chat chat)
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(ViewModel.Unhide, chat, Strings.NewsSettingsShowInNews, Icons.Eye);
            flyout.CreateFlyoutItem(OpenChat, chat, Strings.OpenChannel2, Icons.Megaphone);
            flyout.ShowAt(sender, args);
        }

        private void OnItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is Chat chat)
            {
                OpenChat(chat);
            }
        }

        private void OpenChat(Chat chat)
        {
            SelectedChat = chat;
            Hide();
        }
    }
}
