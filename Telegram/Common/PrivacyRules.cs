//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Collections.Generic;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Settings;

namespace Telegram.Common
{
    // A privacy setting's rules as Privacy and Security summarises them and a rule page edits them.
    public sealed class PrivacyRules
    {
        public PrivacyValue Value { get; set; }

        // What Privacy and Security shows beside the setting.
        public string Badge { get; private set; } = string.Empty;

        public UserPrivacySettingRuleAllowUsers AllowedUsers { get; set; }

        public UserPrivacySettingRuleAllowChatMembers AllowedChatMembers { get; set; }

        public bool AllowedPremium { get; set; }

        public bool AllowedBots { get; set; }

        public UserPrivacySettingRuleRestrictUsers RestrictedUsers { get; set; }

        public UserPrivacySettingRuleRestrictChatMembers RestrictedChatMembers { get; set; }

        public bool RestrictedBots { get; set; }

        public static PrivacyRules Read(IClientService clientService, UserPrivacySettingRules rules)
        {
            PrivacyValue? primary = null;
            var badge = string.Empty;

            var restricted = 0;
            var restrictedBots = false;
            var allowed = 0;
            var allowedPremium = false;
            var allowedBots = false;
            UserPrivacySettingRuleAllowUsers allowedUsers = null;
            UserPrivacySettingRuleAllowChatMembers allowedChatMembers = null;
            UserPrivacySettingRuleRestrictUsers restrictedUsers = null;
            UserPrivacySettingRuleRestrictChatMembers restrictedChatMembers = null;
            foreach (var current in rules.Rules)
            {
                if (current is UserPrivacySettingRuleAllowAll && primary == null)
                {
                    primary = PrivacyValue.AllowAll;
                    badge = Strings.LastSeenEverybody;
                }
                else if (current is UserPrivacySettingRuleAllowContacts && primary == null)
                {
                    primary = PrivacyValue.AllowContacts;
                    badge = Strings.LastSeenContacts;
                }
                else if (current is UserPrivacySettingRuleRestrictAll && primary == null)
                {
                    primary = PrivacyValue.DisallowAll;
                    badge = Strings.LastSeenNobody;
                }
                else if (current is UserPrivacySettingRuleRestrictUsers disallowUsers)
                {
                    restrictedUsers = disallowUsers;
                    restricted += disallowUsers.UserIds.Count;
                }
                else if (current is UserPrivacySettingRuleAllowUsers allowUsers)
                {
                    allowedUsers = allowUsers;
                    allowed += allowUsers.UserIds.Count;
                }
                else if (current is UserPrivacySettingRuleAllowPremiumUsers)
                {
                    allowedPremium = true;
                }
                else if (current is UserPrivacySettingRuleAllowBots)
                {
                    allowedBots = true;
                }
                else if (current is UserPrivacySettingRuleRestrictBots)
                {
                    restrictedBots = true;
                }
                else if (current is UserPrivacySettingRuleRestrictChatMembers restrictChatMembers)
                {
                    restrictedChatMembers = restrictChatMembers;
                    restricted += MemberCount(clientService, restrictChatMembers.ChatIds);
                }
                else if (current is UserPrivacySettingRuleAllowChatMembers allowChatMembers)
                {
                    allowedChatMembers = allowChatMembers;
                    allowed += MemberCount(clientService, allowChatMembers.ChatIds);
                }
            }

            if (primary == null)
            {
                primary = PrivacyValue.DisallowAll;
                badge = allowedPremium
                    ? Strings.LastSeenNobodyPremium
                    : allowedBots
                    ? Strings.PrivacyValueBots
                    : Strings.LastSeenNobody;
            }
            else if (primary == PrivacyValue.AllowContacts && allowedPremium)
            {
                badge = Strings.LastSeenContactsPremium;
            }
            else if (primary == PrivacyValue.AllowContacts && allowedBots)
            {
                badge = Strings.PrivacyContactsAndBotUsers;
            }
            else if (primary == PrivacyValue.DisallowAll && allowedPremium)
            {
                badge = Strings.LastSeenNobodyPremium;
            }
            else if (primary == PrivacyValue.DisallowAll && allowedBots)
            {
                badge = Strings.PrivacyValueBots;
            }
            else if (primary == PrivacyValue.AllowAll && restrictedBots)
            {
                badge = Strings.PrivacyValueEveryoneExceptBots;
            }

            var list = new List<string>();
            if (restricted > 0)
            {
                list.Add("-" + restricted);
            }
            if (allowed > 0)
            {
                list.Add("+" + allowed);
            }

            if (list.Count > 0)
            {
                badge = string.Format("{0} ({1})", badge, string.Join(", ", list));
            }

            return new PrivacyRules
            {
                Value = primary.Value,
                Badge = badge,
                AllowedUsers = allowedUsers ?? new UserPrivacySettingRuleAllowUsers(Array.Empty<long>()),
                AllowedChatMembers = allowedChatMembers ?? new UserPrivacySettingRuleAllowChatMembers(Array.Empty<long>()),
                AllowedPremium = allowedPremium,
                AllowedBots = allowedBots,
                RestrictedUsers = restrictedUsers ?? new UserPrivacySettingRuleRestrictUsers(Array.Empty<long>()),
                RestrictedChatMembers = restrictedChatMembers ?? new UserPrivacySettingRuleRestrictChatMembers(Array.Empty<long>()),
                RestrictedBots = restrictedBots
            };
        }

