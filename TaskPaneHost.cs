// TaskPaneHost.cs
// The Task Pane UserControl: COM-visible so SolidWorks can create it by ProgId (ITaskpaneView.AddControl).
// The pane is the Fastener Stack Builder website itself (the add-in's bundled copy in web\, shown in WebView2), with a
// native strip under it: SolidWorks version, sub-assembly name, "Insert into assembly", "Get Part Info" and the output.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace FsbSolidWorksAddin
{
    /// <summary>Active part details returned by the bridge for "Get Part Info".</summary>
    public sealed class PartInfo
    {
        public bool IsPart;
        public string Message;                 // friendly message or error text; shown when not a part
        public string FileName;
        public string Material;
        public int FeatureCount;
        public readonly List<string> Features = new List<string>();
    }

    /// <summary>What the bridge did with the stack.</summary>
    public sealed class InsertReport
    {
        public bool NoAssembly;                                  // no parent assembly: the sub-assembly was left open on its own
        public string SubAssembly;                               // full path of the saved .SLDASM, null when it failed
        public int Copies, AtEdge, Mated;                        // copies added; of those, placed on a selected circular edge; mated there
        public bool Reused;                                      // the existing sub-assembly of the same stack was inserted again
        public bool Placing;                                     // Insert Component is waiting for the user to place the part
        public readonly List<string> Lines = new List<string>(); // per-step success or failure lines
    }

    /// <summary>Everything the pane needs from SolidWorks. SwHelper implements it; the test harness passes a fake or null.</summary>
    public interface ISwBridge
    {
        string VersionText { get; }
        PartInfo ReadActivePart();
        string ActiveAssemblyTitle();
        string PlanSubAssembly(string assemblyTitle, string name, string signature, out string subPath, out bool reuse);
        InsertReport InsertStack(string assemblyTitle, string name, IList<StackPart> parts, IDictionary<string, string> localSteps, double? seat, string signature);
        InsertReport InsertPart(string assemblyTitle, string title, string stepPath, bool place, PartMaterial material);
    }

    [ComVisible(true)]
    [Guid("12FED7D2-C199-4A3E-BF5F-05B7C3266B20")]
    [ProgId("FsbSolidWorksAddin.TaskPaneHost")]
    public class TaskPaneHost : UserControl
    {
        /// <summary>Set by AddIn before AddControl creates the pane. COM creates the control with a parameterless constructor.</summary>
        public static ISwBridge PendingBridge;

        /// <summary>The live pane instance, so DisconnectFromSW can dispose it.</summary>
        public static TaskPaneHost Current;

        /// <summary>The page is served from the bundled web\ folder under this private host name (see OnRequest).</summary>
        public const string Host = "fsb.addin";

        private static readonly string AddinDir = Path.GetDirectoryName(typeof(TaskPaneHost).Assembly.Location);
        private static bool loaderSet;

        private ISwBridge bridge;
        private readonly WebView2 web = new WebView2 { Dock = DockStyle.Fill };
        private readonly Label versionLabel = new Label { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(8, 4, 8, 4) };
        private readonly TableLayoutPanel strip = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 1, Padding = new Padding(8, 6, 8, 8) };
        private readonly Label nameLabel = new Label { AutoSize = true, Text = "Sub-assembly name", Margin = new Padding(0, 0, 0, 2) };
        private readonly TextBox nameBox = new TextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, AccessibleName = "Sub-assembly name" };
        private readonly Button insertButton = new Button { AutoSize = true, Text = "Insert into assembly", FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 6, 6, 0) };
        private readonly Button infoButton = new Button { AutoSize = true, Text = "Get Part Info", FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 6, 0, 0) };
        private readonly Label edgeHint = new Label { AutoSize = true, Dock = DockStyle.Fill, Text = "To mate it into holes, first select one or more hole edges in the assembly (Ctrl+click): each edge gets its own copy.", Margin = new Padding(0, 4, 0, 0) };
        private readonly Label status = new Label { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0) };
        private readonly TextBox output = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Visible = false, BorderStyle = BorderStyle.FixedSingle, AccessibleName = "Output", WordWrap = true };

        private string lastColors = "";
        private bool nameEdited;      // the user typed a name: stop replacing it with the page's suggestion
        private bool settingName;
        private bool busy;
        private bool loggedMessage;
        private Color accent = Color.FromArgb(0xE0, 0x11, 0x2B);

        public TaskPaneHost()
        {
            Current = this;
            bridge = PendingBridge;
            Font = SystemFonts.MessageBoxFont;

            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0) };
            buttons.Controls.Add(insertButton);
            buttons.Controls.Add(infoButton);
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (Control c in new Control[] { nameLabel, nameBox, buttons, edgeHint, status, output }) strip.Controls.Add(c);
            output.Height = Font.Height * 5;
            insertButton.Font = infoButton.Font = new Font(Font, FontStyle.Bold);
            Controls.Add(web);        // fill first, so the docked strips take their space from it
            Controls.Add(strip);
            Controls.Add(versionLabel);

            versionLabel.Text = "SolidWorks version detected: " + (bridge != null ? bridge.VersionText : "not connected");
            SetStatus("Loading the Fastener Stack Builder...", false);
            nameBox.TextChanged += (s, e) => { if (!settingName) nameEdited = nameBox.Text.Trim().Length > 0; };
            nameBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; InsertClick(); } };
            insertButton.Click += (s, e) => InsertClick();
            infoButton.Click += (s, e) => GetPartInfo();
            web.CoreWebView2InitializationCompleted += (s, e) =>
            {
                if (!e.IsSuccess) ShowWebError(e.InitializationException);
            };
            ApplyColors(new Dictionary<string, object>());
        }

        /// <summary>
        /// Called by AddIn.DisconnectFromSW before it disposes the pane: from here on nothing in the pane calls SolidWorks,
        /// including anything still queued on the UI thread.
        /// </summary>
        public void Detach()
        {
            bridge = null;
        }

        /// <summary>Used by the test harness, which has no SolidWorks: a fake bridge records what Insert would do.</summary>
        public void UseBridge(ISwBridge b)
        {
            bridge = b;
            versionLabel.Text = "SolidWorks version detected: " + (b != null ? b.VersionText : "not connected");
        }

        /// <summary>The page, for the test harness (ExecuteScriptAsync, CapturePreviewAsync).</summary>
        public WebView2 Web { get { return web; } }

        public TextBox NameBox { get { return nameBox; } }
        public string StatusText { get { return status.Text; } }
        public string OutputText { get { return output.Text; } }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Diagnostics: debug.txt in the cache folder holds "noweb" (no WebView2) or "delay" (start it 40 s later).
            string mode = "";
            try { mode = File.ReadAllText(Path.Combine(SiteFiles.CacheRoot, "debug.txt")).Trim(); } catch (IOException) { }
            Log.Write("web: mode '" + mode + "'");
            if (mode == "noweb") return;
            if (mode == "delay")
            {
                var t = new Timer { Interval = 40000 };
                t.Tick += (s, a) => { t.Dispose(); if (!IsDisposed) InitWebAsync(); };
                t.Start();
                return;
            }
            InitWebAsync();
        }

        /// <summary>
        /// Starts WebView2 with its loader and user data in places SolidWorks can use: the loader DLL from the add-in folder
        /// (DllImport would look next to SLDWORKS.exe) and the profile under %LOCALAPPDATA% (the default, next to
        /// SLDWORKS.exe in Program Files, is not writable). Then maps the bundled site to https://fsb.addin/.
        /// </summary>
        private async void InitWebAsync()
        {
            try
            {
                if (!loaderSet)
                {
                    // Once per process, before the loader is loaded. A second pane in the same session (the add-in
                    // unticked and ticked again) finds the loader already loaded, which is fine: it is this one.
                    loaderSet = true;
                    try { CoreWebView2Environment.SetLoaderDllFolderPath(AddinDir); }
                    catch (InvalidOperationException ex) { Log.Write("WebView2 loader already loaded: " + ex.Message); }
                }
                // SolidWorks' own browser (CEF) crashes the whole program once a WebView2 Runtime 146 or newer runs in
                // the same process (known since March 2026; Dassault fixed it only in R2026x HF1.8). So the pane uses its
                // own copy of runtime 145 (WebView2Runtime\, a Fixed Version) when present, and nothing else on the PC
                // changes. Its profile is separate: a profile written by a newer runtime cannot be opened by an older one.
                string fixedRuntime = Path.Combine(AddinDir, "WebView2Runtime");
                bool useFixed = File.Exists(Path.Combine(fixedRuntime, "msedgewebview2.exe"));
                string profile = Path.Combine(SiteFiles.CacheRoot, useFixed ? "WebView2-fixed" : "WebView2");
                Log.Write("web: creating environment (" + (useFixed ? "fixed runtime " + fixedRuntime : "installed runtime") + ")");
                var env = await CoreWebView2Environment.CreateAsync(useFixed ? fixedRuntime : null, profile);
                Log.Write("web: runtime " + env.BrowserVersionString + ", creating controller");
                if (IsDisposed) return;
                await web.EnsureCoreWebView2Async(env);
                if (IsDisposed) return;
                Log.Write("web: controller ready, navigating");
                CoreWebView2 core = web.CoreWebView2;
                core.ProcessFailed += (s, e) => Log.Write("web: process failed " + e.ProcessFailedKind + " " + e.Reason + " exit " + e.ExitCode);
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                // Every request to https://fsb.addin/ is answered by OnRequest (a mapped folder would bypass it for step/).
                core.AddWebResourceRequestedFilter("https://" + Host + "/*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += OnRequest;
                core.NavigationStarting += OnNavigationStarting;
                core.NewWindowRequested += OnNewWindowRequested;
                core.WebMessageReceived += OnWebMessage;
                core.NavigationCompleted += (s, e) =>
                {
                    Log.Write("web: navigation completed " + e.IsSuccess + " " + e.WebErrorStatus);
                    if (e.IsSuccess) SetStatus("Build the stack above, name the sub-assembly, then press Insert into assembly.", false);
                    else SetStatus("The page did not load (" + e.WebErrorStatus + ").", true);
                };
                core.Navigate("https://" + Host + "/index.html");
            }
            catch (Exception ex)
            {
                ShowWebError(ex);
            }
        }

        private void ShowWebError(Exception ex)
        {
            Log.Write("WebView2: " + ex);
            bool noRuntime = ex is WebView2RuntimeNotFoundException;
            SetStatus(noRuntime
                ? "The Microsoft Edge WebView2 Runtime is not installed. Install it from https://go.microsoft.com/fwlink/p/?LinkId=2124703 and restart SolidWorks."
                : "The page could not start: " + ex.Message, true);
        }

        /// <summary>
        /// Serves https://fsb.addin/ entirely from disk: the page and its fonts from web\, and step/... (index.json, the
        /// "Download STEP" links) from the STEP library in step\. Nothing goes to the internet.
        /// </summary>
        private void OnRequest(object sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            CoreWebView2 core = web.CoreWebView2;
            try
            {
                string path = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
                if (path.Length == 0) path = "index.html";
                // Normalize refuses ".." and odd characters, so nothing outside web\ and step\ can be reached.
                string local = path.StartsWith("step/", StringComparison.Ordinal)
                    ? SiteFiles.Step(path.Substring("step/".Length))
                    : Path.Combine(AddinDir, "web", SiteFiles.Normalize(path).Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(local)) throw new FileNotFoundException(path);
                e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(File.ReadAllBytes(local)), 200, "OK",
                    "Content-Type: " + ContentType(local));
            }
            catch (Exception ex)
            {
                Log.Write("page request " + e.Request.Uri + ": " + ex.Message);
                e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
            }
        }

        private static string ContentType(string file)
        {
            switch (Path.GetExtension(file).ToLowerInvariant())
            {
                case ".html": return "text/html; charset=utf-8";
                case ".json": return "application/json";
                case ".woff2": return "font/woff2";
                default: return "application/octet-stream"; // STEP files: the page only downloads them
            }
        }

        /// <summary>The pane only shows the bundled site; any other link opens in the default browser.</summary>
        private void OnNavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            Uri uri;
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out uri) || uri.Host == Host) return;
            e.Cancel = true;
            OpenExternal(uri);
        }

        private void OnNewWindowRequested(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            e.Handled = true;
            Uri uri;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out uri)) OpenExternal(uri);
        }

        private void OpenExternal(Uri uri)
        {
            if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return; // no file:, javascript: or custom schemes
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception ex) { SetStatus("Could not open " + uri.AbsoluteUri + ": " + ex.Message, true); }
        }

        /// <summary>"fsb-state" from the bridge: the stack changed (new name suggestion) or the theme changed (new colours).</summary>
        private void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                if (!loggedMessage) { loggedMessage = true; Log.Write("web: first page message"); }
                var msg = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(e.WebMessageAsJson);
                object v;
                if (msg != null && msg.TryGetValue("type", out v) && (v as string) == "fsb-insert-part")
                {
                    InsertPart(msg.TryGetValue("path", out v) ? v as string : null, msg.TryGetValue("file", out v) ? v as string : null,
                        msg.TryGetValue("name", out v) ? v as string : null, msg.TryGetValue("place", out v) && v is bool && (bool)v,
                        PartMaterial.From(msg.TryGetValue("mat", out v) ? v : null));
                    return;
                }
                if (msg == null || !msg.TryGetValue("type", out v) || (v as string) != "fsb-state") return;
                string title = msg.TryGetValue("title", out v) ? v as string ?? "" : "";
                string noun = msg.TryGetValue("noun", out v) ? v as string ?? "" : "";
                string suggested = SubAssemblyName.Clean(title + " " + noun + " stack");
                if (!nameEdited)
                {
                    settingName = true;
                    nameBox.Text = suggested;
                    settingName = false;
                }
                if (msg.TryGetValue("colors", out v) && v is Dictionary<string, object>)
                {
                    var colors = (Dictionary<string, object>)v;
                    string key = string.Join(",", colors.OrderBy(kv => kv.Key).Select(kv => kv.Key + "=" + kv.Value));
                    if (key != lastColors) { lastColors = key; ApplyColors(colors); } // most messages are stack edits, not theme changes
                }
            }
            catch (Exception ex)
            {
                Log.Write("web message: " + ex.Message);
            }
        }

        /// <summary>The strip takes the page's own colours (its CSS variables), so it matches in light and dark.</summary>
        private void ApplyColors(Dictionary<string, object> c)
        {
            Color panel = Css(c, "panel", Color.White), ink = Css(c, "ink", Color.FromArgb(0x1D, 0x1D, 0x1F));
            Color fill = Css(c, "fill", Color.FromArgb(0xEB, 0xEB, 0xF0)), muted = Css(c, "muted", Color.FromArgb(0x6E, 0x6E, 0x73));
            accent = Css(c, "accent", accent);
            BackColor = strip.BackColor = versionLabel.BackColor = panel;
            ForeColor = ink;
            versionLabel.ForeColor = nameLabel.ForeColor = edgeHint.ForeColor = muted;
            nameBox.BackColor = output.BackColor = fill;
            nameBox.ForeColor = output.ForeColor = ink;
            StyleButton(insertButton, accent, Color.White);
            StyleButton(infoButton, fill, ink);
            web.DefaultBackgroundColor = Css(c, "paper", panel);
            if (status.Tag is bool && (bool)status.Tag) status.ForeColor = accent; else status.ForeColor = ink;
        }

        private static void StyleButton(Button b, Color back, Color fore)
        {
            b.BackColor = back;
            b.ForeColor = fore;
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = ControlPaint.Light(back, 0.15f);
            b.Padding = new Padding(6, 2, 6, 2);
        }

        private static Color Css(Dictionary<string, object> c, string key, Color fallback)
        {
            object v;
            string s = c.TryGetValue(key, out v) ? (v as string ?? "").Trim() : "";
            if (s.Length != 7 || s[0] != '#') return fallback;
            try { return ColorTranslator.FromHtml(s); } catch (Exception) { return fallback; }
        }

        private void SetStatus(string text, bool error)
        {
            status.Text = text;
            status.Tag = error;
            status.ForeColor = error ? accent : ForeColor;
        }

        private void ShowOutput(IEnumerable<string> lines)
        {
            output.Text = string.Join(Environment.NewLine, lines);
            output.Visible = output.Text.Length > 0;
        }

        /// <summary>
        /// Reads the stack from the page, checks the name, finds the STEP files in the add-in's library, then builds the
        /// sub-assembly on the UI thread and inserts it into the assembly that was active at the click.
        /// </summary>
        private async void InsertClick()
        {
            if (busy) return;
            string name = nameBox.Text.Trim();
            string problem = SubAssemblyName.Problem(name);
            if (problem != null) { SetStatus(problem, true); nameBox.Focus(); return; }
            if (bridge == null) { SetStatus("SolidWorks is not connected.", true); return; }
            if (web.CoreWebView2 == null) { SetStatus("The page has not loaded yet.", true); return; }

            busy = true;
            insertButton.Enabled = false;
            try
            {
                StackExport stack = StackExport.Parse(await web.ExecuteScriptAsync(
                    "JSON.stringify(window.fsbExport?fsbExport():{error:'This page has no add-in bridge. Rebuild the add-in with tools\\\\BundleSite.ps1.'})"));
                if (IsDisposed || bridge == null) return;
                if (stack.Error != null) { SetStatus(stack.Error, true); return; }
                var notes = stack.Missing.Select(m => "SKIPPED " + m).Concat(stack.Warnings.Select(w => "WARNING " + w)).ToList();
                if (stack.Parts.Count == 0)
                {
                    SetStatus("Nothing to insert: no part of this stack has a STEP file.", true);
                    ShowOutput(notes);
                    return;
                }

                string parent = bridge.ActiveAssemblyTitle();
                string subPath, signature = stack.Signature();
                bool reuse;
                problem = bridge.PlanSubAssembly(parent, name, signature, out subPath, out reuse);
                if (problem != null) { SetStatus(problem, true); nameBox.Focus(); return; }

                // Reusing the saved sub-assembly of the same stack needs no STEP files.
                var paths = reuse ? new List<string>() : stack.Parts.Select(p => p.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                Dictionary<string, string> local;
                try
                {
                    local = paths.ToDictionary(p => p, SiteFiles.Step, StringComparer.OrdinalIgnoreCase);
                }
                catch (Exception ex)
                {
                    SetStatus(ex.Message, true);
                    return;
                }

                SetStatus((reuse ? "Inserting the saved " : "Building ") + name + " in SolidWorks...", false);
                InsertReport report = bridge.InsertStack(parent, name, stack.Parts, local, stack.Seat, signature);
                ShowOutput(report.Lines.Concat(notes));
                bool failed = report.SubAssembly == null || report.Lines.Any(l => l.StartsWith("FAILED", StringComparison.Ordinal));
                string again = report.Reused ? " (the saved sub-assembly of this same stack)" : "";
                string what = (report.Copies > 1 ? report.Copies + " copies of " + name : name) + again + (report.Copies > 1 ? " were" : " was");
                string edges = report.AtEdge == 1 ? "the selected edge" : "the " + report.AtEdge + " selected edges";
                if (failed) SetStatus("The sub-assembly was not completed. See the output below and " + Log.LogPath + ".", true);
                else if (report.NoAssembly) SetStatus("No assembly was active, so " + name + again + " was opened on its own: " + report.SubAssembly, false);
                else if (report.AtEdge > 0 && report.Mated == report.AtEdge) SetStatus(what + " inserted and mated to " + edges + " in " + parent + ".", false);
                else if (report.AtEdge > 0) SetStatus(what + " placed on " + edges + " in " + parent + ", " + report.Mated + " of them mated: see the output below.", true);
                else SetStatus(what + " inserted at the origin of " + parent + ". Mate it into place, or select hole edges first next time.", false);
                if (!failed) nameEdited = false; // next stack gets a fresh suggestion
            }
            catch (Exception ex)
            {
                SetStatus("Insert failed: " + ex.Message, true);
                Log.Write("InsertClick: " + ex);
            }
            finally
            {
                busy = false;
                if (!IsDisposed) insertButton.Enabled = true;
            }
        }

        /// <summary>
        /// The Search tab's Insert: one library file (path below step/, checked by SiteFiles) added on its own to the
        /// assembly that is active now, named like the page's download ("M8x25.Allen bolt (socket cap)").
        /// </summary>
        private void InsertPart(string path, string file, string name, bool place, PartMaterial material)
        {
            if (busy) return;
            if (bridge == null) { SetStatus("SolidWorks is not connected.", true); return; }
            busy = true;
            try
            {
                string step;
                try { step = SiteFiles.Step(path); }
                catch (Exception ex) { SetStatus(ex.Message, true); return; }
                string title = SubAssemblyName.FileName(file) ?? SiteFiles.LocalTitle(path);
                string label = string.IsNullOrEmpty(name) ? title : name;
                string parent = bridge.ActiveAssemblyTitle();
                SetStatus("Inserting " + label + " in SolidWorks...", false);
                InsertReport report = bridge.InsertPart(parent, title, step, place, material);
                ShowOutput(report.Lines);
                if (report.SubAssembly == null || report.Lines.Any(l => l.StartsWith("FAILED", StringComparison.Ordinal)))
                    SetStatus(label + " was not inserted. See the output below and " + Log.LogPath + ".", true);
                else if (report.NoAssembly) SetStatus("No assembly was active, so " + label + " was opened on its own: " + report.SubAssembly, false);
                else if (report.Placing) SetStatus("Move the pointer into " + parent + " and click to place " + label + " (Insert Component). If it is not on the pointer, pick it under Open documents.", false);
                else SetStatus(label + " was inserted at the origin of " + parent + ". Mate it into place.", false);
            }
            catch (Exception ex)
            {
                SetStatus("Insert failed: " + ex.Message, true);
                Log.Write("InsertPart: " + ex);
            }
            finally { busy = false; }
        }

        /// <summary>The v1 feature: file name, feature count, material and feature names of the active part.</summary>
        private void GetPartInfo()
        {
            if (bridge == null) { SetStatus("SolidWorks is not connected.", true); return; }
            PartInfo info = bridge.ReadActivePart();
            if (!info.IsPart) { SetStatus(info.Message, info.Message != null && info.Message.StartsWith("Error", StringComparison.Ordinal)); ShowOutput(new string[0]); return; }
            SetStatus("Part info for " + info.FileName + ".", false);
            ShowOutput(new[] { "File: " + info.FileName, "Features: " + info.FeatureCount, "Material: " + info.Material, "" }.Concat(info.Features));
        }
    }
}
