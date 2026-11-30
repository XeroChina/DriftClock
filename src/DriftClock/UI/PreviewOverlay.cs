using System;
using System.Drawing;
using System.Windows.Forms;

namespace DriftClock
{
    /// <summary>
    /// Transparent, click-through fullscreen form shown on top of everything while the user tweaks settings.
    /// Mouse clicks pass straight through so the settings dialog behind stays interactive; the user sees the
    /// real clock rendering live as they change values.
    /// </summary>
    internal sealed class PreviewOverlay : Form
    {
        private const int WS_EX_TRANSPARENT = 0x20;
        private const int WS_EX_TOOLWINDOW = 0x80;
        private const int WS_EX_TOPMOST = 0x8;

        private ClockRenderer _renderer;
        private readonly Timer _timer;
        private readonly DateTime _epoch = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private readonly DataService _data;
        private readonly SettingsForm _ownerForm;
        private DateTime _now;
        private ScreenState _state;
        private DriftSample _drift;
        private string _key;
        private string _rendererFontFamily;  // track when the clock font changes so we rebuild
        private Bitmap _blurred;             // captured desktop, recaptured when blur settings change
        private string _blurKey;             // "use|strength" — recapture trigger
        private Rectangle _screenBounds;

        // Flip state
        private const int FlipDurationMs = 500;
        private const int FlipTickMs = 33;
        private bool _flipActive;
        private DateTime _flipStart, _flipFromTime;
        private int _lastMinuteSeen = -1;

        public PreviewOverlay(Settings settings, DataService data, SettingsForm ownerForm)
        {
            _data = data;
            _ownerForm = ownerForm;
            _rendererFontFamily = settings.ClockFontFamily;
            _renderer = new ClockRenderer(settings);

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = Screen.FromControl(ownerForm).Bounds;
            BackColor = Color.Black;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            _data.Start();  // feed live weather/calendar data to the preview

            _timer = new Timer { Interval = 250 };
            _timer.Tick += (s, a) => Tick();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
                return cp;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Bounds = Screen.FromControl(_ownerForm).Bounds;
            _screenBounds = Screen.FromControl(_ownerForm).Bounds;
            RefreshBlur(_ownerForm.CurrentSettings);
            Tick();
            _timer.Start();
        }

        /// <summary>Recaptures the blurred desktop when the toggle or strength changes.</summary>
        private void RefreshBlur(Settings s)
        {
            string key = s.UseBlurBackground + "|" + s.BlurStrengthPercent;
            if (key == _blurKey) return;
            _blurKey = key;
            Bitmap old = _blurred;
            _blurred = s.UseBlurBackground
                ? BlurService.CaptureAndBlur(Math.Max(1, Math.Min(30, s.BlurStrengthPercent / 3 + 3)), downsample: 4)
                : null;
            if (old != null) old.Dispose();
            _key = null;  // force repaint
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _timer.Stop();
            base.OnFormClosing(e);
        }

        private void Tick()
        {
            Settings s = _ownerForm.CurrentSettings;
            RefreshBlur(s);

            // Rebuild the renderer if the font family changed — it's resolved once at construction.
            string currentFont = s.ClockFontFamily;
            if (!string.Equals(currentFont, _rendererFontFamily, StringComparison.OrdinalIgnoreCase))
            {
                _renderer.Dispose();
                var newSettings = _ownerForm.CurrentSettings;
                _renderer = new ClockRenderer(newSettings);
                _rendererFontFamily = currentFont;
                _key = null;
                _flipActive = false;
            }

            DateTime now = DateTime.Now;
            double minutes = Math.Floor((now.ToUniversalTime() - _epoch).TotalMilliseconds / 250.0) * 250.0 / 60000.0;
            DriftSample drift = DriftPath.Sample(minutes, BurnIn.SpeedFactor(_ownerForm.CurrentSettings.BurnInLevel));
            ScreenState state = _data.Current;

            int curMinute = now.Hour * 60 + now.Minute;
            if (_lastMinuteSeen >= 0 && curMinute != _lastMinuteSeen && !_flipActive)
            {
                _flipActive = true;
                _flipStart = now;
                _flipFromTime = _now;
                _timer.Interval = FlipTickMs;
            }
            _lastMinuteSeen = curMinute;

            _now = now;
            _state = state;
            _drift = drift;

            if (_flipActive)
            {
                float progress = (float)(now - _flipStart).TotalMilliseconds / FlipDurationMs;
                if (progress >= 1f) { _flipActive = false; _timer.Interval = 250; }
                Invalidate();
            }
            else
            {
                string key = _renderer.RenderKey(now, state, drift);
                if (_blurred != null)
                    key += "|BD:" + Math.Round(drift.Clock.X, 3) + "," + Math.Round(drift.Clock.Y, 3);
                if (key == _key) return;
                _key = key;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.Black);
            Settings s = _ownerForm.CurrentSettings;
            if (_blurred != null)
            {
                BlurService.DrawBackground(e.Graphics, _blurred, _screenBounds, ClientRectangle,
                                           (float)_drift.Clock.X, (float)_drift.Clock.Y, s.BlurDarkenPercent);
            }
            if (_flipActive)
            {
                float progress = Math.Max(0f, Math.Min(1f, (float)(_now - _flipStart).TotalMilliseconds / FlipDurationMs));
                _renderer.DrawFlip(e.Graphics, ClientRectangle, _now, _flipFromTime, _state, s, _drift, progress);
            }
            else
            {
                _renderer.Draw(e.Graphics, ClientRectangle, _now, _state, s, _drift);
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                _renderer.Dispose();
                if (_blurred != null) { _blurred.Dispose(); _blurred = null; }
                // Don't Stop() the shared DataService — the owner form owns its lifetime.
            }
            base.Dispose(disposing);
        }
    }
}
