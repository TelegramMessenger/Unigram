//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.Graphics.DirectX;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Telegram.Charts;
using Telegram.Common;
using Telegram.Navigation;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using Windows.UI.Composition;
using Windows.UI.Text;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Hosting;

namespace Telegram.Controls
{
    // The storage and network donut as one visual: the ring, the percentage on each sector, the
    // spinner, the empty state and the icons drifting out through the ring. The size in the middle
    // is its host's.
    //
    // Nothing here runs per frame. A change animates two scalars, Loading and Complete, and the ring
    // is expressions over those, so it keeps moving while the thread is blocked. The stroke cap and
    // the gradient can be neither animated nor expressed: a timer swaps them once a transition ends.
    public sealed partial class StorageRing
    {
        public const float Diameter = 172;
        public const float Height = 200;

        // Wide enough for a selected sector, plus two pixels so that the ShapeVisual doesn't clip
        // the outer edge.
        private const float Box = Diameter + SelectGrow * 2 + 4;
        private const float ThicknessLoaded = 38;
        private const float ThicknessLoading = 10;

        // The gap between sectors, in degrees, for a ring with nothing to draw separators in. A gap
        // in degrees flares, from 1.7px at the inner edge to 3.0px at the outer, so with a known
        // background the sectors abut and lines of one width are drawn over them.
        private const float WedgeSeparator = 2;
        private const float SeparatorWidth = 2.5f;
        private const float GlyphSize = 15;
        private const int SectorCount = 11;
        private const int ParticleCount = 52;

        private const string GlyphFontFamily = "ms-appx:///Assets/Fonts/Telegram.ttf#Telegram";
        private const float GlyphFontSize = 28;

        private const float LabelWidth = 48;
        private const float LabelHeight = 20;

        // A composition ellipse geometry trims from twelve o'clock, clockwise; the sectors' angles
        // run from three.
        private const float TrimZero = 90;

        private const double LoadingDuration = 750;
        private const double CompleteDuration = 650;
        private const double AngleDuration = 650;
        private const double TextDuration = 150;
        private const double SelectDuration = 200;

        // A selected sector grows outwards only. On a stroke that is half of it on the radius and
        // all of it on the width.
        private const float SelectGrow = 9;

        // How far past the rim a pointer still counts as being in the ring.
        private const float HitSlop = 14;

        private static readonly Color[] DefaultColors =
        {
            Color.FromArgb(0xFF, 0x58, 0xA8, 0xED), // lightblue
            Color.FromArgb(0xFF, 0x32, 0x7F, 0xE5), // blue
            Color.FromArgb(0xFF, 0x61, 0xC7, 0x52), // green
            Color.FromArgb(0xFF, 0x9F, 0x79, 0xE8), // purple
            Color.FromArgb(0xFF, 0x8F, 0xCF, 0x39), // lightgreen
            Color.FromArgb(0xFF, 0xE0, 0x53, 0x56), // red
            Color.FromArgb(0xFF, 0xE3, 0xB7, 0x27), // orange
            Color.FromArgb(0xFF, 0x40, 0xD0, 0xCA), // cyan
            Color.FromArgb(0xFF, 0x9F, 0x79, 0xE8), // purple
            Color.FromArgb(0xFF, 0xDE, 0xBA, 0x08), // golden
            Color.FromArgb(0xFF, 0xDE, 0xBA, 0x08), // golden
        };

        private static readonly Color CompleteColor = Color.FromArgb(0xFF, 0x55, 0xC6, 0x63);

        // The indeterminate spinner, as a pair of angles over a period. It is a sum of four eased
        // terms over a linear ramp, with no closed form, so it is sampled into key frames rather
        // than expressed.
        private static class CircularProgress
        {
            public const float Period = 5400;

            // One turn of the period is nine seconds of wall clock.
            public const float Rate = .6f;

            private static readonly CubicBezierInterpolator _fastOutSlowIn = new(.4, 0, .2, 1);

            public static void GetSegments(float t, out float from, out float to)
            {
                from = Math.Max(0, 1520 * t / Period - 20);
                to = 1520 * t / Period;

                for (int i = 0; i < 4; i++)
                {
                    to += Ease((t - i * 1350) / 667f) * 250;
                    from += Ease((t - (667 + i * 1350)) / 667f) * 250;
                }
            }

            // CubicBezierInterpolator doesn't clamp its input, and solving for x diverges well
            // outside [0, 1].
            private static float Ease(float t)
            {
                return t <= 0 ? 0 : t >= 1 ? 1 : _fastOutSlowIn.getInterpolation(t);
            }
        }

        // A text drawn in white into a surface of its own.
        private sealed class TextSurface
        {
            public readonly Vector2 Size;
            public readonly CompositionSurfaceBrush Brush;

            public CompositionDrawingSurface Surface;
            public string Text;
            public bool IsDrawn;

            public TextSurface(Compositor compositor, Vector2 size)
            {
                Size = size;
                Brush = compositor.CreateSurfaceBrush();
                Brush.Stretch = CompositionStretch.Fill;
            }
        }

        private sealed class Sector
        {
            public CompositionEllipseGeometry Geometry;
            public CompositionSpriteShape Shape;
            public CompositionRadialGradientBrush Gradient;
            public CompositionColorBrush Solid;
            public CompositionColorGradientStop Stop0;
            public CompositionColorGradientStop Stop1;

            // Settled: where the sector lands once there is data. Blend: that crossfaded with its
            // share of the spinner's window, which is what everything else reads.
            public CompositionPropertySet Settled;
            public CompositionPropertySet Blend;

