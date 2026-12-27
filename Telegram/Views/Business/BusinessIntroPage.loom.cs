//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

#nullable enable

using Loom;
using System;
using System.Threading.Tasks;
using Telegram.Controls.Drawers;
using Telegram.Services;
using Telegram.Td.Api;
using Telegram.ViewModels.Drawers;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;

namespace Telegram.Views.Business
{
    public sealed partial class BusinessIntroPage : LoomBusinessPage
    {
        public BusinessIntroPage()
            : base(Strings.BusinessIntro, hasHero: false)
        {
            Loaded += OnLoaded;
        }

        protected override LoomView CreateView(ISession session) => session.Resolve<BusinessIntroView>();

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            (DataContext as BusinessIntroView)?.Edit();
        }
    }

    [LoomPage("BusinessIntroPage.loom")]
    public sealed partial class BusinessIntroView : LoomBusinessView, IHandle
    {
        private InputBusinessStartPage? _cached;
        private bool _isRead;
        private string _heading = string.Empty;
        private string _message = string.Empty;
        private Sticker? _chosen;
        private Sticker? _random;
        private bool _isNotDefault;
        private int _headingShakes;
        private int _messageShakes;

        private Flyout? _flyout;
        private StickerDrawer? _drawer;

        public BusinessIntroView(IClientService clientService, ISettingsService settingsService, IEventAggregator aggregator)
            : base(clientService, settingsService, aggregator, string.Empty, Strings.BusinessIntroUnsavedChanges)
        {
        }

        public override void Subscribe()
        {
            Aggregator.Subscribe<UpdateGreetingSticker>(this, Handle);
        }

        private void Handle(UpdateGreetingSticker update)
        {
            BeginOnUIThread(() =>
            {
                _random = update.Sticker;
                Show(nameof(Sticker));
            });
        }

        private string Heading
        {
            get => _heading;
            set
            {
                if (_heading != value)
                {
                    _heading = value;
                    OnChanged();
                }
            }
        }

        private int HeadingLimit => (int)ClientService.Options.BusinessStartPageTitleLengthMax;

        private int HeadingShakes => _headingShakes;

        private string Message
        {
            get => _message;
            set
            {
                if (_message != value)
                {
                    _message = value;
                    OnChanged();
                }
            }
        }

        private int MessageLimit => (int)ClientService.Options.BusinessStartPageMessageLengthMax;

        private int MessageShakes => _messageShakes;

        // The file of the sticker in the preview: the chosen one, or a random greeting.
        private int Sticker => (_chosen ?? _random)?.StickerValue.Id ?? 0;

        private string StickerEmoji => _chosen?.Emoji ?? string.Empty;

        private bool IsStickerChosen => _chosen != null;

        private bool IsNotDefault => _isNotDefault;

        protected override Sticker? GetSticker(long fileId)
        {
            if (_chosen?.StickerValue.Id == fileId)
            {
                return _chosen;
            }

            return _random?.StickerValue.Id == fileId ? _random : null;
        }

        // An answer can come after the page was left. A closed page reads every value again if it is opened.
        private void Show(string property)
        {
            if (IsOpen)
            {
                RaisePropertyChanged(property);
            }
        }

        protected override Task LoadAsync(UserFullInfo? fullInfo)
        {
            var startPage = fullInfo?.BusinessInfo?.StartPage;

            _isRead = fullInfo != null;
            _cached = startPage.ToInput();
            SetStartPage(startPage?.Title ?? string.Empty, startPage?.Message ?? string.Empty, startPage?.Sticker);
            return Task.CompletedTask;
        }

        private void Reset()
        {
            SetStartPage(string.Empty, string.Empty, null);
        }

        private void SetStartPage(string heading, string message, Sticker? sticker)
        {
            _heading = heading;
            _message = message;
            Show(nameof(Heading));
            Show(nameof(Message));
            SetSticker(sticker);
        }

        private void SetSticker(Sticker? sticker)
        {
            _chosen = sticker;

            if (sticker == null)
            {
                _random = ClientService.NextGreetingSticker();
            }

            Show(nameof(Sticker));
            Show(nameof(StickerEmoji));
            Show(nameof(IsStickerChosen));
            OnChanged();
        }

        private void OnChanged()
        {
            _isNotDefault = GetSettings() != null;
            Show(nameof(IsNotDefault));
            ShowDone();
        }

        #region Sticker

        private void ChooseSticker()
        {
            if (_flyout != null || Presenter is not LoomPresenter presenter || !Bounds("sticker"u8, out var bounds))
            {
                return;
            }

            // Made for each use, since a drawer that was let go can't be shown again.
            _drawer = new StickerDrawer
            {
                DataContext = StickerDrawerViewModel.Create(Session),
                Width = 300,
                Height = 360
            };

            _drawer.ItemClick += OnStickerClick;
            _drawer.Activate(null);

            var style = new Style(typeof(FlyoutPresenter));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));

            _flyout = new Flyout
            {
                Content = _drawer,
                FlyoutPresenterStyle = style
            };

            _flyout.Closed += OnFlyoutClosed;

            try
            {
                // Transient, so the field being written in keeps the keyboard.
                _flyout.ShowAt(presenter.Element, new FlyoutShowOptions
                {
                    Position = new Windows.Foundation.Point((float)(bounds.X + bounds.Width), (float)(bounds.Y + bounds.Height)),
                    ExclusionRect = new Rect((float)bounds.X, (float)bounds.Y, (float)bounds.Width, (float)bounds.Height),
                    Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
                    ShowMode = FlyoutShowMode.Transient
                });
            }
            catch
            {
                CloseDrawer();
            }
        }

        private void OnStickerClick(object? sender, StickerDrawerItemClickEventArgs e)
        {
            _flyout?.Hide();
            SetSticker(e.Sticker);
        }

        private void OnFlyoutClosed(object? sender, object e)
        {
            CloseDrawer();
        }

        private void CloseDrawer()
        {
            if (_flyout != null)
            {
                _flyout.Closed -= OnFlyoutClosed;
                _flyout = null;
            }

            // The drawer's view model stays subscribed until the drawer lets it go.
            if (_drawer != null)
            {
                _drawer.ItemClick -= OnStickerClick;
                _drawer.Deactivate();
                _drawer.DataContext = null;
                _drawer = null;
            }
        }

        protected override void OnClosing()
        {
            _flyout?.Hide();
            CloseDrawer();
            base.OnClosing();
        }

        #endregion

        // Without the saved settings, a save would replace what the page never showed.
        protected override bool IsModified => _isRead && !_cached.AreTheSame(GetSettings());

        // The fields stop at their limits, but what was saved under a higher one is shown whole.
        protected override bool Validate()
        {
            if (IsTooLong(_heading, HeadingLimit))
            {
                _headingShakes++;
                Show(nameof(HeadingShakes));
                return false;
            }
            else if (IsTooLong(_message, MessageLimit))
            {
                _messageShakes++;
                Show(nameof(MessageShakes));
                return false;
            }

            return true;
        }

        // In code points, as the fields count.
        private static bool IsTooLong(string text, int limit)
        {
            var length = 0;

            foreach (var character in text)
            {
                if (!char.IsLowSurrogate(character))
                {
                    length++;
                }
            }

            return limit > 0 && length > limit;
        }

        protected override Function Save() => new SetBusinessStartPage(GetSettings());

        private InputBusinessStartPage? GetSettings()
        {
            if (_heading.Length == 0 && _message.Length == 0 && _chosen == null)
            {
                return null;
            }

            return new InputBusinessStartPage(_heading, _message, _chosen != null ? new InputFileId(_chosen.StickerValue.Id) : null);
        }
    }
}
