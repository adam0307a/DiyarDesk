// Audio-reactive animated white Bongo Cat widget for DiyarDesk's Caelestia Media drawer.
// Strictly C# 5 compatible (.NET Framework 4.x csc.exe).

#if HAS_WPF_VIDEO
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

sealed class CaelestiaBongoCat : Border
{
    const double BaseTiltDeg = 9.5;
    const double CanvasW = 220.0;
    const double CanvasH = 175.0;

    readonly DispatcherTimer animTimer;
    readonly Canvas rootCanvas;
    readonly ScaleTransform bodyScale;
    readonly RotateTransform bodyRotate;
    readonly TranslateTransform bodyTranslate;

    readonly Path bodyPath;
    readonly Path deskLine;
    readonly Ellipse eyeLeft;
    readonly Ellipse eyeRight;
    readonly ScaleTransform eyeLeftScale;
    readonly ScaleTransform eyeRightScale;
    readonly Path mouthPath;

    readonly Grid pawLeftUp;
    readonly Path pawLeftDown;
    readonly Grid pawRightUp;
    readonly Path pawRightDown;

    readonly Path burstLeft;
    readonly Path burstRight;
    readonly TextBlock musicNote;
    readonly TranslateTransform noteTranslate;

    CaelestiaPalette pal;
    long lastTickMs;

    float livePeak;
    float smoothedPeak;
    bool isPlaying;
    double manualTapRemain;

    bool leftIsDown = true;
    bool rightIsDown = true;
    bool nextHitRight;
    double tapAccumSec;
    double leftImpactAlpha;
    double rightImpactAlpha;
    double bounceVel;
    double bounceOffset;

    double blinkCooldownSec = 3.4;
    double blinkProgressSec = -1.0;
    double breathPhase;

    double noteProgress = -1.0;
    double noteCooldownSec = 1.6;
    double noteBaseX = 164.0;

    int beatTapCounter;