            // The sector's place on the ring, in degrees, for hit testing.
            public float From;
            public float To;

            public CompositionLineGeometry Line;
            public CompositionSpriteShape Separator;

            public TextSurface Label;
            public SpriteVisual LabelVisual;
        }

        private readonly Compositor _compositor;
        private readonly DispatcherQueue _dispatcher;
        private readonly CompositionPropertySet _state;
        private readonly CompositionPropertySet _chart;

        // The spinner's window, as its minimum and maximum angle. While loading every sector takes a
        // fixed share of it, so this is the only thing the sampled animation drives.
        private readonly CompositionPropertySet _window;

        private readonly CompositionEasingFunction _linear;
        private readonly CompositionEasingFunction _easeOutQuint;
        private readonly CompositionEasingFunction _easeOut;

        private readonly CanvasTextFormat _labelFormat;
        private readonly CanvasTextFormat _glyphFormat;
        private readonly Dictionary<string, TextSurface> _glyphs = new();

        private readonly ContainerVisual _root;
        private readonly ShapeVisual _trackVisual;
        private readonly ShapeVisual _shapeVisual;
        private readonly ShapeVisual _separatorVisual;
        private readonly ShapeVisual _completeVisual;
        private readonly ContainerVisual _particleRoot;
        private readonly ContainerVisual _labelRoot;

        private readonly CompositionColorBrush _separatorBrush;
        private readonly CompositionColorBrush _trackBrush;

        private readonly CompositionEllipseGeometry _trackEllipse;
        private readonly CompositionEllipseGeometry _completeEllipse;

        private readonly Sector[] _sectors = new Sector[SectorCount];
        private readonly StorageChartParticles _particles;

        private readonly DispatcherTimer _morphTimer = new DispatcherTimer();
        private bool _roundPending;

        private CompositionGraphicsDevice _device;
        private bool _running;

        private bool _loading = true;
        private bool _complete;
        private bool _spinning;
        private ScalarKeyFrameAnimation _spinFrom;
        private ScalarKeyFrameAnimation _spinTo;
        private bool _even;
        private int _tiled = -1;
        private int _selected = -1;

        private IList<StorageChartItem> _items;

        private Vector2 _size;
        private Vector2 _center;
        private float _scale;
        private bool _mirrored;

        public StorageRing()
        {
            _compositor = BootStrapper.Current.Compositor;
            _dispatcher = DispatcherQueue.GetForCurrentThread();

            _linear = _compositor.CreateLinearEasingFunction();
            _easeOutQuint = _compositor.CreateCubicBezierEasingFunction(new Vector2(.23f, 1), new Vector2(.32f, 1));
            _easeOut = _compositor.CreateCubicBezierEasingFunction(new Vector2(0, 0), new Vector2(.58f, 1));

            _state = _compositor.CreatePropertySet();
            _state.InsertScalar("Loading", 1);
            _state.InsertScalar("Complete", 0);
            _state.InsertScalar("Particles", 1);

            _chart = _compositor.CreatePropertySet();
            _chart.InsertScalar("Diameter", Diameter);
            _chart.InsertScalar("Thickness", ThicknessLoading);
            _chart.InsertScalar("Separator", 0);
            _chart.StartAnimation("Thickness", StateExpression(ThicknessExpression));

            _window = _compositor.CreatePropertySet();
            _window.InsertScalar("From", 0);
            _window.InsertScalar("To", 0);

            _labelFormat = new CanvasTextFormat
            {
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                WordWrapping = CanvasWordWrapping.NoWrap,
                HorizontalAlignment = CanvasHorizontalAlignment.Center,
                VerticalAlignment = CanvasVerticalAlignment.Top
            };

            _glyphFormat = CanvasFonts.CreateTextFormat(GlyphFontFamily);
            _glyphFormat.FontSize = GlyphFontSize;
            _glyphFormat.WordWrapping = CanvasWordWrapping.NoWrap;

            _root = _compositor.CreateContainerVisual();
            _trackVisual = _compositor.CreateShapeVisual();
            _shapeVisual = _compositor.CreateShapeVisual();
            _separatorVisual = _compositor.CreateShapeVisual();
            _completeVisual = _compositor.CreateShapeVisual();
            _particleRoot = _compositor.CreateContainerVisual();
            _labelRoot = _compositor.CreateContainerVisual();

            _root.Children.InsertAtTop(_trackVisual);
            _root.Children.InsertAtTop(_shapeVisual);
            _root.Children.InsertAtTop(_separatorVisual);
            _root.Children.InsertAtTop(_completeVisual);
            _root.Children.InsertAtTop(_particleRoot);
            _root.Children.InsertAtTop(_labelRoot);

            _separatorBrush = _compositor.CreateColorBrush(Colors.Black);

            // Off while loading, where the sectors have no real boundaries, and in the complete
            // state, where there are no sectors.
            _separatorVisual.StartAnimation("Opacity", Expression(
                "C.Separator * (1 - S.Loading) * (1 - S.Complete)"));

            _trackVisual.StartAnimation("Opacity", Expression("S.Loading"));

            // The sectors stay where they are when there turns out to be nothing, and fade as a
            // whole: unwinding every trim at the same time reads as the chart falling apart.
            _shapeVisual.StartAnimation("Opacity", Expression("1 - S.Complete"));
            _completeVisual.StartAnimation("Opacity", Expression("S.Complete"));

            // Only on screen while the ring is thin, so a fixed circle that fades rather than one
            // more geometry generated again on every frame of a transition. So is the complete ring.
            _trackEllipse = _compositor.CreateEllipseGeometry();
            _trackEllipse.Radius = new Vector2((Diameter - ThicknessLoading) / 2);

            var track = _compositor.CreateSpriteShape(_trackEllipse);
            track.StrokeBrush = _trackBrush = _compositor.CreateColorBrush();
            track.StrokeThickness = ThicknessLoading;
            _trackVisual.Shapes.Add(track);

            for (int i = 0; i < SectorCount; i++)
            {
                _sectors[i] = CreateSector(DefaultColors[i]);

                _shapeVisual.Shapes.Add(_sectors[i].Shape);
                _separatorVisual.Shapes.Add(_sectors[i].Separator);
                _labelRoot.Children.InsertAtTop(_sectors[i].LabelVisual);
            }

            for (int i = 0; i < SectorCount; i++)
            {
                BindSector(_sectors[i]);
            }

            Tile(SectorCount);

            _completeEllipse = _compositor.CreateEllipseGeometry();
            _completeEllipse.Radius = new Vector2((Diameter - ThicknessLoading) / 2);

            var complete = _compositor.CreateSpriteShape(_completeEllipse);
            complete.StrokeBrush = _compositor.CreateColorBrush(CompleteColor);
            complete.StrokeThickness = ThicknessLoading;
            _completeVisual.Shapes.Add(complete);
            _completeVisual.Shapes.Add(CreateCheck(complete.StrokeBrush));

            _particles = new StorageChartParticles(_compositor, _particleRoot, _state)
            {
                Count = ParticleCount
            };

            _morphTimer.Tick += OnMorphTick;

            Morph(false);
        }

