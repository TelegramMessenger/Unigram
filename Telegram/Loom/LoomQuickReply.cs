//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using Telegram.Common;
using Telegram.Controls;
using Telegram.Controls.Cells;
using Telegram.Services;
using Telegram.Td.Api;

namespace Telegram.Views
{
    // What QuickReplyPreview shows of a quick reply, for the page's Write to copy into the row of its type
    // `QuickReply { user: int, name: string, brief: string, thumbnail: int, more: string }`.
    public struct LoomQuickReply
    {
        // The account's own.
        public long User;

        public string Name;

        // The text alone: a custom emoji is its fallback character.
        public string Brief;

        // The key of its given picture, always negative, and 0 for none. It changes with the picture, so the new one is
        // drawn without a refresh.
        public long Thumbnail;

        // Empty for a single message.
        public string More;

        // A template is sent under the account's name, and any other quick reply is found by its own.
        public static LoomQuickReply Of(IClientService clientService, QuickReplyShortcut replies, bool template)
        {
            var reply = new LoomQuickReply
            {
                User = clientService.Options.MyId,
                Name = string.Empty,
                Brief = string.Empty,
                More = replies.MessageCount > 1
                    ? Locale.Declension(Strings.R.BusinessRepliesMore, replies.MessageCount - 1)
                    : string.Empty
            };

            if (!template)
            {
                reply.Name = "/" + replies.Name;
            }
            else if (clientService.TryGetUser(clientService.Options.MyId, out User user))
            {
                reply.Name = user.FullName();
            }

            if (replies.FirstMessage != null)
            {
                reply.Brief = ChatCell.UpdateBriefLabel(replies.FirstMessage.Content, true, false, out MinithumbnailId thumbnail).ReplaceSpoilers().Text;

                if (thumbnail != null)
                {
                    reply.Thumbnail = -(((long)replies.Id << 32) | (uint)thumbnail.Id);
                }
            }

            return reply;
        }

        // For the page's GetGivenPicture, with a key that is Thumbnail.
        public static ProfilePictureSource? GetPicture(IClientService clientService, long key)
        {
            var replies = clientService.GetQuickReplyShortcut((int)(-key >> 32));
            if (replies?.FirstMessage == null)
            {
                return null;
            }

            ChatCell.UpdateBriefLabel(replies.FirstMessage.Content, true, false, out MinithumbnailId thumbnail);

            return thumbnail != null ? new LoomThumbnailSource(thumbnail) : null;
        }
    }
}