        public string AllowedBadge(IClientService clientService)
        {
            return ExceptionBadge(clientService, AllowedUsers.UserIds, AllowedChatMembers.ChatIds, AllowedPremium, AllowedBots);
        }

        public string RestrictedBadge(IClientService clientService)
        {
            return ExceptionBadge(clientService, RestrictedUsers.UserIds, RestrictedChatMembers.ChatIds, false, RestrictedBots);
        }

        // The premium and bot rules are kept only where the setting's page offers them, and only with the choice they qualify.
        public UserPrivacySettingRules Write(UserPrivacySetting setting)
        {
            var rules = new MutableVector<UserPrivacySettingRule>();

            if (AllowedPremium && setting is UserPrivacySettingAllowChatInvites && Value != PrivacyValue.AllowAll)
            {
                rules.Add(new UserPrivacySettingRuleAllowPremiumUsers());
            }
            else if (AllowedBots && setting is UserPrivacySettingAutosaveGifts && Value == PrivacyValue.DisallowAll)
            {
                rules.Add(new UserPrivacySettingRuleAllowBots());
            }
            else if (RestrictedBots && setting is UserPrivacySettingAutosaveGifts && Value == PrivacyValue.AllowAll)
            {
                rules.Add(new UserPrivacySettingRuleRestrictBots());
            }

            if (AllowedUsers != null && AllowedUsers.UserIds.Count > 0 && Value != PrivacyValue.AllowAll)
            {
                rules.Add(AllowedUsers);
            }
            if (AllowedChatMembers != null && AllowedChatMembers.ChatIds.Count > 0 && Value != PrivacyValue.AllowAll)
            {
                rules.Add(AllowedChatMembers);
            }

            if (RestrictedUsers != null && RestrictedUsers.UserIds.Count > 0 && Value != PrivacyValue.DisallowAll)
            {
                rules.Add(RestrictedUsers);
            }
            if (RestrictedChatMembers != null && RestrictedChatMembers.ChatIds.Count > 0 && Value != PrivacyValue.DisallowAll)
            {
                rules.Add(RestrictedChatMembers);
            }

            switch (Value)
            {
                case PrivacyValue.AllowAll:
                    rules.Add(new UserPrivacySettingRuleAllowAll());
                    break;
                case PrivacyValue.AllowContacts:
                    rules.Add(new UserPrivacySettingRuleAllowContacts());
                    break;
                case PrivacyValue.DisallowAll:
                    if (rules.Empty())
                    {
                        rules.Add(new UserPrivacySettingRuleRestrictAll());
                    }
                    break;
            }

            return new UserPrivacySettingRules(rules);
        }

        // New chats have settings of their own rather than rules, and a badge of their own.
        public static string NewChatBadge(NewChatPrivacySettings settings)
        {
            return settings.IncomingPaidMessageStarCount > 0
                ? Strings.ContactsAndFee
                : settings.AllowNewChatsFromUnknownUsers
                ? Strings.LastSeenEverybody
                : Strings.ContactsAndPremium;
        }

        private static string ExceptionBadge(IClientService clientService, Vector<long> userIds, Vector<long> chatIds, bool premium, bool bots)
        {
            var count = userIds.Count + MemberCount(clientService, chatIds);

            if (premium)
            {
                return count > 0 ? string.Format(Strings.PrivacyPremiumAnd, Locale.Declension(Strings.R.Users, count)) : Strings.PrivacyPremium;
            }
            else if (bots)
            {
                return count > 0 ? string.Format(Strings.PrivacyValueBotsAnd, Locale.Declension(Strings.R.Users, count)) : Strings.PrivacyValueBots;
            }

            return count > 0 ? Locale.Declension(Strings.R.Users, count) : Strings.EmpryUsersPlaceholder;
        }

        private static int MemberCount(IClientService clientService, Vector<long> chatIds)
        {
            var count = 0;

            foreach (var chatId in chatIds)
            {
                var chat = clientService.GetChat(chatId);
                if (chat == null)
                {
                    continue;
                }

                if (clientService.TryGetBasicGroup(chat, out BasicGroup basicGroup))
                {
                    count += basicGroup.MemberCount;
                }
                else if (clientService.TryGetSupergroup(chat, out Supergroup supergroup))
                {
                    count += supergroup.MemberCount;
                }
            }

            return count;
        }
    }
}
