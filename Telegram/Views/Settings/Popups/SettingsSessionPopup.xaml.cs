//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Collections.Generic;
using System.Threading.Tasks;
using Telegram.Common;
using Telegram.Controls;
using Telegram.Converters;
using Telegram.Streams;
using Telegram.Td.Api;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Media;

namespace Telegram.Views.Settings.Popups
{
    public sealed partial class SettingsSessionPopup : ModalPopup
    {
        public SettingsSessionPopup(Session session)
        {
            InitializeComponent();

            var icon = IconForSession(session);

            IconBackground.Background = new SolidColorBrush(icon.Background);

            if (icon.Animation != null)
            {
                Icon.Source = new LocalFileSource($"ms-appx:///Assets/Animations/Device{icon.Animation}.json")
                {
                    ColorReplacements = new Dictionary<int, int> { { 0x000000, icon.Background.ToValue() } }
                };
            }
            else
            {

            }

            Title.Text = session.DeviceModel;
            Subtitle.Text = session.IsCurrent
                ? Strings.Online
                : Formatter.DateAt(session.LastActiveDate);

            Application.Content = string.Format("{0} {1}", session.ApplicationName, session.ApplicationVersion);

            static void Update(SettingsButton button, string value)
            {
                if (string.IsNullOrEmpty(value))
                {
                    button.Visibility = Visibility.Collapsed;
                }
                else
                {
                    button.Content = value;
                }
            }

            Update(Location, session.Location);
            Update(Address, session.IpAddress);

            AcceptCalls.IsChecked = session.CanAcceptCalls;

            AcceptSecretChats.IsChecked = session.CanAcceptSecretChats;
            AcceptSecretChatsPanel.Visibility = session.ApiId == 2040 || session.ApiId == 2496
                ? Visibility.Collapsed
                : Visibility.Visible;

            PrimaryButtonText = session.IsCurrent
                ? string.Empty
                : Strings.Terminate;
        }

        public bool CanAcceptCalls => AcceptCalls.IsChecked == true;

        public bool CanAcceptSecretChats => AcceptSecretChats.IsChecked == true;

        private async void OnOpened(ModalPopup sender, ModalPopupOpenedEventArgs args)
        {
            await Task.Delay(500);
            Icon.Play();
        }

        private void AcceptCallsPanel_Click(object sender, RoutedEventArgs e)
        {
            AcceptCalls.IsChecked = AcceptCalls.IsChecked != true;
        }

        private void AcceptSecretChatsPanel_Click(object sender, RoutedEventArgs e)
        {
            AcceptSecretChats.IsChecked = AcceptSecretChats.IsChecked != true;
        }

        public static (string Glyph, Color Background, string Animation) IconForSession(Session session)
        {
            return session.DeviceType switch
            {
                SessionDeviceTypeXbox => ("", Color.FromArgb(0xff, 0x35, 0xc7, 0x59), null),
                SessionDeviceTypeChrome => ("\uE96D", Color.FromArgb(0xFF, 0x35, 0xC7, 0x59), "Chrome"),
                SessionDeviceTypeBrave => ("", Color.FromArgb(0xFF, 0xFF, 0x95, 0x00), null),
                SessionDeviceTypeVivaldi => ("", Color.FromArgb(0xFF, 0xFF, 0x3C, 0x30), null),
                SessionDeviceTypeSafari => ("\uE974", Color.FromArgb(0xFF, 0x00, 0x79, 0xFF), "Safari"),
                SessionDeviceTypeApple => ("\uE974", Color.FromArgb(0xFF, 0x00, 0x79, 0xFF), "Safari"),
                SessionDeviceTypeFirefox => ("\uE96F", Color.FromArgb(0xFF, 0xFF, 0x95, 0x00), "Firefox"),
                SessionDeviceTypeOpera => ("", Color.FromArgb(0xFF, 0xFF, 0x3C, 0x30), null),
                SessionDeviceTypeAndroid => ("\uE96C", Color.FromArgb(0xFF, 0x35, 0xC7, 0x59), "Android"),
                SessionDeviceTypeIphone => ("\uE971", Color.FromArgb(0xFF, 0x00, 0x79, 0xFF), "Iphone"),
                SessionDeviceTypeIpad => ("\uE970", Color.FromArgb(0xFF, 0x00, 0x79, 0xFF), "Ipad"),
                SessionDeviceTypeMac => ("\uE973", Color.FromArgb(0xFF, 0x00, 0x79, 0xFF), "Mac"),
                SessionDeviceTypeUbuntu => ("\uE976", Color.FromArgb(0xFF, 0xFF, 0x95, 0x00), "Ubuntu"),
                SessionDeviceTypeLinux => ("\uE972", Color.FromArgb(0xFF, 0x8E, 0x8E, 0x93), "Linux"),
                SessionDeviceTypeWindows => ("\uE977", Color.FromArgb(0xFF, 0x00, 0x79, 0xFF), "Windows"),
                SessionDeviceTypeEdge => ("\uE96E", Color.FromArgb(0xFF, 0x00, 0x79, 0xFF), "Edge"),
                _ => ("", Color.FromArgb(0xFF, 0x8E, 0x8E, 0x93), null)
            };
        }
    }
}