        public Visual Visual => _root;

        /// <summary>
        /// The scalars <c>Loading</c> and <c>Complete</c>, for what a host shows or hides with the ring.
        /// </summary>
        public CompositionPropertySet State => _state;

        public IList<StorageChartItem> Items => _items;

        /// <summary>
        /// The bytes of the visible items the ring has sectors for.
        /// </summary>
        public long Total { get; private set; }

        #region Expressions

        // As strings, because a float written into an expression under a comma decimal locale comes
        // out as "4,5" and the parser will not have it.
        private const string Grow = "9";
        private const string Half = "4.5";
        private const string SelectText = "0.15";

        private const string RadiusExpression =
            "Vector2((C.Diameter - C.Thickness) / 2 + T.Selected * " + Half + ", " +
            "(C.Diameter - C.Thickness) / 2 + T.Selected * " + Half + ")";

        private const string StrokeExpression = "C.Thickness + T.Selected * " + Grow;

        private const string ThicknessExpression = "Lerp(38, 10, Max(S.Loading, S.Complete))";

        // C is the chart's metrics, S its state and - where a sector supplies them - T where it
        // settles and B where it is.
        private ExpressionAnimation Expression(string expression)
        {
            var animation = StateExpression(expression);
            animation.SetReferenceParameter("C", _chart);

            return animation;
        }

        // Without C, for the property of _chart that is itself an expression: a reference to the set
        // an animation is applied to is a cycle.
        private ExpressionAnimation StateExpression(string expression)
        {
            var animation = _compositor.CreateExpressionAnimation(expression);
            animation.SetReferenceParameter("S", _state);

            return animation;
        }

        // The share of the spinner's window each sector holds while loading. Sectors without an item
        // get none, or they would sweep across the ring at full width on their way to its end.
        private void Tile(int count)
        {
            if (_tiled == count)
            {
                return;
            }

            _tiled = count;

            for (int i = 0; i < SectorCount; i++)
            {
                BindBlend(
                    _sectors[i],
                    i < count ? (float)i / count : 1,
                    i < count ? (float)(i + 1) / count : 1);
            }
        }

        // Interpolating a sector's centre and half-width is interpolating its two boundaries, so the
        // ring stays whole at every frame in between as long as both ends of the blend are whole.
        // That is why the sectors share out the spinner's window rather than each spin on its own.
        private void BindBlend(Sector sector, float w0, float w1)
        {
            // The spinner's angles are unbounded, so the settled target is lifted by the turns the
            // window has taken. Otherwise the ring unwinds backwards through every lap it has done.
            var center = _compositor.CreateExpressionAnimation(
                "Lerp(T.Center + Floor(M.To / 360) * 360, M.From + W * (M.To - M.From), S.Loading)");

            var size = _compositor.CreateExpressionAnimation(
                "Lerp(T.Size, W * (M.To - M.From), S.Loading)");

            center.SetScalarParameter("W", (w0 + w1) / 2);
            size.SetScalarParameter("W", (w1 - w0) / 2);

            foreach (var animation in new[] { center, size })
            {
                animation.SetReferenceParameter("M", _window);
                animation.SetReferenceParameter("T", sector.Settled);
                animation.SetReferenceParameter("S", _state);
            }

            sector.Blend.StartAnimation("Center", center);
            sector.Blend.StartAnimation("Size", size);
        }

