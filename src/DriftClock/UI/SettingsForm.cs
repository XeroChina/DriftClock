using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DriftClock
{
    internal sealed class Win32Owner : IWin32Window
    {
        public Win32Owner(IntPtr handle) { Handle = handle; }
        public IntPtr Handle { get; private set; }
    }

    internal sealed class SettingsForm : Form
    {
        private readonly Settings _settings;
        private string _locName;
        private double? _lat, _lon;

        private readonly TextBox _search = new TextBox();
        private readonly Button _searchBtn = new Button();
        private readonly ListBox _results = new ListBox();
        private readonly Label _chosen = new Label();
        private readonly Button _clear = new Button();
        private readonly CheckBox _weather = new CheckBox(), _battery = new CheckBox(), _month = new CheckBox(),
                                  _events = new CheckBox(), _12h = new CheckBox(), _fahrenheit = new CheckBox(),
                                  _blur = new CheckBox();
        private readonly TrackBar _blurStrength = new TrackBar();
        private readonly Label _blurStrengthValue = new Label();
        private readonly TrackBar _blurDarken = new TrackBar();
        private readonly Label _blurDarkenValue = new Label();
        private readonly TextBox _ical = new TextBox();
        private readonly TrackBar _night = new TrackBar();
        private readonly Label _nightValue = new Label();
        private readonly ComboBox _burnIn = new ComboBox();
        private readonly Label _burnInHint = new Label();
        private readonly TrackBar _maxBright = new TrackBar();
        private readonly Label _maxBrightValue = new Label();
        private readonly DateTimePicker _nightFrom = new DateTimePicker(), _nightTo = new DateTimePicker();
        private readonly ComboBox _fontCombo = new ComboBox();
        private readonly TrackBar _size = new TrackBar();
        private readonly Label _sizeValue = new Label();
        private readonly Button _ok = new Button(), _cancel = new Button(), _preview = new Button();
        private readonly float _scale;
        private PreviewOverlay _previewOverlay;
        private readonly DataService _previewData;

        public SettingsForm(Settings settings)
        {
            _settings = settings;
            _locName = settings.LocationName;
            _lat = settings.Latitude;
            _lon = settings.Longitude;

            Text = "DriftClock settings";
            Font = new Font("Segoe UI", 9f);
            // Fonts are rendered at the real monitor DPI, but this fixed pixel layout is not scaled by
            // WinForms (the per-monitor manifest means AutoScaleMode.Dpi never sees a DPI change), so the
            // dialog came out cramped: text was clipped and the track bar grew over the label below it.
            // Scale the layout from the font metrics instead: Segoe UI 9pt is 16px high at 96 DPI.
            _scale = Math.Max(1f, Font.Height / 16f);
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScroll = true;
            var area = Screen.FromControl(this).WorkingArea;
            ClientSize = new Size(S(860), Math.Min(S(600), area.Height - S(24)));

            // Two-column layout — left: location/weather + blur; right: clock display + burn-in.
            // ---- Location & weather (left top) ----
            var gLoc = Grp("Location & weather", 12, 8, 420, 360);
            LblIn(gLoc, "Location (for weather and sunset/sunrise)", 10, 22, 380);
            PlaceIn(gLoc, _search, 10, 46, 322, 24);
            PlaceIn(gLoc, _searchBtn, 340, 45, 70, 26);
            _searchBtn.Text = "Search";
            _searchBtn.Click += (s, e) => RunSearch();
            _search.Enter += (s, e) => AcceptButton = _searchBtn;
            _search.Leave += (s, e) => AcceptButton = _ok;
            PlaceIn(gLoc, _results, 10, 78, 400, 130);
            _results.SelectedIndexChanged += (s, e) => PickResult();
            PlaceIn(gLoc, _chosen, 10, 216, 320, 20);
            PlaceIn(gLoc, _clear, 336, 212, 64, 24);
            _clear.Text = "Clear";
            _clear.Click += (s, e) => { _locName = null; _lat = _lon = null; ShowChosen(); };
            CheckIn(gLoc, _weather, "Show weather", 10, 246);
            CheckIn(gLoc, _fahrenheit, "Fahrenheit (°F)", 216, 246);
            CheckIn(gLoc, _events, "Show calendar events", 10, 270);
            _events.CheckedChanged += (s, e) => _ical.Enabled = _events.Checked;
            LblIn(gLoc, "Calendar link (private iCal / webcal address)", 10, 300, 380);
            PlaceIn(gLoc, _ical, 10, 322, 400, 24);

            // ---- Blur background (left bottom) ----
            var gBlur = Grp("Blur background", 12, 376, 420, 176);
            CheckIn(gBlur, _blur, "Blur desktop behind clock (captured when saver starts)", 10, 20, 400);
            _blur.CheckedChanged += (s, e) => { _blurStrength.Enabled = _blurDarken.Enabled = _blur.Checked; _blurStrengthValue.Enabled = _blurDarkenValue.Enabled = _blur.Checked; };
            LblIn(gBlur, "Blur strength", 30, 50, 200);
            _blurStrength.Minimum = 10;
            _blurStrength.Maximum = 100;
            _blurStrength.TickFrequency = 10; _blurStrength.TickStyle = TickStyle.None;
            PlaceIn(gBlur, _blurStrength, 30, 72, 300, 28);
            PlaceIn(gBlur, _blurStrengthValue, 340, 76, 60, 20);
            _blurStrength.Scroll += (s, e) => _blurStrengthValue.Text = _blurStrength.Value + "%";
            LblIn(gBlur, "Desktop visibility (0 = pure black, higher = more desktop)", 30, 112, 340);
            _blurDarken.Minimum = 0;
            _blurDarken.Maximum = 100;
            _blurDarken.TickFrequency = 10; _blurDarken.TickStyle = TickStyle.None;
            PlaceIn(gBlur, _blurDarken, 30, 134, 300, 28);
            PlaceIn(gBlur, _blurDarkenValue, 340, 138, 60, 20);
            _blurDarken.Scroll += (s, e) => _blurDarkenValue.Text = _blurDarken.Value + "%";

            // ---- Clock display (right top) ----
            var gClock = Grp("Clock display", 440, 8, 408, 200);
            CheckIn(gClock, _battery, "Show battery (if any)", 10, 20);
            CheckIn(gClock, _12h, "12-hour clock", 214, 20);
            CheckIn(gClock, _month, "Show month calendar", 10, 44);
            LblIn(gClock, "Clock font (bundled)", 10, 78, 200);
            _fontCombo.DropDownStyle = ComboBoxStyle.DropDownList;
            foreach (string name in FontLoader.BundledFamilies) _fontCombo.Items.Add(name);
            PlaceIn(gClock, _fontCombo, 10, 100, 388, 24);
            LblIn(gClock, "Clock size", 10, 134, 200);
            _size.Minimum = 50;
            _size.Maximum = 150;
            _size.TickFrequency = 10; _size.TickStyle = TickStyle.None;
            PlaceIn(gClock, _size, 10, 156, 320, 28);
            PlaceIn(gClock, _sizeValue, 340, 160, 58, 20);
            _size.Scroll += (s, e) => _sizeValue.Text = _size.Value + "%";

            // ---- Burn-in protection (right bottom) ----
            var gBurn = Grp("Anti burn-in protection (OLED)", 440, 216, 408, 246);
            _burnIn.DropDownStyle = ComboBoxStyle.DropDownList;
            foreach (string name in BurnIn.LevelNames) _burnIn.Items.Add(name);
            PlaceIn(gBurn, _burnIn, 10, 22, 160, 24);
            _burnInHint.SetBounds(S(180), S(26), S(218), S(20));
            _burnInHint.AutoSize = false;
            gBurn.Controls.Add(_burnInHint);
            _burnIn.SelectedIndexChanged += (s, e) => UpdateBurnInHint();
            LblIn(gBurn, "Maximum clock brightness", 10, 58, 200);
            _maxBright.Minimum = 20;
            _maxBright.Maximum = 100;
            _maxBright.TickFrequency = 10; _maxBright.TickStyle = TickStyle.None;
            PlaceIn(gBurn, _maxBright, 10, 80, 320, 28);
            PlaceIn(gBurn, _maxBrightValue, 340, 84, 58, 20);
            _maxBright.Scroll += (s, e) => _maxBrightValue.Text = _maxBright.Value + "%";
            LblIn(gBurn, "Brightness at night", 10, 120, 200);
            _night.Minimum = 10;
            _night.Maximum = 100;
            _night.TickFrequency = 10; _night.TickStyle = TickStyle.None;
            PlaceIn(gBurn, _night, 10, 142, 320, 28);
            PlaceIn(gBurn, _nightValue, 340, 146, 58, 20);
            _night.Scroll += (s, e) => _nightValue.Text = _night.Value + "%";
            LblIn(gBurn, "Night hours when sunrise/sunset isn't available", 10, 182, 380);
            foreach (var p in new[] { _nightFrom, _nightTo })
            {
                p.Format = DateTimePickerFormat.Custom;
                p.CustomFormat = "HH:mm";
                p.ShowUpDown = true;
            }
            PlaceIn(gBurn, _nightFrom, 10, 206, 70, 24);
            LblIn(gBurn, "to", 88, 210, 24);
            PlaceIn(gBurn, _nightTo, 116, 206, 70, 24);

            // ---- Buttons ----
            Place(_ok, 692, 560, 75, 28);
            _ok.Text = "OK";
            _ok.Click += (s, e) => Save();
            Place(_cancel, 773, 560, 75, 28);
            _cancel.Text = "Cancel";
            _cancel.DialogResult = DialogResult.Cancel;
            Place(_preview, 12, 560, 110, 28);
            _preview.Text = "Preview overlay";
            _preview.Click += (s, e) => TogglePreview();
            AcceptButton = _ok;
            CancelButton = _cancel;

            LoadValues();
            _previewData = new DataService(_settings);
        }

        /// <summary>A live snapshot of whatever the form controls currently say, without writing to disk.</summary>
        public Settings CurrentSettings
        {
            get
            {
                var s = new Settings
                {
                    LocationName = _locName,
                    Latitude = _lat,
                    Longitude = _lon,
                    Use12Hour = _12h.Checked,
                    UseFahrenheit = _fahrenheit.Checked,
                    ShowWeather = _weather.Checked,
                    ShowBattery = _battery.Checked,
                    ShowMonthGrid = _month.Checked,
                    ShowEvents = _events.Checked,
                    ICalUrl = _ical.Text.Trim().Length == 0 ? null : _ical.Text.Trim(),
                    NightBrightnessPercent = _night.Value,
                    MaxBrightnessPercent = _maxBright.Value,
                    BurnInLevel = Math.Max(BurnIn.Off, Math.Min(BurnIn.High, _burnIn.SelectedIndex)),
                    ManualNightStart = _nightFrom.Value.TimeOfDay,
                    ManualNightEnd = _nightTo.Value.TimeOfDay,
                    ClockFontFamily = (string)_fontCombo.SelectedItem,
                    ClockScalePercent = _size.Value,
                    UseBlurBackground = _blur.Checked,
                    BlurStrengthPercent = _blurStrength.Value,
                    // The slider shows desktop visibility; the setting stores its inverse (darken).
                    BlurDarkenPercent = 100 - _blurDarken.Value,
                };
                return s;
            }
        }

        private void TogglePreview()
        {
            if (_previewOverlay != null && _previewOverlay.IsHandleCreated)
            {
                _previewOverlay.Close();
                _previewOverlay.Dispose();
                _previewOverlay = null;
                _preview.Text = "Preview overlay";
                return;
            }
            _previewOverlay = new PreviewOverlay(_settings, _previewData, this);
            _previewOverlay.Show();
            _preview.Text = "Hide preview";
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_previewOverlay != null && _previewOverlay.IsHandleCreated)
            {
                _previewOverlay.Close();
                _previewOverlay.Dispose();
                _previewOverlay = null;
            }
            _previewData.Stop();
            base.OnFormClosing(e);
        }

        private void LoadValues()
        {
            _weather.Checked = _settings.ShowWeather;
            _battery.Checked = _settings.ShowBattery;
            _month.Checked = _settings.ShowMonthGrid;
            _events.Checked = _settings.ShowEvents;
            _12h.Checked = _settings.Use12Hour;
            _fahrenheit.Checked = _settings.UseFahrenheit;
            _ical.Text = _settings.ICalUrl ?? "";
            _ical.Enabled = _events.Checked;
            _burnIn.SelectedIndex = Math.Max(BurnIn.Off, Math.Min(BurnIn.High, _settings.BurnInLevel));
            UpdateBurnInHint();
            _maxBright.Value = Math.Max(20, Math.Min(100, _settings.MaxBrightnessPercent));
            _maxBrightValue.Text = _maxBright.Value + "%";
            _night.Value = Math.Max(10, Math.Min(100, _settings.NightBrightnessPercent));
            _nightValue.Text = _night.Value + "%";
            _nightFrom.Value = DateTime.Today + _settings.ManualNightStart;
            _nightTo.Value = DateTime.Today + _settings.ManualNightEnd;
            _blur.Checked = _settings.UseBlurBackground;
            _blurStrength.Value = Math.Max(10, Math.Min(100, _settings.BlurStrengthPercent));
            _blurStrengthValue.Text = _blurStrength.Value + "%";
            _blurDarken.Value = 100 - Math.Max(0, Math.Min(100, _settings.BlurDarkenPercent));
            _blurDarkenValue.Text = _blurDarken.Value + "%";
            _blurStrength.Enabled = _blurDarken.Enabled = _blur.Checked;
            _blurStrengthValue.Enabled = _blurDarkenValue.Enabled = _blur.Checked;
            _size.Value = Math.Max(50, Math.Min(150, _settings.ClockScalePercent));
            _sizeValue.Text = _size.Value + "%";
            PickFont(_settings.ClockFontFamily);
            ShowChosen();
        }

        /// <summary>Explains what the selected burn-in level actually does to the drift.</summary>
        private void UpdateBurnInHint()
        {
            switch (_burnIn.SelectedIndex)
            {
                case BurnIn.Off:
                    _burnInHint.Text = "clock stays still";
                    break;
                case BurnIn.Low:
                    _burnInHint.Text = "small, slow movement";
                    break;
                case BurnIn.High:
                    _burnInHint.Text = "faster movement";
                    break;
                default:
                    _burnInHint.Text = "moves over the whole screen";
                    break;
            }
        }

        private void PickFont(string preferred)
        {
            if (!string.IsNullOrEmpty(preferred))
            {
                for (int i = 0; i < _fontCombo.Items.Count; i++)
                    if (string.Equals((string)_fontCombo.Items[i], preferred, StringComparison.OrdinalIgnoreCase))
                    {
                        _fontCombo.SelectedIndex = i;
                        return;
                    }
            }
            _fontCombo.SelectedIndex = 0; // first available (bundled default)
        }

        private void ShowChosen()
        {
            _chosen.Text = string.IsNullOrEmpty(_locName) || !_lat.HasValue
                ? "No location selected"
                : "Selected: " + _locName;
        }

        private void RunSearch()
        {
            string q = _search.Text;
            if (string.IsNullOrWhiteSpace(q)) return;
            _searchBtn.Enabled = false;
            _results.Items.Clear();
            _chosen.Text = "Searching…";
            Task.Run(() =>
            {
                List<GeoResult> found = Weather.Search(q);
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)(() =>
                {
                    _searchBtn.Enabled = true;
                    foreach (GeoResult g in found) _results.Items.Add(g);
                    if (found.Count == 0) _chosen.Text = "No results (or you are offline)";
                    else ShowChosen();
                }));
            });
        }

        private void PickResult()
        {
            var g = _results.SelectedItem as GeoResult;
            if (g == null) return;
            _locName = g.Name;
            _lat = g.Latitude;
            _lon = g.Longitude;
            ShowChosen();
        }

        private void Save()
        {
            string url = _ical.Text.Trim();
            if (_events.Checked && url.Length > 0 && !ICal.IsSecureUrl(url))
            {
                MessageBox.Show(this,
                    "The calendar link must start with https:// or webcal://.\n" +
                    "Plain http:// links are not accepted because the link is a secret and would be sent unencrypted.",
                    "DriftClock", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // The cached calendar holds private events: drop it now if the link changed or events were turned off.
            string newUrl = url.Length == 0 ? null : url;
            bool linkChanged = ICal.NormalizeUrl(_settings.ICalUrl) != ICal.NormalizeUrl(newUrl);
            if (linkChanged || !_events.Checked) DataService.DeleteCalendarCache(DataService.DefaultCacheDir);

            _settings.LocationName = _locName;
            _settings.Latitude = _lat;
            _settings.Longitude = _lon;
            _settings.ShowWeather = _weather.Checked;
            _settings.ShowBattery = _battery.Checked;
            _settings.ShowMonthGrid = _month.Checked;
            _settings.ShowEvents = _events.Checked;
            _settings.Use12Hour = _12h.Checked;
            _settings.UseFahrenheit = _fahrenheit.Checked;
            _settings.ICalUrl = url.Length == 0 ? null : url;
            _settings.NightBrightnessPercent = _night.Value;
            _settings.MaxBrightnessPercent = _maxBright.Value;
            _settings.BurnInLevel = Math.Max(BurnIn.Off, Math.Min(BurnIn.High, _burnIn.SelectedIndex));
            _settings.ManualNightStart = _nightFrom.Value.TimeOfDay;
            _settings.ManualNightEnd = _nightTo.Value.TimeOfDay;
            _settings.ClockFontFamily = (string)_fontCombo.SelectedItem;
            _settings.ClockScalePercent = _size.Value;
            _settings.UseBlurBackground = _blur.Checked;
            _settings.BlurStrengthPercent = _blurStrength.Value;
            // The slider shows desktop visibility; the setting stores its inverse (darken).
            _settings.BlurDarkenPercent = 100 - _blurDarken.Value;

            try
            {
                _settings.Save(Settings.DefaultPath);
                DialogResult = DialogResult.OK;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not save settings: " + ex.Message, "DriftClock",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // ---- layout helpers ----------------------------------------------------------------------------------

        private void Add(Control c) { Controls.Add(c); }

        private void Place(Control c, int x, int y, int w, int h)
        {
            c.SetBounds(S(x), S(y), S(w), S(h));
            Controls.Add(c);
        }

        private GroupBox Grp(string text, int x, int y, int w, int h)
        {
            var g = new GroupBox { Text = text, AutoSize = false };
            g.SetBounds(S(x), S(y), S(w), S(h));
            Controls.Add(g);
            return g;
        }

        private void PlaceIn(Control parent, Control c, int x, int y, int w, int h)
        {
            c.SetBounds(S(x), S(y), S(w), S(h));
            parent.Controls.Add(c);
        }

        private Label LblIn(Control parent, string text, int x, int y, int w)
        {
            // AutoSize — the label always fits its own text, so no DPI/scaling combination can clip it.
            var l = new Label { Text = text, AutoSize = true, Left = S(x), Top = S(y) };
            parent.Controls.Add(l);
            return l;
        }

        private void CheckIn(Control parent, CheckBox c, string text, int x, int y, int w = 190)
        {
            c.Text = text;
            c.SetBounds(S(x), S(y), S(w), S(22));
            parent.Controls.Add(c);
        }

        private int S(int value)
        {
            return (int)Math.Round(value * _scale);
        }
    }
}
