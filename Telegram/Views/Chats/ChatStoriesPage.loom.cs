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
using System.Text;
using System.Threading.Tasks;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Controls.Stories;
using Telegram.Navigation;
using Telegram.Navigation.Services;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.ViewModels.Stories;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Telegram.Views.Chats
{
    public enum ChatStoriesType
    {
        Pinned,
        Archive
    }

    public partial class ChatStoriesArgs
    {
        public ChatStoriesArgs(long chatId, ChatStoriesType type)
        {
            ChatId = chatId;
            Type = type;
        }

        public long ChatId { get; }

        public ChatStoriesType Type { get; }
    }

    public sealed partial class ChatStoriesPage : LoomHostedPage, INavigablePage
    {
        public ChatStoriesPage()
        {
            NavigationMode = HostedNavigationMode.RootWhenParameterless;
        }

        // The view has its type by now: it is navigated to before its host.
        protected override void OnNavigatedTo(Telegram.Navigation.Services.NavigatedEventArgs e)
        {
            Title = (DataContext as ChatStoriesView)?.Title;
            base.OnNavigatedTo(e);
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<ChatStoriesView>();

        public void OnBackRequested(BackRequestedRoutedEventArgs args)
        {
            if (DataContext is ChatStoriesView view && view.EndSelection())
            {
                args.Handled = true;
            }
        }
    }

    // A tap opens a story until something is selected; from then on a tap selects, as in SettingsProxyView.
    [LoomPage("ChatStoriesPage.loom")]
    public sealed partial class ChatStoriesView : LoomPageBase, IIncrementalCollectionOwner, IHandle
    {
        private readonly IStoryService _storyService;

        private readonly IncrementalCollection<StoryViewModel> _items;
        private readonly HashSet<int> _selected = new();

        private Chat? _chat;
        private ChatStoriesType _type = ChatStoriesType.Pinned;

        private Vector<int> _pinnedStoryIds = Vector<int>.Empty;
        private int _fromStoryId;

        private int _anchor;
        private int _removals;
        private bool _loading;
        private bool _outdated;
        private bool _confirming;
        private bool _showsEmpty;

        public ChatStoriesView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
            _storyService = Session.Resolve<IStoryService>();
            _items = new IncrementalCollection<StoryViewModel>(this);
        }

        protected override bool StaysLoaded => true;

        protected override Task OnNavigatedToAsync(object? parameter, NavigationMode mode, NavigationState state)
        {
            // Resumed with everything in place.
            if (_chat != null)
            {
                return RefreshAsync();
            }

            if (parameter is ChatStoriesArgs args)
            {
                _chat = ClientService.GetChat(args.ChatId);
                _type = args.Type;
            }
            else if (parameter is ChatMessageTopic chatMessageTopic)
            {
                _chat = ClientService.GetChat(chatMessageTopic.ChatId);
            }
            else if (parameter is long chatId)
            {
                _chat = ClientService.GetChat(chatId);
            }
            else
            {
                _chat = ClientService.GetChat(ClientService.Options.MyId);
            }

            return Task.CompletedTask;
        }

        protected override Task OnReturnedAsync(object? parameter, NavigationMode mode, NavigationState state) => RefreshAsync();

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateStory>(this, Handle)
                .Subscribe<UpdateStoryChanged>(Handle)
                .Subscribe<UpdateStoryDeleted>(Handle);
        }

        private void Handle(UpdateStory update)
        {
            // Read from the update, not the view model: IStoryService may not have applied it yet.
            if (update.Story.PosterChatId == _chat?.Id && !IsArchive && !update.Story.IsPostedToChatPage)
            {
                BeginOnUIThread(() => RemoveStory(update.Story.Id));
            }
        }

        // Comes once IStoryService has applied an edit.
        private void Handle(UpdateStoryChanged update)
        {
            if (update.Story.PosterChatId == _chat?.Id)
            {
                BeginOnUIThread(() => RefreshStory(update.Story));
            }
        }

        private void Handle(UpdateStoryDeleted update)
        {
            if (update.StoryPosterChatId == _chat?.Id)
            {
                BeginOnUIThread(() => RemoveStory(update.StoryId));
            }
        }

        public string Title => IsArchive ? Strings.ProfileStoriesArchive : Strings.ProfileMyStories;

        private bool IsArchive => _type == ChatStoriesType.Archive;

        private string Hint => _chat?.Type is ChatTypePrivate
            ? Strings.ProfileStoriesArchiveHint
            : Strings.ProfileStoriesArchiveChannelHint;

        private bool ShowsEmpty => _showsEmpty;

        private string EmptyTitle => IsArchive ? Strings.NoArchivedStoriesTitle : Strings.NoPublicStoriesTitle;

        private IReadOnlyList<LoomSpan> EmptySubtitle => LoomMarkdown.Spans(IsArchive ? Strings.NoArchivedStoriesSubtitle : Strings.NoStoriesSubtitle);

        private IncrementalCollection<StoryViewModel> Stories => _items;

        private bool HasMore => _chat != null && _items.HasMoreItems;

        private bool Loading => _loading;

        private bool Selecting => _selected.Count > 0;

        private string SelectedText => Locale.Declension(Strings.R.StoriesSelected, _selected.Count);

        private string ToggleText => IsArchive ? Strings.SaveToProfile : Locale.Declension(Strings.R.ArchiveStories, _selected.Count);

        private bool CanToggleSelected
        {
            get
            {
                foreach (var story in _items)
                {
                    if (_selected.Contains(story.Id) && !story.CanToggleIsPostedToChatPage)
                    {
                        return false;
                    }
                }

                return true;
            }
        }

        private bool CanDeleteSelected
        {
            get
            {
                foreach (var story in _items)
                {
                    if (_selected.Contains(story.Id) && !story.CanBeDeleted)
                    {
                        return false;
                    }
                }

                return true;
            }
        }

        private void Write(StoryViewModel story, ref StoryRow row)
        {
            row.Id = story.Id;
            row.Selected = _selected.Contains(story.Id);

            var privacy = string.Empty;

            switch (story.PrivacySettings)
            {
                case StoryPrivacySettingsCloseFriends:
                    row.Privacy = nameof(Icons.StarFilled16);
                    privacy = ", " + Strings.StoryPrivacyOptionCloseFriends;
                    break;
                case StoryPrivacySettingsSelectedUsers:
                    row.Privacy = nameof(Icons.PeopleFilled16);
                    privacy = ", " + Strings.StoryPrivacyOptionSelectedContacts;
                    break;
                case StoryPrivacySettingsContacts:
                    row.Privacy = nameof(Icons.PersonCircleFilled16);
                    privacy = ", " + Strings.StoryPrivacyOptionContacts;
                    break;
                default:
                    row.Privacy = string.Empty;
                    break;
            }

            if (story.Content is StoryContentVideo video)
            {
                row.Duration = video.Video.GetDuration();
                row.Name = Strings.AttachVideo + ", " + row.Duration + privacy;
            }
            else
            {
                row.Duration = string.Empty;
                row.Name = (story.Content is StoryContentPhoto ? Strings.AttachPhoto : Strings.Story) + privacy;
            }
        }

        protected override LoomThumbnail GetGivenThumbnail(long key)
        {
            var content = Find(key)?.Content;
            if (content is StoryContentPhoto photo)
            {
                var big = photo.Photo.GetBig();
                var small = photo.Photo.GetSmall();

                return new LoomThumbnail(big?.Photo, big?.Width ?? 0, big?.Height ?? 0, small?.Photo, photo.Photo.Minithumbnail);
            }
            else if (content is StoryContentVideo video)
            {
                return new LoomThumbnail(null, 0, 0, video.Video.Thumbnail?.File, video.Video.Minithumbnail);
            }

            return default;
        }

        #region Loading

        private async void LoadStories()
        {
            if (_loading || !HasMore)
            {
                return;
            }

            _loading = true;
            Update(nameof(Loading));

            await _items.LoadMoreItemsAsync(50);

            EndLoading();
        }

        private void EndLoading()
        {
            _loading = false;
            Update(nameof(Loading));
            Update(nameof(HasMore));

            CheckEmpty();

            if (_outdated && IsOpen)
            {
                _ = RefreshAsync();
            }
        }

        // Also called by the story viewer, which goes on past the last story loaded.
        public async Task<IncrementalLoadResult> LoadMoreItemsAsync(uint count)
        {
            Logger.Info();

            var totalCount = 0u;

            var response = await SendAsync(_fromStoryId);
            if (response is Td.Api.Stories stories)
            {
                if (_fromStoryId == 0)
                {
                    // Only the first page says which are pinned.
                    _pinnedStoryIds = stories.PinnedStoryIds;
                }

                foreach (var story in stories.StoriesValue)
                {
                    _fromStoryId = story.Id;
                    totalCount++;

                    if (Find(story.Id) == null)
                    {
                        _items.Add(_storyService.GetOrCreate(story));
                    }
                }

                _items.TotalCount = stories.TotalCount;
            }

            return new IncrementalLoadResult(totalCount, totalCount > 0);
        }

        private Task<Td.Api.Object> SendAsync(int fromStoryId)
        {
            return IsArchive
                ? ClientService.SendAsync(new GetChatArchivedStories(_chat!.Id, fromStoryId, 50))
                : ClientService.SendAsync(new GetChatPostedToChatPageStories(_chat!.Id, fromStoryId, 50));
        }

        // Stories may have been posted, archived or deleted from the page that was in front, so what
        // was loaded is asked again.
        private async Task RefreshAsync()
        {
            // What is still loading was asked before the page was left.
            _outdated = _loading;

            if (_loading || _chat == null)
            {
                return;
            }

            _loading = true;
            Update(nameof(Loading));

            var stories = new List<StoryViewModel>();
            var pinned = _pinnedStoryIds;
            var count = _items.Count;
            var removals = _removals;
            var fromStoryId = 0;
            var totalCount = 0;
            var hasMore = true;
            var complete = true;

            do
            {
                var response = await SendAsync(fromStoryId);
                if (!IsOpen || response is not Td.Api.Stories page)
                {
                    complete = false;
                    break;
                }

                if (fromStoryId == 0)
                {
                    pinned = page.PinnedStoryIds;
                }

                totalCount = page.TotalCount;

                if (page.StoriesValue.Count == 0)
                {
                    hasMore = false;
                    break;
                }

                foreach (var story in page.StoriesValue)
                {
                    fromStoryId = story.Id;

                    var item = _storyService.GetOrCreate(story);
                    if (!stories.Contains(item))
                    {
                        stories.Add(item);
                    }
                }
            }
            while (stories.Count < count);

            // Not when one was removed or more were loaded meanwhile, which the answers may miss.
            if (complete && count == _items.Count && removals == _removals)
            {
                _pinnedStoryIds = pinned;
                _fromStoryId = fromStoryId;

                if (!stories.SequenceEqual(_items))
                {
                    _items.ReplaceWith(stories);

                    if (_selected.RemoveWhere(x => Find(x) == null) > 0)
                    {
                        SelectionChanged();
                    }
                }

                _items.TotalCount = totalCount;
                _items.HasMoreItems = hasMore;
            }

            EndLoading();
        }

        private void CheckEmpty()
        {
            var empty = _items.Count == 0 && !_items.HasMoreItems;
            if (empty != _showsEmpty)
            {
                _showsEmpty = empty;
                RaisePropertyChanged(nameof(ShowsEmpty));
            }
        }

        private StoryViewModel? Find(long id)
        {
            foreach (var story in _items)
            {
                if (story.Id == id)
                {
                    return story;
                }
            }

            return null;
        }

        private void RefreshStory(StoryViewModel story)
        {
            var index = _items.IndexOf(story);
            if (index < 0)
            {
                return;
            }

            StoriesRowChanged(index);
            RefreshGivenThumbnail(story.Id);

            if (_selected.Contains(story.Id))
            {
                SelectionChanged();
            }
        }

        private void RemoveStory(int storyId)
        {
            _removals++;

            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Id == storyId)
                {
                    _items.RemoveAt(i);
                    break;
                }
            }

            if (_selected.Remove(storyId))
            {
                SelectionChanged();
            }

            CheckEmpty();
        }

        #endregion

        #region Selection

        private void Tap(long id, bool control, bool shift)
        {
            var story = Find(id);
            if (story == null)
            {
                return;
            }

            if (shift && _anchor != 0 && Find(_anchor) is StoryViewModel anchor)
            {
                var from = _items.IndexOf(anchor);
                var to = _items.IndexOf(story);

                for (int i = Math.Min(from, to); i <= Math.Max(from, to); i++)
                {
                    if (_selected.Add(_items[i].Id))
                    {
                        StoriesRowChanged(i);
                    }
                }

                SelectionChanged();
            }
            else if (control || shift || Selecting)
            {
                Toggle(story);
            }
            else
            {
                Open(story);
            }
        }

        private void Select(long id)
        {
            if (Find(id) is StoryViewModel story && !_selected.Contains(story.Id))
            {
                Toggle(story);
            }
        }

        private void Toggle(StoryViewModel story)
        {
            if (!_selected.Remove(story.Id))
            {
                _selected.Add(story.Id);
            }

            _anchor = story.Id;

            var index = _items.IndexOf(story);
            if (index >= 0)
            {
                StoriesRowChanged(index);
            }

            SelectionChanged();
        }

        private void SelectAll()
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (_selected.Add(_items[i].Id))
                {
                    StoriesRowChanged(i);
                }
            }

            SelectionChanged();
        }

        private void ClearSelection()
        {
            EndSelection();
        }

        // True when there was a selection to end.
        public bool EndSelection()
        {
            _anchor = 0;

            if (_selected.Count == 0)
            {
                return false;
            }

            _selected.Clear();

            for (int i = 0; i < _items.Count; i++)
            {
                StoriesRowChanged(i);
            }

            SelectionChanged();
            return true;
        }

        private void SelectionChanged()
        {
            RaisePropertyChanged(nameof(Selecting));

            // The bar leaves with what it said.
            if (_selected.Count > 0)
            {
                RaisePropertyChanged(nameof(SelectedText));
                RaisePropertyChanged(nameof(ToggleText));
                RaisePropertyChanged(nameof(CanToggleSelected));
                RaisePropertyChanged(nameof(CanDeleteSelected));
            }
        }

        private List<StoryViewModel> Selection()
        {
            var selection = new List<StoryViewModel>(_selected.Count);

            foreach (var story in _items)
            {
                if (_selected.Contains(story.Id))
                {
                    selection.Add(story);
                }
            }

            return selection;
        }

        #endregion

        private void OpenArchive()
        {
            if (_chat != null)
            {
                NavigationService.Navigate(typeof(ChatStoriesPage), new ChatStoriesArgs(_chat.Id, ChatStoriesType.Archive));
            }
        }

        private void Menu(long id, double x, double y)
        {
            var story = Find(id);
            if (story == null)
            {
                return;
            }

            var flyout = new MenuFlyout();

            if (story.CanToggleIsPostedToChatPage)
            {
                flyout.CreateFlyoutItem(ToggleIsPosted, story, story.IsPostedToChatPage ? Strings.ArchiveStory : Strings.SaveToProfile, story.IsPostedToChatPage ? Icons.StoriesPinnedOff : Icons.StoriesPinned);
            }

            if (story.CanBeDeleted)
            {
                flyout.CreateFlyoutItem(Delete, story, Strings.Delete, Icons.Delete, destructive: true);
            }

            if (flyout.Items.Count == 0)
            {
                return;
            }

            if (!_selected.Contains(story.Id))
            {
                flyout.CreateFlyoutSeparator();
                flyout.CreateFlyoutItem(Toggle, story, Strings.Select, Icons.CheckmarkCircle);
            }

            flyout.ShowAt(Presenter!.Element, new Point((float)x, (float)y));
        }

        // The archive also holds the stories that are on the profile, so it is the story that decides.
        private void ToggleIsPosted(StoryViewModel story)
        {
            var posted = !story.IsPostedToChatPage;

            SetIsPosted(story, posted);
            ShowToast(posted ? Strings.StorySavedToProfile : Strings.StoryRemovedFromProfile);
        }

        private void ToggleSelected()
        {
            var selection = Selection();
            if (selection.Count == 0)
            {
                return;
            }

            foreach (var story in selection)
            {
                SetIsPosted(story, IsArchive);
            }

            ShowToast(Locale.Declension(IsArchive ? Strings.R.StoriesSavedToProfile : Strings.R.StoriesRemovedFromProfile, selection.Count));
            EndSelection();
        }

        private void SetIsPosted(StoryViewModel story, bool posted)
        {
            ClientService.Send(new ToggleStoryIsPostedToChatPage(story.PosterChatId, story.Id, posted));

            if (!IsArchive && !posted)
            {
                RemoveStory(story.Id);
            }
        }

        private async void Delete(StoryViewModel story)
        {
            var confirm = await ShowPopupAsync(Strings.DeleteStorySubtitle, Strings.DeleteStoryTitle, Strings.Delete, Strings.Cancel, destructive: true);
            if (confirm == ModalPopupResult.Primary)
            {
                ClientService.Send(new DeleteStory(story.PosterChatId, story.Id));
                RemoveStory(story.Id);
            }
        }

        private async void DeleteSelected()
        {
            // The Delete key repeats while it is held, before the popup takes the keyboard.
            var selection = Selection();
            if (selection.Count == 0 || _confirming)
            {
                return;
            }

            _confirming = true;

            var message = Locale.Declension(Strings.R.DeleteStoriesSubtitle, selection.Count);
            var title = selection.Count == 1 ? Strings.DeleteStoryTitle : Strings.DeleteStoriesTitle;

            var confirm = await ShowPopupAsync(message, title, Strings.Delete, Strings.Cancel, destructive: true);
            _confirming = false;

            if (confirm == ModalPopupResult.Primary)
            {
                foreach (var story in selection)
                {
                    ClientService.Send(new DeleteStory(story.PosterChatId, story.Id));
                    RemoveStory(story.Id);
                }

                EndSelection();
            }
        }

        #region Viewer

        private void Open(StoryViewModel story)
        {
            var element = Presenter!.Element;

            // The viewer can't open from nowhere, so failing the row it opens from the whole page.
            if (!TryGetBounds(story, out var bounds))
            {
                bounds = new Rect(0, 0, (float)element.ActualWidth, (float)element.ActualHeight);
            }

            var activeStories = new ActiveStoriesViewModel(ClientService, Settings, Aggregator, story, _items)
            {
                IsPinned = IsPinned,
                TotalCount = GetTotalCount,
                SegmentGroup = GetSegmentGroup
            };

            var viewModel = StoryListViewModel.Create(NavigationService, activeStories);

            var window = new StoriesWindow(XamlRoot);
            window.Update(viewModel, activeStories, StoryOpenOrigin.Card, ToWindow(element, bounds), GetOrigin);
            _ = window.ShowAsync();
        }

        // Empty, and the viewer then fades, for a story whose row isn't held or is out of sight: Loom
        // holds rows further away than XAML does.
        private Rect GetOrigin(ActiveStoriesViewModel activeStories)
        {
            var element = Presenter?.Element;
            if (element != null && TryGetBounds(activeStories.SelectedItem, out var bounds) && bounds.Y + bounds.Height > 0 && bounds.Y < element.ActualHeight)
            {
                return ToWindow(element, bounds);
            }

            return Rect.Empty;
        }

        private bool TryGetBounds(StoryViewModel? story, out Rect bounds)
        {
            if (story != null && Bounds(Encoding.UTF8.GetBytes("story-" + story.Id), out var found))
            {
                bounds = new Rect((float)found.X, (float)found.Y, (float)found.Width, (float)found.Height);
                return true;
            }

            bounds = default;
            return false;
        }

        // Where the viewer wants it.
        private static Rect ToWindow(UIElement element, Rect bounds)
        {
            var point = element.TransformToVisual(null).TransformPoint(new Point(bounds.X, bounds.Y));
            return new Rect(point.X, point.Y, bounds.Width, bounds.Height);
        }

        private bool IsPinned(StoryViewModel story)
        {
            return _pinnedStoryIds.Contains(story.Id);
        }

        private int GetTotalCount()
        {
            return Math.Max(_items.TotalCount, _items.Count);
        }

        // A profile can hold thousands of stories, too many for a segment each: the pinned ones
        // are one group, the rest one per local day.
        private long GetSegmentGroup(StoryViewModel story)
        {
            if (IsPinned(story))
            {
                return -1;
            }

            var date = Converters.Formatter.ToLocalTime(story.Date);
            return date.Year * 10000L + date.Month * 100L + date.Day;
        }

        #endregion
    }
}
