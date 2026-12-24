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
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Supergroups
{
    public sealed partial class SupergroupTopicsPage : LoomHostedPage
    {
        public SupergroupTopicsPage()
        {
            ShowHeader = false;
            Title = Strings.TopicsTitle;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<SupergroupTopicsView>();
    }

    [LoomPage("SupergroupTopicsPage.loom")]
    public sealed partial class SupergroupTopicsView : LoomPageBase
    {
        // Where the title rests in the page: the animation's 16 above it and the 120 it takes.
        private const double TitleRest = 136;

        private enum TopicsLayout
        {
            Tabs,
            List,
            Sidebar
        }

        private readonly IReadOnlyList<LoomSpan> _info = LoomMarkdown.Spans(Strings.TopicsInfo);

        private Chat? _chat;
        private Task<Chat>? _upgrade;
        private bool _isEnabled;
        private TopicsLayout _layout;
        private double _scrolled;
        private double _progress;

        public SupergroupTopicsView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        private IReadOnlyList<LoomSpan> Info => _info;

        private double Rest => TitleRest;

        private double Span => StickyHeader.CollapseRange;

        // Set by the page on every frame it moves, so the back button follows the same value as the title.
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
                    Host?.Collapse(progress);
                }
            }
        }

        private bool IsEnabled
        {
            get => _isEnabled;
            set
            {
                if (Set(ref _isEnabled, value))
                {
                    Save(false);
                }
            }
        }

        private TopicsLayout Layout
        {
            get => _layout;
            set
            {
                if (Set(ref _layout, value))
                {
                    Save(value == TopicsLayout.Tabs);
                }
            }
        }

        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            if (parameter is long chatId && ClientService.TryGetChat(chatId, out Chat chat))
            {
                _chat = chat;
                ReadChat(chat);
            }

            return Task.CompletedTask;
        }

        private void ReadChat(Chat chat)
        {
            if (ClientService.TryGetSupergroup(chat, out Supergroup supergroup))
            {
                _isEnabled = supergroup.IsForum;
                _layout = supergroup.HasForumSidebar
                    ? TopicsLayout.Sidebar
                    : supergroup.HasForumTabs
                    ? TopicsLayout.Tabs
                    : TopicsLayout.List;
            }
            else
            {
                _isEnabled = false;
            }

            RaisePropertyChanged(nameof(IsEnabled));
            RaisePropertyChanged(nameof(Layout));
        }

        private async void Save(bool hideTopicList)
        {
            var chat = _chat;
            if (chat == null)
            {
                return;
            }

            if (chat.Type is ChatTypeBasicGroup)
            {
                // A layout can be chosen while the group is still being upgraded, which must happen only once.
                _upgrade ??= UpgradeAsync(chat);
                chat = await _upgrade;

                _upgrade = null;
                _chat = chat;
            }

            if (chat.Type is not ChatTypeSupergroup supergroup)
            {
                ReadChat(chat);
                return;
            }

            var request = ClientService.SendAsync(new ToggleSupergroupIsForum(supergroup.SupergroupId, _isEnabled, _layout == TopicsLayout.Tabs, _layout == TopicsLayout.Sidebar));

            if (hideTopicList)
            {
                Aggregator.Publish(new UpdateChatViewAsTopics(chat.Id, false));
            }

            var response = await request;
            if (response is Error error)
            {
                ReadChat(chat);
                ShowToast(error);
            }
        }

        private async Task<Chat> UpgradeAsync(Chat oldChat)
        {
            var response = await ClientService.SendAsync(new UpgradeBasicGroupChatToSupergroupChat(oldChat.Id));
            if (response is Chat newChat && newChat.Type is ChatTypeSupergroup supergroup)
            {
                NavigationService.ReplaceChatInBackStack(oldChat.Id, newChat.Id);
                await ClientService.SendAsync(new GetSupergroupFullInfo(supergroup.SupergroupId));

                return newChat;
            }
            else if (response is Error error)
            {
                ShowToast(error);
            }

            return oldChat;
        }
    }
}
