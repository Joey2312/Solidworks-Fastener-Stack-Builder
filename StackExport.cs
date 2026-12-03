// StackExport.cs
// Pure logic (no SolidWorks or WinForms types): reads the page's fsbExport() result and checks sub-assembly names.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace FsbSolidWorksAddin
{
    /// <summary>One fastener of the stack, as the page placed it.</summary>
    public sealed class StackPart
    {
        public string Path;     // below step/, e.g. jc/cap/M8x35.step
        public string Name;     // "Allen bolt (socket cap) M8 × 35"
        public string File;     // the page's STEP file name without .step: "M6x35.Allen bolt partly threaded-B6A0206035"
        public double Z;        // mm down the bolt axis from the underside of the head (page and STEP library frame)
        public double H;        // mm, height of the part (used when it is flipped)
        public bool Flip;       // turned over: spans Z..Z+H face down
        public bool Bolt;
    }

    /// <summary>The page's current stack: parts that have a STEP file, and the ones that do not, with the reason.</summary>
    public sealed class StackExport
    {
        public string Title = "", Noun = "", Material = "", Error;
        public readonly List<StackPart> Parts = new List<StackPart>();
        public readonly List<string> Missing = new List<string>();
        public readonly List<string> Warnings = new List<string>();

        /// <summary>
        /// Parses the JSON that ExecuteScriptAsync returns for JSON.stringify(fsbExport()). That result is itself a JSON
        /// string literal, so it is decoded twice.
        /// </summary>
        public static StackExport Parse(string scriptResult)
        {
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var x = new StackExport();
            string json = scriptResult == null || scriptResult == "null" ? null : ser.Deserialize<string>(scriptResult);
            var root = json == null ? null : ser.Deserialize<Dictionary<string, object>>(json);
            if (root == null) { x.Error = "The page did not return the stack. Reload the pane and try again."; return x; }
            object v;
            if (root.TryGetValue("error", out v)) { x.Error = Convert.ToString(v, CultureInfo.InvariantCulture); return x; }
            x.Title = Str(root, "title");
            x.Noun = Str(root, "noun");
            x.Material = Str(root, "material");
            x.Missing.AddRange(List(root, "missing").Select(o => Convert.ToString(o, CultureInfo.InvariantCulture)));
            x.Warnings.AddRange(List(root, "warnings").Select(o => Convert.ToString(o, CultureInfo.InvariantCulture)));
            foreach (var p in List(root, "parts").OfType<Dictionary<string, object>>())
            {
                x.Parts.Add(new StackPart
                {
                    Path = SiteFiles.Normalize(Str(p, "path")),
                    Name = Str(p, "name"),
                    File = Str(p, "file"),
                    Z = Num(p, "z"),
                    H = Num(p, "h"),
                    Flip = p.TryGetValue("flip", out v) && v is bool && (bool)v,
                    Bolt = p.TryGetValue("bolt", out v) && v is bool && (bool)v,
                });
            }
            return x;
        }

        /// <summary>
        /// The placement of a library part in the sub-assembly, as a SolidWorks MathTransform array (metres): 3x3 rotation,
        /// translation, scale 1, 3 unused. The page's z runs down the bolt axis and the library files are drawn in that
        /// same frame, so a part keeps its orientation and moves to z; a flipped part is turned 180° about X, which maps
        /// its 0..H onto z+H..z.
        /// </summary>
        public static double[] Transform(StackPart p)
        {
            return p.Flip
                ? new double[] { 1, 0, 0, 0, -1, 0, 0, 0, -1, 0, 0, (p.Z + p.H) / 1000.0, 1, 0, 0, 0 }
                : new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, p.Z / 1000.0, 1, 0, 0, 0 };
        }

        private static string Str(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";
        }

        private static double Num(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null ? Convert.ToDouble(v, CultureInfo.InvariantCulture) : 0;
        }

        private static IEnumerable<object> List(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v is System.Collections.IEnumerable && !(v is string)
                ? ((System.Collections.IEnumerable)v).Cast<object>() : Enumerable.Empty<object>();
        }
    }

    /// <summary>Rules for the sub-assembly name typed in the pane: it becomes &lt;name&gt;.SLDASM on disk.</summary>
    public static class SubAssemblyName
    {
        private static readonly string[] Reserved =
            { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
              "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

        /// <summary>Null when the name can be used, otherwise the reason it cannot.</summary>
        public static string Problem(string name)
        {
            string n = (name ?? "").Trim();
            if (n.Length == 0) return "Enter a name for the sub-assembly.";
            if (n.Length > 120) return "The name is too long (120 characters at most).";
            char bad = n.FirstOrDefault(c => Path.GetInvalidFileNameChars().Contains(c));
            if (bad != '\0') return "The name cannot contain " + (char.IsControl(bad) ? "control characters" : "\"" + bad + "\"") + ".";
            if (n.EndsWith(".", StringComparison.Ordinal)) return "The name cannot end with a dot.";
            string stem = n.Split('.')[0].Trim().ToUpperInvariant();
            if (Reserved.Contains(stem)) return "\"" + n + "\" is a name Windows reserves. Choose another.";
            return null;
        }

        /// <summary>Turns free text into a usable name: invalid characters become spaces, "×" becomes "x".</summary>
        public static string Clean(string text)
        {
            return FileName(text) ?? "Fastener stack";
        }

        /// <summary>The text made into a usable file name (bad characters become spaces), or null if nothing usable is left.</summary>
        public static string FileName(string text)
        {
            var chars = (text ?? "").Replace("×", "x").Replace("Ø", "D")
                .Select(c => Path.GetInvalidFileNameChars().Contains(c) ? ' ' : c).ToArray();
            string n = string.Join(" ", new string(chars).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.');
            if (n.Length > 120) n = n.Substring(0, 120).TrimEnd();
            return Problem(n) == null ? n : null;
        }
    }
}
