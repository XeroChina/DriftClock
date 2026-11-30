using System;
using System.Drawing;
using System.Windows.Forms;

namespace DriftClock
{
    /// <summary>
    /// Fullscreen window for one monitor. The primary monitor draws the clock and drifts it; every other
    /// monitor is pure black.
    /// </summary>
    internal sealed class SaverForm : Form
    {
        private static readonly DateTime Epoch = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        /// <summary>Captured + blurred desktop, shared by all primary screens in multi-monitor setups.</summary>
        private static Bitmap _blurredDesktop;
        private static int _blurRefCount;
        private static readonly object _blurLock = new object();

        private readonly Screen _screen;
        private readonly bool _primary;
        private readonly DataService _data;
        private readonly Settings _settings;
        private readonly float _driftSpeed;
        private ClockRenderer _renderer;
        private Timer _timer;
        private DateTime _now;
        private ScreenState _state;
        private DriftSample _drift;
        private string _key;

        // Flip animation state: active for ~800ms around a minute rollover.
        private const int FlipDurationMs = 800;
        private const int FlipTickMs = 33;  // ~30 fps during the flip
        private bool _flipActive;
        private DateTime _flipStart;
        private DateTime _flipFromTime;
        private int _lastMinuteSeen = -1;
        private bool _forceFlipOnStart = true;  // first frame shows the flip animation so users see it work

        public SaverForm(Screen screen, bool primary, DataService data, Settings settings)
        {
            _screen = screen;
            _primary = primary;
            _data = data;
            _settings = settings;
            _driftSpeed = BurnIn.SpeedFactor(settings.BurnInLevel);

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = screen.Bounds;
            BackColor = Color.Black;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Bounds = _screen.Bounds;

            // Every form's Load runs — but only the primary one (which actually renders content) needs the
            // blurred background, and we only want to capture once regardless of how many screens we have.
            if (_settings.UseBlurBackground)
            {
                lock (_blurLock)
                {
                    _blurRefCount++;
                    if (_blurredDesktop == null)
                    {
                        int strength = Math.Max(1, Math.Min(30, _settings.BlurStrengthPercent / 3 + 3));
                        _blurredDesktop = BlurService.CaptureAndBlur(strength, downsample: 4);
                    }
                }
            }

            if (!_primary) return;

            _renderer = new ClockRenderer(_settings);
            Tick();
            _timer = new Timer { Interval = 250 };
            _timer.Tick += (s, a) => Tick();
            _timer.Start();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Bounds = _screen.Bounds;
            Cursor.Hide();
        }

        private void Tick()
        {
            DateTime now = DateTime.Now;
            double minutes = Math.Floor((now.ToUniversalTime() - Epoch).TotalMilliseconds / 250.0) * 250.0 / 60000.0;
            DriftSample drift = DriftPath.Sample(minutes, _driftSpeed);
            ScreenState state = _data.Current;

            // Force a flip on the very first tick so the animation is visible immediately, not 0-60s later.
            if (_forceFlipOnStart)
            {
                _forceFlipOnStart = false;
                _flipActive = true;
                _flipStart = now;
                // Show the same time for both panels — the user still sees the *animation* even though digits match.
                // We subtract a minute so old/new are guaranteed to differ on every launch.
                _flipFromTime = now.AddMinutes(-1);
                _lastMinuteSeen = now.Hour * 60 + now.Minute;
                if (_timer != null) _timer.Interval = FlipTickMs;  // guard: Tick() can run before _timer is created
            }

            int curMinute = now.Hour * 60 + now.Minute;
            if (_lastMinuteSeen >= 0 && curMinute != _lastMinuteSeen && !_flipActive)
            {
                _flipActive = true;
                _flipStart = now;
                _flipFromTime = now;          // use local 'now', not the stale _now field
                if (_timer != null) _timer.Interval = FlipTickMs;
            }
            _lastMinuteSeen = curMinute;

            _now = now;
            _state = state;
            _drift = drift;

            if (_flipActive)
            {
                float progress = (float)(now - _flipStart).TotalMilliseconds / FlipDurationMs;
                if (progress >= 1f)
                {
                    _flipActive = false;
                    _timer.Interval = 250;
                }
                Invalidate();
            }
            else
            {
                string key = _renderer.RenderKey(now, state, drift);
                // When a blurred desktop is active, the drift image offsets — invalidate whenever drift moves.
                if (_blurredDesktop != null) key += "|BD:" + Math.Round(drift.Clock.X, 3) + "," + Math.Round(drift.Clock.Y, 3);
                if (key == _key) return;
                _key = key;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.Black);
            if (_renderer == null) return;

            // Optional blurred desktop background — drawn first, under everything, and offset by the same
            // drift vector as the clock so the whole picture (including background pixels) moves across the panel.
            if (_blurredDesktop != null)
            {
                DrawBlurredBackground(e.Graphics);
            }

            if (_flipActive)
            {
                float progress = Math.Max(0f, Math.Min(1f, (float)(_now - _flipStart).TotalMilliseconds / FlipDurationMs));
                _renderer.DrawFlip(e.Graphics, ClientRectangle, _now, _flipFromTime,
                                   _state, _settings, _drift, progress);
            }
            else
            {
                _renderer.Draw(e.Graphics, ClientRectangle, _now, _state, _settings, _drift);
            }
        }

