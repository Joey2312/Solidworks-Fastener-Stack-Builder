// VersionHelper.cs
// Pure logic: parses ISldWorks.RevisionNumber() ("30.1") and gates newer features by revision.
// Only SolidWorks 2021 members are called directly in this add-in. Anything newer goes through
// TryInvokeIfAtLeast, which uses late binding so an older SolidWorks never has to load the call.
using System;
using System.Globalization;
using System.Reflection;

namespace FsbSolidWorksAddin
{
    public static class VersionHelper
    {
        /// <summary>SolidWorks 2021 is API revision 29. The year is revision + 1992 (29 -> 2021, 34 -> 2026); no per-version table.</summary>
        public const int FirstRevisionYearBase = 1992;

        /// <summary>Parses "30.1" (or "30") into the major revision. Returns false for anything else.</summary>
        public static bool TryParseRevision(string revision, out int major, out int minor)
        {
            major = 0;
            minor = 0;
            if (string.IsNullOrWhiteSpace(revision)) return false;
            string[] parts = revision.Trim().Split('.');
            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out major)) return false;
            if (parts.Length > 1 && !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out minor)) return false;
            return true;
        }

        public static int YearForMajor(int major)
        {
            return major + FirstRevisionYearBase;
        }

        /// <summary>Text for the pane header, e.g. "2022 / 30.1". Falls back to the raw string when it cannot be parsed.</summary>
        public static string Describe(string revision)
        {
            int major, minor;
            if (!TryParseRevision(revision, out major, out minor)) return revision ?? "unknown";
            return YearForMajor(major) + " / " + revision.Trim();
        }

        /// <summary>True when the detected SolidWorks revision is at least the required major revision.</summary>
        public static bool AtLeast(int detectedMajor, int requiredMajor)
        {
            return detectedMajor >= requiredMajor;
        }

        /// <summary>
        /// Calls a method by name on a COM object only when the detected revision is at least requiredMajor.
        /// Returns false (and does not touch the object) on older versions. Late binding means no interop type
        /// from the newer API is referenced at compile time.
        /// </summary>
        public static bool TryInvokeIfAtLeast(int detectedMajor, int requiredMajor, object target, string member, out object result, params object[] args)
        {
            result = null;
            if (!AtLeast(detectedMajor, requiredMajor) || target == null) return false;
            result = target.GetType().InvokeMember(member, BindingFlags.InvokeMethod | BindingFlags.Public | BindingFlags.Instance, null, target, args, CultureInfo.InvariantCulture);
            return true;
        }
    }
}
