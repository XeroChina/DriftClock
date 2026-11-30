using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Text;

namespace DriftClock
{
    /// <summary>
    /// Draws layout C: huge clock + date that roams over the whole panel, small dim extras sliding along the
    /// edges. Every element gets its own drift channel so nothing is ever pinned to the same pixels.
    /// </summary>
    public sealed class ClockRenderer : IDisposable
    {
        private const int ClockGray = 200;      // ~#C8C8C8
        private const int DateGray = 150;       // ~#969696: step down from the clock so the hierarchy reads at a glance
        private const int ExtraGray = 112;      // ~#707070
        private const int HighlightGray = 48;   // ~#303030

        private static FontFamily _clockFamily;
        private static FontFamily _textFamily = new FontFamily("Segoe UI");
        private const string SymbolFamily = "Segoe UI Symbol";

        private readonly string _requestedFamily;
        private readonly Dictionary<string, Font> _fonts = new Dictionary<string, Font>();
        private readonly StringFormat _fmt = new StringFormat(StringFormat.GenericTypographic);
        private readonly StringFormat _center = new StringFormat(StringFormat.GenericTypographic);
        private readonly StringFormat _centerH = new StringFormat(StringFormat.GenericTypographic);
        // Last-frame debug values for the keepalive render log.
        private PointF _dbgDrift;
        private float _dbgLeft, _dbgTop;

        public ClockRenderer(Settings settings = null)
        {
            _requestedFamily = settings != null ? settings.ClockFontFamily : null;
            FontFamily resolved = FontLoader.Resolve(_requestedFamily);
            _clockFamily = resolved;
            _fmt.FormatFlags |= StringFormatFlags.NoWrap;
            _center.FormatFlags |= StringFormatFlags.NoWrap;
            _center.Alignment = StringAlignment.Center;
            _center.LineAlignment = StringAlignment.Center;
            _centerH.FormatFlags |= StringFormatFlags.NoWrap;
            _centerH.Alignment = StringAlignment.Center;   // horizontal only — vertical is baseline-math'ed
        }

        public void Dispose()
        {
            foreach (Font f in _fonts.Values) f.Dispose();
            _fonts.Clear();
            _fmt.Dispose();
            _center.Dispose();
            _centerH.Dispose();
        }

        public string RenderKey(DateTime now, ScreenState st, DriftSample drift)
        {
            var sb = new StringBuilder();
            sb.Append(now.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture));
            sb.Append('|').Append(Pos(drift.Clock));
            sb.Append('|').Append(Pos(drift.TopLeft)).Append(Pos(drift.TopRight))
              .Append(Pos(drift.BottomLeft)).Append(Pos(drift.BottomRight));
            if (st == null) return sb.ToString();
            sb.Append('|').Append(st.IsNight ? 'N' : 'D');
            if (st.Weather != null)
                sb.Append("|W").Append(Math.Round(st.Weather.CurrentTemp)).Append(',').Append(st.Weather.WeatherCode)
                  .Append(',').Append(Math.Round(st.Weather.High)).Append(',').Append(st.Weather.Low);
            if (st.BatteryPercent.HasValue) sb.Append("|B").Append(st.BatteryPercent.Value).Append(st.Charging ? "+" : "-");
            if (st.Events != null)
                foreach (EventLine e in st.Events) sb.Append("|E").Append(e.Text);
            return sb.ToString();
        }

        private static string Pos(PointF p)
        {
            return Math.Round(p.X, 3).ToString(CultureInfo.InvariantCulture) + "," +
                   Math.Round(p.Y, 3).ToString(CultureInfo.InvariantCulture) + ";";
        }

