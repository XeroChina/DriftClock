using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Linq;

namespace DriftClock
{
    /// <summary>
    /// Loads bundled SIL-OFL fonts from embedded resources using the GDI32 AddFontMemResourceEx API
    /// (.NET Framework 4.8 does not have PrivateFontCollection.AddFontMemory which was added in .NET 6).
    /// Falls back to a system font if a requested family is not available.
    /// </summary>
    public static class FontLoader
    {
        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr AddFontMemResourceEx(IntPtr pbFont, uint cbFont, IntPtr pdv, [In] ref uint pcFonts);

        private static readonly HashSet<string> _loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<FontFamily> _embedded = new List<FontFamily>();
        private static readonly List<IntPtr> _handles = new List<IntPtr>();
        private static readonly object _lock = new object();

        /// <summary>
        /// Bundled families we ship. Each maps to the TTF's internal family name, not the filename.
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

        private static void EnsureLoaded()
        {
            if (_loaded.Count > 0) return;
            lock (_lock)
            {
                if (_loaded.Count > 0) return;
                Assembly asm = Assembly.GetExecutingAssembly();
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

                            // Pin the byte array so AddFontMemResourceEx can read it safely across calls.
                            var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                            try
                            {
                                uint numFonts = 0;
                                IntPtr hFont = AddFontMemResourceEx(handle.AddrOfPinnedObject(), (uint)len, IntPtr.Zero, ref numFonts);
                                if (hFont != IntPtr.Zero && numFonts > 0)
                                {
                                    _handles.Add(hFont);
                                    _loaded.Add(friendly);
                                }
                            }
                            finally
                            {
                                handle.Free();
                            }
                        }
                    }
                    catch
                    {
                        // A single bad font should not take down the whole saver.
                    }
                }
            }
        }

        public static FontFamily Resolve(string preferred)
        {
            EnsureLoaded();

            // 1. exact match (font is now registered with GDI, FontFamily ctor should find it)
            if (!string.IsNullOrEmpty(preferred))
            {
                FontFamily found = TryCreate(preferred);
                if (found != null) return found;
            }
            // 2. bundled defaults
            foreach (string name in BundledFamilies)
            {
                FontFamily found = TryCreate(name);
                if (found != null) return found;
            }
            // 3. system fallback
            foreach (string name in SystemFallback)
            {
                FontFamily found = TryCreate(name);
                if (found != null) return found;
            }

            return FontFamily.GenericSansSerif;
        }

        /// <summary>Try to create a FontFamily by name; return null if unavailable.</summary>
        private static FontFamily TryCreate(string name)
        {
            try
            {
                // FontFamily constructor throws ArgumentException for unknown names on some platforms;
                // the InstalledFontCollection lookup is more reliable on net48.
                using (var fc = new InstalledFontCollection())
                    foreach (FontFamily ff in fc.Families)
                        if (string.Equals(ff.Name, name, StringComparison.OrdinalIgnoreCase))
                            return ff;
                // Registered-but-not-in-InstalledFontCollection (AddFontMemResourceEx) — direct ctor.
                return new FontFamily(name);
            }
            catch
            {
                return null;
            }
        }

        public static bool IsAvailable(string name)
        {
            return Resolve(name) != FontFamily.GenericSansSerif;
        }
    }
}
