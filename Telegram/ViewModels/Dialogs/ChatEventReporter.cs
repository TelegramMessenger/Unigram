//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using System.Linq;
using Telegram.Common;
using Telegram.Common.Chats;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation.Peers;

namespace Telegram.ViewModels
{
    /// <summary>
    /// Reports to screen readers what happens in the open chat. A new message or a deletion is
    /// reported at once, and whatever follows within two seconds together.
    /// </summary>
    public class ChatEventReporter
    {
        // Someone who stops typing, recording or the like isn't reported again if they go on within
        // this time, nor is a message that is edited again without changing what is reported of it.
        private const int RepeatMilliseconds = 30_000;

        // An expired message can be deleted a little ahead of the deadline known here.
        private const int ExpiryToleranceSeconds = 5;

        private readonly DialogViewModel _viewModel;

        private readonly List<MessageViewModel> _added = new();
        private readonly List<MessageViewModel> _deleted = new();
        private readonly List<MessageViewModel> _edited = new();
        private readonly List<(MessageViewModel Message, UnreadReaction Reaction)> _reactions = new();

        // The added messages that have waited for their text once already.
        private List<MessageViewModel> _late = new();

        // What each sender was last reported doing, and since when they have paused.
        private readonly Dictionary<MessageSender, (string Text, ulong? PausedSince)> _reportedActions = new(new MessageSenderEqualityComparer());

        // What was last reported of each edited message, and when it was last edited.
        private readonly Dictionary<MessageKey, (string Summary, ulong Time)> _reportedEdits = new();

        private DispatcherTimer _timer;

        public ChatEventReporter(DialogViewModel viewModel)
        {
            _viewModel = viewModel;
        }

        private bool CanReport => _viewModel.Delegate?.CanReportChatEvents is true;

        public void MessageAdded(MessageViewModel message)
        {
            // While the view is scrolled back, a new message isn't listed.
            if (!CanReport || message.SendingState is not null || _viewModel.IsNewestSliceLoaded is not true)
                return;

            // An album arrives message by message: wait for the last of them, but for one album only.
            if (message.MediaAlbumId != 0 && _added.All(x => x.MediaAlbumId == 0 || x.MediaAlbumId == message.MediaAlbumId))
                _timer?.Stop();

            _added.Add(message);
            Schedule(message.MediaAlbumId == 0 && !IsLoading(message));
        }

        public void MessagesDeleted(UpdateDeleteMessages update, bool local)
        {
            if (update.IsPermanent && !local && CanReport)
                foreach (long messageId in update.MessageIds)
                {
                    MessageViewModel message = GetMessage(update.ChatId, messageId);
                    if (message is { SendingState: null } && !_added.Contains(message) && !IsExpired(message))
                        _deleted.Add(message);
                }

            _added.RemoveAll(IsDeleted);
            _edited.RemoveAll(IsDeleted);
            _reactions.RemoveAll(x => IsDeleted(x.Message));

            if (_deleted.Count > 0)
                Schedule(true);

            bool IsDeleted(MessageViewModel message)
            {
                return message.ChatId == update.ChatId && update.MessageIds.Contains(message.Id);
            }
        }

        public void ContentChanging(MessageViewModel message, MessageContent content, bool local)
        {
            // Media that expired or was paid for changes without having been edited. So does a message
            // that TDLib has only now learned to read, or that showed content meant for this user alone.
            if (local || !CanReport || message.SendingState is not null
                || message.Content is MessageUnsupported || message.EphemeralContent is not null
                || content is MessageExpiredPhoto or MessageExpiredVideo or MessageExpiredVideoNote or MessageExpiredVoiceNote or MessagePaidMedia)
                return;

            // The copies that replies quote change too, and can have missed earlier edits.
            if (message == GetMessage(message.ChatId, message.Id) && !_added.Contains(message) && !_edited.Contains(message)
                && GetText(message.Content) != GetText(content))
            {
                _edited.Add(message);
                Schedule(false);
            }
        }

        public void ReactionsChanged(MessageViewModel message, Vector<UnreadReaction> reactions)
        {
            if (!CanReport || _added.Contains(message))
                return;

            foreach (UnreadReaction reaction in reactions)
                if (!reaction.SenderId.IsUser(_viewModel.ClientService.Options.MyId)
                    && !message.UnreadReactions.Any(x => x.SenderId.AreTheSame(reaction.SenderId) && x.Type.AreTheSame(reaction.Type)))
                {
                    _reactions.Add((message, reaction));
                    Schedule(false);
                }
        }

