// Log.cs
// Pure logic: a tiny append-only log under %LOCALAPPDATA%\FsbSolidWorksAddin\addin.log plus Debug output.
// Logging must never throw, so every failure is swallowed here.
using System;
using System.Diagnostics;
using System.IO;

namespace FsbSolidWorksAddin
{
    public static class Log
    {
        private static readonly object Gate = new object();

        public static string LogPath
        {
            get { return Path.Combine(SiteFiles.CacheRoot, "addin.log"); }
        }

        public static void Write(string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "  " + message;
            Debug.WriteLine("[FsbSolidWorksAddin] " + line);
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(SiteFiles.CacheRoot);
                    File.AppendAllText(LogPath, line + Environment.NewLine);
                }
            }
            catch (Exception)
            {
                // Logging is best effort: a locked or read-only profile must not break SolidWorks.
            }
        }
    }
}
