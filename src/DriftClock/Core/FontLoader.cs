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
    /// Loads bundled SIL-OFL fonts from embedded resources. Uses PrivateFontCollection.AddMemoryFont
    /// (available since .NET Framework 1.1 — the earlier "not on net48" note was wrong) so we hold real
    /// FontFamily objects, plus the GDI32 AddFontMemResourceEx registration for classic GDI text APIs.
    /// Falls back to a system font if a requested family is not available.
    /// </summary>
    public static class FontLoader
    {
        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr AddFontMemResourceEx(IntPtr pbFont, uint cbFont, IntPtr pdv, [In] ref uint pcFonts);

        private static readonly PrivateFontCollection _collection = new PrivateFontCollection();
        // Memory fonts must stay valid for the lifetime of the collection — keep the pinned buffers forever.
        private static readonly List<GCHandle> _pins = new List<GCHandle>();
        private static readonly Dictionary<string, FontFamily> _byName =
            new Dictionary<string, FontFamily>(StringComparer.OrdinalIgnoreCase);
        private static bool _loaded;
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
            if (_loaded) return;
            lock (_lock)
            {
                if (_loaded) return;
                Assembly asm = Assembly.GetExecutingAssembly();
                foreach (string name in asm.GetManifestResourceNames())
                {
                    if (!name.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)
                        && !name.EndsWith(".otf", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        using (Stream stream = asm.GetManifestResourceStream(name))
                        {
                            if (stream == null) continue;
                            int len = (int)stream.Length;
                            var bytes = new byte[len];
                            stream.Read(bytes, 0, len);

                            var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                            IntPtr ptr = handle.AddrOfPinnedObject();

                            // PrivateFontCollection hands us the FontFamily directly — no name lookup needed.
                            int before = _collection.Families.Length;
                            _collection.AddMemoryFont(ptr, len);

                            // AddMemoryFont requires the buffer to stay valid for the collection's lifetime,
                            // and AddFontMemResourceEx makes the face visible to classic GDI too.
                            _pins.Add(handle);
                            uint numFonts = 0;
                            AddFontMemResourceEx(ptr, (uint)len, IntPtr.Zero, ref numFonts);

                            if (_collection.Families.Length > before)
                            {
                                FontFamily family = _collection.Families[_collection.Families.Length - 1];
                                string friendly = Path.GetFileNameWithoutExtension(name);
                                _byName[friendly] = family;
                                _byName[family.Name] = family;   // the TTF's internal name as well
                            }
                        }
                    }
                    catch
                    {
                        // A single bad font should not take down the whole saver.
                    }
                }
                _loaded = true;
            }
        }

        public static FontFamily Resolve(string preferred)
        {
            EnsureLoaded();

            // 1. exact match against the memory-loaded bundled families
            if (!string.IsNullOrEmpty(preferred))
            {
                FontFamily f;
                if (_byName.TryGetValue(preferred, out f)) return f;
                FontFamily found = TryCreate(preferred);   // installed system font
                if (found != null) return found;
            }
            // 2. bundled defaults
            foreach (string name in BundledFamilies)
            {
                FontFamily f;
                if (_byName.TryGetValue(name, out f)) return f;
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