        public void Draw(Graphics g, Rectangle b, DateTime now, ScreenState st, Settings s, DriftSample drift)
        {
            if (st == null) st = new ScreenState();
            CultureInfo culture = CultureInfo.CurrentCulture;
            float f = st.IsNight ? Math.Max(10, Math.Min(100, s.NightBrightnessPercent)) / 100f : 1f;
            float cap = Math.Max(20, Math.Min(100, s.MaxBrightnessPercent)) / 100f;
            float clockF = f * cap;

            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float margin = Math.Max(b.Width, b.Height) * 0.02f;
            float ep = Math.Max(6f, b.Height * 0.024f);

            float reach = BurnIn.RangeFactor(s.BurnInLevel);
            ClockLayout layout = MeasureClock(g, b, now, s, culture, margin);
            float roomX = Math.Max(0f, b.Width - 2 * margin - layout.BlockWidth) * reach;
            float roomY = Math.Max(0f, b.Height - 2 * margin - layout.BlockHeight) * reach;
            float freeX = Math.Max(0f, b.Width - 2 * margin - layout.BlockWidth);
            float freeY = Math.Max(0f, b.Height - 2 * margin - layout.BlockHeight);
            float left = margin + (freeX - roomX) / 2f + roomX * Unit(drift.Clock.X);
            float top = margin + (freeY - roomY) / 2f + roomY * Unit(drift.Clock.Y);
            _dbgDrift = drift.Clock; _dbgLeft = left; _dbgTop = top;

            var clockRect = new RectangleF(left, top, layout.BlockWidth, layout.BlockHeight);

            float bandX = b.Width * 0.06f, bandY = b.Height * 0.08f;
            if (s.ShowWeather && st.Weather != null)
            {
                float x = margin + bandX * Unit(drift.TopLeft.X);
                float y = margin + bandY * Unit(drift.TopLeft.Y);
                float k = Fade(WeatherBounds(g, x, y, ep, st.Weather, s), clockRect);
                DrawWeather(g, x, y, ep, st.Weather, s, Gray(ExtraGray, f * k));
            }
            if (s.ShowBattery && st.BatteryPercent.HasValue)
            {
                float right = b.Right - margin - bandX * Unit(drift.TopRight.X);
                float y = margin + bandY * Unit(drift.TopRight.Y);
                float k = Fade(BatteryBounds(g, right, y, ep, st), clockRect);
                DrawBattery(g, right, y, ep, st, Gray(ExtraGray, f * k));
            }
            if (st.Events != null && st.Events.Count > 0)
            {
                float x = margin + bandX * Unit(drift.BottomLeft.X);
                float bottom = b.Bottom - margin - bandY * Unit(drift.BottomLeft.Y);
                float k = Fade(EventsBounds(g, x, bottom, ep, st.Events), clockRect);
                DrawEvents(g, x, bottom, ep, st.Events, Gray(ExtraGray, f * k));
            }
            if (s.ShowMonthGrid)
            {
                float right = b.Right - margin - bandX * Unit(drift.BottomRight.X);
                float bottom = b.Bottom - margin - bandY * Unit(drift.BottomRight.Y);
                float k = Fade(MonthBounds(g, right, bottom, ep, now, culture), clockRect);
                DrawMonth(g, right, bottom, ep, now, culture, f, Gray(ExtraGray, f * k), k);
            }

            DrawClock(g, now, s, layout, left, top, Gray(ClockGray, clockF), Gray(DateGray, clockF), Gray(ExtraGray, clockF));
        }

        /// <summary>
        /// Same layout as <see cref="Draw"/> but the big time digits flip from <paramref name="oldNow"/> to
        /// <paramref name="now"/> with per-digit Solari cards.
        /// <param name="progress">0 = old time fully visible, 1 = new time fully visible.</param>
        public void DrawFlip(Graphics g, Rectangle b, DateTime now, DateTime oldNow,
                             ScreenState st, Settings s, DriftSample drift, float progress)
        {
            if (st == null) st = new ScreenState();
            CultureInfo culture = CultureInfo.CurrentCulture;
            float f = st.IsNight ? Math.Max(10, Math.Min(100, s.NightBrightnessPercent)) / 100f : 1f;
            float cap = Math.Max(20, Math.Min(100, s.MaxBrightnessPercent)) / 100f;
            float clockF = f * cap;

            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float margin = Math.Max(b.Width, b.Height) * 0.02f;
            float ep = Math.Max(6f, b.Height * 0.024f);

            float reach = BurnIn.RangeFactor(s.BurnInLevel);
            ClockLayout layout = MeasureClock(g, b, now, s, culture, margin);
            float roomX = Math.Max(0f, b.Width - 2 * margin - layout.BlockWidth) * reach;
            float roomY = Math.Max(0f, b.Height - 2 * margin - layout.BlockHeight) * reach;
            float freeX = Math.Max(0f, b.Width - 2 * margin - layout.BlockWidth);
            float freeY = Math.Max(0f, b.Height - 2 * margin - layout.BlockHeight);
            float left = margin + (freeX - roomX) / 2f + roomX * Unit(drift.Clock.X);
            float top = margin + (freeY - roomY) / 2f + roomY * Unit(drift.Clock.Y);
            _dbgDrift = drift.Clock; _dbgLeft = left; _dbgTop = top;

            var clockRect = new RectangleF(left, top, layout.BlockWidth, layout.BlockHeight);

            float bandX = b.Width * 0.06f, bandY = b.Height * 0.08f;
            if (s.ShowWeather && st.Weather != null)
            {
                float x = margin + bandX * Unit(drift.TopLeft.X);
                float y = margin + bandY * Unit(drift.TopLeft.Y);
                float k = Fade(WeatherBounds(g, x, y, ep, st.Weather, s), clockRect);
                DrawWeather(g, x, y, ep, st.Weather, s, Gray(ExtraGray, f * k));
            }
            if (s.ShowBattery && st.BatteryPercent.HasValue)
            {
                float right = b.Right - margin - bandX * Unit(drift.TopRight.X);
                float y = margin + bandY * Unit(drift.TopRight.Y);
                float k = Fade(BatteryBounds(g, right, y, ep, st), clockRect);
                DrawBattery(g, right, y, ep, st, Gray(ExtraGray, f * k));
            }
            if (st.Events != null && st.Events.Count > 0)
            {
                float x = margin + bandX * Unit(drift.BottomLeft.X);
                float bottom = b.Bottom - margin - bandY * Unit(drift.BottomLeft.Y);
                float k = Fade(EventsBounds(g, x, bottom, ep, st.Events), clockRect);
                DrawEvents(g, x, bottom, ep, st.Events, Gray(ExtraGray, f * k));
            }
            if (s.ShowMonthGrid)
            {
                float right = b.Right - margin - bandX * Unit(drift.BottomRight.X);
                float bottom = b.Bottom - margin - bandY * Unit(drift.BottomRight.Y);
                float k = Fade(MonthBounds(g, right, bottom, ep, now, culture), clockRect);
                DrawMonth(g, right, bottom, ep, now, culture, f, Gray(ExtraGray, f * k), k);
            }
            DrawFlipDate(g, now, layout, left, top, Gray(DateGray, clockF));

            FlipTime(g, now, oldNow, s, layout, left, top, Gray(ClockGray, clockF), progress);
        }