        private void BindSector(Sector sector)
        {
            sector.Geometry.StartAnimation("Radius", SectorExpression(sector, RadiusExpression));
            sector.Geometry.StartAnimation("TrimEnd", SectorExpression(sector, "Min(B.Size * 2 / 360, 1)"));

            // The shape is rotated rather than the trim offset: a trim that runs past the geometry's
            // origin is drawn as two arcs with a hairline of background between them.
            sector.Shape.StartAnimation("RotationAngleInDegrees",
                SectorExpression(sector, "B.Center - B.Size + " + TrimZero));

            sector.Shape.StartAnimation("StrokeThickness", SectorExpression(sector, StrokeExpression));

            // Halfway between the ring's two edges, of which only the outer one moves on selection.
            sector.LabelVisual.StartAnimation("Offset", SectorExpression(sector,
                "Vector3(" +
                "Cos(B.Center * 0.017453292) * ((C.Diameter - C.Thickness) / 2 + T.Selected * " + Half + "), " +
                "Sin(B.Center * 0.017453292) * ((C.Diameter - C.Thickness) / 2 + T.Selected * " + Half + "), 0)"));

            // Angle zero is three o'clock and the line is drawn along +X, so there is no correction.
            sector.Separator.StartAnimation("RotationAngleInDegrees", SectorExpression(sector, "B.Center - B.Size"));
            sector.Separator.StartAnimation("StrokeThickness", SectorExpression(sector,
                "B.Size > 0.0001 ? " + SeparatorWidth.ToString(CultureInfo.InvariantCulture) + " : 0"));

            sector.LabelVisual.StartAnimation("Opacity", SectorExpression(sector, "T.TextAlpha * (1 - S.Loading) * (1 - S.Complete)"));
            sector.LabelVisual.StartAnimation("Scale", SectorExpression(sector,
                "Vector3(T.TextScale * (1 + T.Selected * " + SelectText + "), " +
                "T.TextScale * (1 + T.Selected * " + SelectText + "), 1)"));
        }

        private ExpressionAnimation SectorExpression(Sector sector, string expression)
        {
            var animation = Expression(expression);
            animation.SetReferenceParameter("B", sector.Blend);
            animation.SetReferenceParameter("T", sector.Settled);

            return animation;
        }

        #endregion

        #region Construction

        private Sector CreateSector(Color color)
        {
            var sector = new Sector();

            sector.Stop0 = _compositor.CreateColorGradientStop(.3f, BlendOver(color, Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)));
            sector.Stop1 = _compositor.CreateColorGradientStop(1f, BlendOver(color, Color.FromArgb(0x03, 0x00, 0x00, 0x00)));

            sector.Gradient = _compositor.CreateRadialGradientBrush();
            sector.Gradient.MappingMode = CompositionMappingMode.Absolute;
            sector.Gradient.EllipseRadius = new Vector2(Diameter / 2);
            sector.Gradient.ColorStops.Add(sector.Stop0);
            sector.Gradient.ColorStops.Add(sector.Stop1);

            sector.Solid = _compositor.CreateColorBrush(color);

            sector.Settled = _compositor.CreatePropertySet();
            sector.Settled.InsertScalar("Center", 0);
            sector.Settled.InsertScalar("Size", 0);
            sector.Settled.InsertScalar("TextAlpha", 0);
            sector.Settled.InsertScalar("TextScale", 1);
            sector.Settled.InsertScalar("Selected", 0);

            sector.Blend = _compositor.CreatePropertySet();
            sector.Blend.InsertScalar("Center", 0);
            sector.Blend.InsertScalar("Size", 0);

            sector.Geometry = _compositor.CreateEllipseGeometry();
            sector.Geometry.TrimStart = 0;
            sector.Geometry.TrimEnd = 0;

            sector.Shape = _compositor.CreateSpriteShape(sector.Geometry);
            sector.Shape.StrokeBrush = sector.Gradient;

            // A composition ellipse is four bezier segments, and the default mitre limit of 1 bevels
            // the joins between them, which shows as a faceted edge on a stroke this wide.
            sector.Shape.StrokeLineJoin = CompositionStrokeLineJoin.Round;
            sector.Shape.StrokeMiterLimit = 10;

            // The shape carries the rotation, so the line itself never changes.
            sector.Line = _compositor.CreateLineGeometry();

            sector.Separator = _compositor.CreateSpriteShape(sector.Line);
            sector.Separator.StrokeBrush = _separatorBrush;
            sector.Separator.StrokeThickness = SeparatorWidth;

            sector.Label = new TextSurface(_compositor, new Vector2(LabelWidth, LabelHeight));

            sector.LabelVisual = _compositor.CreateSpriteVisual();
            sector.LabelVisual.Size = sector.Label.Size;
            sector.LabelVisual.CenterPoint = new Vector3(LabelWidth / 2, LabelHeight / 2, 0);
            sector.LabelVisual.Brush = sector.Label.Brush;

            return sector;
        }

        private CompositionSpriteShape CreateCheck(CompositionBrush brush)
        {
            // Rooted with using: the Win2D projection has no KeepAlive, so a geometry whose only
            // reference is a temporary can be finalized while CompositionPath is reading it.
            using var builder = new CanvasPathBuilder(ElementComposition.GetSharedDevice());
            builder.BeginFigure(Diameter * .348f, Diameter * .538f);
            builder.AddLine(Diameter * .447f, Diameter * .636f);
            builder.AddLine(Diameter * .678f, Diameter * .402f);
            builder.EndFigure(CanvasFigureLoop.Open);

            using var geometry = CanvasGeometry.CreatePath(builder);

            var shape = _compositor.CreateSpriteShape(_compositor.CreatePathGeometry(new CompositionPath(geometry)));
            shape.StrokeBrush = brush;
            shape.StrokeThickness = 10;
            shape.StrokeStartCap = CompositionStrokeCap.Round;
            shape.StrokeEndCap = CompositionStrokeCap.Round;
            shape.StrokeLineJoin = CompositionStrokeLineJoin.Round;
            shape.Offset = new Vector2((Box - Diameter) / 2);

            return shape;
        }

