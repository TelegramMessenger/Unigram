//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Navigation;
using Telegram.Services;
using Telegram.Td.Api;

namespace Telegram.ViewModels.Supergroups
{
    public abstract class SupergroupViewModelBase : ViewModelBase
    {
        public SupergroupViewModelBase(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator)
        {
        }

        protected async Task<Chat> UpgradeAsync(Chat oldChat)
        {
            var response = await ClientService.SendAsync(new UpgradeBasicGroupChatToSupergroupChat(oldChat.Id));
            if (response is Chat newChat && newChat.Type is ChatTypeSupergroup supergroup)
            {
                NavigationService.ReplaceChatInBackStack(oldChat.Id, newChat.Id);
                await ClientService.SendAsync(new GetSupergroupFullInfo(supergroup.SupergroupId));

                return newChat;
            }

            return oldChat;
        }
    }
}