        private void DrawFlipDate(Graphics g, DateTime now, ClockLayout l, float left, float top, Color dateColor)
        {
            using (var db = new SolidBrush(dateColor))
            {
                g.DrawString(now.ToString("dddd, d MMMM", CultureInfo.CurrentCulture), l.DateFont, db,
                             left + (l.BlockWidth - l.DateSize.Width) / 2f, top + l.CardH + l.Gap, _fmt);
            }
        }

        /// <summary>
        /// Per-digit Solari flip clock. Each character has its own rounded card with a thick BLACK hinge
        /// line across the middle. Top panel rotates DOWN around hinge, bottom panel rotates UP around hinge.
        /// Horizontal scale = |cos θ| and panel brightness = cos θ for edge-on shading.
        ///
        /// Physics model (corrected from earlier version):
        ///   panelH = timeH / 2   (each half-panel height)
        ///   hingeY = innerTop + panelH
        ///   θ = progress * π     (0..180°)
        ///
        ///   For top half (hinge at BOTTOM edge, rotates DOWN):
        ///     visualCenterY = hingeY - (panelH / 2) * cos θ
        ///     This gives: hingeY - panelH/2 at θ=0, hingeY at θ=π/2, hingeY + panelH/2 at θ=π
        ///
        ///   For bottom half (hinge at TOP edge, rotates UP):
        ///     visualCenterY = hingeY + (panelH / 2) * cos θ
        ///     This gives: hingeY + panelH/2 at θ=0, hingeY at θ=π/2, hingeY - panelH/2 at θ=π
        /// </summary>
        private void FlipTime(Graphics g, DateTime now, DateTime oldNow, Settings s, ClockLayout l,
                              float left, float top, Color color, float progress)
        {
            string newTime = now.ToString(s.Use12Hour ? "h\\:mm" : "HH\\:mm", CultureInfo.InvariantCulture);
            string oldTime = oldNow.ToString(s.Use12Hour ? "h\\:mm" : "HH\\:mm", CultureInfo.InvariantCulture);

            // Digit-only cards — the colon gets NO card at all (classic flip-clock look).
            var newDigits = new List<char>();
            foreach (char c in newTime) if (c != ':') newDigits.Add(c);
            var oldDigits = new List<char>();
            foreach (char c in oldTime) if (c != ':') oldDigits.Add(c);

            float cardW = l.CardW, cardH = l.CardH, cardGap = l.CardGap;
            float radius = cardH * 0.055f;
            float hingeW = Math.Max(2f, cardH * 0.018f);

            float rowLeft = left + (l.BlockWidth - l.CardsWidth) / 2f;
            float rowTop = top;

            // ---- Animation math — flipclock-style leaf fall (the ClockLockScreen reference):
            //   • 0..50%  top half: OLD digit folds DOWN into the hinge (cos θ); bottom half: OLD digit STATIC.
            //   • 50%     the leaf passes edge-on at the hinge.
            //   • 50..100% top half: NEW digit unfolds UP out of the hinge; bottom half: NEW digit unfolds
            //     DOWN out of the hinge (sin phase) — like the falling leaf landing and flattening out.
            double angle = progress * Math.PI;
            float cosA = Math.Max(0f, (float)Math.Cos(angle));
            float topScale = Math.Max(0.02f, cosA);
            bool secondHalf = progress >= 0.5f;
            float botScale = secondHalf ? Math.Max(0.02f, (float)Math.Sin((progress - 0.5f) * Math.PI)) : 1f;

            float cursorX = rowLeft;
            for (int j = 0; j < newDigits.Count; j++)
            {
                char newC = newDigits[j];
                // Digits align from the right (minutes/seconds), so a 9:05→10:05 rollover still maps cleanly.
                int oldIdx = oldDigits.Count - (newDigits.Count - j);
                char oldC = oldIdx >= 0 && oldIdx < oldDigits.Count ? oldDigits[oldIdx] : newC;
                char topC = secondHalf ? newC : oldC;
                char botC = secondHalf ? newC : oldC;

                var cardRect = new RectangleF(cursorX, rowTop, cardW, cardH);
                float hingeY = cardRect.Top + cardH / 2f;

                DrawCard(g, cardRect, radius);

                Color topShade = Gray(ColorToGray(color), Math.Max(0.15f, cosA));
                Color botShade = secondHalf ? Gray(ColorToGray(color), Math.Max(0.15f, botScale)) : color;
                DrawFlipPanel(g, cardRect, hingeY, topScale, topC, l, topShade, true);
                DrawFlipPanel(g, cardRect, hingeY, botScale, botC, l, botShade, false);

                // Hinge line on top, spanning the FULL card width, crossing through the digit.
                DrawHinge(g, cardRect, hingeY, hingeW);

                cursorX += cardW + cardGap;
            }

            if (l.Suffix != null)
            {
                using (var br = new SolidBrush(color))
                {
                    Font sf = GetFont(_textFamily, l.SufPx);
                    float sufY = top + cardH * 0.58f;
                    float sufX = rowLeft + l.CardsWidth + l.SufPx * 0.4f;
                    g.DrawString(l.Suffix, sf, br, sufX, sufY, _fmt);
                }
            }
        }

