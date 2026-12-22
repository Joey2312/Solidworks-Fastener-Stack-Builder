// SiteFiles.cs
// Pure I/O (no SolidWorks or WinForms types): the website's STEP library, shipped with the add-in in its step\ folder.
// Fully offline: nothing is ever downloaded.
using System;
using System.IO;
using System.IO.Compression;

namespace FsbSolidWorksAddin
{
    public static class SiteFiles
    {
        /// <summary>%LOCALAPPDATA%\FsbSolidWorksAddin: log, WebView2 profile, imported parts. Settable for the test.</summary>
        public static string CacheRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FsbSolidWorksAddin");

        /// <summary>The site's step\ folder, copied next to the add-in DLL by tools\BundleSite.ps1 and MakeZip.ps1. Settable for the test.</summary>
        public static string StepRoot = Path.Combine(Path.GetDirectoryName(typeof(SiteFiles).Assembly.Location), "step");

        /// <summary>The local file for step/&lt;relative&gt;; throws when the library does not have it.</summary>
        public static string Step(string relative)
        {
            string local = Path.Combine(StepRoot, Normalize(relative).Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(local) && File.Exists(local + ".gz")) return Unpack(local + ".gz", relative);
            if (!File.Exists(local)) throw new FileNotFoundException("step/" + relative + " is not in the add-in's STEP library (" + StepRoot + ").");
            return local;
        }

        /// <summary>The threaded parts ship compressed (x.step.gz): unpacked once to the cache, dated like the library file.</summary>
        private static string Unpack(string gz, string relative)
        {
            string local = Path.Combine(CacheRoot, "step", Normalize(relative).Replace('/', Path.DirectorySeparatorChar));
            DateTime stamp = File.GetLastWriteTimeUtc(gz);
            if (File.Exists(local) && File.GetLastWriteTimeUtc(local) == stamp) return local;
            Directory.CreateDirectory(Path.GetDirectoryName(local));
            string part = local + ".part";
            using (var source = new GZipStream(File.OpenRead(gz), CompressionMode.Decompress))
            using (var target = File.Create(part)) source.CopyTo(target);
            File.SetLastWriteTimeUtc(part, stamp);
            if (File.Exists(local)) File.Delete(local);
            File.Move(part, local);
            return local;
        }

        /// <summary>
        /// The relative path below step/, checked: only letters, digits and . _ - in each segment, no "..", so a page
        /// request can never reach outside the library folder.
        /// </summary>
        public static string Normalize(string relative)
        {
            string rel = (relative ?? "").Replace('\\', '/').TrimStart('/');
            int q = rel.IndexOfAny(new[] { '?', '#' });
            if (q >= 0) rel = rel.Substring(0, q);
            rel = Uri.UnescapeDataString(rel);
            string[] parts = rel.Split('/');
            foreach (string p in parts)
            {
                if (p.Length == 0 || p == "." || p == "..") throw new ArgumentException("Bad path: " + relative);
                foreach (char c in p)
                    if (!(char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-')) throw new ArgumentException("Bad path: " + relative);
            }
            return rel;
        }

        /// <summary>
        /// Unique SolidWorks title for a library file: jc/cap/M8x35.step -> jc_cap_M8x35. The site's own file names
        /// collide (part/n-hex/M8.step and part/w-plain/M8.step would both open as "M8").
        /// </summary>
        public static string LocalTitle(string relative)
        {
            string rel = Normalize(relative);
            return Path.ChangeExtension(rel, null).Replace('/', '_');
        }
    }
}