    public CaelestiaBongoCat()
    {
        pal = CaelestiaPalette.GetById("caelestia", System.Drawing.Color.Empty);
        Background = Brushes.Transparent;
        Cursor = Cursors.Hand;
        ToolTip = "Bongo Cat";

        var inkBrush = CreateFrozenBrush(Color.FromRgb(0x1B, 0x17, 0x1A));
        var whiteBrush = Brushes.White;

        var sceneCanvas = new Canvas
        {
            Width = CanvasW,
            Height = CanvasH,
            ClipToBounds = false
        };

        rootCanvas = new Canvas
        {
            Width = CanvasW,
            Height = CanvasH
        };

        bodyScale = new ScaleTransform(1.0, 1.0, 110.0, 128.0);
        bodyRotate = new RotateTransform(BaseTiltDeg, 110.0, 128.0);
        bodyTranslate = new TranslateTransform(0.0, 0.0);

        var tg = new TransformGroup();
        tg.Children.Add(bodyScale);
        tg.Children.Add(bodyRotate);
        tg.Children.Add(bodyTranslate);
        rootCanvas.RenderTransform = tg;

        // 1. White cat body + ears
        bodyPath = new Path
        {
            Data = Geometry.Parse("M 44,128 C 42,102 48,78 60,64 C 57,46 61,32 69,31 C 76,30 83,42 88,52 C 101,48 119,48 132,52 C 137,42 144,30 151,31 C 159,32 163,46 160,64 C 172,78 178,102 176,128 Z"),
            Fill = whiteBrush,
            Stroke = inkBrush,
            StrokeThickness = 4.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };
        rootCanvas.Children.Add(bodyPath);

        // 2. Face: eyes + ":3" mouth
        eyeLeftScale = new ScaleTransform(1.0, 1.0, 3.75, 4.25);
        eyeLeft = new Ellipse
        {
            Width = 7.5,
            Height = 8.5,
            Fill = inkBrush,
            RenderTransform = eyeLeftScale
        };
        Canvas.SetLeft(eyeLeft, 85.0);
        Canvas.SetTop(eyeLeft, 75.5);

        eyeRightScale = new ScaleTransform(1.0, 1.0, 3.75, 4.25);
        eyeRight = new Ellipse
        {
            Width = 7.5,
            Height = 8.5,
            Fill = inkBrush,
            RenderTransform = eyeRightScale
        };
        Canvas.SetLeft(eyeRight, 127.5);
        Canvas.SetTop(eyeRight, 75.5);

        mouthPath = new Path
        {
            Data = Geometry.Parse("M 101,88 C 101,94 108,95 110,90 C 112,95 119,94 119,88"),
            Stroke = inkBrush,
            StrokeThickness = 3.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };

        rootCanvas.Children.Add(eyeLeft);
        rootCanvas.Children.Add(eyeRight);
        rootCanvas.Children.Add(mouthPath);

        // 3. Slanted desk line
        deskLine = new Path
        {
            Data = Geometry.Parse("M 16,128 L 204,128"),
            Stroke = inkBrush,
            StrokeThickness = 4.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        rootCanvas.Children.Add(deskLine);

        // 4. Paws (rendered above the desk line)
        pawLeftUp = CreateSeamlessUpPaw(
            "M 51,114 C 33,114 24,102 27,89 C 30,78 42,76 50,83 C 54,87 55,94 54,101 L 51,114 Z",
            "M 51,114 C 33,114 24,102 27,89 C 30,78 42,76 50,83 C 54,87 55,94 54,101",
            whiteBrush,
            inkBrush);

        pawLeftDown = new Path
        {
            Data = Geometry.Parse("M 40,126 C 38,117 48,113 59,115 C 69,117 74,124 72,132 C 70,139 58,141 48,139 C 40,137 41,132 40,126 Z"),
            Fill = whiteBrush,
            Stroke = inkBrush,
            StrokeThickness = 4.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };

        pawRightUp = CreateSeamlessUpPaw(
            "M 169,114 C 187,114 196,102 193,89 C 190,78 178,76 170,83 C 166,87 165,94 166,101 L 169,114 Z",
            "M 169,114 C 187,114 196,102 193,89 C 190,78 178,76 170,83 C 166,87 165,94 166,101",
            whiteBrush,
            inkBrush);

        pawRightDown = new Path
        {
            Data = Geometry.Parse("M 180,126 C 182,117 172,113 161,115 C 151,117 146,124 148,132 C 150,139 162,141 172,139 C 180,137 179,132 180,126 Z"),
            Fill = whiteBrush,
            Stroke = inkBrush,
            StrokeThickness = 4.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        };

        rootCanvas.Children.Add(pawLeftUp);
        rootCanvas.Children.Add(pawLeftDown);
        rootCanvas.Children.Add(pawRightUp);
        rootCanvas.Children.Add(pawRightDown);

        // 5. Impact slap bursts
        burstLeft = new Path
        {
            Data = Geometry.Parse("M 33,134 L 24,139 M 38,141 L 32,148 M 48,144 L 46,152"),
            StrokeThickness = 2.6,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Opacity = 0.0
        };
        burstRight = new Path
        {
            Data = Geometry.Parse("M 187,134 L 196,139 M 182,141 L 188,148 M 172,144 L 174,152"),
            StrokeThickness = 2.6,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Opacity = 0.0
        };
        rootCanvas.Children.Add(burstLeft);
        rootCanvas.Children.Add(burstRight);

        sceneCanvas.Children.Add(rootCanvas);

        // 6. Subtle floating music note
        noteTranslate = new TranslateTransform(0.0, 0.0);
        musicNote = new TextBlock
        {
            Text = "\u266A",
            FontFamily = new FontFamily("Segoe UI Symbol, Segoe UI"),
            FontSize = 16.0,
            FontWeight = FontWeights.Bold,
            Opacity = 0.0,
            RenderTransform = noteTranslate,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(musicNote, noteBaseX);
        Canvas.SetTop(musicNote, 42.0);
        sceneCanvas.Children.Add(musicNote);

        Child = new Viewbox
        {
            Stretch = Stretch.Uniform,
            Child = sceneCanvas
        };

        animTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        animTimer.Tick += OnAnimTick;

        MouseLeftButtonDown += OnMouseTap;
        IsVisibleChanged += OnVisibleChanged;
        Unloaded += OnUnloaded;

        ApplyPawVisibility();
        ApplyPalette(pal);
    }

    static SolidColorBrush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    static Grid CreateSeamlessUpPaw(string fillData, string strokeData, Brush fillBrush, Brush strokeBrush)
    {
        var g = new Grid { Width = CanvasW, Height = CanvasH };
        g.Children.Add(new Path
        {
            Data = Geometry.Parse(fillData),
            Fill = fillBrush
        });
        g.Children.Add(new Path
        {
            Data = Geometry.Parse(strokeData),
            Stroke = strokeBrush,
            StrokeThickness = 4.2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        });
        return g;
    }

    void OnMouseTap(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        manualTapRemain = 0.55;
        TriggerTap(nextHitRight, true);
        nextHitRight = !nextHitRight;
        tapAccumSec = 0.0;
        EnsureTimerState();
    }

    void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        EnsureTimerState();
    }

    void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Stop();
    }