        /// <summary>
        /// One half-panel of a flipping card. The panel FOLDS around the horizontal hinge like a real
        /// Solari leaf: full width is preserved, the content compresses VERTICALLY toward the hinge
        /// (scaleY = |cos θ|, anchored at the hinge line), going edge-on at 90° and unfolding with the
        /// new digit afterwards.
        /// </summary>
        private void DrawFlipPanel(Graphics g, RectangleF cardRect, float hingeY, float scaleY, char ch,
                                   ClockLayout l, Color color, bool top)
        {
            float panelH = cardRect.Height / 2f;
            float clipY = top ? cardRect.Top : cardRect.Top + panelH;
            using (var clip = new Region(new RectangleF(cardRect.Left, clipY, cardRect.Width, panelH)))
            {
                var os = g.Save();
                g.SetClip(clip, CombineMode.Replace);
                // y' = hingeY + (y - hingeY) * scaleY — compress the half-panel toward the hinge line.
                g.TranslateTransform(0f, hingeY);
                g.ScaleTransform(1f, scaleY);
                g.TranslateTransform(0f, -hingeY);
                using (var br = new SolidBrush(color))
                    DrawDigit(g, ch, l.Big, cardRect, br, l.Px);
                g.Restore(os);
            }
        }

        /// <summary>
        /// One flip-clock tile: solid near-black fill with a subtle gray outline. The hinge line is drawn
        /// separately (on top of the digit) by <see cref="DrawHinge"/>.
        /// </summary>
        private static void DrawCard(Graphics g, RectangleF cardRect, float radius)
        {
            using (var cardBg = new SolidBrush(Color.FromArgb(30, 30, 32)))   // #1E1E20 solid
            using (var borderPen = new Pen(Color.FromArgb(70, 70, 74), 1.5f))
            {
                FillRounded(g, cardBg, cardRect, radius);
                DrawRoundedBorder(g, borderPen, cardRect, radius);
            }
        }

        /// <summary>Thin dark hinge line spanning the FULL card width, drawn over the digit.</summary>
        private static void DrawHinge(Graphics g, RectangleF cardRect, float hingeY, float hingeW)
        {
            if (!RectValid(cardRect) || float.IsNaN(hingeY) || hingeW <= 0f) return;
            using (var pen = new Pen(Color.FromArgb(14, 14, 16), hingeW))
                g.DrawLine(pen, cardRect.Left, hingeY, cardRect.Right, hingeY);
        }

        /// <summary>
        /// Draw a digit so its OPTICAL middle sits exactly at the card's middle — where the hinge line
        /// crosses. Line-height centering would place the glyph too high (the line box includes descent
        /// space digits never use), so this positions the baseline explicitly:
        ///   baseline = card middle + cap/2  →  glyph spans [middle - cap/2, middle + cap/2].
        /// </summary>
        private void DrawDigit(Graphics g, char ch, Font font, RectangleF cardRect, Brush brush, float px)
        {
            if (_clockFamily == null)
            {
                g.DrawString(ch.ToString(), font, brush, cardRect, _center);
                return;
            }
            FontStyle style = FontStyle.Bold;
            float em = _clockFamily.GetEmHeight(style);
            float ascent = _clockFamily.GetCellAscent(style) / em * px;
            float cap = CapRatio * px;
            float baselineY = cardRect.Top + cardRect.Height / 2f + cap / 2f;
            float lineTop = baselineY - ascent;
            var pos = new PointF(cardRect.Left + cardRect.Width / 2f, lineTop);
            g.DrawString(ch.ToString(), font, brush, pos, _centerH);
        }

