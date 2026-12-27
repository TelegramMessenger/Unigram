//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using System.Collections.Generic;
using System.Linq;
using Telegram.Collections;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Media;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Folders;
using Telegram.Views.Popups;
using Windows.Foundation;
using Windows.UI.Xaml.Controls;

namespace Telegram.Views.Business
{
    // A business feature that works in some chats alone: all private ones except a list, or only a list, each shown by
    // the page with RecipientList. The page writes the rows, since their type is its own.
    public abstract class LoomBusinessRecipientsView : LoomBusinessView
    {
        private readonly RangeObservableCollection<ChatFolderElement> _included = new();
        private readonly RangeObservableCollection<ChatFolderElement> _excluded = new();
        private bool _isInclude;

        protected LoomBusinessRecipientsView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, string info, string unsavedChanges)
            : base(clientService, settingsService, aggregator, info, unsavedChanges)
        {
        }

        // Whether chats can be excluded from the selected ones too, which makes both lists one choice.
        protected virtual bool ExcludesFromSelected => false;

        protected bool IsInclude => _isInclude;

        protected RangeObservableCollection<ChatFolderElement> IncludedChats => _included;

        protected RangeObservableCollection<ChatFolderElement> ExcludedChats => _excluded;

        protected LoomPeer PeerOf(ChatFolderElement element) => element switch
        {
            FolderChat chat => LoomPeer.Of(ClientService, new MessageSenderChat(chat.ChatId)),
            FolderFlag flag => new LoomPeer { Name = NameOf(flag.Flag) },
            _ => default
        };

        // The flags are counted from 0, so they are kept away from the ids of chats.
        protected static long KeyOf(ChatFolderElement element) => element switch
        {
            FolderChat chat => chat.ChatId,
            FolderFlag flag => long.MinValue + (int)flag.Flag,
            _ => 0
        };

        // The key of a flag's given picture.
        protected static long FlagOf(ChatFolderElement element) => element is FolderFlag flag ? (int)flag.Flag : 0;

        private static string NameOf(ChatListFolderFlags flag) => flag switch
        {
            ChatListFolderFlags.IncludeContacts => Strings.FilterContacts,
            ChatListFolderFlags.IncludeNonContacts => Strings.FilterNonContacts,
            ChatListFolderFlags.ExistingChats => Strings.FilterExistingChats,
            ChatListFolderFlags.NewChats => Strings.FilterNewChats,
            _ => string.Empty
        };

        protected override ProfilePictureSource? GetGivenPicture(long key)
        {
            return ProfilePictureSourceText.GetGlyph(MainPage.GetFolderIcon((ChatListFolderFlags)key), key);
        }

        protected void SelectRecipients(bool include)
        {
            if (_isInclude != include)
            {
                _isInclude = include;

                if (ExcludesFromSelected)
                {
                    _included.Clear();
                    _excluded.Clear();
                }

                RaisePropertyChanged(nameof(IsInclude));
                ShowDone();
            }
        }

        protected async void AddRecipients(bool included)
        {
            var chats = included ? _included : _excluded;

            var result = await ChooseChatsPopup.AddExecute(NavigationService, included, included || !_isInclude, true, chats.ToList());
            if (result != null)
            {
                chats.ReplaceWith(result);

                if (ExcludesFromSelected)
                {
                    RemoveChats(included ? _excluded : _included, result);
                }

                ShowDone();
            }
        }

        // A chat is in one of the two lists at most.
        private static void RemoveChats(RangeObservableCollection<ChatFolderElement> chats, IList<ChatFolderElement> others)
        {
            foreach (var chat in others.OfType<FolderChat>())
            {
                chats.Remove(chat);
            }
        }

        protected void MenuPicked(bool included, long key, double x, double y)
        {
            var element = (included ? _included : _excluded).FirstOrDefault(z => KeyOf(z) == key);
            if (element == null)
            {
                return;
            }

            var flyout = new MenuFlyout();
            flyout.CreateFlyoutItem(included ? RemoveIncluded : RemoveExcluded, element, Strings.StickersRemove, Icons.Delete);
            flyout.ShowAt(Presenter!.Element, new Point((float)x, (float)y));
        }

        private void RemoveIncluded(ChatFolderElement element)
        {
            _included.Remove(element);
            ShowDone();
        }

        private void RemoveExcluded(ChatFolderElement element)
        {
            _excluded.Remove(element);
            ShowDone();
        }

        protected void ReadRecipients(BusinessRecipients? recipients)
        {
            var target = new List<ChatFolderElement>();
            var excluded = new List<ChatFolderElement>();

            if (recipients != null)
            {
                if (recipients.SelectExistingChats) target.Add(new FolderFlag(ChatListFolderFlags.ExistingChats));
                if (recipients.SelectNewChats) target.Add(new FolderFlag(ChatListFolderFlags.NewChats));
                if (recipients.SelectContacts) target.Add(new FolderFlag(ChatListFolderFlags.IncludeContacts));
                if (recipients.SelectNonContacts) target.Add(new FolderFlag(ChatListFolderFlags.IncludeNonContacts));

                target.AddRange(recipients.ChatIds.Select(x => new FolderChat(x)));
                excluded.AddRange(recipients.ExcludedChatIds.Select(x => new FolderChat(x)));
            }

            _isInclude = recipients?.ExcludeSelected is false;

            // When all chats but the selected are chosen, TDLib gives the excluded ones back as the selected.
            _included.ReplaceWith(_isInclude ? target : new List<ChatFolderElement>());
            _excluded.ReplaceWith(_isInclude ? excluded : target.Union(excluded).ToList());

            RaisePropertyChanged(nameof(IsInclude));
        }

        protected BusinessRecipients GetRecipients()
        {
            var target = _isInclude ? _included : _excluded;
            var flags = target.OfType<FolderFlag>().Select(x => x.Flag).ToList();

            return new BusinessRecipients
            {
                ExcludeSelected = !_isInclude,
                SelectContacts = flags.Contains(ChatListFolderFlags.IncludeContacts),
                SelectNonContacts = flags.Contains(ChatListFolderFlags.IncludeNonContacts),
                SelectExistingChats = flags.Contains(ChatListFolderFlags.ExistingChats),
                SelectNewChats = flags.Contains(ChatListFolderFlags.NewChats),
                ChatIds = ChatIdsOf(target),
                ExcludedChatIds = _isInclude && ExcludesFromSelected ? ChatIdsOf(_excluded) : new MutableVector<long>()
            };
        }

        private static MutableVector<long> ChatIdsOf(IEnumerable<ChatFolderElement> elements)
        {
            var chatIds = new MutableVector<long>();

            foreach (var chat in elements.OfType<FolderChat>())
            {
                chatIds.Add(chat.ChatId);
            }

            return chatIds;
        }
    }
}
