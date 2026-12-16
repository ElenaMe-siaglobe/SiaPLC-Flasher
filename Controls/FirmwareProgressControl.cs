/* MIT License · Copyright (c) 2026 Elena Me · SiaPLC-AiStudio (SiaGlobe, SiaPLC) · Source: https://siaplc.ru · MANIFEST-CODE-MIT */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace SiaFlasher.Controls;

/// <summary>Полоса прогресса прошивки: плавный градиент или сегментная HUD-шкала — по параметрам темы.</summary>
public sealed class FirmwareProgressControl : Control
{
    public static readonly StyledProperty<double> ProgressProperty =
        AvaloniaProperty.Register<FirmwareProgressControl, double>(nameof(Progress));

    public static readonly StyledProperty<IBrush?> AccentProperty =
        AvaloniaProperty.Register<FirmwareProgressControl, IBrush?>(nameof(Accent));

    public static readonly StyledProperty<IBrush?> TrackProperty =
        AvaloniaProperty.Register<FirmwareProgressControl, IBrush?>(nameof(Track));

    public static readonly StyledProperty<IBrush?> LineProperty =
        AvaloniaProperty.Register<FirmwareProgressControl, IBrush?>(nameof(Line));

    public static readonly StyledProperty<IBrush?> GradientStartProperty =
        AvaloniaProperty.Register<FirmwareProgressControl, IBrush?>(nameof(GradientStart));

    public static readonly StyledProperty<IBrush?> GradientEndProperty =
        AvaloniaProperty.Register<FirmwareProgressControl, IBrush?>(nameof(GradientEnd));

    public static readonly StyledProperty<bool> HudModeProperty =
        AvaloniaProperty.Register<FirmwareProgressControl, bool>(nameof(HudMode));

    public static readonly StyledProperty<bool> IsBusyProperty =
        AvaloniaProperty.Register<FirmwareProgressControl, bool>(nameof(IsBusy));

    private readonly DispatcherTimer _timer;
    private double _displayed;
    private double _target;

    static FirmwareProgressControl()
    {
        AffectsRender<FirmwareProgressControl>(ProgressProperty, AccentProperty, TrackProperty, LineProperty, GradientStartProperty, GradientEndProperty, HudModeProperty, IsBusyProperty);
        ProgressProperty.Changed.AddClassHandler<FirmwareProgressControl>((c, _) => c.OnTargetChanged());
    }

    public FirmwareProgressControl()
    {
        Height = 16;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => Step();
    }

    public double Progress
    {
        get => GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public IBrush? Accent
    {
        get => GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    public IBrush? Track
    {
        get => GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    public IBrush? Line
    {
        get => GetValue(LineProperty);
        set => SetValue(LineProperty, value);
    }

    public IBrush? GradientStart
    {
        get => GetValue(GradientStartProperty);
        set => SetValue(GradientStartProperty, value);
    }

    public IBrush? GradientEnd
    {
        get => GetValue(GradientEndProperty);
        set => SetValue(GradientEndProperty, value);
    }

    public bool HudMode
    {
        get => GetValue(HudModeProperty);
        set => SetValue(HudModeProperty, value);
    }

    public bool IsBusy
    {
        get => GetValue(IsBusyProperty);
        set => SetValue(IsBusyProperty, value);
    }

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _target = Math.Clamp(Progress, 0, 100);
        _displayed = _target;
        _timer.Start();
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnTargetChanged()
    {
        _target = Math.Clamp(Progress, 0, 100);
        if (!_timer.IsEnabled)
        {
            _timer.Start();
        }
    }

    private void Step()
    {
        _target = Math.Clamp(Progress, 0, 100);
        var diff = _target - _displayed;
        if (Math.Abs(diff) < 0.05)
        {
            _displayed = _target;
            if (!IsBusy)
            {
                _timer.Stop();
            }
        }
        else
        {
            _displayed += diff * (HudMode ? 0.22 : 0.14);
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 0 || h <= 0)
        {
            return;
        }

        var radius = HudMode ? 2.0 : h / 2.0;
        var trackBrush = Track ?? Brushes.Transparent;
        var accent = Accent ?? Brushes.Gray;
        context.DrawRectangle(trackBrush, null, new RoundedRect(new Rect(0, 0, w, h), radius));

        var fraction = Math.Clamp(_displayed, 0, 100) / 100.0;
        var fillWidth = Math.Max(fraction > 0 ? Math.Min(h, w) * fraction : 0, fraction > 0 ? 4 : 0);
        if (fillWidth > 0)
        {
            var fillRect = new Rect(0, 0, Math.Min(w, fillWidth), h);
            if (HudMode)
            {
                var glow = (accent as SolidColorBrush)?.Color ?? Colors.Gray;
                var glowBrush = new SolidColorBrush(Color.FromArgb(50, glow.R, glow.G, glow.B));
                context.DrawRectangle(glowBrush, null, new RoundedRect(new Rect(-3, -3, fillRect.Width + 6, h + 6), 3));
                context.DrawRectangle(accent, null, fillRect);
                var lineBrush = Line ?? Brushes.Transparent;
                var step = 18.0;
                for (var x = step; x < fillRect.Width; x += step)
                {
                    context.DrawRectangle(lineBrush, null, new Rect(x, 0, 1.5, h));
                }

                // бегущий блик, пока идёт работа
                if (IsBusy)
                {
                    var t = (Environment.TickCount64 % 1600) / 1600.0;
                    var bx = t * Math.Max(1, fillRect.Width);
                    var shine = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255));
                    context.DrawRectangle(shine, null, new Rect(bx, 0, Math.Min(26, fillRect.Width - bx), h));
                }
            }
            else
            {
                var accentColor = (accent as SolidColorBrush)?.Color ?? Colors.Gray;
                var startColor = (GradientStart as SolidColorBrush)?.Color ?? accentColor;
                var endColor = (GradientEnd as SolidColorBrush)?.Color ?? accentColor;
                var grad = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                    GradientStops =
                    {
                        new GradientStop(startColor, 0),
                        new GradientStop(endColor, 1),
                    },
                };
                context.DrawRectangle(grad, null, new RoundedRect(fillRect, radius));
                var highlight = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255));
                context.DrawRectangle(highlight, null, new RoundedRect(new Rect(4, 2, Math.Max(0, fillRect.Width - 8), Math.Max(2, h * 0.3)), radius));
            }
        }
    }
}