        private static Color BlendOver(Color bottom, Color top)
        {
            var a = top.A / 255f;

            return Color.FromArgb(
                bottom.A,
                (byte)(bottom.R * (1 - a) + top.R * a),
                (byte)(bottom.G * (1 - a) + top.G * a),
                (byte)(bottom.B * (1 - a) + top.B * a));
        }

        #endregion

        #region Lifetime

        /// <summary>
        /// Starts what moves by itself, and draws the texts. Off screen a ring has to be stopped:
        /// its spinner and icons are endless, and run whether they are seen or not.
        /// </summary>
        public void Start()
        {
            if (_running)
            {
                return;
            }

            _running = true;

            _device ??= Direct2D.Current.Device;
            _device.RenderingDeviceReplaced += OnRenderingDeviceReplaced;

            DrawLabels();

            if (_loading)
            {
                StartSpin();
            }

            // A transition that is still running builds them when it ends.
            if (!_morphTimer.IsEnabled)
            {
                Particles();
            }
        }

        public void Stop()
        {
            if (!_running)
            {
                return;
            }

            _running = false;
            _device.RenderingDeviceReplaced -= OnRenderingDeviceReplaced;

            StopSpin();

            if (_morphTimer.IsEnabled)
            {
                Morph(false);
            }
            else
            {
                Particles();
            }

            // From here on nobody hears of a device that takes the drawings with it.
            InvalidateTexts();
        }

        #endregion

        #region Text

        // Raised by the compositor, off the window's thread, once it has thrown away whatever the
        // surfaces held.
        private void OnRenderingDeviceReplaced(CompositionGraphicsDevice sender, RenderingDeviceReplacedEventArgs args)
        {
            _dispatcher.TryEnqueue(Redraw);
        }

        private void Redraw()
        {
            InvalidateTexts();
            DrawLabels();

            foreach (var glyph in _glyphs.Values)
            {
                Draw(glyph, _glyphFormat);
            }
        }

        private void InvalidateTexts()
        {
            foreach (var sector in _sectors)
            {
                sector.Label.IsDrawn = false;
            }

            foreach (var glyph in _glyphs.Values)
            {
                glyph.IsDrawn = false;
            }
        }

        private void DrawLabels()
        {
            foreach (var sector in _sectors)
            {
                Draw(sector.Label, _labelFormat);
            }
        }

        private void SetLabel(Sector sector, int percent)
        {
            var text = percent.ToString() + "%";

            if (sector.Label.Text == text)
            {
                return;
            }

            sector.Label.Text = text;
            sector.Label.IsDrawn = false;

            Draw(sector.Label, _labelFormat);
        }

        private TextSurface GetGlyph(string text)
        {
            if (!_glyphs.TryGetValue(text, out TextSurface glyph))
            {
                using var layout = new CanvasTextLayout(ElementComposition.GetSharedDevice(), text, _glyphFormat, 0, 0);
                var bounds = layout.LayoutBounds;

                glyph = new TextSurface(_compositor, new Vector2((float)bounds.Width, (float)bounds.Height))
                {
                    Text = text
                };

                _glyphs[text] = glyph;
            }

            Draw(glyph, _glyphFormat);
            return glyph;
        }

        private void Draw(TextSurface target, CanvasTextFormat format)
        {
            if (!_running || _scale <= 0 || target.Text == null || target.IsDrawn)
            {
                return;
            }

            var pixels = new SizeInt32
            {
                Width = (int)MathF.Ceiling(target.Size.X * _scale),
                Height = (int)MathF.Ceiling(target.Size.Y * _scale)
            };

            // The session's DPI is the shared device's, so the scale goes into the transform.
            var transform = Matrix3x2.CreateScale(pixels.Width / target.Size.X, pixels.Height / target.Size.Y);

            if (_mirrored)
            {
                transform = new Matrix3x2(-1, 0, 0, 1, target.Size.X, 0) * transform;
            }

            try
            {
                if (target.Surface == null)
                {
                    target.Surface = _device.CreateDrawingSurface2(pixels, DirectXPixelFormat.B8G8R8A8UIntNormalized, DirectXAlphaMode.Premultiplied);
                    target.Brush.Surface = target.Surface;
                }
                else if (target.Surface.SizeInt32.Width != pixels.Width || target.Surface.SizeInt32.Height != pixels.Height)
                {
                    target.Surface.Resize(pixels);
                }

                using (var session = CanvasComposition.CreateDrawingSession(target.Surface))
                {
                    session.Clear(Colors.Transparent);
                    session.TextAntialiasing = CanvasTextAntialiasing.Grayscale;
                    session.Transform = transform;
                    session.DrawText(target.Text, new Rect(0, 0, target.Size.X, target.Size.Y), Colors.White, format);
                }

                target.IsDrawn = true;
            }
            catch
            {
                // The device is lost, and its replacement draws the text again.
            }
        }

        #endregion

        #region Spinner

        // The curve moves at most .37 degrees per ms, so with a sample every 45ms a linear segment
        // is within about a degree of it.
        private const int SpinSteps = 120;

        private void StartSpin()
        {
            if (_spinning || !_running)
            {
                return;
            }

            _spinning = true;

            if (_spinFrom == null)
            {
                _spinFrom = _compositor.CreateScalarKeyFrameAnimation();
                _spinTo = _compositor.CreateScalarKeyFrameAnimation();

                FillSpin(_spinFrom, _spinTo);

                _spinFrom.Duration = TimeSpan.FromMilliseconds(CircularProgress.Period / CircularProgress.Rate);
                _spinTo.Duration = _spinFrom.Duration;

                _spinFrom.IterationBehavior = AnimationIterationBehavior.Forever;
                _spinTo.IterationBehavior = AnimationIterationBehavior.Forever;
            }

            _window.StartAnimation("From", _spinFrom);
            _window.StartAnimation("To", _spinTo);
        }

