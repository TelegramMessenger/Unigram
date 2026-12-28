//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Telegram.Common;
using Telegram.Controls;
using Telegram.Services;
using Telegram.Td.Api;
using Windows.UI.Xaml.Controls;

namespace Telegram.Views.Popups
{
    public sealed partial class TextRecognitionDownloadPopup : ModalPopup
    {
        private long _fileToken;
        private bool _determinate;

        public TextRecognitionDownloadPopup(IClientService clientService, IEventAggregator aggregator, File file)
        {
            InitializeComponent();

            aggregator.Subscribe<UpdateTextRecognition>(this, Handle);

            UpdateManager.Subscribe(this, clientService, file, ref _fileToken, UpdateFile);
            UpdateFile(file);
        }

        private void Handle(UpdateTextRecognition update)
        {
            this.BeginOnUIThread(() => Hide(ModalPopupResult.Primary));
        }

        private void UpdateFile(File file)
        {
            // Once: every write replaces the boxed value under the control's own bindings, which
            // can read the freed one.
            if (!_determinate)
            {
                _determinate = true;
                Status.IsIndeterminate = false;
            }

            Status.Value = (double)file.Local.DownloadedSize / file.Size;
        }
    }
}
