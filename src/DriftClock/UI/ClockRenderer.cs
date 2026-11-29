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

        /// <summary>Changes only when the drawn output would change (minute, position, night, extras content).</summary>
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
            // Three decimals: the drift moves about 20 px per repaint, so a coarser key would freeze the
            // picture in visible steps.
            return Math.Round(p.X, 3).ToString(CultureInfo.InvariantCulture) + "," +
                   Math.Round(p.Y, 3).ToString(CultureInfo.InvariantCulture) + ";";
        }

        public void Draw(Graphics g, Rectangle b, DateTime now, ScreenState st, Settings s, DriftSample drift)
        {
            if (st == null) st = new ScreenState();
            CultureInfo culture = CultureInfo.CurrentCulture;
            float f = st.IsNight ? Math.Max(10, Math.Min(100, s.NightBrightnessPercent)) / 100f : 1f;
            // Daytime ceiling on the clock itself: the night setting dims the whole picture, this one only caps
            // how bright the big digits may get, so a dim clock can be combined with bright corner info.
            float cap = Math.Max(20, Math.Min(100, s.MaxBrightnessPercent)) / 100f;
            float clockF = f * cap;

            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float margin = Math.Max(b.Width, b.Height) * 0.02f;
            float ep = Math.Max(6f, b.Height * 0.024f); // extras font size in px

            // The clock is sized so it still fits when parked against any edge, then it roams the leftover space.
            // The burn-in level decides how much of that leftover space it may use.
            float reach = BurnIn.RangeFactor(s.BurnInLevel);
            ClockLayout layout = MeasureClock(g, b, now, s, culture, margin);
            float roomX = Math.Max(0f, b.Width - 2 * margin - layout.BlockWidth) * reach;
            float roomY = Math.Max(0f, b.Height - 2 * margin - layout.BlockHeight) * reach;
            float freeX = Math.Max(0f, b.Width - 2 * margin - layout.BlockWidth);
            float freeY = Math.Max(0f, b.Height - 2 * margin - layout.BlockHeight);
            float left = margin + (freeX - roomX) / 2f + roomX * Unit(drift.Clock.X);
            float top = margin + (freeY - roomY) / 2f + roomY * Unit(drift.Clock.Y);

            var clockRect = new RectangleF(left, top, layout.BlockWidth, layout.BlockHeight);

            // The corner blocks slide along the edges inside a small band: they stay legible in their corner but
            // never sit on the same pixels for long. They fade out while the clock passes over them, so the big
            // digits always stay readable.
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

            // The clock goes on top of everything, so its strokes always win over the dim corner info.
            DrawClock(g, now, s, layout, left, top, Gray(ClockGray, clockF), Gray(DateGray, clockF), Gray(ExtraGray, clockF));
        }

        /// <summary>
        /// Same layout as <see cref="Draw"/> but the big time digits flip from <paramref name="oldNow"/> to
        /// <paramref name="now"/> using a "top half folds down, bottom half folds up" effect.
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

            // Draw extras and date exactly like the static version — they don't flip.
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
            // Date under the clock stays static during the flip.
            DrawFlipDate(g, now, layout, left, top, Gray(DateGray, clockF));

            // Now the flip itself. Split the time string into a top-half panel and a bottom-half panel.
            // Each half transitions from old time to new time by scaling vertically around the middle line.
            FlipTime(g, now, oldNow, s, layout, left, top, Gray(ClockGray, clockF), progress);
        }

        /// <summary>Draws the date line under the clock (static, not part of the flip).</summary>
        private void DrawFlipDate(Graphics g, DateTime now, ClockLayout l, float left, float top, Color dateColor)
        {
            using (var db = new SolidBrush(dateColor))
            {
                g.DrawString(now.ToString("dddd, d MMMM", CultureInfo.CurrentCulture), l.DateFont, db,
                             left + (l.BlockWidth - l.DateSize.Width) / 2f, top + l.TimeSize.Height + l.Gap, _fmt);
            }
        }

        /// <summary>
        /// Solari-style flip clock: each character (digit or colon) sits in its own rounded card with a
        /// thick BLACK hinge line across the exact middle. Cards have gaps between them and semi-transparent
        /// dark backgrounds so the blurred desktop bleeds through. The top panel of each card rotates down,
        /// the bottom panel rotates up. Horizontal scale follows |cos θ| and panel brightness follows cos θ
        /// so panels disappear into the card as they rotate edge-on.
        /// </summary>
        private void FlipTime(Graphics g, DateTime now, DateTime oldNow, Settings s, ClockLayout l,
                              float left, float top, Color color, float progress)
        {
            string newTime = now.ToString(s.Use12Hour ? "h\\:mm" : "HH\\:mm", CultureInfo.InvariantCulture);
            string oldTime = oldNow.ToString(s.Use12Hour ? "h\\:mm" : "HH\\:mm", CultureInfo.InvariantCulture);
            Font big = l.Big;

            float timeH = l.TimeSize.Height;
            float cardGap = timeH * 0.14f;        // gap between adjacent cards
            float cardPadX = timeH * 0.18f;       // horizontal padding inside each card
            float cardPadY = timeH * 0.10f;       // vertical padding inside each card
            float cardRadius = timeH * 0.06f;     // corner radius
            float hingeW = Math.Max(2f, timeH * 0.025f);  // thick black hinge line

            // Pre-measure each character so we can size and position its card independently.
            var chars = new char[newTime.Length];
            for (int i = 0; i < chars.Length; i++) chars[i] = newTime[i];

            float totalCardsWidth = 0;
            var charWidths = new float[chars.Length];
            var isColon = new bool[chars.Length];
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                isColon[i] = c == ':';
                // Use the same font for all characters, measure the actual glyph width.
                SizeF sz = Measure(g, c.ToString(), big);
                charWidths[i] = sz.Width;
                // Colons are thin — give them a narrower card so they look like spacers, not digits.
                float charBoxW = isColon[i] ? charWidths[i] + 2 * cardPadX * 0.4f
                                            : charWidths[i] + 2 * cardPadX;
                totalCardsWidth += charBoxW;
                if (i > 0) totalCardsWidth += cardGap;
            }

            // Center the whole card row around (left, top) — the original DrawString anchors at left.
            float rowLeft = left + (l.TimeSize.Width - totalCardsWidth) / 2f;
            float timeY = top;

            // ---- Draw cards + hinge lines ----
            double angle = progress * Math.PI;
            float cosA = Math.Max(0f, (float)Math.Cos(angle));   // brightness factor, 1→0
            float swingTop = (float)(Math.Sin(angle) * (timeH / 2.0));
            float swingBot = (float)(Math.Sin(angle) * (timeH / 2.0));
            float scaleX = (float)Math.Abs(Math.Cos(angle));

            float cursorX = rowLeft;
            for (int i = 0; i < chars.Length; i++)
            {
                float w = isColon[i] ? charWidths[i] + 2 * cardPadX * 0.4f
                                     : charWidths[i] + 2 * cardPadX;
                float h = timeH + 2 * cardPadY;
                var cardRect = new RectangleF(cursorX, timeY - cardPadY, w, h);
                float hingeY = cardRect.Top + h / 2f;

                // ---- Card background: semi-transparent dark so the blur shows through ----
                using (var cardBg = new SolidBrush(Color.FromArgb(128, 18, 18, 20)))  // ~50% alpha, near-black
                using (var borderPen = new Pen(Color.FromArgb(90, 60, 60, 64), Math.Max(1f, timeH * 0.01f)))
                using (var hingePen = new Pen(Color.Black, hingeW))
                using (var hingeShadow = new Pen(Color.FromArgb(120, 8, 8, 10), Math.Max(1f, timeH * 0.02f)))
                {
                    FillRounded(g, cardBg, cardRect, cardRadius);

                    // Subtle border — very dark gray outline so cards read against any blur content.
                    DrawRoundedBorder(g, borderPen, cardRect, cardRadius);

                    // Thick BLACK hinge line across the exact middle of the card.
                    // Draw a faint dark shadow under it for depth, then the solid black line on top.
                    g.DrawLine(hingeShadow,
                        cardRect.Left + cardRadius, hingeY + hingeW * 0.4f,
                        cardRect.Right - cardRadius, hingeY + hingeW * 0.4f);
                    g.DrawLine(hingePen,
                        cardRect.Left + cardRadius, hingeY,
                        cardRect.Right - cardRadius, hingeY);
                }

                // ---- Flip panels for this card ----
                float innerX = cardRect.Left + cardPadX;
                float innerTop = cardRect.Top + cardPadY;
                float innerW = cardRect.Width - (isColon[i] ? 2 * cardPadX * 0.4f : 2 * cardPadX);
                float innerH = timeH;
                float innerMid = innerTop + innerH / 2f;

                string topChar = progress < 0.5 ? oldTime[i].ToString() : newTime[i].ToString();
                string botChar = progress < 0.5 ? oldTime[i].ToString() : newTime[i].ToString();

                // Top half: old → new, rotates DOWN around the hinge.
                using (var topClip = new Region(new RectangleF(innerX, innerTop, innerW, innerMid - innerTop)))
                {
                    var os = g.Save();
                    g.SetClip(topClip, CombineMode.Replace);

                    float pivotY = innerMid;
                    float visualCenterY = pivotY + swingTop / 2f;
                    Color tc = Gray(ColorToGray(color), Math.Max(0.15f, cosA));

                    g.TranslateTransform(innerX + innerW / 2f, visualCenterY);
                    g.ScaleTransform(scaleX, 1f);
                    g.TranslateTransform(-(innerX + innerW / 2f), -visualCenterY);

                    using (var br = new SolidBrush(tc))
                        g.DrawString(topChar, big, br, innerX, innerTop, _fmt);

                    g.Restore(os);
                }

                // Bottom half: old → new, rotates UP around the hinge.
                using (var botClip = new Region(new RectangleF(innerX, innerMid, innerW, innerTop + innerH - innerMid)))
                {
                    var os = g.Save();
                    g.SetClip(botClip, CombineMode.Replace);

                    float pivotY = innerMid;
                    float visualCenterY = pivotY - swingBot / 2f;
                    Color bc = Gray(ColorToGray(color), Math.Max(0.15f, cosA));

                    g.TranslateTransform(innerX + innerW / 2f, visualCenterY);
                    g.ScaleTransform(scaleX, 1f);
                    g.TranslateTransform(-(innerX + innerW / 2f), -visualCenterY);

                    using (var br = new SolidBrush(bc))
                        g.DrawString(botChar, big, br, innerX, innerTop, _fmt);

                    g.Restore(os);
                }

                cursorX += w + cardGap;
            }

            // ---- Suffix (AM/PM) — outside the card row, simple static text ----
            if (l.Suffix != null)
            {
                using (var br = new SolidBrush(color))
                {
                    Font sf = GetFont(_textFamily, l.SufPx);
                    float sufY = top + timeH * 0.62f;
                    // Anchor suffix to the right of the last card.
                    float sufX = rowLeft + totalCardsWidth + l.SufPx * 0.4f;
                    g.DrawString(l.Suffix, sf, br, sufX, sufY, _fmt);
                }
            }
        }

        /// <summary>Stroke-only version of FillRounded for card borders.</summary>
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

        /// <summary>1 while the corner block is clear of the clock, 0 when the clock runs over it.</summary>
        private static float Fade(RectangleF extra, RectangleF clock)
        {
            float dx = Math.Max(0f, Math.Max(clock.Left - extra.Right, extra.Left - clock.Right));
            float dy = Math.Max(0f, Math.Max(clock.Top - extra.Bottom, extra.Top - clock.Bottom));
            float d = (float)Math.Sqrt(dx * dx + dy * dy);
            return Math.Max(0f, Math.Min(1f, d / 56f));
        }

        /// <summary>Maps a drift value in [-1, 1] onto the free space.</summary>
        private static float Unit(float v)
        {
            return (v + 1f) * 0.5f;
        }

        // ---- centre ------------------------------------------------------------------------------------------

        /// <summary>Metrics of the clock block: fonts, sizes and the offset of the date under the time.</summary>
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

            // Leave room on both sides so the clock can be parked against either edge without being cut off.
            float maxWidth = b.Width - 2 * margin;
            float px = b.Height * 0.34f;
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
                    // Per-digit Solari cards — always visible (both static and flipping modes).
                    string time = now.ToString(s.Use12Hour ? "h\\:mm" : "HH\\:mm", CultureInfo.InvariantCulture);
                    DrawStaticCards(g, time, l, left, top, clockColor);

                    // Suffix (AM/PM) and date stay outside the card row.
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

        /// <summary>Draw the static (non-flipping) time row as per-digit Solari cards.</summary>
        private void DrawStaticCards(Graphics g, string time, ClockLayout l, float left, float top, Color color)
        {
            Font big = l.Big;
            float timeH = l.TimeSize.Height;
            float cardGap = timeH * 0.14f;
            float cardPadX = timeH * 0.18f;
            float cardPadY = timeH * 0.10f;
            float cardRadius = timeH * 0.06f;
            float hingeW = Math.Max(2f, timeH * 0.025f);

            // ---- Measure each character ----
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

            float rowLeft = left + (l.TimeSize.Width - totalCardsWidth) / 2f;
            float timeY = top;
            float cursorX = rowLeft;

            for (int i = 0; i < chars.Length; i++)
            {
                float w = isColon[i] ? charWidths[i] + 2 * cardPadX * 0.4f
                                     : charWidths[i] + 2 * cardPadX;
                float h = timeH + 2 * cardPadY;
                var cardRect = new RectangleF(cursorX, timeY - cardPadY, w, h);
                float hingeY = cardRect.Top + h / 2f;

                using (var cardBg = new SolidBrush(Color.FromArgb(128, 18, 18, 20)))
                using (var borderPen = new Pen(Color.FromArgb(90, 60, 60, 64), Math.Max(1f, timeH * 0.01f)))
                using (var hingePen = new Pen(Color.Black, hingeW))
                using (var hingeShadow = new Pen(Color.FromArgb(120, 8, 8, 10), Math.Max(1f, timeH * 0.02f)))
                using (var br = new SolidBrush(color))
                {
                    FillRounded(g, cardBg, cardRect, cardRadius);
                    DrawRoundedBorder(g, borderPen, cardRect, cardRadius);

                    g.DrawLine(hingeShadow,
                        cardRect.Left + cardRadius, hingeY + hingeW * 0.4f,
                        cardRect.Right - cardRadius, hingeY + hingeW * 0.4f);
                    g.DrawLine(hingePen,
                        cardRect.Left + cardRadius, hingeY,
                        cardRect.Right - cardRadius, hingeY);

                    // Static text split along the hinge — draw top half text and bottom half text
                    // inside their clipped regions so the hinge line visually bisects the glyph.
                    float innerX = cardRect.Left + cardPadX;
                    float innerTop = cardRect.Top + cardPadY;
                    float innerW = cardRect.Width - (isColon[i] ? 2 * cardPadX * 0.4f : 2 * cardPadX);
                    float innerMid = innerTop + timeH / 2f;
                    string ch = chars[i].ToString();

                    using (var topClip = new Region(new RectangleF(innerX, innerTop, innerW, innerMid - innerTop)))
                    {
                        var os = g.Save();
                        g.SetClip(topClip, CombineMode.Replace);
                        g.DrawString(ch, big, br, innerX, innerTop, _fmt);
                        g.Restore(os);
                    }
                    using (var botClip = new Region(new RectangleF(innerX, innerMid, innerW, timeH - (innerMid - innerTop))))
                    {
                        var os = g.Save();
                        g.SetClip(botClip, CombineMode.Replace);
                        g.DrawString(ch, big, br, innerX, innerTop, _fmt);
                        g.Restore(os);
                    }
                }

                cursorX += w + cardGap;
            }
        }

        // ---- corners -----------------------------------------------------------------------------------------

        /// <summary>Rectangle the weather line occupies, used to fade it when the clock comes close.</summary>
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

        /// <summary>Rectangle the battery readout occupies.</summary>
        private RectangleF BatteryBounds(Graphics g, float right, float y, float ep, ScreenState st)
        {
            Font text = GetFont(_textFamily, ep);
            Font sym = GetFont(SymbolFamily, ep * 1.1f);
            float tw = Measure(g, st.BatteryPercent.Value.ToString(CultureInfo.InvariantCulture) + "%", text).Width;
            float bw = st.Charging ? Measure(g, "⚡", sym).Width + ep * 0.2f : 0f;
            return new RectangleF(right - tw - bw, y, tw + bw, ep * 1.4f);
        }

        /// <summary>Right-aligned at <paramref name="right"/>.</summary>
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

        /// <summary>Rectangle the event list occupies.</summary>
        private RectangleF EventsBounds(Graphics g, float x, float bottom, float ep, List<EventLine> events)
        {
            Font text = GetFont(_textFamily, ep);
            float lineH = ep * 1.5f;
            float w = 0f;
            foreach (EventLine e in events) w = Math.Max(w, Measure(g, e.Text, text).Width);
            return new RectangleF(x, bottom - events.Count * lineH, w, events.Count * lineH);
        }

        /// <summary>Anchored at the bottom-left of the block.</summary>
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

        /// <summary>Metrics of the month grid.</summary>
        private struct MonthLayout
        {
            public Font Font;
            public float CellW;
            public float LineH;
            public int Lead;
            public int Days;
            public RectangleF Rect;   // the whole grid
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

        /// <summary>Rectangle the month grid occupies.</summary>
        private RectangleF MonthBounds(Graphics g, float right, float bottom, float ep, DateTime now, CultureInfo culture)
        {
            return MeasureMonth(g, right, bottom, ep, now, culture).Rect;
        }

        /// <summary>Anchored at the bottom-right of the block.</summary>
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
                // Centered over the columns (the weekday initials and day numbers are centered in their cells too).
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
