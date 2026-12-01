using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.Windows.Shapes.Path;

namespace ItsCopy;

/// <summary>
/// En lille enhjørning der lever nederst i vinduet i det pinke tema. Den går, galopperer, hopper,
/// hviler, sover og drysser hjerter, helt af sig selv. Klikker man på den, regner det med hjerter,
/// diamanter og regnbuekrymmel, som den går hen og spiser. Kun selve enhjørningen kan klikkes på,
/// så resten af vinduet virker som normalt.
/// </summary>
class Unicorn : Canvas
{
    enum Mood { Walk, Gallop, Stand, Jump, Sit, Sleep, Seek, Chomp, Dangle }

    // Træk med musen
    bool _pressed, _dragging;
    Point _pressAt;
    double _grabX, _grabY;
    readonly ScaleTransform _legScale = new(1, 1, 4, 0);   // benenes tykkelse og længde
    readonly Canvas _ribs = new();
    Path? _neckOutline, _neckFill;
    double _neckFat = -1;
    readonly ScaleTransform _mane = new(1, 1, 71, 4);

    // Halsens bredde: en tynd stilk når den er udsultet, kraftig når den er rund
    static double NeckWidth(double fat) => 4 + 11 * fat;

    // Halsen fra kroppen (der flytter med maven) op til hovedet
    static string NeckData(double fat, double bellyScaleX)
    {
        var w = NeckWidth(fat);
        double bx = 46 + 18 * bellyScaleX, by = 38, mx = 66, my = 22, tx = 74, ty = 10;
        return FormattableString.Invariant(
            $"M {bx - w / 2},{by - 4} C {mx - w / 2},{my + 4} {tx - w / 2 - 2},{ty + 2} {tx - w * 0.35},{ty - 2} L {tx + w * 0.45},{ty + 2} C {mx + w / 2 + 2},{my} {bx + w / 2},{by - 8} {bx + w / 2},{by + 2} Z");
    }

    class Treat
    {
        public required FrameworkElement El;
        public required ScaleTransform Scale;
        public required TranslateTransform Move;
        public double X;
        public bool Landed;
    }

    readonly List<Treat> _treats = [];
    bool _seekMoving;
    Treat? _target;           // den godbid den er på vej hen til (låst, så den ikke vrikker frem og tilbage)

    // Hvor tyk den er: 0 = helt spinkel, 1 = rund. Mad gør den tykkere, at gå gør den tyndere.
    double _fat, _shownFat;
    readonly ScaleTransform _belly = new(1, 1, 46, 38);
    readonly TranslateTransform[] _legPos = new TranslateTransform[4];
    static readonly double[] LegX = [26, 34, 56, 63];
    const double FatPerTreat = 0.09;
    double Slow => 1 - 0.35 * _shownFat;   // tykke enhjørninger går lidt langsommere

    const double W = 92, H = 72;   // enhjørningens egen størrelse

    readonly Canvas _me = new() { Width = W, Height = H };
    readonly ScaleTransform _flip = new(1, 1, W / 2, H / 2);
    readonly TranslateTransform _bob = new();
    readonly RotateTransform _tilt = new(0, W / 2, H);
    readonly RotateTransform[] _legs = new RotateTransform[4];
    readonly RotateTransform _tail = new(0, 22, 32);
    readonly ScaleTransform _eye = new(1, 1, 80, 10.5);
    readonly Ellipse _shadow = new() { Width = 52, Height = 6 };
    readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
    readonly Random _rnd = new();

    bool _broken;
    public bool IsBroken => _broken;

    Mood _mood = Mood.Walk;
    double _x = 40, _dir = 1, _left, _t, _phase, _blink = 3, _jumpV, _jumpY, _particle;

