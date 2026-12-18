//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Loom;
using System;
using System.Collections.Generic;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Settings;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;

namespace Telegram.Views.Settings
{
    [LoomPage("SettingsBlockedChats.loom")]
    public sealed unsafe partial class SettingsBlockedChatsLoom : LoomViewBase<SettingsBlockedChatsViewModel>
    {
        // Where the title rests in the page: the animation's 16 above it and the 120 it takes.
        private const double TitleRest = 136;

        private readonly LoomChats _senders;
        private readonly IReadOnlyList<LoomSpan> _info = LoomMarkdown.Spans(Strings.BlockedUsersInfo);
        private readonly IReadOnlyList<LoomSpan> _footer = LoomMarkdown.Spans(Strings.UnblockText);
        private readonly Action<double> _collapse;
        private double _scrolled;
        private double _progress;
        private bool _loading;

        public SettingsBlockedChatsLoom(SettingsBlockedChatsViewModel viewModel, Action<double> collapse)
            : base(viewModel)
        {
            _senders = new LoomChats(viewModel.ClientService, viewModel.Aggregator, viewModel.Items);
            _collapse = collapse;
        }

        private LoomChats Senders => _senders;

        private IReadOnlyList<LoomSpan> Info => _info;

        private IReadOnlyList<LoomSpan> Footer => _footer;

        private bool HasMore => ViewModel.Items.HasMoreItems;

        private bool Loading => _loading;

        private double Rest => TitleRest;

        private double Span => StickyHeader.CollapseRange;

        // Set by the page on every frame the list moves, so the back button follows the same value as the title.
        private double Scrolled
        {
            get => _scrolled;
            set
            {
                _scrolled = value;

                var progress = Math.Clamp((value - TitleRest) / StickyHeader.CollapseRange, 0, 1);
                if (progress != _progress)
                {
                    _progress = progress;
                    _collapse(progress);
                }
            }
        }

        private async void LoadSenders()
        {
            if (_loading)
            {
                return;
            }

            _loading = true;
            Update(nameof(Loading));

            await ViewModel.Items.LoadMoreItemsAsync(20);

            _loading = false;
            Update(nameof(Loading));
            Update(nameof(HasMore));
        }

        private void Block()
        {
            ViewModel.Block();
        }

        private void Open(long chatId, long userId)
        {
            ViewModel.NavigationService.NavigateToSender(SenderOf(chatId, userId));
        }

        // The page can't say what type its pointer's position is.
        private void Menu(long chatId, long userId, LoomValue x, LoomValue y)
        {
            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(ViewModel.Unblock, SenderOf(chatId, userId), Strings.Unblock, Icons.SubtractCircle);
            flyout.ShowAt(Presenter.Element, new Point((float)x.ToDouble(), (float)y.ToDouble()));
        }

        // The view model's list holds the senders TDLib gave, so the one removed is found by its id, not by reference.
        private MessageSender SenderOf(long chatId, long userId)
        {
            foreach (var sender in ViewModel.Items)
            {
                if (sender is MessageSenderChat chat && chat.ChatId == chatId && userId == 0)
                {
                    return sender;
                }
                else if (sender is MessageSenderUser user && user.UserId == userId && chatId == 0)
                {
                    return sender;
                }
            }

            return chatId != 0 ? new MessageSenderChat(chatId) : new MessageSenderUser(userId);
        }

        protected override void OnClosing()
        {
            _senders.Dispose();
        }
    }
}