        public void ActionsChanged(IDictionary<MessageSender, ChatAction> actions)
        {
            if (actions is null)
                return;

            Dictionary<MessageSender, ChatAction> others = actions.Where(
                x => !x.Key.IsUser(_viewModel.ClientService.Options.MyId)
                    && !x.Key.AreTheSame(_viewModel.Chat.MessageSenderId)
            ).ToDictionary(x => x.Key, x => x.Value, _reportedActions.Comparer);

            foreach (MessageSender sender in _reportedActions.Keys.ToList())
            {
                (string text, ulong? pausedSince) = _reportedActions[sender];
                if (Logger.TickCount - pausedSince > RepeatMilliseconds)
                    _reportedActions.Remove(sender);
                else if (!others.ContainsKey(sender))
                    _reportedActions[sender] = (text, pausedSince ?? Logger.TickCount);
            }

            if (!CanReport)
            {
                // These senders can't be reported now, so forget them. Then they are reported the next
                // time they start typing, even if they only stopped for a moment.
                foreach (MessageSender sender in others.Keys)
                    _reportedActions.Remove(sender);

                return;
            }

            // Leaves only those who weren't doing the same before.
            foreach (MessageSender sender in others.Keys.ToList())
            {
                string text = GetTypingString(new Dictionary<MessageSender, ChatAction> { [sender] = others[sender] });
                if (_reportedActions.TryGetValue(sender, out (string Text, ulong? PausedSince) last) && last.Text == text)
                    others.Remove(sender);

                _reportedActions[sender] = (text, null);
            }

            string action = GetTypingString(others);
            if (action.Length > 0)
                _viewModel.Delegate.ReportChatEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.CurrentThenMostRecent, action, "ChatEventTyping");
        }

        // Without a chat type, whoever is acting is named in private chats too.
        private string GetTypingString(IDictionary<MessageSender, ChatAction> actions)
        {
            return InputChatActionManager.GetTypingString(null, actions, _viewModel.ClientService, out _);
        }

        private void Schedule(bool now)
        {
            if (_timer is null)
            {
                _timer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(2)
                };

                _timer.Tick += OnTick;
            }