    public Unicorn()
    {
        // Ingen baggrund: kun enhjørningen selv fanger klik, resten går igennem til vinduet
        Height = H + 30;
        VerticalAlignment = VerticalAlignment.Bottom;
        ClipToBounds = false;
        // Enhjørningen må aldrig vælte programmet: går tegningen galt, bliver den bare væk
        try { Build(); }
        catch
        {
            _broken = true;
            Visibility = Visibility.Collapsed;
            return;
        }
        _shadow.Fill = new SolidColorBrush(Color.FromArgb(55, 0xC9, 0x6F, 0xA8));
        _shadow.IsHitTestVisible = false;
        Children.Add(_shadow);
        Children.Add(_me);

        // Klik på enhjørningen = godbidder
        _me.Children.Insert(0, new Rectangle { Width = W - 16, Height = H - 10, Fill = Brushes.Transparent, Margin = new Thickness(10, 4, 0, 0) });
        _me.Cursor = Cursors.Hand;
        _me.ToolTip = Lang.T("unicorn.feed_me");
        _me.MouseLeftButtonDown += (_, e) =>
        {
            _pressed = true;
            _dragging = false;
            _pressAt = e.GetPosition(this);
            _grabX = _pressAt.X - _x;
            _grabY = _pressAt.Y - (GetTop(_me) + _bob.Y);
            _me.CaptureMouse();
            e.Handled = true;
        };
        _me.MouseMove += (_, e) =>
        {
            if (!_pressed) return;
            var p = e.GetPosition(this);
            if (!_dragging && (p - _pressAt).Length < 5) return;
            _dragging = true;
            _mood = Mood.Dangle;
            _target = null;
            _x = Math.Clamp(p.X - _grabX, 8, Math.Max(8, ActualWidth - W - 8));
            _jumpY = Math.Clamp(Height - H - 2 - (p.Y - _grabY), 0, 420);
            _jumpV = 0;
        };
        _me.MouseLeftButtonUp += (_, e) =>
        {
            if (!_pressed) return;
            _pressed = false;
            _me.ReleaseMouseCapture();
            e.Handled = true;
            if (!_dragging) { Feed(); return; }
            _dragging = false;
            _mood = Mood.Jump;   // slipper: falder ned
            _left = 1.5;
            _jumpV = 0;
            if (_jumpY > 20) Float(Lang.T("unicorn.wee"), B(0xD6, 0x33, 0x84), 11);
        };
        _me.LostMouseCapture += (_, _) =>
        {
            if (!_dragging) return;
            _pressed = _dragging = false;
            _mood = Mood.Jump;
            _left = 1.5;
        };
        _me.RenderTransform = new TransformGroup { Children = { _flip, _tilt, _bob } };
        _timer.Tick += (_, _) => Step(0.033);
        IsVisibleChanged += (_, _) => { if (IsVisible) _timer.Start(); else _timer.Stop(); };
        NewMood();
    }

    #region Tegning

