using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DriftClock
{
    public sealed class Settings
    {
        public string LocationName { get; set; }
        public double? Latitude { get; set; }
        public double? Longitude { get; set; }
        public bool Use12Hour { get; set; }
        public bool UseFahrenheit { get; set; }
        public bool ShowWeather { get; set; }
        public bool ShowBattery { get; set; }
        public bool ShowMonthGrid { get; set; }
        public bool ShowEvents { get; set; }
        public string ICalUrl { get; set; }
        public int NightBrightnessPercent { get; set; }
        public int MaxBrightnessPercent { get; set; }
        public int BurnInLevel { get; set; }
        public TimeSpan ManualNightStart { get; set; }
        public TimeSpan ManualNightEnd { get; set; }
        public string ClockFontFamily { get; set; }
        public int ClockScalePercent { get; set; }      // 50-150, scales the clock/cards relative to the screen
        public bool UseBlurBackground { get; set; }
        public int BlurStrengthPercent { get; set; }   // 1-30, captured at saver start
        public int BlurDarkenPercent { get; set; }      // 0-100, 100 = pure black on top

        public Settings()
        {
            ShowWeather = true;
            ShowBattery = true;
            NightBrightnessPercent = 35;
            MaxBrightnessPercent = 100;
            BurnInLevel = BurnIn.Normal;
            ManualNightStart = TimeSpan.FromHours(23);
            ManualNightEnd = TimeSpan.FromHours(7);
            ClockFontFamily = "Bebas Neue";
            ClockScalePercent = 100;
            UseBlurBackground = true;
            BlurStrengthPercent = 40;   // mapped down to a concrete radius at capture time
            BlurDarkenPercent = 70;     // 70% black overlay on the blurred desktop
        }

        public static string DefaultPath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                                    "DriftClock", "settings.ini");
            }
        }

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static Settings Load(string path)
        {
            var s = new Settings();
            Dictionary<string, string> kv;
            try { kv = Read(path); } catch { return s; }

            string v;
            if (kv.TryGetValue("LocationName", out v)) s.LocationName = v;
            double d;
            if (kv.TryGetValue("Latitude", out v) && double.TryParse(v, NumberStyles.Float, Inv, out d)) s.Latitude = d;
            if (kv.TryGetValue("Longitude", out v) && double.TryParse(v, NumberStyles.Float, Inv, out d)) s.Longitude = d;
            s.Use12Hour = Bool(kv, "Use12Hour", s.Use12Hour);
            s.UseFahrenheit = Bool(kv, "UseFahrenheit", s.UseFahrenheit);
            s.ShowWeather = Bool(kv, "ShowWeather", s.ShowWeather);
            s.ShowBattery = Bool(kv, "ShowBattery", s.ShowBattery);
            s.ShowMonthGrid = Bool(kv, "ShowMonthGrid", s.ShowMonthGrid);
            s.ShowEvents = Bool(kv, "ShowEvents", s.ShowEvents);
            int n;
            if (kv.TryGetValue("NightBrightnessPercent", out v) && int.TryParse(v, NumberStyles.Integer, Inv, out n))
                s.NightBrightnessPercent = Math.Max(10, Math.Min(100, n));
            if (kv.TryGetValue("MaxBrightnessPercent", out v) && int.TryParse(v, NumberStyles.Integer, Inv, out n))
                s.MaxBrightnessPercent = Math.Max(20, Math.Min(100, n));
            if (kv.TryGetValue("BurnInLevel", out v) && int.TryParse(v, NumberStyles.Integer, Inv, out n))
                s.BurnInLevel = Math.Max(BurnIn.Off, Math.Min(BurnIn.High, n));
            s.ManualNightStart = Time(kv, "ManualNightStart", s.ManualNightStart);
            s.ManualNightEnd = Time(kv, "ManualNightEnd", s.ManualNightEnd);
            if (kv.TryGetValue("ClockFontFamily", out v) && !string.IsNullOrWhiteSpace(v))
                s.ClockFontFamily = v;
            if (kv.TryGetValue("ClockScalePercent", out v) && int.TryParse(v, NumberStyles.Integer, Inv, out n))
                s.ClockScalePercent = Math.Max(50, Math.Min(150, n));
            s.UseBlurBackground = Bool(kv, "UseBlurBackground", s.UseBlurBackground);
            if (kv.TryGetValue("BlurStrengthPercent", out v) && int.TryParse(v, NumberStyles.Integer, Inv, out n))
                s.BlurStrengthPercent = Math.Max(1, Math.Min(100, n));
            if (kv.TryGetValue("BlurDarkenPercent", out v) && int.TryParse(v, NumberStyles.Integer, Inv, out n))
                s.BlurDarkenPercent = Math.Max(0, Math.Min(100, n));
            if (kv.TryGetValue("ICalUrlProtected", out v) && !string.IsNullOrEmpty(v))
            {
                try
                {
                    s.ICalUrl = Encoding.UTF8.GetString(
                        ProtectedData.Unprotect(Convert.FromBase64String(v), null, DataProtectionScope.CurrentUser));
                }
                catch { s.ICalUrl = null; }
            }
            return s;
        }

        public void Save(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            var sb = new StringBuilder();
            if (LocationName != null) sb.AppendLine("LocationName=" + LocationName.Replace("\r", " ").Replace("\n", " "));
            if (Latitude.HasValue) sb.AppendLine("Latitude=" + Latitude.Value.ToString("R", Inv));
            if (Longitude.HasValue) sb.AppendLine("Longitude=" + Longitude.Value.ToString("R", Inv));
            sb.AppendLine("Use12Hour=" + Use12Hour);
            sb.AppendLine("UseFahrenheit=" + UseFahrenheit);
            sb.AppendLine("ShowWeather=" + ShowWeather);
            sb.AppendLine("ShowBattery=" + ShowBattery);
            sb.AppendLine("ShowMonthGrid=" + ShowMonthGrid);
            sb.AppendLine("ShowEvents=" + ShowEvents);
            sb.AppendLine("NightBrightnessPercent=" + Math.Max(10, Math.Min(100, NightBrightnessPercent)).ToString(Inv));
            sb.AppendLine("MaxBrightnessPercent=" + Math.Max(20, Math.Min(100, MaxBrightnessPercent)).ToString(Inv));
            sb.AppendLine("BurnInLevel=" + Math.Max(BurnIn.Off, Math.Min(BurnIn.High, BurnInLevel)).ToString(Inv));
            sb.AppendLine("ManualNightStart=" + ManualNightStart.ToString(@"hh\:mm", Inv));
            sb.AppendLine("ManualNightEnd=" + ManualNightEnd.ToString(@"hh\:mm", Inv));
            if (!string.IsNullOrWhiteSpace(ClockFontFamily))
                sb.AppendLine("ClockFontFamily=" + ClockFontFamily.Replace("\r", " ").Replace("\n", " "));
            sb.AppendLine("ClockScalePercent=" + Math.Max(50, Math.Min(150, ClockScalePercent)).ToString(Inv));
            sb.AppendLine("UseBlurBackground=" + UseBlurBackground);
            sb.AppendLine("BlurStrengthPercent=" + Math.Max(1, Math.Min(100, BlurStrengthPercent)).ToString(Inv));
            sb.AppendLine("BlurDarkenPercent=" + Math.Max(0, Math.Min(100, BlurDarkenPercent)).ToString(Inv));
            if (!string.IsNullOrWhiteSpace(ICalUrl))
            {
                byte[] enc = ProtectedData.Protect(Encoding.UTF8.GetBytes(ICalUrl.Trim()), null, DataProtectionScope.CurrentUser);
                sb.AppendLine("ICalUrlProtected=" + Convert.ToBase64String(enc));
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        private static Dictionary<string, string> Read(string path)
        {
            var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in File.ReadAllLines(path))
            {
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                kv[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
            }
            return kv;
        }

        private static bool Bool(Dictionary<string, string> kv, string key, bool def)
        {
            string v; bool b;
            return kv.TryGetValue(key, out v) && bool.TryParse(v, out b) ? b : def;
        }

        private static TimeSpan Time(Dictionary<string, string> kv, string key, TimeSpan def)
        {
            string v; TimeSpan t;
            return kv.TryGetValue(key, out v) && TimeSpan.TryParseExact(v, @"hh\:mm", Inv, out t) ? t : def;
        }
    }
}
