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
using System.Linq;
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Services.Updates;
using Telegram.Td.Api;
using Telegram.Views.Folders.Popups;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Folders
{
    public sealed partial class FoldersPage : LoomHostedPage
    {
        public FoldersPage()
        {
            NavigationMode = HostedNavigationMode.Root;
            Transition = PageTransition.Entrance;
            ShowHeader = false;
            Title = Strings.Filters;
            UseStickyChrome();
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<FoldersView>();
    }

    [LoomPage("FoldersPage.loom")]
    public sealed partial class FoldersView : LoomPageBase, IHandle
    {
        // Where the title rests in the page: the animation's 16 above it and the 120 it takes.
        private const double TitleRest = 136;

        private enum FoldersPlacement
        {
            Top,
            Left
        }

        // A recommended folder has no id of its own, so it's numbered when it first comes.
        private sealed record RecommendedFolder(int Id, string Name, string Icon, string Description, ChatFolder Folder);

        private readonly DiffObservableCollection<ChatFolderInfo> _folders = new(new DiffHandler<ChatFolderInfo>((x, y) => x.Id == y.Id));
        private readonly IReadOnlyList<LoomSpan> _info = LoomMarkdown.Spans(Strings.CreateNewFilterInfo);

        private IReadOnlyList<RecommendedFolder> _recommended = Array.Empty<RecommendedFolder>();
        private int _recommendedId;

        // How many folders Premium allows, 0 until TDLib answers.
        private int _premiumLimit;

        // An answer or an update that comes after the page was left is dropped: going back reads everything again.
        private bool _left;

        private double _scrolled;
        private double _progress;

        public FoldersView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateChatFolders>(this, Handle)
                .Subscribe<UpdateOption>(Handle);
        }

        protected override bool StaysLoaded => true;

        protected override async Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            _left = false;

            ReadFolders();
            ReadPremium();
            RaisePropertyChanged(nameof(Placement));

            var limit = await ClientService.SendAsync(new GetPremiumLimit(new PremiumLimitTypeChatFolderCount()));
            if (_left)
            {
                return;
            }

            if (limit is PremiumLimit premiumLimit)
            {
                _premiumLimit = premiumLimit.PremiumValue;
                RaisePropertyChanged(nameof(CanCreateNew));
            }

            if (FolderCount >= FolderLimit)
            {
                SetRecommended(Array.Empty<RecommendedFolder>());
                return;
            }

            var response = await ClientService.SendAsync(new GetRecommendedChatFolders());
            if (response is RecommendedChatFolders recommended && !_left)
            {
                SetRecommended(recommended.ChatFolders.Select(ToRecommended).ToList());
            }
        }

        protected override void OnNavigatedFrom(NavigationState suspensionState, bool suspending)
        {
            _left = true;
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

        // The host's header starts at rest, and only a change moves it.
        protected override void OnOpened()
        {
            _scrolled = 0;
            _progress = 0;
        }

        #region Folders

        private DiffObservableCollection<ChatFolderInfo> Folders => _folders;

        private void Write(ChatFolderInfo folder, ref FolderRow row)
        {
            row.Id = folder.Id;
            row.Name = folder.Name.Text.Text;
            row.Icon = Icons.FolderToGlyph(Icons.ParseFolder(folder.Icon)).Item1;
            row.Color = folder.ColorId != -1 ? LoomColors.OfName(ClientService, folder.ColorId).FirstOrDefault() ?? string.Empty : string.Empty;
            row.Shared = folder.HasMyInviteLinks || folder.IsShareable;
        }

        private int MainPosition => IndexOf(Constants.ChatListMain);

        // All Chats is a row of the list and not one of the folders TDLib counts.
        private int FolderCount => _folders.Count(x => x.Id != Constants.ChatListMain);

        private int FolderLimit => (int)ClientService.Options.ChatFolderCountMax;

        private bool CanCreateNew => _premiumLimit == 0 || FolderCount < _premiumLimit;

        private int IndexOf(int id)
        {
            for (int i = 0; i < _folders.Count; i++)
            {
                if (_folders[i].Id == id)
                {
                    return i;
                }
            }

            return -1;
        }

        private void ReadFolders()
        {
            if (_left)
            {
                return;
            }

            var folders = ClientService.ChatFolders.ToList();
            folders.Insert(Math.Clamp(ClientService.MainChatListPosition, 0, folders.Count), new ChatFolderInfo
            {
                Id = Constants.ChatListMain,
                Name = new ChatFolderName(Strings.FilterAllChats.AsFormattedText(), false),
                Icon = new ChatFolderIcon("All"),
                ColorId = -1
            });

            _folders.ReplaceDiff(folders);

            // The diff keeps the old object of a folder that stays.
            for (int i = 0; i < folders.Count && i < _folders.Count; i++)
            {
                if (_folders[i].Id == folders[i].Id && IsChanged(_folders[i], folders[i]))
                {
                    _folders[i] = folders[i];
                }
            }

            RaisePropertyChanged(nameof(MainPosition));
            RaisePropertyChanged(nameof(CanCreateNew));
            RaisePropertyChanged(nameof(ShowTags));
        }

        // Not AreTheSame for the names: it compares two texts by reference, and every update brings new ones.
        private static bool IsChanged(ChatFolderInfo x, ChatFolderInfo y)
        {
            return x.ColorId != y.ColorId
                || x.IsShareable != y.IsShareable
                || x.HasMyInviteLinks != y.HasMyInviteLinks
                || !x.Icon.AreTheSame(y.Icon)
                || !x.Name.Text.Equals(y.Name.Text);
        }

        // The page takes the drop from this one change, so it has to come before any other update. A
        // drop that changes nothing slides back.
        private void Move(int id, int? before)
        {
            var (from, to) = PlacesOf(_folders, x => x.Id == id, before == null ? null : x => x.Id == before);

            if (from == to || from < 0 || to < 0 || from >= _folders.Count || to >= _folders.Count)
            {
                return;
            }

            if (!CanMove(from, to))
            {
                ToastPopup.ShowPromo(NavigationService, string.Format(Strings.LimitReachedReorderFolder, Strings.FilterAllChats), Strings.PremiumMore, new PremiumSourceLimitExceeded(new PremiumLimitTypeChatFolderCount()));
                return;
            }

            _folders.Move(from, to);
            RaisePropertyChanged(nameof(MainPosition));

            var folders = _folders.Where(x => x.Id != Constants.ChatListMain).Select(x => x.Id).ToArray();
            ClientService.Send(new ReorderChatFolders(folders, IsPremium ? MainPosition : 0));
        }

        // Without Premium nothing goes above All Chats, which itself can only go first.
        private bool CanMove(int from, int to)
        {
            if (IsPremium)
            {
                return true;
            }

            var folders = _folders.ToList();
            var folder = folders[from];

            folders.RemoveAt(from);
            folders.Insert(to, folder);

            var compare = folders[to > 0 ? to - 1 : to + 1];
            if (compare.Id == Constants.ChatListMain && to > 0 && to < folders.Count - 1)
            {
                compare = folders[to + 1];
            }

            return compare.Id != Constants.ChatListMain && (folder.Id != Constants.ChatListMain || to == 0);
        }

        private void Edit(int id)
        {
            var index = IndexOf(id);
            if (index < 0 || id == Constants.ChatListMain)
            {
                return;
            }

            if (index > MainPosition)
            {
                index--;
            }

            if (index < FolderLimit)
            {
                NavigationService.Navigate(typeof(FolderPage), id);
            }
            else
            {
                NavigationService.ShowLimitReached(new PremiumLimitTypeChatFolderCount());
            }
        }

        private void Create()
        {
            if (FolderCount < FolderLimit)
            {
                NavigationService.Navigate(typeof(FolderPage));
            }
            else
            {
                NavigationService.ShowLimitReached(new PremiumLimitTypeChatFolderCount());
            }
        }

        private void Menu(int id, double x, double y)
        {
            var index = IndexOf(id);
            if (index < 0 || id == Constants.ChatListMain)
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(Delete, _folders[index], Strings.FilterDeleteItem, Icons.Delete);
            flyout.ShowAt(Presenter!.Element, new Point((float)x, (float)y));
        }

        private void Delete(ChatFolderInfo folder)
        {
            Delete(ClientService, NavigationService, folder);
        }

        public static async void Delete(IClientService clientService, INavigationService navigationService, ChatFolderInfo info)
        {
            var response = await clientService.SendAsync(new GetChatFolderChatsToLeave(info.Id));
            if (response is Td.Api.Chats leave && leave.TotalCount > 0)
            {
                var folderResponse = await clientService.SendAsync(new GetChatFolder(info.Id));
                if (folderResponse is ChatFolder folder)
                {
                    var popup = new RemoveFolderPopup();

                    var confirm = await navigationService.ShowPopupAsync(popup, Tuple.Create(folder, leave));
                    if (confirm == ModalPopupResult.Primary)
                    {
                        clientService.Send(new DeleteChatFolder(info.Id, popup.SelectedItems.ToVector()));
                    }
                }
            }
            else
            {
                var confirm = await navigationService.ShowPopupAsync(info.HasMyInviteLinks ? Strings.FilterDeleteAlertLinks : Strings.FilterDeleteAlert, Strings.FilterDelete, Strings.Delete, Strings.Cancel, destructive: true);
                if (confirm != ModalPopupResult.Primary)
                {
                    return;
                }

                clientService.Send(new DeleteChatFolder(info.Id, Array.Empty<long>()));
            }
        }

        #endregion

        #region Recommended

        private IReadOnlyList<RecommendedFolder> Recommended => _recommended;

        private void SetRecommended(IReadOnlyList<RecommendedFolder> recommended)
        {
            _recommended = recommended;
            RaisePropertyChanged(nameof(Recommended));
        }

        private RecommendedFolder ToRecommended(RecommendedChatFolder recommended)
        {
            var shown = _recommended.FirstOrDefault(x => x.Folder.Name.Text.Equals(recommended.Folder.Name.Text));
            var icon = Icons.FolderToGlyph(Icons.ParseFolder(recommended.Folder)).Item1;

            return new RecommendedFolder(shown?.Id ?? ++_recommendedId, recommended.Folder.Name.Text.Text, icon, recommended.Description, recommended.Folder);
        }

        private async void AddRecommended(int id)
        {
            var recommended = _recommended.FirstOrDefault(x => x.Id == id);
            if (recommended == null)
            {
                return;
            }

            if (FolderCount >= FolderLimit)
            {
                NavigationService.ShowLimitReached(new PremiumLimitTypeChatFolderCount());
                return;
            }

            SetRecommended(_recommended.Where(x => x.Id != id).ToList());

            var response = await ClientService.SendAsync(new CreateChatFolder(recommended.Folder));
            if (response is Error error && !_left)
            {
                if (_recommended.All(x => !x.Folder.Name.Text.Equals(recommended.Folder.Name.Text)))
                {
                    SetRecommended(_recommended.Append(recommended).ToList());
                }

                ShowToast(error);
            }
        }

        #endregion

        #region Tags

        private bool ShowTags => ClientService.AreTagsEnabled;

        private IReadOnlyList<LoomSpan> ShowTagsInfo => LoomMarkdown.Spans(IsPremium ? Strings.FolderShowTagsInfo : Strings.FolderShowTagsInfoPremium);

        // The box follows TDLib's update.
        private void ChangeShowTags()
        {
            if (IsPremium)
            {
                ClientService.Send(new ToggleChatFolderTags(!ClientService.AreTagsEnabled));
            }
            else if (IsPremiumAvailable)
            {
                NavigationService.ShowPromo();
            }
        }

        #endregion

        private FoldersPlacement Placement
        {
            get => AppSettings.UseLeftTabsForChats ? FoldersPlacement.Left : FoldersPlacement.Top;
            set
            {
                if (value != Placement)
                {
                    AppSettings.UseLeftTabsForChats = value == FoldersPlacement.Left;
                    Aggregator.Publish(new UpdateChatFoldersLayout());
                }
            }
        }

        private void ReadPremium()
        {
            if (_left)
            {
                return;
            }

            RaisePropertyChanged(nameof(IsPremium));
            RaisePropertyChanged(nameof(ShowTagsInfo));
            RaisePropertyChanged(nameof(FolderLimit));
        }

        // From TDLib's thread.
        private void Handle(UpdateChatFolders update)
        {
            BeginOnUIThread(ReadFolders);
        }

        // From TDLib's thread.
        private void Handle(UpdateOption update)
        {
            if (update.Name == OptionsService.R.IsPremium || update.Name == OptionsService.R.ChatFolderCountMax)
            {
                BeginOnUIThread(ReadPremium);
            }
        }
    }
}