    static SolidColorBrush B(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

    void Build()
    {
        var outline = B(0xE3, 0x9C, 0xC4);
        var hoof = B(0xB9, 0x8F, 0xD8);
        var white = B(0xFF, 0xFF, 0xFF);
        var far = B(0xF6, 0xEA, 0xF3);   // de fjerneste ben lidt mørkere
        var belly = new LinearGradientBrush(Colors.White, Color.FromRgb(0xFF, 0xE3, 0xF0), 90);
        belly.Freeze();
        Brush[] rainbow = [B(0xFF, 0x8F, 0xC4), B(0xFF, 0xB8, 0x6C), B(0xFF, 0xE0, 0x6A), B(0x8F, 0xE3, 0xB0), B(0x86, 0xC5, 0xFF), B(0xB7, 0x9B, 0xFF)];

        Path Stroke(string data, Brush brush, double thickness, Transform? t = null) => new()
        {
            Data = Geometry.Parse(data), Stroke = brush, StrokeThickness = thickness, RenderTransform = t,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        };

        // Hale: flydende regnbuelokker bag kroppen
        var tail = new Canvas { RenderTransform = _tail };
        for (var i = 4; i >= 0; i--)
            tail.Children.Add(Stroke(FormattableString.Invariant($"M 24,{31 + i} C {12 - i},{25 + i * 2} {5 - i},{36 + i * 2} {10 - i * 0.5},{46 + i * 2} C 12,{52 + i} {8 - i},{58 + i} {4 - i},{56 + i}"), rainbow[i], 4.6));
        _me.Children.Add(tail);

        // Silhuet: alle konturer tegnes først (tykke), og fyldet ovenpå, så krop, hals, hoved og ben smelter sammen
        var outlines = new Canvas();
        var fills = new Canvas();
        _me.Children.Add(outlines);
        _me.Children.Add(fills);
        (Path Outline, Path Fill) Part(string data, Brush fill, Transform? t = null)
        {
            var g = Geometry.Parse(data);
            var o = new Path { Data = g, Stroke = outline, StrokeThickness = 2.6, StrokeLineJoin = PenLineJoin.Round, RenderTransform = t };
            var f = new Path { Data = g, Fill = fill, RenderTransform = t };
            outlines.Children.Add(o);
            fills.Children.Add(f);
            return (o, f);
        }

        const string legShape = "M 0,0 L 8,0 C 8,6 7,12 6.6,17 L 1.4,17 C 1,12 0,6 0,0 Z";
        double[] legX = [26, 34, 56, 63];   // 0-1 bagben, 2-3 forben (1 og 3 er de fjerneste)
        var legT = new Transform[4];
        for (var i = 0; i < 4; i++)
        {
            _legs[i] = new RotateTransform(0, 4, 0);
            _legPos[i] = new TranslateTransform(legX[i], 46);
            legT[i] = new TransformGroup { Children = { _legScale, _legs[i], _legPos[i] } };
        }

        Part(legShape, far, legT[1]);
        Part(legShape, far, legT[3]);
        Part("M 22,36 C 20,26 30,22 42,23 L 58,24 C 66,25 72,31 71,39 C 70,48 63,53 54,53 L 34,53 C 25,53 21,46 22,36 Z", belly, _belly);
        (_neckOutline, _neckFill) = Part(NeckData(0.5, 1), white);
        Part("M 66,7 C 70,1 79,0 84,5 C 88,9 90,14 88,18 C 86,21 81,21 76,19 C 71,17 66,15 65,11 Z", white);
        Part("M 69,6 L 69,-3 L 75,4 Z", white);
        Part(legShape, white, legT[0]);
        Part(legShape, white, legT[2]);

        // Ribben der kan ses, når den er helt udsultet
        foreach (var rib in new[] { "M 36,29 Q 33.5,38 36,47", "M 42,28 Q 39.5,38 42,48", "M 48,28 Q 45.5,38 48,48", "M 54,29 Q 51.5,38 54,47" })
            _ribs.Children.Add(new Path { Data = Geometry.Parse(rib), Stroke = outline, StrokeThickness = 1.1, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
        _ribs.RenderTransform = _belly;
        fills.Children.Add(_ribs);

        // Hove
        const string hoofShape = "M 1,16 L 7,16 L 7.6,20 C 7.6,21.2 0.4,21.2 0.4,20 Z";
        for (var i = 0; i < 4; i++)
            (i is 1 or 3 ? outlines : fills).Children.Add(new Path { Data = Geometry.Parse(hoofShape), Fill = hoof, RenderTransform = legT[i] });

        // Indre øre
        _me.Children.Add(new Path { Data = Geometry.Parse("M 70.2,4 L 70.2,0.2 L 73,3.6 Z"), Fill = B(0xFF, 0xC2, 0xDD) });

        // Manke: regnbuelokker ned langs halsen + en lille pandelok
        var mane = new Canvas { RenderTransform = _mane };
        for (var i = 4; i >= 0; i--)
            mane.Children.Add(Stroke(FormattableString.Invariant($"M {70 - i},{3 + i * 1.5} C {62 - i * 2},{4 + i * 2} {60 - i * 2},{14 + i * 2} {55 - i * 1.5},{26 + i * 1.6}"), rainbow[i], 4.8));
        _me.Children.Add(mane);
        _me.Children.Add(Stroke("M 72.5,4 C 75.5,6 76.5,9 74.5,11", rainbow[0], 3.4));

        // Gyldent snoet horn
        var gold = new LinearGradientBrush(Color.FromRgb(0xFF, 0xE9, 0x9A), Color.FromRgb(0xF2, 0xA9, 0x3B), new Point(0, 1), new Point(1, 0));
        gold.Freeze();
        _me.Children.Add(new Path { Data = Geometry.Parse("M 73.5,3.5 L 84,-13 L 78.5,5.5 Z"), Fill = gold, Stroke = B(0xE8, 0xA2, 0x3A), StrokeThickness = 0.6, StrokeLineJoin = PenLineJoin.Round });
        _me.Children.Add(Stroke("M 75,0.6 L 79,1.9 M 77.1,-3.4 L 80.6,-2.4 M 79.2,-7.4 L 81.7,-6.6", Brushes.White, 0.9));

        // Øje med glimt og vipper (blinker samlet)
        var eye = new Canvas { RenderTransform = _eye };
        var pupil = new Ellipse { Width = 4.4, Height = 5.4, Fill = B(0x4A, 0x2A, 0x55) };
        SetLeft(pupil, 78.4); SetTop(pupil, 8.4);
        var shine = new Ellipse { Width = 1.7, Height = 1.7, Fill = Brushes.White };
        SetLeft(shine, 79.6); SetTop(shine, 9.1);
        eye.Children.Add(pupil);
        eye.Children.Add(shine);
        eye.Children.Add(Stroke("M 78.6,9.6 L 76.8,8.4 M 79.2,8.7 L 78.1,6.9", B(0x4A, 0x2A, 0x55), 0.9));
        _me.Children.Add(eye);

        // Kind, næsebor og smil
        var cheek = new Ellipse { Width = 5.2, Height = 3.4, Fill = B(0xFF, 0xB0, 0xD2), Opacity = 0.85 };
        SetLeft(cheek, 80.2); SetTop(cheek, 14.4);
        _me.Children.Add(cheek);
        var nostril = new Ellipse { Width = 1.6, Height = 1.4, Fill = outline };
        SetLeft(nostril, 85.6); SetTop(nostril, 12.6);
        _me.Children.Add(nostril);
        _me.Children.Add(Stroke("M 82.6,17.2 Q 84.6,18.8 86.6,17", outline, 1));
    }

    #endregion

    #region Opførsel

    void NewMood()
    {
        var r = _rnd.NextDouble();
        _mood = r switch
        {
            < 0.38 => Mood.Walk,
            < 0.50 => Mood.Gallop,
            < 0.66 => Mood.Stand,
            < 0.78 => Mood.Jump,
            < 0.90 => Mood.Sit,
            _ => Mood.Sleep,
        };
        _left = _mood switch
        {
            Mood.Walk => 4 + _rnd.NextDouble() * 8,
            Mood.Gallop => 2 + _rnd.NextDouble() * 3,
            Mood.Stand => 2 + _rnd.NextDouble() * 4,
            Mood.Jump => 1.2,
            Mood.Sit => 4 + _rnd.NextDouble() * 5,
            _ => 8 + _rnd.NextDouble() * 10,
        };
        if (_mood == Mood.Jump) { _jumpV = 190 * (1 - 0.4 * _shownFat); Burst("✦", 4); }
        if (_mood is Mood.Walk or Mood.Gallop && _rnd.NextDouble() < 0.3) _dir = -_dir;
    }

    void Step(double dt)
    {
        if (ActualWidth < W * 2) return;
        _t += dt;
        _left -= dt;
        var max = ActualWidth - W - 8;

        // Godbidder går forud for alt andet (den vågner også op for at spise)
        if (_treats.Count > 0 && _mood is not (Mood.Seek or Mood.Chomp or Mood.Dangle) && _jumpY == 0) _mood = Mood.Seek;
        if (_mood == Mood.Dangle) { }   // bliver holdt med musen
        else if (_mood == Mood.Seek) SeekTreat(dt, max);
        else if (_mood == Mood.Chomp) { if (_left <= 0) { if (_treats.Count > 0) _mood = Mood.Seek; else Celebrate(); } }
        else if (_left <= 0 && _jumpY == 0) NewMood();

        var speed = _mood switch { Mood.Walk => 38, Mood.Gallop => 95, Mood.Jump => 55, _ => 0 } * Slow;

        // Motion forbrænder: går den uden at få mad, bliver den langsomt tyndere igen (galop forbrænder mest)
        var burn = _mood switch { Mood.Gallop => 0.035, Mood.Walk or Mood.Jump => 0.016, Mood.Seek when _seekMoving => 0.008, _ => 0 };
        _fat = Math.Max(0, _fat - burn * dt);
        _shownFat += (_fat - _shownFat) * Math.Min(1, dt * 3);   // vokser/skrumper blødt
        // 0 = næsten uhyggeligt tynd (smal stribe, lange pibede ben, ribben), 1 = næsten en kugle med stumpede ben
        _belly.ScaleX = 0.62 + 0.75 * _shownFat;
        _belly.ScaleY = 0.28 + 1.47 * _shownFat;
        var legTop = Math.Min(38 + 15 * _belly.ScaleY - 4, 58);    // benene starter under maven
        _legScale.ScaleX = 0.55 + 0.75 * _shownFat;
        _legScale.ScaleY = (66.5 - legTop) / 20.5;                   // og når altid jorden
        _ribs.Opacity = Math.Clamp((0.22 - _shownFat) / 0.22, 0, 0.9);
        if (Math.Abs(_shownFat - _neckFat) > 0.01)   // halsen tegnes om når tykkelsen ændrer sig
        {
            _neckFat = _shownFat;
            var neck = Geometry.Parse(NeckData(_shownFat, _belly.ScaleX));
            _neckOutline!.Data = neck;
            _neckFill!.Data = neck;
            _mane.ScaleX = 0.4 + 0.6 * Math.Min(1, NeckWidth(_shownFat) / 13);   // manken følger halsen
        }
        for (var i = 0; i < 4; i++)
        {
            _legPos[i].X = 46 + (LegX[i] + 4 - 46) * Math.Min(_belly.ScaleX, 1.05) - 4 * _legScale.ScaleX;
            _legPos[i].Y = legTop;
        }
        _x += speed * _dir * dt;
        if (_x < 8) { _x = 8; _dir = 1; }
        if (_x > max) { _x = max; _dir = -1; }

        // Ben, hoved og hale
        var seekLegs = _mood == Mood.Seek && _seekMoving;
        var legSpeed = _mood switch { Mood.Gallop => 16, Mood.Dangle => 20, Mood.Walk or Mood.Jump => 8, _ => seekLegs ? 13 : 0 };
        _phase += legSpeed * dt;
        var swing = _mood switch { Mood.Gallop => 32, Mood.Dangle => 26, Mood.Walk => 20, _ => seekLegs ? 28 : 0 };   // sprælder i luften
        for (var i = 0; i < 4; i++)
            _legs[i].Angle = _mood == Mood.Sit || _mood == Mood.Sleep
                ? (i < 2 ? -70 : 65)
                : Math.Sin(_phase + (i % 2 == 0 ? 0 : Math.PI) + (i >= 2 ? Math.PI / 2 : 0)) * swing;
        _tail.Angle = Math.Sin(_t * (_mood == Mood.Sleep ? 1 : 4)) * (_mood == Mood.Sleep ? 3 : 12);

        // Hop
        if ((_mood == Mood.Jump || _jumpY > 0) && _mood != Mood.Dangle)
        {
            _jumpV -= 520 * dt;
            _jumpY = Math.Max(0, _jumpY + _jumpV * dt);
            if (_jumpY == 0 && _jumpV < 0) { _jumpV = 0; Burst("✧", 2); }
        }

        var bob = _mood switch
        {
            Mood.Walk => Math.Abs(Math.Sin(_phase)) * 2,
            Mood.Gallop => Math.Abs(Math.Sin(_phase)) * 5,
            Mood.Seek => Math.Abs(Math.Sin(_phase)) * 3,
            Mood.Stand => Math.Sin(_t * 2) * 0.6,
            Mood.Sit or Mood.Sleep => -11,   // sidder lavere
            _ => 0,
        };
        _bob.Y = -bob - _jumpY;
        _tilt.Angle = _mood switch
        {
            Mood.Jump => -Math.Clamp(_jumpV / 25, -8, 8),
            Mood.Sleep => 4,
            Mood.Dangle => Math.Sin(_t * 5) * 7,   // svinger lidt, mens den bliver holdt
            Mood.Chomp => 9 * _dir * Math.Abs(Math.Sin(_t * 14)),   // nikker ned og tygger
            _ => 0,
        };
        _flip.ScaleX = _dir;

        // Blink, og lukkede øjne når den sover
        _blink -= dt;
        if (_blink < 0) _blink = 2.5 + _rnd.NextDouble() * 4;
        _eye.ScaleY = _mood == Mood.Sleep || _blink < 0.12 ? 0.15 : 1;

        // Små drys
        _particle -= dt;
        if (_particle <= 0)
        {
            switch (_mood)
            {
                case Mood.Sleep: Float("z", B(0x9C, 0x7C, 0xC9), 13); _particle = 1.4; break;
                case Mood.Sit: if (_rnd.NextDouble() < 0.5) Float("♥", B(0xFF, 0x6F, 0xAE), 12); _particle = 1.6; break;
                case Mood.Gallop: Float("✦", B(0xFF, 0xC8, 0x57), 9, behind: true); _particle = 0.25; break;
                default: _particle = 0.5; break;
            }
        }

        SetLeft(_me, _x);
        SetTop(_me, Height - H - 2);

        // Skygge på jorden: bliver mindre og lysere når den hopper
        var lift = Math.Clamp(_jumpY / 70, 0, 0.7);
        _shadow.Width = 52 * (1 - lift * 0.5);
        _shadow.Opacity = 1 - lift;
        SetLeft(_shadow, _x + 46 - _shadow.Width / 2 - 4 * _dir);
        SetTop(_shadow, Height - 10);
    }

    // Et lille tegn der svæver op og forsvinder
    void Float(string text, Brush color, double size, bool behind = false)
    {
        var tb = new TextBlock { Text = text, Foreground = color, FontSize = size, FontWeight = FontWeights.Bold, IsHitTestVisible = false };
        var headX = _dir > 0 ? _x + W - 14 : _x + 10;
        var startX = behind ? (_dir > 0 ? _x + 6 : _x + W - 12) : headX;
        SetLeft(tb, startX + _rnd.Next(-4, 5));
        SetTop(tb, Height - H - 4 + _bob.Y + (behind ? 34 : 0));
        var move = new TranslateTransform();
        tb.RenderTransform = move;
        Children.Add(tb);

        var dur = TimeSpan.FromSeconds(behind ? 0.8 : 2.2);
        var up = new DoubleAnimation(0, behind ? -10 : -32, dur);
        var side = new DoubleAnimation(0, (behind ? -_dir * 10 : _rnd.Next(-8, 9)), dur);
        var fade = new DoubleAnimation(1, 0, dur) { BeginTime = TimeSpan.FromSeconds(behind ? 0.2 : 0.8) };
        fade.Completed += (_, _) => Children.Remove(tb);
        move.BeginAnimation(TranslateTransform.YProperty, up);
        move.BeginAnimation(TranslateTransform.XProperty, side);
        tb.BeginAnimation(OpacityProperty, fade);
    }

    void Burst(string text, int n)
    {
        for (var i = 0; i < n; i++) Float(text, B(0xFF, 0xC8, 0x57), 8 + _rnd.Next(0, 5), behind: i % 2 == 0);
    }

    #endregion

    #region Godbidder

    void Feed()
    {
        Float("♥", B(0xFF, 0x6F, 0xAE), 14);
        // Ny mad først når den gamle er spist
        if (_treats.Count > 0 || ActualWidth < W * 2) return;
        var n = _rnd.Next(4, 8);
        for (var i = 0; i < n; i++)
        {
            var x = Math.Clamp(_x + W / 2 + _rnd.Next(-280, 281), 24, ActualWidth - 24);
            SpawnTreat(_rnd.Next(3), x, i * 0.12);
        }
    }

    void SpawnTreat(int kind, double x, double delay)
    {
        FrameworkElement el = kind switch { 0 => Heart(), 1 => Diamond(), _ => Sprinkles() };
        var scale = new ScaleTransform(1.4, 1.4, 8, 14);
        var move = new TranslateTransform(0, -(Height + 80 + _rnd.Next(0, 120)));
        el.RenderTransform = new TransformGroup { Children = { scale, move } };
        el.IsHitTestVisible = false;
        SetLeft(el, x - 8);
        SetTop(el, Height - 22);
        Children.Insert(0, el);   // bag enhjørningen, så det ser ud som om den spiser dem

        var t = new Treat { El = el, Scale = scale, Move = move, X = x };
        _treats.Add(t);
        var fall = new DoubleAnimation(move.Y, 0, TimeSpan.FromSeconds(1 + _rnd.NextDouble() * 0.5))
        {
            BeginTime = TimeSpan.FromSeconds(delay),
            EasingFunction = new BounceEase { Bounces = 2, Bounciness = 3, EasingMode = EasingMode.EaseOut },
        };
        fall.Completed += (_, _) => t.Landed = true;
        move.BeginAnimation(TranslateTransform.YProperty, fall);
    }

    void SeekTreat(double dt, double max)
    {
        var landed = _treats.Where(t => t.Landed).ToList();
        _seekMoving = false;
        if (landed.Count == 0) return;   // venter på at de lander

        // Vælg én godbid og hold fast i den (og i retningen), indtil den er spist
        if (_target is null || !_treats.Contains(_target))
        {
            var center = _x + W / 2;
            _target = landed.OrderBy(t => Math.Abs(t.X - center)).First();
            var dir = _target.X >= center ? 1.0 : -1.0;
            if (MouthX(_target, dir) < 8 || MouthX(_target, dir) > max) dir = -dir;
            _dir = dir;
        }

        // Gå hen så munden er lige over godbidden
        var dx = Math.Clamp(MouthX(_target, _dir), 8, max) - _x;
        if (Math.Abs(dx) < 3)
        {
            Eat(_target);
            _target = null;
            _mood = Mood.Chomp;
            _left = 0.7;
            return;
        }
        _x += Math.Sign(dx) * Math.Min(Math.Abs(dx), 90 * Slow * dt);
        _seekMoving = true;
    }

    // Hvor enhjørningen skal stå, for at munden er over godbidden
    static double MouthX(Treat t, double dir) => dir > 0 ? t.X - 86 : t.X - 6;

    void Eat(Treat t)
    {
        _treats.Remove(t);
        _fat = Math.Min(1, _fat + FatPerTreat);
        var dur = TimeSpan.FromSeconds(0.35);
        var shrink = new DoubleAnimation(1.4, 0, dur);
        shrink.Completed += (_, _) => Children.Remove(t.El);
        t.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
        t.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.4, 0, dur));
        t.Move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -12, dur));
        Float(_rnd.Next(3) == 0 ? Lang.T("unicorn.yum") : Lang.T("unicorn.nom"), B(0xD6, 0x33, 0x84), 10);
    }

    void Celebrate()
    {
        _mood = Mood.Jump;
        _left = 1.4;
        _jumpV = 240 * (1 - 0.4 * _shownFat);
        for (var i = 0; i < 3; i++) Float("♥", B(0xFF, 0x6F, 0xAE), 11 + _rnd.Next(0, 5));
        Burst("✦", 4);
    }

    static Path Heart()
    {
        var fill = new LinearGradientBrush(Color.FromRgb(0xFF, 0x9C, 0xC9), Color.FromRgb(0xFF, 0x4F, 0x98), 90);
        return new Path
        {
            Data = Geometry.Parse("M 8,14 C 0,8 0,2 4,1 C 6,0.5 8,2 8,4 C 8,2 10,0.5 12,1 C 16,2 16,8 8,14 Z"),
            Fill = fill, Stroke = B(0xE2, 0x55, 0x8F), StrokeThickness = 0.6,
        };
    }

    static Canvas Diamond()
    {
        var c = new Canvas { Width = 16, Height = 15 };
        var fill = new LinearGradientBrush(Color.FromRgb(0xB5, 0xF3, 0xFF), Color.FromRgb(0x8C, 0x7C, 0xFF), new Point(0, 0), new Point(1, 1));
        c.Children.Add(new Path { Data = Geometry.Parse("M 4,0 L 12,0 L 16,5 L 8,15 L 0,5 Z"), Fill = fill, Stroke = B(0x7A, 0x6C, 0xE8), StrokeThickness = 0.6 });
        c.Children.Add(new Path { Data = Geometry.Parse("M 0,5 L 16,5 M 4,0 L 6,5 L 8,15 L 10,5 L 12,0"), Stroke = Brushes.White, StrokeThickness = 0.7, Opacity = 0.8 });
        return c;
    }

    Canvas Sprinkles()
    {
        Brush[] colors = [B(0xFF, 0x8F, 0xC4), B(0xFF, 0xB8, 0x6C), B(0xFF, 0xE0, 0x6A), B(0x8F, 0xE3, 0xB0), B(0x86, 0xC5, 0xFF), B(0xB7, 0x9B, 0xFF)];
        var c = new Canvas { Width = 18, Height = 14 };
        for (var i = 0; i < 6; i++)
        {
            var r = new Rectangle
            {
                Width = 7, Height = 2.6, RadiusX = 1.3, RadiusY = 1.3, Fill = colors[i],
                RenderTransform = new RotateTransform(_rnd.Next(-70, 71), 3.5, 1.3),
            };
            SetLeft(r, 1 + _rnd.NextDouble() * 10);
            SetTop(r, 2 + _rnd.NextDouble() * 9);
            c.Children.Add(r);
        }
        return c;
    }

    #endregion
}