    void EnsureTimerState()
    {
        if (IsVisible)
        {
            if (!animTimer.IsEnabled)
            {
                lastTickMs = Environment.TickCount;
                animTimer.Start();
            }
        }
        else
        {
            if (animTimer.IsEnabled) animTimer.Stop();
        }
    }

    public void Stop()
    {
        animTimer.Stop();
    }

    public void FeedAudio(float peak, bool playing)
    {
        float clamped = Math.Max(0f, Math.Min(1f, peak));
        bool transient = (clamped - smoothedPeak) > 0.09f;

        livePeak = clamped;
        smoothedPeak = smoothedPeak * 0.65f + clamped * 0.35f;
        isPlaying = playing;

        if (transient && (playing || smoothedPeak > 0.04f))
        {
            if (tapAccumSec > 0.085)
            {
                bool both = clamped > 0.42f && (beatTapCounter % 3 == 0);
                TriggerTap(nextHitRight, both);
                nextHitRight = !nextHitRight;
                tapAccumSec = 0.0;
            }
        }
    }

    public void ApplyPalette(CaelestiaPalette p)
    {
        if (p == null) return;
        pal = p;
        deskLine.Stroke = p.IsLight
            ? CreateFrozenBrush(Color.FromRgb(0x1B, 0x17, 0x1A))
            : CaelestiaPalette.Brush(p.OnSurfaceVariant, 0.90);

        var accent = CaelestiaPalette.Brush(p.Primary);
        burstLeft.Stroke = accent;
        burstRight.Stroke = accent;
        musicNote.Foreground = accent;
    }

    public void SetPoseForPreview(bool leftDown, bool rightDown, double impactOpacity)
    {
        leftIsDown = leftDown;
        rightIsDown = rightDown;
        ApplyPawVisibility();

        double imp = Math.Max(0.0, Math.Min(1.0, impactOpacity));
        leftImpactAlpha = leftDown ? imp : 0.0;
        rightImpactAlpha = rightDown ? imp : 0.0;
        burstLeft.Opacity = leftImpactAlpha;
        burstRight.Opacity = rightImpactAlpha;

        bodyScale.ScaleX = 1.0;
        bodyScale.ScaleY = 1.0;
        bodyRotate.Angle = BaseTiltDeg;
        bodyTranslate.Y = 0.0;
        eyeLeftScale.ScaleY = 1.0;
        eyeRightScale.ScaleY = 1.0;
        musicNote.Opacity = 0.0;
    }

    void TriggerTap(bool hitRight, bool allowBothSlam)
    {
        beatTapCounter++;
        bool slamBoth = allowBothSlam && livePeak > 0.42f && (beatTapCounter % 4 == 0);
        if (slamBoth)
        {
            leftIsDown = true;
            rightIsDown = true;
            leftImpactAlpha = 0.90;
            rightImpactAlpha = 0.90;
            bounceVel = 0.42;
        }
        else if (hitRight)
        {
            leftIsDown = false;
            rightIsDown = true;
            rightImpactAlpha = 0.90;
            bounceVel = 0.34;
        }
        else
        {
            leftIsDown = true;
            rightIsDown = false;
            leftImpactAlpha = 0.90;
            bounceVel = 0.34;
        }

        ApplyPawVisibility();

        if (isPlaying && noteProgress < 0.0 && noteCooldownSec <= 0.0)
        {
            noteProgress = 0.0;
            noteCooldownSec = 1.8;
            noteBaseX = (beatTapCounter % 2 == 0) ? 164.0 : 48.0;
            Canvas.SetLeft(musicNote, noteBaseX);
        }
    }