        /// <summary>Stroke-only rounded rect.</summary>
        private static void DrawRoundedBorder(Graphics g, Pen pen, RectangleF r, float radius)
        {
            if (!RectValid(r)) return;
            radius = Math.Max(0.5f, Math.Min(radius, Math.Min(r.Width, r.Height) / 2f));
            float d = radius * 2;
            using (var path = new GraphicsPath())
            {
                path.AddArc(r.Left, r.Top, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                g.DrawPath(pen, path);
            }
        }

        /// <summary>Luminance helper.</summary>
        private static int ColorToGray(Color c)
        {
            return (int)(0.299 * c.R + 0.587 * c.G + 0.114 * c.B);
        }

        private static float Fade(RectangleF extra, RectangleF clock)
        {
            float dx = Math.Max(0f, Math.Max(clock.Left - extra.Right, extra.Left - clock.Right));
            float dy = Math.Max(0f, Math.Max(clock.Top - extra.Bottom, extra.Top - clock.Bottom));
            float d = (float)Math.Sqrt(dx * dx + dy * dy);
            return Math.Max(0f, Math.Min(1f, d / 56f));
        }

        private static float Unit(float v)
        {
            return (v + 1f) * 0.5f;
        }

        // ---- centre ------------------------------------------------------------------------------------------

        private struct ClockLayout
        {
            public Font Big;
            public SizeF TimeSize;
            public string Suffix;
            public float SufPx;
            public float SufW;
            public Font DateFont;
            public SizeF DateSize;
            public float Gap;
            public float BlockWidth;
            public float BlockHeight;
            // Solari card metrics — single source of truth for MeasureClock and both card painters.
            public float CardW;
            public float CardH;
            public float CardGap;
            public float CardsWidth;
            public float Px;
        }

        private ClockLayout MeasureClock(Graphics g, Rectangle b, DateTime now, Settings s, CultureInfo culture, float margin)
        {
            var l = new ClockLayout();
            string time = now.ToString(s.Use12Hour ? "h\\:mm" : "HH\\:mm", CultureInfo.InvariantCulture);
            l.Suffix = null;
            if (s.Use12Hour)
            {
                l.Suffix = now.Hour < 12 ? culture.DateTimeFormat.AMDesignator : culture.DateTimeFormat.PMDesignator;
                if (string.IsNullOrEmpty(l.Suffix)) l.Suffix = now.Hour < 12 ? "AM" : "PM";
            }

            float maxWidth = b.Width - 2 * margin;
            // Bold weight — flip-clock digits are always heavy, matching the classic Solari look.
            // Sized so the card row lands ~35% of screen height at 100%, then scaled by the user's
            // display-size setting (50-150%).
            float px = Math.Min(b.Height * 0.28f, b.Width * 0.24f);
            px *= Math.Max(50, Math.Min(150, s.ClockScalePercent)) / 100f;
            l.Big = GetFont(_clockFamily, px, FontStyle.Bold);
            l.TimeSize = Measure(g, time, l.Big);
            l.SufPx = px * 0.16f;
            l.SufW = l.Suffix == null ? 0 : Measure(g, l.Suffix, GetFont(_textFamily, l.SufPx)).Width + l.SufPx * 0.4f;

            int digitCount = CountDigits(time);
            ComputeCardMetrics(g, ref l, time, px, digitCount);
            while (l.CardsWidth + l.SufW > maxWidth && px > 8)
            {
                px *= 0.92f;
                l.Big = GetFont(_clockFamily, px, FontStyle.Bold);
                l.TimeSize = Measure(g, time, l.Big);
                l.SufPx = px * 0.16f;
                l.SufW = l.Suffix == null ? 0 : Measure(g, l.Suffix, GetFont(_textFamily, l.SufPx)).Width + l.SufPx * 0.4f;
                ComputeCardMetrics(g, ref l, time, px, digitCount);
            }

            float datePx = Math.Max(b.Height * 0.04f, 10f);
            l.DateFont = GetFont(_textFamily, datePx);
            l.DateSize = Measure(g, now.ToString("dddd, d MMMM", culture), l.DateFont);
            while (l.DateSize.Width > maxWidth && datePx > 8)
            {
                datePx *= 0.92f;
                l.DateFont = GetFont(_textFamily, datePx);
                l.DateSize = Measure(g, now.ToString("dddd, d MMMM", culture), l.DateFont);
            }

            // Date sits BELOW the cards (which are taller than the raw text) with real breathing room.
            l.Gap = l.CardH * 0.12f;
            l.BlockWidth = Math.Max(l.CardsWidth + l.SufW, l.DateSize.Width);
            l.BlockHeight = l.CardH + l.Gap + l.DateSize.Height;

            // Automated-capture diagnostics: dump layout metrics so a broken render can be diagnosed
            // from the crash-log-free capture path.
            if (Environment.GetEnvironmentVariable("DRIFTCLOCK_KEEPALIVE") == "1")
            {
                try
                {
                    string line = "[" + DateTime.Now.ToString("HH:mm:ss.fff") + "] px=" + px.ToString("F1")
                        + " family=" + _clockFamily.Name
                        + " time='" + time + "'"
                        + " TimeSize=" + l.TimeSize.Width.ToString("F1") + "x" + l.TimeSize.Height.ToString("F1")
                        + " CardW=" + l.CardW.ToString("F1") + " CardH=" + l.CardH.ToString("F1")
                        + " gap=" + l.CardGap.ToString("F1") + " CardsWidth=" + l.CardsWidth.ToString("F1")
                        + " block=" + l.BlockWidth.ToString("F0") + "x" + l.BlockHeight.ToString("F0")
                        + " drift=" + _dbgDrift.X.ToString("F2") + "," + _dbgDrift.Y.ToString("F2")
                        + " clockPos=" + _dbgLeft.ToString("F0") + "," + _dbgTop.ToString("F0")
                        + " screen=" + b.Width + "x" + b.Height
                        + Environment.NewLine;
                    System.IO.File.AppendAllText(System.IO.Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "DriftClock", "render_debug.log"), line);
                }
                catch { }
            }
            return l;
        }

