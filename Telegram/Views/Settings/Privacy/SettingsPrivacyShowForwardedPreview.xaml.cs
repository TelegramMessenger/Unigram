//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Numerics;
using Telegram.Common;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels;
using Telegram.ViewModels.Settings;
using Windows.Foundation.Metadata;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Telegram.Views.Settings.Privacy
{
    // A forwarded message of the user's own over the chat background, with what others see of the link
    // to the account for the choice made.
    public sealed partial class SettingsPrivacyShowForwardedPreview : UserControl
    {
        private readonly ThemeShadow _shadow;

        private IClientService _clientService;
        private ISettingsService _settingsService;
        private IEventAggregator _aggregator;

        public SettingsPrivacyShowForwardedPreview()
        {
            InitializeComponent();

            if (ApiInformation.IsPropertyPresent("Windows.UI.Xaml.UIElement", "Shadow"))
            {
                _shadow = new ThemeShadow();
                ToolTip.Shadow = _shadow;
                ToolTip.Translation += new Vector3(0, 0, 32);

                _shadow.Receivers.Add(MessagePreview);
            }
        }

        public void Update(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator, PrivacyValue value)
        {
            _clientService = clientService;
            _settingsService = settingsService;
            _aggregator = aggregator;

            BackgroundControl?.Update(clientService, aggregator);
            UpdateValue(value);
        }

        public void UpdateValue(PrivacyValue value)
        {
            ToolTip.Content = value switch
            {
                PrivacyValue.AllowAll => Strings.PrivacyForwardsEverybody,
                PrivacyValue.AllowContacts => Strings.PrivacyForwardsContacts,
                _ => Strings.PrivacyForwardsNobody
            };

            var user = _clientService.GetUser(_clientService.Options.MyId);
            if (user != null && _clientService.TryGetChat(user.Id, out Chat chat))
            {
                MessageOrigin origin = value == PrivacyValue.DisallowAll
                    ? new MessageOriginHiddenUser(user.FullName())
                    : new MessageOriginUser(user.Id);

                var forwardInfo = new MessageForwardInfo(origin, 0, null, string.Empty);
                var content = new MessageText(Strings.PrivacyForwardsMessageLine.AsFormattedText(), null, null);

                var message = new Message(0, new MessageSenderUser(user.Id), null, 0, null, null, false, false, false, false, false, false, false, false, false, false, DateTime.Now.ToUnixTimeSeconds(), 0, forwardInfo, null, null, Array.Empty<UnreadReaction>(), null, null, null, null, null, 0, 0, 0, null, 0, 0, string.Empty, 0, string.Empty, 0, 0, null, string.Empty, content, null, null);

                var delegato = new ChatMessageDelegate(_clientService, _settingsService, chat);
                var viewModel = new MessageViewModel(_clientService, delegato, chat, null, null, message, true);

                MessagePreview.UpdateMessage(viewModel);
            }
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (BackgroundControl == null && _clientService != null)
            {
                FindName(nameof(BackgroundControl));
                BackgroundControl.Update(_clientService, _aggregator);

                _shadow?.Receivers.Add(BackgroundControl);
            }
        }
    }
}
