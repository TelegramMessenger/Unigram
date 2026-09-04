//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Collections.Generic;
using System.Linq;
using Telegram.Common.Chats;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Xaml.Automation.Peers;

namespace Telegram.ViewModels
{
    /// <summary>
    /// Reports to screen readers what happens in the open chat.
    /// </summary>
    public class ChatEventReporter
    {
        // Someone who stops typing, recording or the like isn't reported again if they go on within
        // this time.
        private const int RepeatMilliseconds = 30_000;

        private readonly DialogViewModel _viewModel;

        // What each sender was last reported doing, and since when they have paused.
        private readonly Dictionary<MessageSender, (string Text, ulong? PausedSince)> _reportedActions = new(new MessageSenderEqualityComparer());

        public ChatEventReporter(DialogViewModel viewModel)
        {
            _viewModel = viewModel;
        }

        private bool CanReport => _viewModel.Delegate?.CanReportChatEvents is true;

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
    }
}