        private static int CountDigits(string time)
        {
            int n = 0;
            foreach (char c in time) if (c != ':') n++;
            return n;
        }

        /// <summary>Approximate cap-height ratio of a digit glyph vs the em size (Segoe UI family).</summary>
        private const float CapRatio = 0.72f;

        /// <summary>Card sizing: tiles hug the digits (~12% side padding, ~88% vertical fill).
        /// Takes the layout BY REF — ClockLayout is a struct, so by-value would mutate a throwaway copy.</summary>
        private void ComputeCardMetrics(Graphics g, ref ClockLayout l, string time, float px, int digitCount)
        {
            // Defensive: if MeasureString returned empty (font/graphics glitch), fall back to px-derived metrics
            // so the layout stays sane instead of collapsing every digit onto one point.
            if (l.TimeSize.Height <= 0f || float.IsNaN(l.TimeSize.Height))
                l.TimeSize = new SizeF(px * 2.6f, px * 1.15f);

            l.Px = px;

            float digitW = 0f;
            for (char d = '0'; d <= '9'; d++)
                digitW = Math.Max(digitW, Measure(g, d.ToString(), l.Big).Width);
            if (digitW <= 0f || float.IsNaN(digitW)) digitW = l.TimeSize.Height * 0.55f;

            float cap = CapRatio * px;
            l.CardH = cap * 1.14f;                                   // digit fills ~88% of the card height
            l.CardW = Math.Max(digitW * 1.12f, l.CardH * 0.55f);     // ~12% padding per side
            l.CardGap = px * 0.09f;
            l.CardsWidth = digitCount * l.CardW + Math.Max(0, digitCount - 1) * l.CardGap;
        }

        private void DrawClock(Graphics g, DateTime now, Settings s, ClockLayout l, float left, float top,
                               Color clockColor, Color dateColor, Color dimColor)
        {
            using (var db = new SolidBrush(dateColor))
            using (var sb = new SolidBrush(dimColor))
            {
                TextRenderingHint hint = g.TextRenderingHint;
                if (l.TimeSize.Height >= 96f) g.TextRenderingHint = TextRenderingHint.AntiAlias;
                try
                {
                    DrawStaticCards(g, now.ToString(s.Use12Hour ? "h\\:mm" : "HH\\:mm", CultureInfo.InvariantCulture),
                                    l, left, top, clockColor);

                    if (l.Suffix != null)
                    {
                        Font sf = GetFont(_textFamily, l.SufPx);
                        float sy = top + l.CardH * 0.58f;
                        float sufX = left + (l.BlockWidth - l.CardsWidth) / 2f + l.CardsWidth + l.SufPx * 0.4f;
                        g.DrawString(l.Suffix, sf, sb, sufX, sy, _fmt);
                    }
                    g.DrawString(now.ToString("dddd, d MMMM", CultureInfo.CurrentCulture), l.DateFont, db,
                                 left + (l.BlockWidth - l.DateSize.Width) / 2f, top + l.CardH + l.Gap, _fmt);
                }
                finally { g.TextRenderingHint = hint; }
            }
        }

