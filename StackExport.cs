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
    /// <summary>What a fastener is made of, as chosen in the pane.</summary>
    public sealed class PartMaterial
    {
        public string Text;     // "MS 12.9 Zn-Ni", also part of the file name
        public string Grade, Finish, PartNumber;
        public string SwName;   // the closest material in SolidWorks' own database

        public static PartMaterial From(object o)
        {
            var d = o as Dictionary<string, object>;
            if (d == null) return null;
            Func<string, string> s = k => { object v; return d.TryGetValue(k, out v) ? Convert.ToString(v, CultureInfo.InvariantCulture) : ""; };
            return new PartMaterial { Text = s("text"), Grade = s("grade"), Finish = s("finish"), PartNumber = s("pn"), SwName = s("sw") };
        }
    }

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
        public PartMaterial Material;

        /// <summary>One SolidWorks part per library file and material.</summary>
        public string Key { get { return Path + "|" + (Material == null ? "" : Material.Text); } }
    }

    /// <summary>The page's current stack: parts that have a STEP file, and the ones that do not, with the reason.</summary>
    public sealed class StackExport
    {
        public string Title = "", Noun = "", Material = "", Error;
        public double? Seat;    // mm down the bolt axis: top surface of the first plate; null when the stack has no plate
        public readonly List<StackPart> Parts = new List<StackPart>();
        public readonly List<string> Missing = new List<string>();
        public readonly List<string> Warnings = new List<string>();
        public readonly List<string> Plates = new List<string>();   // what the stack fastens, top down: "plate 10", "tapped 12"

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
            if (root.TryGetValue("seat", out v) && v != null) x.Seat = Convert.ToDouble(v, CultureInfo.InvariantCulture);
            x.Plates.AddRange(List(root, "plates").Select(o => Convert.ToString(o, CultureInfo.InvariantCulture)));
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
                    Material = PartMaterial.From(p.TryGetValue("mat", out v) ? v : null),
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

        /// <summary>
        /// What makes two stacks the same: every part (library file, name, place, turned over or not) and the thickness of
        /// everything it fastens. One line each, so the stack file stays readable.
        /// </summary>
        public string Signature()
        {
            var inv = CultureInfo.InvariantCulture;
            return string.Join("\n", Parts.Select(p => "part " + p.Path + " | " + p.File + " | z " + p.Z.ToString("0.###", inv) + " | h " + p.H.ToString("0.###", inv) + (p.Flip ? " | turned over" : "") + (p.Material == null ? "" : " | " + p.Material.Text))
                .Concat(Plates.Select(t => "fastens " + t)).Concat(new[] { "material " + Material }));
        }

        /// <summary>&lt;name&gt;.stack.txt beside &lt;name&gt;.SLDASM: the stack it was built from, so the name can be reused for the same stack.</summary>
        public static string StackFile(string subPath)
        {
            return Path.ChangeExtension(subPath, ".stack.txt");
        }

        public static void WriteStackFile(string subPath, string signature, string seatName)
        {
            File.WriteAllText(StackFile(subPath), "Fastener Stack Builder: the stack in " + Path.GetFileName(subPath)
                + ". The add-in compares it before it reuses the name; do not edit.\n" + signature + "\nseat " + (seatName ?? "") + "\n");
        }

        /// <summary>The recorded signature and the component that sits on the plate; false when there is no stack file.</summary>
        public static bool ReadStackFile(string subPath, out string signature, out string seatName)
        {
            signature = seatName = null;
            string file = StackFile(subPath);
            if (!File.Exists(file)) return false;
            string[] lines = File.ReadAllText(file).Replace("\r", "").Split('\n');
            signature = string.Join("\n", lines.Where(l => new[] { "part ", "fastens ", "material " }.Any(k => l.StartsWith(k, StringComparison.Ordinal))));
            seatName = lines.Where(l => l.StartsWith("seat ", StringComparison.Ordinal)).Select(l => l.Substring(5)).FirstOrDefault();
            if (seatName == "") seatName = null;
            return true;
        }

        /// <summary>
        /// The part that sits on the top plate: the one whose lower end is at the seat (a washer under the head, else the
        /// bolt, whose file has its origin where it sits: the head's underside, or a countersunk head's top). fileZ is the
        /// seat in that part's own file. facesPlate: that face looks down the stack onto the plate (washers, nuts, a head's
        /// underside); a countersunk head's top is flush with the plate and looks away from it. -1 when no part ends there.
        /// </summary>
        public static int SeatPart(IList<StackPart> parts, double seat, out double fileZ, out bool facesPlate)
        {
            fileZ = 0; facesPlate = true;
            for (int i = 0; i < parts.Count; i++)
            {
                StackPart p = parts[i];
                if (Math.Abs((p.Bolt ? p.Z : p.Z + p.H) - seat) > 0.01) continue;
                fileZ = p.Bolt || p.Flip ? 0 : p.H;   // a flipped part's file 0..H runs z+H..z (see Transform)
                string[] path = (p.Path ?? "").Split('/');
                facesPlate = !(p.Bolt && path.Length > 1 && path[1].StartsWith("csk", StringComparison.Ordinal));
                return i;
            }
            return -1;
        }

        /// <summary>
        /// The sub-assembly's placement (MathTransform array, metres) that puts the stack's seat point (0, 0, seat) on
        /// <paramref name="centre"/> with the bolt axis (+z, down the stack) along <paramref name="down"/>, the way into
        /// the plate. SolidWorks transforms rows: the first three rows are the images of the x, y and z axes.
        /// </summary>
        public static double[] PlaceAt(double[] centre, double[] down, double seatMm)
        {
            double[] z = Unit(down);
            double[] x = Unit(Cross(Math.Abs(z[0]) < 0.9 ? new double[] { 1, 0, 0 } : new double[] { 0, 1, 0 }, z));
            double[] y = Cross(z, x);
            double s = seatMm / 1000.0;
            return new[] { x[0], x[1], x[2], y[0], y[1], y[2], z[0], z[1], z[2],
                           centre[0] - s * z[0], centre[1] - s * z[1], centre[2] - s * z[2], 1, 0, 0, 0 };
        }

        public static double[] Cross(double[] a, double[] b)
        {
            return new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
        }

        public static double[] Unit(double[] a)
        {
            double n = Math.Sqrt(a[0] * a[0] + a[1] * a[1] + a[2] * a[2]);
            return new[] { a[0] / n, a[1] / n, a[2] / n };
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