        private void StopSpin()
        {
            if (!_spinning)
            {
                return;
            }

            _spinning = false;

            // Stopping leaves the properties at their last value, so the ring unwinds from wherever
            // the spinner had got to.
            _window.StopAnimation("From");
            _window.StopAnimation("To");
        }

        private void FillSpin(ScalarKeyFrameAnimation from, ScalarKeyFrameAnimation to)
        {
            for (int s = 0; s <= SpinSteps; s++)
            {
                var progress = (float)s / SpinSteps;

                // The end of the loop is the value just before it restarts, not the one at zero, or
                // the last segment would run every turn backwards.
                var t = s == SpinSteps
                    ? CircularProgress.Period - 1
                    : progress * CircularProgress.Period;

                CircularProgress.GetSegments(t, out var f, out var v);

                from.InsertKeyFrame(progress, f, _linear);
                to.InsertKeyFrame(progress, v, _linear);
            }
        }

        #endregion

        #region Layout

        /// <param name="mirrored">
        /// Whether the ring is shown in a space that is mirrored, as XAML's is from right to left.
        /// The texts are then drawn the other way round, so that they can be read.
        /// </param>
        public void Arrange(Vector2 size, float scale, bool mirrored)
        {
            if (_size != size)
            {
                _size = size;
                _center = size / 2;

                Place();
            }

            if (_scale != scale || _mirrored != mirrored)
            {
                _scale = scale;
                _mirrored = mirrored;

                Redraw();
            }
        }

        private void Place()
        {
            _root.Size = _size;
            _particleRoot.Size = _size;

            _labelRoot.Offset = new Vector3(_center.X - LabelWidth / 2, _center.Y - LabelHeight / 2, 0);

            // Everything a shape visual owns is rasterized again whenever any of its shapes changes,
            // so its surface is the ring's box rather than the whole width.
            var middle = new Vector2(Box / 2);

            PlaceShapes(_trackVisual);
            PlaceShapes(_shapeVisual);
            PlaceShapes(_separatorVisual);
            PlaceShapes(_completeVisual);

            _trackEllipse.Center = middle;
            _completeEllipse.Center = middle;

            // Out to where a selected sector reaches. On the others the overhang is the background's
            // color over the background.
            var inner = new Vector2((Diameter - ThicknessLoaded * 2) / 2, 0);
            var outer = new Vector2(Diameter / 2 + SelectGrow, 0);

            foreach (var sector in _sectors)
            {
                sector.Geometry.Center = middle;
                sector.Gradient.EllipseCenter = middle;
                sector.Shape.CenterPoint = middle;

                sector.Line.Start = inner;
                sector.Line.End = outer;
                sector.Separator.Offset = middle;
            }

            _particles.SetRing(
                _center,
                (Diameter - ThicknessLoaded * 2) / 2,
                Diameter / 2,
                GlyphSize);

            ClipParticles();
        }

        private void PlaceShapes(ShapeVisual visual)
        {
            visual.Size = new Vector2(Box);
            visual.Offset = new Vector3(_center.X - Box / 2, _center.Y - Box / 2, 0);
        }

        // The icons are only visible on the settled ring, whose two radii are constant, so the clip
        // is built once for each place of the ring. Fading an icon by how much of it is outside
        // would still show some of it there.
        private void ClipParticles()
        {
            // Unassigned before it is disposed: a clip that is still on a visual when it goes is a
            // use after free waiting for the next commit.
            var stale = _particleRoot.Clip;

            _particleRoot.Clip = null;
            stale?.Dispose();

            var device = ElementComposition.GetSharedDevice();

            using (var disc = CanvasGeometry.CreateCircle(device, _center, Diameter / 2))
            using (var hole = CanvasGeometry.CreateCircle(device, _center, (Diameter - ThicknessLoaded * 2) / 2))
            using (var ring = disc.CombineWith(hole, Matrix3x2.Identity, CanvasGeometryCombine.Exclude))
            {
                _particleRoot.Clip = _compositor.CreateGeometricClip(
                    _compositor.CreatePathGeometry(new CompositionPath(ring)));
            }
        }

        #endregion

        #region Icons

        private void Particles()
        {
            // The icons are decoration, so they go with the transitions. The setting isn't watched:
            // it is a page away, and coming back from there starts the ring again. Loading and
            // complete hold the field at zero opacity, where it would only loop unseen.
            if (!_running || _items == null || _loading || _complete || !PowerSavingPolicy.AreSmoothTransitionsEnabled)
            {
                _particles.SetBands(null);
                return;
            }

            var count = Math.Min(_items.Count, SectorCount);
            var bands = new List<StorageChartBand>(count);

            for (int i = 0; i < count; i++)
            {
                if (_items[i].Glyph == null || _sectors[i].To <= _sectors[i].From)
                {
                    continue;
                }

                var glyph = GetGlyph(_items[i].Glyph);

                bands.Add(new StorageChartBand
                {
                    From = _sectors[i].From,
                    To = _sectors[i].To,
                    Brush = glyph.Brush,
                    Size = glyph.Size
                });
            }

            _particles.SetBands(bands);
        }

        #endregion

        #region Input

        /// <summary>
        /// Grows the sector under a pointer, in the coordinates of <see cref="Visual"/>.
        /// </summary>
        public void Hover(float x, float y)
        {
            Select(HitTest(x - _center.X, y - _center.Y));
        }