        /// <summary>Static digit cards: full digit centered in each tile, hinge line crossing through it.</summary>
        private void DrawStaticCards(Graphics g, string time, ClockLayout l, float left, float top, Color color)
        {
            float cardW = l.CardW, cardH = l.CardH, cardGap = l.CardGap;
            float radius = cardH * 0.055f;
            float hingeW = Math.Max(2f, cardH * 0.018f);

            float rowLeft = left + (l.BlockWidth - l.CardsWidth) / 2f;
            float cursorX = rowLeft;

            using (var br = new SolidBrush(color))
            {
                foreach (char c in time)
                {
                    if (c == ':') continue;
                    var cardRect = new RectangleF(cursorX, top, cardW, cardH);
                    float hingeY = cardRect.Top + cardH / 2f;

                    DrawCard(g, cardRect, radius);
                    DrawDigit(g, c, l.Big, cardRect, br, l.Px);
                    DrawHinge(g, cardRect, hingeY, hingeW);

                    cursorX += cardW + cardGap;
                }
            }
        }

        // ---- corners -----------------------------------------------------------------------------------------

        private RectangleF WeatherBounds(Graphics g, float x, float y, float ep, WeatherInfo w, Settings s)
        {
            Font text = GetFont(_textFamily, ep);
            Font sym = GetFont(SymbolFamily, ep * 1.25f);
            string body = WeatherBody(w, s);
            float gw = Measure(g, Weather.GlyphFor(w.WeatherCode), sym).Width + ep * 0.5f;
            float bw = Measure(g, body, text).Width;
            return new RectangleF(x, y - ep * 0.1f, gw + bw, ep * 1.4f);
        }

        private static string WeatherBody(WeatherInfo w, Settings s)
        {
            string body = string.Format(CultureInfo.InvariantCulture, "{0}°   ↑{1}° ↓{2}°",
                Whole(w.CurrentTemp), Whole(w.High), Whole(w.Low));
            if (!string.IsNullOrWhiteSpace(s.LocationName)) body += "   " + s.LocationName;
            return body;
        }

        private void DrawWeather(Graphics g, float x, float y, float ep, WeatherInfo w, Settings s, Color c)
        {
            Font text = GetFont(_textFamily, ep);
            Font sym = GetFont(SymbolFamily, ep * 1.25f);
            string glyph = Weather.GlyphFor(w.WeatherCode);
            string body = WeatherBody(w, s);

            using (var br = new SolidBrush(c))
            {
                g.DrawString(glyph, sym, br, x, y - ep * 0.1f, _fmt);
                float gw = Measure(g, glyph, sym).Width + ep * 0.5f;
                g.DrawString(body, text, br, x + gw, y, _fmt);
            }
        }

        private RectangleF BatteryBounds(Graphics g, float right, float y, float ep, ScreenState st)
        {
            Font text = GetFont(_textFamily, ep);
            Font sym = GetFont(SymbolFamily, ep * 1.1f);
            float tw = Measure(g, st.BatteryPercent.Value.ToString(CultureInfo.InvariantCulture) + "%", text).Width;
            float bw = st.Charging ? Measure(g, "⚡", sym).Width + ep * 0.2f : 0f;
            return new RectangleF(right - tw - bw, y, tw + bw, ep * 1.4f);
        }

        private void DrawBattery(Graphics g, float right, float y, float ep, ScreenState st, Color c)
        {
            Font text = GetFont(_textFamily, ep);
            Font sym = GetFont(SymbolFamily, ep * 1.1f);
            string body = st.BatteryPercent.Value.ToString(CultureInfo.InvariantCulture) + "%";
            float tw = Measure(g, body, text).Width;
            string bolt = "⚡";
            float bw = st.Charging ? Measure(g, bolt, sym).Width + ep * 0.2f : 0f;
            float x = right - tw - bw;
            using (var br = new SolidBrush(c))
            {
                if (st.Charging) g.DrawString(bolt, sym, br, x, y, _fmt);
                g.DrawString(body, text, br, x + bw, y, _fmt);
            }
        }

        private RectangleF EventsBounds(Graphics g, float x, float bottom, float ep, List<EventLine> events)
        {
            Font text = GetFont(_textFamily, ep);
            float lineH = ep * 1.5f;
            float w = 0f;
            foreach (EventLine e in events) w = Math.Max(w, Measure(g, e.Text, text).Width);
            return new RectangleF(x, bottom - events.Count * lineH, w, events.Count * lineH);
        }

        private void DrawEvents(Graphics g, float x, float bottom, float ep, List<EventLine> events, Color c)
        {
            Font text = GetFont(_textFamily, ep);
            float lineH = ep * 1.5f;
            float y = bottom - events.Count * lineH;
            using (var br = new SolidBrush(c))
                foreach (EventLine e in events)
                {
                    g.DrawString(e.Text, text, br, x, y, _fmt);
                    y += lineH;
                }
        }

        private struct MonthLayout
        {
            public Font Font;
            public float CellW;
            public float LineH;
            public int Lead;
            public int Days;
            public RectangleF Rect;
        }

