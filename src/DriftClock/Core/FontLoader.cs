using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Linq;

namespace DriftClock
{
    /// <summary>
    /// Loads bundled SIL-OFL fonts from embedded resources so the clock can look good even on machines that do not
    /// have those fonts installed. Falls back to a system font if a requested family is not available.
    /// </summary>
    public static class FontLoader
    {
        private static readonly PrivateFontCollection _embedded = new PrivateFontCollection();
        private static readonly HashSet<string> _loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly object _lock = new object();

        /// <summary>
        /// Bundled families we ship. Each maps to the resource base name without the folder prefix.
        /// Add a .ttf/.otf under Fonts/ in the project and list it here to make it available.
        /// </summary>
        public static readonly string[] BundledFamilies =
        {
            "Bebas Neue",
            "Share Tech Mono",
            "Orbitron",
        };

        /// <summary>System fonts we use as fallback when nothing else is configured.</summary>
        public static readonly string[] SystemFallback =
        {
            "Segoe UI Variable Display Light",
            "Segoe UI Light",
            "Segoe UI",
        };

        /// <summary>
        /// All font families currently usable — bundled ones first, then a pick of system fonts that look good at
        /// large sizes. Used to populate the settings dropdown.
        /// </summary>
        public static string[] AvailableFamilies
        {
            get
            {
                EnsureLoaded();
                var names = new List<string>(BundledFamilies);
                using (var installed = new InstalledFontCollection())
                {
                    foreach (FontFamily ff in installed.Families)
                    {
                        // Only suggest the ones we'd actually pick by default so the list stays short.
                        if (SystemFallback.Contains(ff.Name, StringComparer.OrdinalIgnoreCase)
                            || ff.Name.StartsWith("Segoe UI Variable"))
                        {
                            names.Add(ff.Name);
                        }
                    }
                }
                return names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }

        /// <summary>
        /// Ensures the embedded fonts are loaded into the PrivateFontCollection, called once before any use.
        /// Safe to call from multiple threads.
        /// </summary>
        private static void EnsureLoaded()
        {
            if (_loaded.Count > 0) return;
            lock (_lock)
            {
                if (_loaded.Count > 0) return;
                Assembly asm = Assembly.GetExecutingAssembly();
                string prefix = asm.GetName().Name + ".Fonts.";
                foreach (string name in asm.GetManifestResourceNames())
                {
                    if (!name.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)
                        && !name.EndsWith(".otf", StringComparison.OrdinalIgnoreCase)) continue;
                    string friendly = Path.GetFileNameWithoutExtension(name);
                    if (_loaded.Contains(friendly)) continue;
                    try
                    {
                        using (Stream stream = asm.GetManifestResourceStream(name))
                        {
                            if (stream == null) continue;
                            int len = (int)stream.Length;
                            var bytes = new byte[len];
                            stream.Read(bytes, 0, len);
                            unsafe
                            {
                                fixed (byte* ptr = bytes)
                                {
                                    _embedded.AddFontMemory((IntPtr)ptr, len);
                                }
                            }
                            _loaded.Add(friendly);
                        }
                    }
                    catch
                    {
                        // A single bad font should not take down the whole saver.
                    }
                }
            }
        }

        /// <summary>
        /// Returns a <see cref="FontFamily"/> for the requested name, falling back through the bundled list
        /// and then the system fallback chain if the exact name is not found.
        /// </summary>
        public static FontFamily Resolve(string preferred)
        {
            EnsureLoaded();
            var all = new List<FontFamily>(_embedded.Families);
            using (var installed = new InstalledFontCollection())
                all.AddRange(installed.Families);

            // 1. exact match
            if (!string.IsNullOrEmpty(preferred))
            {
                foreach (FontFamily ff in all)
                    if (string.Equals(ff.Name, preferred, StringComparison.OrdinalIgnoreCase))
                        return ff;
            }
            // 2. bundled default
            foreach (string name in BundledFamilies)
                foreach (FontFamily ff in all)
                    if (string.Equals(ff.Name, name, StringComparison.OrdinalIgnoreCase))
                        return ff;
            // 3. system fallback
            foreach (string name in SystemFallback)
                foreach (FontFamily ff in all)
                    if (string.Equals(ff.Name, name, StringComparison.OrdinalIgnoreCase))
                        return ff;

            // absolute last resort
            return FontFamily.GenericSansSerif;
        }

        /// <summary>True when the requested family is actually available (embedded or installed).</summary>
        public static bool IsAvailable(string name)
        {
            EnsureLoaded();
            var all = new List<FontFamily>(_embedded.Families);
            using (var installed = new InstalledFontCollection())
                all.AddRange(installed.Families);
            foreach (FontFamily ff in all)
                if (string.Equals(ff.Name, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
