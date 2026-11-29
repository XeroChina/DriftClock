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

        public ClockRenderer(Settings settings = null)
        {
            _requestedFamily = settings != null ? settings.ClockFontFamily : null;
            FontFamily resolved = FontLoader.Resolve(_requestedFamily);
            _clockFamily = resolved;
            _fmt.FormatFlags |= StringFormatFlags.NoWrap;
            _center.FormatFlags |= StringFormatFlags.NoWrap;
            _center.Alignment = StringAlignment.Center;
            _center.LineAlignment = StringAlignment.Center;
        }

        public void Dispose()
        {
            foreach (Font f in _fonts.Values) f.Dispose();
            _fonts.Clear();
            _fmt.Dispose();
            _center.Dispose();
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
                             left + (l.BlockWidth - l.DateSize.Width) / 2f, top + l.TimeSize.Height + l.Gap, _fmt);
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
            Font big = l.Big;

            float timeH = l.TimeSize.Height;
            float panelH = timeH / 2f;
            float cardGap = timeH * 0.14f;
            float cardPadX = timeH * 0.18f;
            float cardPadY = timeH * 0.10f;
            float cardRadius = timeH * 0.06f;
            float hingeW = Math.Max(2f, timeH * 0.025f);

            var chars = new char[newTime.Length];
            for (int i = 0; i < chars.Length; i++) chars[i] = newTime[i];
            float totalCardsWidth = 0;
            var charWidths = new float[chars.Length];
            var isColon = new bool[chars.Length];
            for (int i = 0; i < chars.Length; i++)
            {
                isColon[i] = chars[i] == ':';
                charWidths[i] = Measure(g, chars[i].ToString(), big).Width;
                float w = isColon[i] ? charWidths[i] + 2 * cardPadX * 0.4f
                                     : charWidths[i] + 2 * cardPadX;
                totalCardsWidth += w;
                if (i > 0) totalCardsWidth += cardGap;
            }

            float rowLeft = left + (l.BlockWidth - totalCardsWidth) / 2f;
            float timeY = top;

            // ---- Animation math ----
            double angle = progress * Math.PI;
            float cosA = Math.Max(0f, (float)Math.Cos(angle));      // brightness 1→0
            float scaleX = (float)Math.Abs(Math.Cos(angle));        // horizontal shrink 1→0
            float panelHCosA = panelH * 0.5f * cosA;                // reuse in formulas below

            float cursorX = rowLeft;
            for (int i = 0; i < chars.Length; i++)
            {
                float w = isColon[i] ? charWidths[i] + 2 * cardPadX * 0.4f
                                     : charWidths[i] + 2 * cardPadX;
                float h = timeH + 2 * cardPadY;
                var cardRect = new RectangleF(cursorX, timeY - cardPadY, w, h);
                float hingeY = cardRect.Top + h / 2f;

                DrawCard(g, cardRect, cardRadius, hingeY, hingeW);

                float innerX = cardRect.Left + cardPadX;
                float innerTop = cardRect.Top + cardPadY;
                float innerW = cardRect.Width - (isColon[i] ? 2 * cardPadX * 0.4f : 2 * cardPadX);
                // innerMid = innerTop + panelH  (hinge line position in inner coordinates)
                float innerHingeY = innerTop + panelH;

                // Pick which character to show: 0..0.5 old, 0.5..1 new
                char topChar = progress < 0.5 ? oldTime[i] : newTime[i];
                char botChar = progress < 0.5 ? oldTime[i] : newTime[i];

                float dotR = Math.Max(3f, innerW * 0.12f);

                // ---- Top half panel: rotates DOWN around hinge ----
                using (var topClip = new Region(new RectangleF(innerX, innerTop, innerW, innerHingeY - innerTop)))
                {
                    var os = g.Save();
                    g.SetClip(topClip, CombineMode.Replace);

                    float visualCY = innerHingeY - panelHCosA;
                    Color tc = Gray(ColorToGray(color), Math.Max(0.15f, cosA));

                    g.TranslateTransform(innerX + innerW / 2f, visualCY);
                    g.ScaleTransform(scaleX, 1f);
                    g.TranslateTransform(-(innerX + innerW / 2f), -visualCY);

                    using (var br = new SolidBrush(tc))
                    {
                        if (topChar == ':')
                            g.FillEllipse(br, innerX + innerW / 2f - dotR,
                                          innerTop + panelH * 0.30f - dotR,
                                          dotR * 2, dotR * 2);
                        else
                            g.DrawString(topChar.ToString(), big, br, innerX, innerTop, _fmt);
                    }

                    g.Restore(os);
                }

                // ---- Bottom half panel: rotates UP around hinge ----
                using (var botClip = new Region(new RectangleF(innerX, innerHingeY, innerW, innerTop + timeH - innerHingeY)))
                {
                    var os = g.Save();
                    g.SetClip(botClip, CombineMode.Replace);

                    float visualCY = innerHingeY + panelHCosA;
                    Color bc = Gray(ColorToGray(color), Math.Max(0.15f, cosA));

                    g.TranslateTransform(innerX + innerW / 2f, visualCY);
                    g.ScaleTransform(scaleX, 1f);
                    g.TranslateTransform(-(innerX + innerW / 2f), -visualCY);

                    using (var br = new SolidBrush(bc))
                    {
                        if (botChar == ':')
                            g.FillEllipse(br, innerX + innerW / 2f - dotR,
                                          innerTop + panelH * 1.30f - dotR,
                                          dotR * 2, dotR * 2);
                        else
                            g.DrawString(botChar.ToString(), big, br, innerX, innerTop, _fmt);
                    }

                    g.Restore(os);
                }

                cursorX += w + cardGap;
            }

            if (l.Suffix != null)
            {
                using (var br = new SolidBrush(color))
                {
                    Font sf = GetFont(_textFamily, l.SufPx);
                    float sufY = top + timeH * 0.62f;
                    float sufX = rowLeft + totalCardsWidth + l.SufPx * 0.4f;
                    g.DrawString(l.Suffix, sf, br, sufX, sufY, _fmt);
                }
            }
        }

        /// <summary>
        /// Draw one Solari card — the classic flip-clock tile:
        ///   • Solid dark gray fill (#2A2A2C) so cards read clearly against any background
        ///   • Darker outline
        ///   • A visible hinge GAP down the exact middle: a dark shadow band with a slightly lighter
        ///     line across it (this is what makes Solari cards look like two physical panels that meet)
        ///
        /// Visual reference: https://upload.wikimedia.org/wikipedia/commons/6/6f/Solari-Budikus_Uhr.JPG
        /// </summary>
        private static void DrawCard(Graphics g, RectangleF cardRect, float radius, float hingeY, float hingeW)
        {
            // Solid fill — not transparent. Cards must punch through whatever is behind them.
            using (var cardBg = new SolidBrush(Color.FromArgb(42, 42, 44)))   // #2A2A2C
            using (var borderPen = new Pen(Color.FromArgb(12, 12, 14), Math.Max(1.5f, hingeW * 0.45f)))
            using (var hingeGap = new SolidBrush(Color.FromArgb(0, 0, 0)))      // pure black gap
            using (var hingeLine = new Pen(Color.FromArgb(55, 55, 58), Math.Max(1f, hingeW * 0.35f)))
            {
                FillRounded(g, cardBg, cardRect, radius);

                // Outline — very dark, nearly black, so each card is crisply separated from neighbors
                // and from whatever the blurred desktop shows behind it.
                DrawRoundedBorder(g, borderPen, cardRect, radius);

                // The "hinge" is a 3-part structure:
                //   1. A thick black band (the physical gap between upper and lower panels)
                //   2. A thin light line across the TOP of that band (edge of the lower panel catching light)
                //   3. A thin dark line across the BOTTOM of that band (underside shadow of the upper panel)
                float gapH = hingeW * 3.2f;           // total hinge band height
                float gapTop = hingeY - gapH / 2f;
                float gapBottom = hingeY + gapH / 2f;
                var gapRect = new RectangleF(cardRect.Left + radius, gapTop, cardRect.Width - 2 * radius, gapH);
                g.FillRectangle(hingeGap, gapRect);

                // Light top edge — where the lower panel's top surface catches ambient light
                g.DrawLine(hingeLine, gapRect.Left, gapTop + hingeW * 0.4f, gapRect.Right, gapTop + hingeW * 0.4f);
                // Dark bottom edge — shadow under the upper panel
                using (var shadowPen = new Pen(Color.FromArgb(10, 10, 12), Math.Max(1f, hingeW * 0.5f)))
                    g.DrawLine(shadowPen, gapRect.Left, gapBottom - hingeW * 0.3f, gapRect.Right, gapBottom - hingeW * 0.3f);
            }
        }

        /// <summary>Stroke-only rounded rect.</summary>
        private static void DrawRoundedBorder(Graphics g, Pen pen, RectangleF r, float radius)
        {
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
            // Initial font: ~22% of shorter screen dimension. Caps out on 4K ultrawides so cards don't
            // stretch edge-to-edge horizontally, and on tall portrait panels the cap keeps them roomy.
            float px = Math.Min(b.Height * 0.22f, b.Width * 0.20f);
            l.Big = GetFont(_clockFamily, px);
            l.TimeSize = Measure(g, time, l.Big);
            l.SufPx = px * 0.16f;
            l.SufW = l.Suffix == null ? 0 : Measure(g, l.Suffix, GetFont(_textFamily, l.SufPx)).Width + l.SufPx * 0.4f;
            while (l.TimeSize.Width + l.SufW > maxWidth && px > 8)
            {
                px *= 0.92f;
                l.Big = GetFont(_clockFamily, px);
                l.TimeSize = Measure(g, time, l.Big);
                l.SufPx = px * 0.16f;
                l.SufW = l.Suffix == null ? 0 : Measure(g, l.Suffix, GetFont(_textFamily, l.SufPx)).Width + l.SufPx * 0.4f;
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

            l.Gap = l.TimeSize.Height * -0.06f;
            l.BlockWidth = Math.Max(l.TimeSize.Width + l.SufW, l.DateSize.Width);
            l.BlockHeight = l.TimeSize.Height + l.Gap + l.DateSize.Height;
            return l;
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
                        float sy = top + l.TimeSize.Height * 0.62f;
                        float sufX = left + l.TimeSize.Width + l.SufPx * 0.4f;
                        g.DrawString(l.Suffix, sf, sb, sufX, sy, _fmt);
                    }
                    g.DrawString(now.ToString("dddd, d MMMM", CultureInfo.CurrentCulture), l.DateFont, db,
                                 left + (l.BlockWidth - l.DateSize.Width) / 2f, top + l.TimeSize.Height + l.Gap, _fmt);
                }
                finally { g.TextRenderingHint = hint; }
            }
        }

        /// <summary>Static per-digit Solari cards (no animation).</summary>
        private void DrawStaticCards(Graphics g, string time, ClockLayout l, float left, float top, Color color)
        {
            Font big = l.Big;
            float timeH = l.TimeSize.Height;
            float panelH = timeH / 2f;
            float cardGap = timeH * 0.14f;
            float cardPadX = timeH * 0.18f;
            float cardPadY = timeH * 0.10f;
            float cardRadius = timeH * 0.06f;
            float hingeW = Math.Max(2f, timeH * 0.025f);

            var chars = new char[time.Length];
            for (int i = 0; i < chars.Length; i++) chars[i] = time[i];
            float totalCardsWidth = 0;
            var charWidths = new float[chars.Length];
            var isColon = new bool[chars.Length];
            for (int i = 0; i < chars.Length; i++)
            {
                isColon[i] = chars[i] == ':';
                charWidths[i] = Measure(g, chars[i].ToString(), big).Width;
                float w = isColon[i] ? charWidths[i] + 2 * cardPadX * 0.4f
                                     : charWidths[i] + 2 * cardPadX;
                totalCardsWidth += w;
                if (i > 0) totalCardsWidth += cardGap;
            }

            float rowLeft = left + (l.BlockWidth - totalCardsWidth) / 2f;
            float timeY = top;
            float cursorX = rowLeft;

            for (int i = 0; i < chars.Length; i++)
            {
                float w = isColon[i] ? charWidths[i] + 2 * cardPadX * 0.4f
                                     : charWidths[i] + 2 * cardPadX;
                float h = timeH + 2 * cardPadY;
                var cardRect = new RectangleF(cursorX, timeY - cardPadY, w, h);
                float hingeY = cardRect.Top + h / 2f;

                DrawCard(g, cardRect, cardRadius, hingeY, hingeW);

                float innerX = cardRect.Left + cardPadX;
                float innerTop = cardRect.Top + cardPadY;
                float innerW = cardRect.Width - (isColon[i] ? 2 * cardPadX * 0.4f : 2 * cardPadX);
                float innerHingeY = innerTop + panelH;
                string ch = chars[i].ToString();
                bool isDot = chars[i] == ':';
                float dotR = Math.Max(3f, innerW * 0.12f);

                using (var br = new SolidBrush(color))
                using (var topClip = new Region(new RectangleF(innerX, innerTop, innerW, innerHingeY - innerTop)))
                using (var botClip = new Region(new RectangleF(innerX, innerHingeY, innerW, innerTop + timeH - innerHingeY)))
                {
                    var os1 = g.Save();
                    g.SetClip(topClip, CombineMode.Replace);
                    if (isDot)
                        g.FillEllipse(br, innerX + innerW / 2f - dotR,
                                      innerTop + panelH * 0.30f - dotR,
                                      dotR * 2, dotR * 2);
                    else
                        g.DrawString(ch, big, br, innerX, innerTop, _fmt);
                    g.Restore(os1);

                    var os2 = g.Save();
                    g.SetClip(botClip, CombineMode.Replace);
                    if (isDot)
                        g.FillEllipse(br, innerX + innerW / 2f - dotR,
                                      innerTop + panelH * 1.30f - dotR,
                                      dotR * 2, dotR * 2);
                    else
                        g.DrawString(ch, big, br, innerX, innerTop, _fmt);
                    g.Restore(os2);
                }

                cursorX += w + cardGap;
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

        private Font GetFont(string family, float px)
        {
            return GetFont(new FontFamily(family), px);
        }

        private Font GetFont(FontFamily family, float px)
        {
            string key = family.Name + "|" + Math.Round(px, 1).ToString(CultureInfo.InvariantCulture);
            Font font;
            if (!_fonts.TryGetValue(key, out font))
                _fonts[key] = font = new Font(family, Math.Max(1f, px), FontStyle.Regular, GraphicsUnit.Pixel);
            return font;
        }

        private static void FillRounded(Graphics g, Brush brush, RectangleF r, float radius)
        {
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