        /// <summary>
        /// Draws the captured blurred desktop, offset by the current clock drift, overlaid with a black
        /// mask whose darkness is controlled by <see cref="Settings.BlurDarkenPercent"/>.
        /// </summary>
        private void DrawBlurredBackground(Graphics g)
        {
            Bitmap bm = _blurredDesktop;
            if (bm == null || bm.Width <= 0) return;

            // Offset proportional to drift, scaled up from the normalized [-1, 1] range. A drift amplitude of
            // ~half the screen width keeps the background visibly moving without scrolling past the edges.
            float ampX = ClientSize.Width * 0.3f;
            float ampY = ClientSize.Height * 0.3f;
            float offsetX = (float)_drift.Clock.X * ampX;
            float offsetY = (float)_drift.Clock.Y * ampY;

            // The captured image covers the whole virtual screen — pick out just the portion for *this*
            // form's bounds, shifted by the drift offset, then scale it UNIFORMLY ("cover" mode) so the
            // desktop keeps its original aspect ratio. The uniform scale always covers the client (the
            // overflow is cropped), and the heavy blur hides the crop.
            Rectangle virtualBounds = SystemInformation.VirtualScreen;
            Rectangle target = new Rectangle(_screen.Bounds.X + (int)offsetX, _screen.Bounds.Y + (int)offsetY,
                                             _screen.Bounds.Width, _screen.Bounds.Height);
            Rectangle source = Rectangle.Intersect(target, virtualBounds);
            if (source.IsEmpty) return;

            float k = Math.Max(ClientRectangle.Width / (float)source.Width,
                               ClientRectangle.Height / (float)source.Height);
            int destW = (int)Math.Ceiling(source.Width * k);
            int destH = (int)Math.Ceiling(source.Height * k);
            var dest = new Rectangle((ClientRectangle.Width - destW) / 2,
                                     (ClientRectangle.Height - destH) / 2, destW, destH);

            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            g.DrawImage(bm, dest, source, GraphicsUnit.Pixel);

            // Darken overlay so the time digits stay readable — 0% = original desktop, 100% = pure black.
            int darken = Math.Max(0, Math.Min(100, _settings.BlurDarkenPercent));
            if (darken > 0)
            {
                using (var brush = new SolidBrush(Color.FromArgb(darken * 255 / 100, Color.Black)))
                    g.FillRectangle(brush, ClientRectangle);
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // OnPaint clears; skipping the background pass avoids flicker.
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // Release the static blurred bitmap once no SaverForm instance still needs it.
                lock (_blurLock)
                {
                    if (_blurredDesktop != null && --_blurRefCount <= 0)
                    {
                        _blurredDesktop.Dispose();
                        _blurredDesktop = null;
                        _blurRefCount = 0;
                    }
                }
                if (_timer != null) _timer.Dispose();
                if (_renderer != null) _renderer.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Closes the saver on key presses, clicks, or a real mouse movement anywhere in the process.</summary>
    internal sealed class SaverInput : IMessageFilter
    {
        private const int WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104;
        private const int WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204,
                          WM_MBUTTONDOWN = 0x0207, WM_MOUSEWHEEL = 0x020A, WM_XBUTTONDOWN = 0x020B;

        private readonly ExitDetector _exit = new ExitDetector();

        public bool PreFilterMessage(ref Message m)
        {
            // Automated verification sets DRIFTCLOCK_KEEPALIVE=1 so synthetic input (IME, AHK, automation)
            // can't kill the saver mid-capture. Normal runs are unaffected.
            if (Environment.GetEnvironmentVariable("DRIFTCLOCK_KEEPALIVE") == "1") return false;
            bool quit = false;
            switch (m.Msg)
            {
                case WM_KEYDOWN:
                case WM_SYSKEYDOWN:
                case WM_LBUTTONDOWN:
                case WM_RBUTTONDOWN:
                case WM_MBUTTONDOWN:
                case WM_XBUTTONDOWN:
                case WM_MOUSEWHEEL:
                    quit = _exit.OnKeyOrClick();
                    break;
                case WM_MOUSEMOVE:
                    quit = _exit.OnMouseMove(Cursor.Position);
                    break;
            }
            if (quit) Application.Exit();
            return false;
        }
    }
}