        public void ClearHover()
        {
            Select(-1);
        }

        private int HitTest(float x, float y)
        {
            // Nothing to hit while the ring is a spinner or a tick.
            if (_loading || _complete || _items == null)
            {
                return -1;
            }

            var radius = MathF.Sqrt(x * x + y * y);

            // The slop is more than a sector grows, so the pointer does not fall out of one the
            // moment it has grown to meet it.
            if (radius < Diameter / 2 - ThicknessLoaded || radius > Diameter / 2 + HitSlop)
            {
                return -1;
            }

            var angle = MathF.Atan2(y, x) * 180 / MathF.PI;
            if (angle < 0)
            {
                angle += 360;
            }

            var count = Math.Min(_items.Count, SectorCount);

            for (int i = 0; i < count; i++)
            {
                if (angle >= _sectors[i].From && angle < _sectors[i].To)
                {
                    return i;
                }
            }

            return -1;
        }

        private void Select(int index)
        {
            if (_selected == index)
            {
                return;
            }

            if (_selected >= 0)
            {
                Animate(_sectors[_selected].Settled, "Selected", 0, SelectDuration, _easeOutQuint, true);
            }

            _selected = index;

            if (_selected >= 0)
            {
                Animate(_sectors[_selected].Settled, "Selected", 1, SelectDuration, _easeOutQuint, true);
            }
        }

        #endregion

        #region State

        private void SetLoading()
        {
            if (_loading)
            {
                return;
            }

            _loading = true;
            _complete = false;

            Select(-1);
            StartSpin();

            Animate(_state, "Loading", 1, LoadingDuration, _easeOutQuint, true);
            Animate(_state, "Complete", 0, CompleteDuration, _easeOutQuint, true);

            Morph(true);
        }