        private MonthLayout MeasureMonth(Graphics g, float right, float bottom, float ep, DateTime now, CultureInfo culture)
        {
            var m = new MonthLayout();
            float gp = ep * 0.9f;
            m.Font = GetFont(_textFamily, gp);
            m.CellW = gp * 2.2f;
            m.LineH = gp * 1.55f;

            DateTime first = new DateTime(now.Year, now.Month, 1);
            DayOfWeek firstDow = culture.DateTimeFormat.FirstDayOfWeek;
            m.Lead = ((int)first.DayOfWeek - (int)firstDow + 7) % 7;
            m.Days = DateTime.DaysInMonth(now.Year, now.Month);
            int rows = (m.Lead + m.Days + 6) / 7;

            float gridW = m.CellW * 7, gridH = m.LineH * (rows + 2);
            m.Rect = new RectangleF(right - gridW, bottom - gridH, gridW, gridH);
            return m;
        }

        private RectangleF MonthBounds(Graphics g, float right, float bottom, float ep, DateTime now, CultureInfo culture)
        {
            return MeasureMonth(g, right, bottom, ep, now, culture).Rect;
        }

        private void DrawMonth(Graphics g, float right, float bottom, float ep, DateTime now, CultureInfo culture, float f, Color c, float k)
        {
            MonthLayout m = MeasureMonth(g, right, bottom, ep, now, culture);
            Font font = m.Font;
            float cellW = m.CellW, lineH = m.LineH;
            float x0 = m.Rect.Left, y0 = m.Rect.Top;

            using (var br = new SolidBrush(c))
            using (var todayBg = new SolidBrush(Gray(HighlightGray, f * k)))
            using (var todayFg = new SolidBrush(Gray(ClockGray, f * k)))
            {
                g.DrawString(now.ToString("MMMM yyyy", culture).ToUpper(culture), font, br,
                             new RectangleF(x0, y0, m.Rect.Width, lineH), _center);
                DayOfWeek firstDow = culture.DateTimeFormat.FirstDayOfWeek;
                for (int i = 0; i < 7; i++)
                {
                    var dow = (DayOfWeek)(((int)firstDow + i) % 7);
                    string name = culture.DateTimeFormat.GetAbbreviatedDayName(dow);
                    string initial = string.IsNullOrEmpty(name) ? "" : name.Substring(0, 1).ToUpper(culture);
                    g.DrawString(initial, font, br, new RectangleF(x0 + i * cellW, y0 + lineH, cellW, lineH), _center);
                }
                for (int d = 1; d <= m.Days; d++)
                {
                    int slot = m.Lead + d - 1;
                    var cell = new RectangleF(x0 + (slot % 7) * cellW, y0 + (2 + slot / 7) * lineH, cellW, lineH);
                    bool today = d == now.Day;
                    if (today) FillRounded(g, todayBg, cell, lineH * 0.3f);
                    g.DrawString(d.ToString(CultureInfo.InvariantCulture), font, today ? todayFg : br, cell, _center);
                }
            }
        }

        // ---- helpers -----------------------------------------------------------------------------------------

        private static int Whole(double v)
        {
            return (int)Math.Round(v, MidpointRounding.AwayFromZero);
        }

        private static Color Gray(int v, float f)
        {
            int n = Math.Max(0, Math.Min(255, (int)(v * f + 0.5f)));
            return Color.FromArgb(n, n, n);
        }

        private SizeF Measure(Graphics g, string text, Font font)
        {
            return g.MeasureString(text, font, PointF.Empty, _fmt);
        }

        private Font GetFont(string family, float px, FontStyle style = FontStyle.Regular)
        {
            return GetFont(new FontFamily(family), px, style);
        }

        private Font GetFont(FontFamily family, float px, FontStyle style = FontStyle.Regular)
        {
            string key = family.Name + "|" + Math.Round(px, 1).ToString(CultureInfo.InvariantCulture) + "|" + (int)style;
            Font font;
            if (!_fonts.TryGetValue(key, out font))
                _fonts[key] = font = new Font(family, Math.Max(1f, px), style, GraphicsUnit.Pixel);
            return font;
        }

        /// <summary>True when the rect is finite and usable for path building.</summary>
        private static bool RectValid(RectangleF r)
        {
            return !float.IsNaN(r.X) && !float.IsNaN(r.Y)
                && !float.IsNaN(r.Width) && !float.IsNaN(r.Height)
                && !float.IsInfinity(r.X) && !float.IsInfinity(r.Y)
                && r.Width > 0f && r.Height > 0f;
        }

        private static void FillRounded(Graphics g, Brush brush, RectangleF r, float radius)
        {
            if (!RectValid(r)) return;
            // Clamp radius to half the shorter side — AddArc throws on out-of-range values.
            radius = Math.Max(0.5f, Math.Min(radius, Math.Min(r.Width, r.Height) / 2f));
            float d = radius * 2;
            using (var path = new GraphicsPath())
            {
                path.AddArc(r.Left, r.Top, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                g.FillPath(brush, path);
            }
        }
    }
}