    void ApplyPawVisibility()
    {
        pawLeftUp.Visibility = leftIsDown ? Visibility.Collapsed : Visibility.Visible;
        pawLeftDown.Visibility = leftIsDown ? Visibility.Visible : Visibility.Collapsed;
        pawRightUp.Visibility = rightIsDown ? Visibility.Collapsed : Visibility.Visible;
        pawRightDown.Visibility = rightIsDown ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnAnimTick(object sender, EventArgs e)
    {
        long now = Environment.TickCount;
        long diff = unchecked(now - lastTickMs);
        lastTickMs = now;
        double dt = diff / 1000.0;
        if (dt <= 0.0 || dt > 0.12) dt = 0.033;

        if (manualTapRemain > 0.0)
            manualTapRemain = Math.Max(0.0, manualTapRemain - dt);

        if (noteCooldownSec > 0.0)
            noteCooldownSec = Math.Max(0.0, noteCooldownSec - dt);

        bool active = isPlaying || smoothedPeak > 0.04f || manualTapRemain > 0.0;
        if (active)
        {
            double energy = Math.Max(isPlaying ? 0.25 : 0.0, Math.Min(1.0, Math.Max(smoothedPeak * 1.4, manualTapRemain > 0.0 ? 0.55 : 0.0)));
            double tapsPerSec = 3.6 + energy * 3.2;
            double interval = 1.0 / tapsPerSec;
            tapAccumSec += dt;
            if (tapAccumSec >= interval)
            {
                tapAccumSec -= interval;
                TriggerTap(nextHitRight, true);
                nextHitRight = !nextHitRight;
            }
        }
        else
        {
            tapAccumSec = 0.0;
            if (!leftIsDown || !rightIsDown)
            {
                leftIsDown = true;
                rightIsDown = true;
                ApplyPawVisibility();
            }
        }

        // Decay slap burst opacity smoothly over ~130 ms
        if (leftImpactAlpha > 0.0)
            leftImpactAlpha = Math.Max(0.0, leftImpactAlpha - dt / 0.13);
        if (rightImpactAlpha > 0.0)
            rightImpactAlpha = Math.Max(0.0, rightImpactAlpha - dt / 0.13);
        burstLeft.Opacity = leftImpactAlpha;
        burstRight.Opacity = rightImpactAlpha;

        // Bounce spring & squash/stretch
        bounceOffset += bounceVel;
        bounceVel -= bounceOffset * 0.42;
        bounceVel *= 0.68;
        if (Math.Abs(bounceOffset) < 0.002 && Math.Abs(bounceVel) < 0.002)
        {
            bounceOffset = 0.0;
            bounceVel = 0.0;
        }

        breathPhase += dt * 2.2;
        double calmBreath = active ? 0.0 : (Math.Sin(breathPhase) * 0.014);
        double squash = Math.Max(-0.08, Math.Min(0.10, bounceOffset * 0.16));

        bodyScale.ScaleX = 1.0 + squash * 0.75 - calmBreath * 0.35;
        bodyScale.ScaleY = 1.0 - squash + calmBreath;
        bodyTranslate.Y = squash * 16.0;

        double headBob = 0.0;
        if (active)
        {
            if (leftIsDown && !rightIsDown) headBob = -2.2;
            else if (rightIsDown && !leftIsDown) headBob = 2.2;
        }
        bodyRotate.Angle = BaseTiltDeg + headBob * (0.4 + Math.Min(0.6, leftImpactAlpha + rightImpactAlpha));

        // Natural blinking
        if (blinkProgressSec >= 0.0)
        {
            blinkProgressSec += dt;
            double totalBlink = 0.16;
            if (blinkProgressSec >= totalBlink)
            {
                blinkProgressSec = -1.0;
                eyeLeftScale.ScaleY = 1.0;
                eyeRightScale.ScaleY = 1.0;
            }
            else
            {
                double t = blinkProgressSec / totalBlink;
                double open = Math.Abs(t * 2.0 - 1.0);
                double sy = 0.12 + 0.88 * open;
                eyeLeftScale.ScaleY = sy;
                eyeRightScale.ScaleY = sy;
            }
        }
        else
        {
            blinkCooldownSec -= dt;
            if (blinkCooldownSec <= 0.0)
            {
                blinkProgressSec = 0.0;
                blinkCooldownSec = 3.2 + ((beatTapCounter * 37 + Math.Abs(Environment.TickCount)) % 18) * 0.1;
            }
        }

        // Floating music note
        if (noteProgress >= 0.0)
        {
            noteProgress += dt / 1.15;
            if (noteProgress >= 1.0)
            {
                noteProgress = -1.0;
                musicNote.Opacity = 0.0;
            }
            else
            {
                double p = noteProgress;
                noteTranslate.Y = -p * 26.0;
                noteTranslate.X = Math.Sin(p * Math.PI * 2.0) * 5.0;
                musicNote.Opacity = (p < 0.2 ? (p / 0.2) : (1.0 - (p - 0.2) / 0.8)) * 0.72;
            }
        }
    }
}
#endif