        /// <param name="items">Null while they are loading.</param>
        public void SetItems(IList<StorageChartItem> items, bool animated)
        {
            if (items == null)
            {
                SetLoading();
                return;
            }

            var wasLoading = _loading;

            _items = items;

            for (int i = 0; i < items.Count && i < SectorCount; i++)
            {
                _sectors[i].Stop0.Color = BlendOver(items[i].Stroke, Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
                _sectors[i].Stop1.Color = BlendOver(items[i].Stroke, Color.FromArgb(0x03, 0x00, 0x00, 0x00));
                _sectors[i].Solid.Color = items[i].Stroke;
            }

            Total = Sum(items);

            _loading = false;
            _complete = Total <= 0;

            Select(-1);
            StopSpin();

            // Out of loading the sectors have to be in place before the blend starts, or it chases a
            // target that is itself easing. Once loaded, new numbers do ease, and so do those that
            // arrive before the ring has finished turning back into a spinner.
            var settle = animated && (!wasLoading || _morphTimer.IsEnabled);

            Animate(_state, "Loading", 0, LoadingDuration, _easeOutQuint, animated);
            Animate(_state, "Complete", _complete ? 1 : 0, CompleteDuration, _easeOutQuint, animated);

            if (!_complete)
            {
                Layout(items, Total, settle);
            }

            Morph(animated);
        }

        private static long Sum(IList<StorageChartItem> items)
        {
            long sum = 0;

            for (int i = 0; i < items.Count && i < SectorCount; i++)
            {
                if (items[i].IsVisible)
                {
                    sum += items[i].TotalBytes;
                }
            }

            return sum;
        }

        private void Animate(CompositionPropertySet properties, string property, float value,
            double duration, CompositionEasingFunction easing, bool animated)
        {
            if (!animated)
            {
                Set(properties, property, value);
                return;
            }

            var animation = _compositor.CreateScalarKeyFrameAnimation();

            // From wherever the property is, so that a target that changes on the way redirects the
            // ease instead of starting it over.
            animation.InsertExpressionKeyFrame(0, "this.StartingValue");
            animation.InsertKeyFrame(1, value, easing);
            animation.Duration = TimeSpan.FromMilliseconds(duration);

            properties.StartAnimation(property, animation);
        }

        // Run on every transition, not only the ones that move the ring's thickness.
        private void Morph(bool animated)
        {
            _morphTimer.Stop();

            // The icons' key frames have the sectors' angles in them, so they are stale the moment
            // those start moving.
            Set(_state, "Particles", 0);

            var round = _loading || _complete;

            // A CompositionRadialGradientBrush is realized again whenever the geometry it paints
            // changes bounds, which eleven of them do on every frame of a transition.
            Stroke(false);

            if (!animated)
            {
                Caps(round);
                Stroke(!_loading);

                Particles();
                Set(_state, "Particles", 1);

                return;
            }

            // A cap can't be animated, and the jump it makes when it is swapped is half the stroke's
            // width at each end. So it is swapped while the ring is thin: at once on the way to a
            // thick one, and at the end on the way back.
            _roundPending = round;

            if (!round)
            {
                Caps(false);
            }

            _morphTimer.Interval = TimeSpan.FromMilliseconds(LoadingDuration);
            _morphTimer.Start();
        }

        private void OnMorphTick(object sender, object e)
        {
            _morphTimer.Stop();

            if (_roundPending)
            {
                _roundPending = false;
                Caps(true);
            }

            // Not on the spinner, whose trims never stop.
            Stroke(!_loading);

            Particles();
            Animate(_state, "Particles", 1, TextDuration, _easeOut, true);
        }

        private void Stroke(bool gradient)
        {
            foreach (var sector in _sectors)
            {
                sector.Shape.StrokeBrush = gradient ? sector.Gradient : sector.Solid;
            }
        }

        // A round cap on a loaded ring would add 19px to each end, over the next sector.
        private void Caps(bool round)
        {
            var cap = round
                ? CompositionStrokeCap.Round
                : CompositionStrokeCap.Flat;

            foreach (var sector in _sectors)
            {
                sector.Shape.StrokeStartCap = cap;
                sector.Shape.StrokeEndCap = cap;
            }
        }

        // The caller's order is kept: sorting the sectors by size would open gaps between them for
        // the length of an animation, since a boundary would no longer be shared by the same two.
        private void Layout(IList<StorageChartItem> items, long sum, bool animated)
        {
            var count = Math.Min(items.Count, SectorCount);

            Tile(count);

            var shares = new float[SectorCount];
            var percents = new int[SectorCount];

            var visible = 0;

            for (int i = 0; i < count; i++)
            {
                shares[i] = items[i].IsVisible ? (float)((double)items[i].TotalBytes / sum) : 0;

                if (shares[i] > 0)
                {
                    visible++;
                }
            }

            RoundPercents(shares, percents);

            // Anything under 2% of the ring is pushed up to 2%, and everything else is squeezed by
            // what that cost, so that the smallest ones don't collapse into the separator.
            var under = 0;
            var minus = 0f;

            for (int i = 0; i < count; i++)
            {
                if (shares[i] > 0 && shares[i] < .02f)
                {
                    under++;
                    minus += shares[i];
                }
            }

            var separator = _even ? 0 : WedgeSeparator;
            var span = 360 - separator * (visible < 2 ? 0 : visible);
            var prev = 0f;
            var k = 0;

            for (int i = 0; i < count; i++)
            {
                var sector = _sectors[i];
                var share = shares[i];

                var textAlpha = share > .05f && share < 1 ? 1 : 0;
                var textScale = share < .08f || percents[i] >= 100 ? .85f : 1;

                if (textAlpha > 0)
                {
                    SetLabel(sector, percents[i]);
                }

                if (share < .02f && share > 0)
                {
                    share = .02f;
                }
                else
                {
                    share *= 1 - (.02f * under - minus);
                }

                var from = prev * span + k * separator;
                var to = from + share * span;

                if (share <= 0)
                {
                    textAlpha = 0;
                }
                else
                {
                    prev += share;
                    k++;
                }

                sector.From = from;
                sector.To = to;

                Animate(sector.Settled, "Center", (from + to) / 2, AngleDuration, _easeOutQuint, animated);
                Animate(sector.Settled, "Size", Math.Abs(to - from) / 2, AngleDuration, _easeOutQuint, animated);
                Animate(sector.Settled, "TextAlpha", textAlpha, TextDuration, _easeOut, animated);
                Animate(sector.Settled, "TextScale", textScale, TextDuration, _easeOut, animated);
            }

            // A sector without an item collapses at the end of the ring. Left at its default it
            // would sweep back to the start during the blend, across everything on its way.
            var tail = prev * span + k * separator;

            for (int i = count; i < SectorCount; i++)
            {
                _sectors[i].From = tail;
                _sectors[i].To = tail;

                Animate(_sectors[i].Settled, "Center", tail, AngleDuration, _easeOutQuint, animated);
                Animate(_sectors[i].Settled, "Size", 0, AngleDuration, _easeOutQuint, animated);
                Animate(_sectors[i].Settled, "TextAlpha", 0, TextDuration, _easeOut, animated);
            }
        }

        // Largest remainder, so the labels add up to 100.
        private static void RoundPercents(float[] shares, int[] percents)
        {
            var total = 0;

            for (int i = 0; i < shares.Length; i++)
            {
                percents[i] = (int)(shares[i] * 100);
                total += percents[i];
            }

            while (total < 100)
            {
                var best = -1;
                var bestRemainder = -1f;

                for (int i = 0; i < shares.Length; i++)
                {
                    if (shares[i] <= 0)
                    {
                        continue;
                    }

                    var remainder = shares[i] * 100 - percents[i];
                    if (remainder > bestRemainder)
                    {
                        bestRemainder = remainder;
                        best = i;
                    }
                }

                if (best < 0)
                {
                    break;
                }

                percents[best]++;
                total++;
            }
        }

        private static void Set(CompositionPropertySet properties, string property, float value)
        {
            properties.StopAnimation(property);
            properties.InsertScalar(property, value);
        }

        #endregion

        #region Colors

        /// <param name="layer">
        /// What the page lays over the window behind the ring. The separators are drawn in the two
        /// colors composited: the layer is usually translucent, and in its own color they would be
        /// hard lines. Without one the sectors are spaced instead.
        /// </param>
        public void SetBackground(bool dark, Color? layer)
        {
            _trackBrush.Color = dark
                ? Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0x14, 0x00, 0x00, 0x00);

            var even = layer.HasValue;

            if (even)
            {
                _separatorBrush.Color = BlendOver(GetWindowColor(dark), layer.Value);
            }

            if (_even == even)
            {
                return;
            }

            _even = even;
            _chart.InsertScalar("Separator", even ? 1 : 0);

            if (_items != null && !_loading && !_complete)
            {
                Layout(_items, Total, false);
            }
        }

        // Mica's own tints, which are also the window's color with the effect turned off.
        private static Color GetWindowColor(bool dark)
        {
            if (new AccessibilitySettings().HighContrast)
            {
                return new UISettings().GetColorValue(UIColorType.Background);
            }

            return dark
                ? Color.FromArgb(0xFF, 0x20, 0x20, 0x20)
                : Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF3);
        }

        #endregion
    }
}
