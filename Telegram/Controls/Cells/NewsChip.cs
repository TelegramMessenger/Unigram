//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System;
using System.Numerics;
using Telegram.Services;
using Telegram.Streams;
using Telegram.Td.Api;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;

namespace Telegram.Controls.Cells
{
    /// <summary>
    /// Something to pick in News, such as an interest or a folder. Picking it fills the chip from
    /// where it was pressed.
    /// </summary>
    public partial class NewsChip : ToggleButton
    {
        // Radius of a fill that covers the chip whatever its size, for a state set without motion.
        private const float Covered = 1000;

        private readonly IClientService _clientService;

        private readonly string _title;
        private readonly string _emoji;
        private readonly long _customEmojiId;

        private TextBlock _checkedLabel;

        private CompositionEllipseGeometry _fillGeometry;
        private CompositionEllipseGeometry _labelGeometry;

        // Where the press that toggles the chip went down; a keyboard toggle fills from the middle.
        private Vector2 _pressed;
        private bool _hasPressed;

        public NewsChip(IClientService clientService, NewsfeedInterestCategory category)
            : this(category.Id, category.Title)
        {
            _clientService = clientService;
            _emoji = category.Emoji;
            _customEmojiId = category.CustomEmojiId;
        }

        public NewsChip(int id, string title)
        {
            DefaultStyleKey = typeof(NewsChip);

            Id = id;
            _title = title;

            AutomationProperties.SetName(this, title);
        }

        public int Id { get; }

        protected override void OnApplyTemplate()
        {
            var fill = GetTemplateChild("Fill") as UIElement;
            var label = GetTemplateChild("Label") as TextBlock;
            var emojiLabel = GetTemplateChild("EmojiLabel") as TextBlock;
            var emojiIcon = GetTemplateChild("EmojiIcon") as CustomEmojiIcon;

            _checkedLabel = GetTemplateChild("CheckedLabel") as TextBlock;

            var emoji = false;

            if (_customEmojiId != 0)
            {
                emojiIcon.Source = new CustomEmojiFileSource(_clientService, _customEmojiId);
                emojiIcon.Visibility = Visibility.Visible;
                emoji = true;
            }
            else if (!string.IsNullOrEmpty(_emoji))
            {
                emojiLabel.Text = _emoji;
                emojiLabel.Visibility = Visibility.Visible;
                emoji = true;
            }

            // The checked label is a copy over the plain one, revealed with the fill.
            var margin = new Thickness(emoji ? 36 : 12, 0, 12, 0);

            label.Text = _title;
            label.Margin = margin;

            _checkedLabel.Text = _title;
            _checkedLabel.Margin = margin;

            var radius = new Vector2(IsChecked == true ? Covered : 0);

            var visual = ElementComposition.GetElementVisual(fill);
            var compositor = visual.Compositor;

            _fillGeometry = compositor.CreateEllipseGeometry();
            _fillGeometry.Radius = radius;
            visual.Clip = compositor.CreateGeometricClip(_fillGeometry);

            _labelGeometry = compositor.CreateEllipseGeometry();
            _labelGeometry.Radius = radius;
            ElementComposition.GetElementVisual(_checkedLabel).Clip = compositor.CreateGeometricClip(_labelGeometry);

            base.OnApplyTemplate();
        }

        // The view model decides: a click asks it, and its owner sets the state it answers with.
        protected override void OnToggle()
        {
        }

        protected override void OnPointerPressed(PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(this).Position;

            _pressed = new Vector2((float)point.X, (float)point.Y);
            _hasPressed = true;

            base.OnPointerPressed(e);
        }

        public void SetChecked(bool value, bool animated)
        {
            if (IsChecked == value)
            {
                return;
            }

            IsChecked = value;

            // Before the template, OnApplyTemplate takes the state from IsChecked.
            if (_fillGeometry == null)
            {
                return;
            }

            var size = ActualSize;
            var center = _hasPressed ? _pressed : size / 2;

            _hasPressed = false;

            if (!animated || size.X == 0)
            {
                _fillGeometry.StopAnimation("Radius");
                _labelGeometry.StopAnimation("Radius");

                _fillGeometry.Radius = new Vector2(value ? Covered : 0);
                _labelGeometry.Radius = new Vector2(value ? Covered : 0);
                return;
            }

            var dx = MathF.Max(center.X, size.X - center.X);
            var dy = MathF.Max(center.Y, size.Y - center.Y);
            var radius = new Vector2(MathF.Sqrt(dx * dx + dy * dy));

            // The label's clip is in its own space, which starts at its offset in the chip.
            var offset = _checkedLabel.ActualOffset;

            _fillGeometry.Center = center;
            _labelGeometry.Center = center - new Vector2(offset.X, offset.Y);

            var animation = _fillGeometry.Compositor.CreateVector2KeyFrameAnimation();
            animation.InsertKeyFrame(0, value ? Vector2.Zero : radius);
            animation.InsertKeyFrame(1, value ? radius : Vector2.Zero);
            animation.Duration = Constants.FastAnimation;

            _fillGeometry.StartAnimation("Radius", animation);
            _labelGeometry.StartAnimation("Radius", animation);
        }
    }
}