            if (!_timer.IsEnabled)
            {
                if (now)
                    Flush();

                _timer.Start();
            }
        }

        private void OnTick(object sender, object e)
        {
            _timer.Stop();

            // The text of the latest messages may not be there yet: they wait for the next tick, but
            // only once. An album has waited since its last message, and can't be split.
            int ready = 1 + _added.FindLastIndex(x => x.MediaAlbumId != 0 || !IsLoading(x) || _late.Contains(x));
            _late = _added.GetRange(ready, _added.Count - ready);

            _added.RemoveRange(ready, _late.Count);
            Flush();

            if (_late.Count > 0)
            {
                _added.AddRange(_late);
                _timer.Start();
            }
        }

        // A translation, or the message that a service message quotes, arrives after the message.
        private static bool IsLoading(MessageViewModel message)
        {
            return message.TranslatedText is MessageTranslateResultPending
                || (message.Content.IsService() && message.ReplyToState is MessageReplyToState.Loading);
        }

        private void Flush()
        {
            try
            {
                if (CanReport)
                    ReportPending();
            }
            finally
            {
                // In any case, or one message that fails would keep all later ones from being reported.
                _added.Clear();
                _deleted.Clear();
                _edited.Clear();
                _reactions.Clear();
            }
        }

        private void ReportPending()
        {
            if (_added.Count > 0)
            {
                int count = _added.Select(GetListed).Distinct().Count();
                string latest = Automation.GetReportSummary(GetListed(_added[^1]), count > 1 ? 200 : int.MaxValue);

                Report(AutomationNotificationKind.ItemAdded, WithLatest(Strings.R.NewMessages, count, latest), "ChatEventMessagesAdded");

                foreach (MessageViewModel message in _added)
                    _reportedActions.Remove(message.SenderId);
            }

            if (_deleted.Count > 0)
            {
                string summary = Automation.GetReportSummary(_deleted[0], 100);
                string text = _deleted.Count == 1 && summary.Length > 0
                    ? string.Format(Strings.AccReportMessageDeleted, summary)
                    : Locale.Declension(Strings.R.AccReportMessagesDeleted, _deleted.Count);

                Report(AutomationNotificationKind.ItemRemoved, text, "ChatEventMessagesDeleted");
            }

            foreach (MessageKey key in _reportedEdits.Where(x => Logger.TickCount - x.Value.Time > RepeatMilliseconds).Select(x => x.Key).ToList())
                _reportedEdits.Remove(key);

            _edited.RemoveAll(IsRepeatedEdit);
            if (_edited.Count > 0)
            {
                string summary = _reportedEdits[_edited[0].Key].Summary;
                string text = _edited.Count == 1 && summary.Length > 0
                    ? string.Format(Strings.AccReportMessageEdited, summary)
                    : Locale.Declension(Strings.R.AccReportMessagesEdited, _edited.Count);

                Report(AutomationNotificationKind.Other, text, "ChatEventMessagesEdited");
            }

            if (_reactions.Count > 0)
            {
                (MessageViewModel message, UnreadReaction reaction) = _reactions[^1];
                string emoji = reaction.Type is ReactionTypeEmoji type ? type.Emoji : Strings.AccDescrCustomEmoji2;
                string reacted = string.Format(Strings.AccDescrReactedWith, _viewModel.ClientService.GetTitle(reaction.SenderId), emoji);
                string latest = $"{reacted}: {Automation.GetReportSummary(message, 100, withName: false)}";

                Report(AutomationNotificationKind.Other, WithLatest(Strings.R.ReactionsCount, _reactions.Count, latest), "ChatEventReactions");
            }
        }

        // A bot that streams its answer edits one message again and again, and once that is longer than
        // what is reported of it, every report would be the same. Remembers this edit for the next one.
        private bool IsRepeatedEdit(MessageViewModel message)
        {
            string summary = Automation.GetReportSummary(GetListed(message), 200);
            bool repeated = _reportedEdits.TryGetValue(message.Key, out (string Summary, ulong Time) last) && last.Summary == summary;

            _reportedEdits[message.Key] = (summary, Logger.TickCount);
            return repeated;
        }

        private void Report(AutomationNotificationKind kind, string text, string activityId)
        {
            _viewModel.Delegate.ReportChatEvent(kind, AutomationNotificationProcessing.All, text, activityId);
        }

        // Some service messages have no text. In that case, only the number of
        // new messages is reported.
        private static string WithLatest(string key, int count, string latest)
        {
            string text = Locale.Declension(key, count);
            return latest.Length == 0 ? text : count > 1 ? string.Format(Strings.AccReportLatest, text, latest) : latest;
        }

        private MessageViewModel GetMessage(long chatId, long messageId)
        {
            if (_viewModel.Items.TryGetValue(_viewModel.GetKey(chatId, messageId), out MessageViewModel message) && message.Content is MessageAlbum album)
                album.Messages.TryGetValue(messageId, out message);

            return message;
        }

        // An album is listed, and reported, as one message.
        private MessageViewModel GetListed(MessageViewModel message)
        {
            return _viewModel.Items.TryGetValue(message.Key, out MessageViewModel listed) ? listed : message;
        }

        private string GetText(MessageContent content)
        {
            string summary = Automation.GetSummary(_viewModel.ClientService, new Message { Content = content });
            string omitted = content switch
            {
                MessageChecklist checklist => string.Join("\n", checklist.List.Tasks.Select(x => x.Text.Text)),
                MessageRichMessage richMessage => PageBlockHelper.GetFormattedText(richMessage.Message).Text,
                MessageWidget widget => widget.Caption.Text,
                _ => null
            };

            return summary + omitted;
        }

        // TDLib deletes expired messages like any other. A self-destruct timer starts when the message
        // is read, so it can't run out sooner than its length after the message was sent.
        private bool IsExpired(MessageViewModel message)
        {
            return message.AutoDeleteIn is > 0 and < ExpiryToleranceSeconds
                || (_viewModel.Chat.Type is ChatTypeSecret
                    && message.SelfDestructType is MessageSelfDestructTypeTimer timer
                    && _viewModel.ClientService.UnixTime + ExpiryToleranceSeconds > message.Date + timer.SelfDestructTime);
        }
    }
}
