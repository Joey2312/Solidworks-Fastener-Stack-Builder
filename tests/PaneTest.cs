// PaneTest.cs: runs the real Task Pane (WebView2 + the bundled site) in a plain window, without SolidWorks.
// A fake bridge stands in for SolidWorks and records what "Insert into assembly" asks for.
// Build and run with tests\PaneTest.ps1. Exit code 0 = every check passed.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using FsbSolidWorksAddin;
using Microsoft.Web.WebView2.Core;

static class PaneTest
{
    static int failures, checks;
    static string outDir;

    static void Check(bool ok, string what)
    {
        checks++;
        if (!ok) failures++;
        Console.WriteLine((ok ? "ok    " : "FAIL  ") + what);
    }

    sealed class FakeBridge : ISwBridge
    {
        public string Name;
        public List<StackPart> Parts;
        public IDictionary<string, string> Local;
        public HashSet<string> Taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Taken name" };
        public string VersionText { get { return "2022 / 30.1 (fake)"; } }
        public PartInfo ReadActivePart() { return new PartInfo { Message = "No document is open. Open a part to read its info." }; }
        public string ActiveAssemblyTitle() { return "Frame.SLDASM"; }
        public Dictionary<string, string> Saved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // name -> stack signature
        public string PlanSubAssembly(string asm, string name, string signature, out string subPath, out bool reuse)
        {
            subPath = Path.Combine(outDir, name + ".SLDASM");
            reuse = Saved.ContainsKey(name) && Saved[name] == signature;
            if (Taken.Contains(name)) return "A sub-assembly called \"" + name + "\" already exists. Choose another name.";
            return Saved.ContainsKey(name) && !reuse ? "A sub-assembly called \"" + name + "\" already exists with a different stack. Choose another name." : null;
        }
        public double? Seat;
        public string Signature;
        public int Edges;   // how many hole edges the fake pretends are selected
        public InsertReport InsertStack(string asm, string name, IList<StackPart> parts, IDictionary<string, string> local, double? seat, string signature)
        {
            Name = name; Parts = parts.ToList(); Local = local; Seat = seat; Signature = signature;
            var r = new InsertReport { SubAssembly = Path.Combine(outDir, name + ".SLDASM"), Reused = Saved.ContainsKey(name), Copies = Math.Max(1, Edges), AtEdge = Edges, Mated = Edges };
            Saved[name] = signature;
            r.Lines.Add("OK      fake insert of " + parts.Count + " parts");
            return r;
        }
        public string OneTitle, OneStep;
        public bool OnePlace;
        public PartMaterial OneMaterial;
        public InsertReport InsertPart(string asm, string title, string step, bool place, PartMaterial material)
        {
            OneTitle = title; OneStep = step; OnePlace = place; OneMaterial = material;
            var r = new InsertReport { SubAssembly = Path.Combine(outDir, title + ".sldprt"), Placing = place };
            r.Lines.Add("OK      fake insert of " + title);
            return r;
        }
    }

    [STAThread]
    static int Main(string[] args)
    {
        outDir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "FsbPaneTest");
        Directory.CreateDirectory(outDir);
        SiteFiles.CacheRoot = Path.Combine(outDir, "cache");   // never touch the real cache
        if (args.Length > 1) SiteFiles.StepRoot = args[1];     // the STEP library (the site's step folder, read only)
        var form = new Form { ClientSize = new Size(380, 900), Text = "Fastener Stack Builder pane test", StartPosition = FormStartPosition.Manual, Location = new Point(-2000, 0), ShowInTaskbar = false };
        var bridge = new FakeBridge();
        var pane = new TaskPaneHost { Dock = DockStyle.Fill };
        pane.UseBridge(bridge);
        form.Controls.Add(pane);
        int code = 1;
        form.Shown += async (s, e) =>
        {
            try
            {
                await Run(pane, bridge);
                // A second pane in the same process, as when the add-in is unticked and ticked again in one session.
                form.Controls.Remove(pane);
                pane.Dispose();
                var again = new TaskPaneHost { Dock = DockStyle.Fill };
                again.UseBridge(bridge);
                form.Controls.Add(again);
                Check(await Until(() => Ready(again), 60000), "a second pane in the same process loads the page");
                code = failures == 0 ? 0 : 1;
            }
            catch (Exception ex) { Console.WriteLine("FAIL  harness: " + ex); code = 1; }
            Console.WriteLine(checks + " checks, " + failures + " failed.");
            form.Close();
        };
        Application.Run(form);
        return code;
    }

    static async Task<string> Js(TaskPaneHost pane, string script)
    {
        return await pane.Web.ExecuteScriptAsync(script);
    }

    static async Task<bool> Until(Func<Task<bool>> cond, int ms)
    {
        var end = DateTime.Now.AddMilliseconds(ms);
        while (DateTime.Now < end) { if (await cond()) return true; await Task.Delay(200); }
        return false;
    }

    static async Task<bool> Ready(TaskPaneHost pane)
    {
        if (pane.Web.CoreWebView2 == null) return false;
        string r = await Js(pane, "(function(){try{var x=window.fsbExport&&fsbExport();return !!x&&!x.error;}catch(e){return false;}})()");
        return r == "true";
    }

    static async Task Run(TaskPaneHost pane, FakeBridge bridge)
    {
        var ser = new JavaScriptSerializer();
        Check(await Until(() => Ready(pane), 60000), "the bundled page loads and the bridge sees the STEP catalogue (served through the step/ handler)");

        // 1. The default stack: hex M8, washer, two 8 mm plates, washer, nut.
        StackExport x = StackExport.Parse(await Js(pane, "JSON.stringify(fsbExport())"));
        Check(x.Error == null && x.Parts.Count == 4, "default stack exports 4 fasteners (plates left out): " + string.Join(", ", x.Parts.Select(p => p.Path + "@" + p.Z)));
        Check(x.Parts.Count == 4 && x.Parts[0].Bolt && x.Parts[0].Path.StartsWith("std/hex/M8x", StringComparison.Ordinal) && x.Parts[0].Z == 0, "bolt is the std hex M8 file at z 0");
        Check(x.Parts.Count == 4 && x.Parts[1].Path == "part/w-plain/M8.step" && Math.Abs(x.Parts[1].Z) < 1e-9, "washer under the head at z 0");
        Check(x.Parts.Count == 4 && Math.Abs(x.Parts[2].Z - 17.6) < 1e-6 && Math.Abs(x.Parts[3].Z - 19.2) < 1e-6 && x.Parts[3].Path == "part/n-hex/M8.step",
            "washer and nut below the plates at z 17.6 and 19.2 (1.6 + 8 + 8, then + 1.6)");

        // 2. The name box follows the page until the user types.
        Check(await Until(() => Task.FromResult(pane.NameBox.Text.Length > 0), 5000) && pane.NameBox.Text.Contains("M8 x"), "name box suggests a name from the stack: " + pane.NameBox.Text);

        // 3. Name checks happen before anything is downloaded or built.
        Button insert = (Button)typeof(TaskPaneHost).GetField("insertButton", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(pane);
        foreach (var bad in new[] { "a:b", "", "CON", "Taken name" })
        {
            pane.NameBox.Text = bad;
            insert.PerformClick();
            await Task.Delay(300);
            Check(bridge.Name == null && pane.StatusText.Length > 0 && (pane.StatusText.Contains("cannot") || pane.StatusText.Contains("Enter a name") || pane.StatusText.Contains("reserves") || pane.StatusText.Contains("already exists")),
                "name \"" + bad + "\" is refused: " + pane.StatusText);
        }

        // 4. A good name: the STEP files are found in the local library and handed to the bridge.
        pane.NameBox.Text = "Bracket bolt A";
        insert.PerformClick();
        Check(await Until(() => Task.FromResult(bridge.Name != null), 60000), "Insert reaches the bridge with the typed name: " + bridge.Name);
        Check(bridge.Parts != null && bridge.Parts.Count == 4, "4 parts are passed to the sub-assembly");
        Check(bridge.Local != null && bridge.Local.Count == 3 && bridge.Local.Values.All(f => File.Exists(f) && File.ReadAllText(f).StartsWith("ISO-10303", StringComparison.Ordinal)),
            "3 unique STEP files found in the local library and valid (two washers share one file)");
        Check(pane.StatusText.Contains("Bracket bolt A") && pane.StatusText.Contains("Frame.SLDASM"), "status reports the insert: " + pane.StatusText);
        // Mating to a picked edge: the seat is the top plate's surface (1.6, under the head washer), and the part on it is
        // that washer, whose file has its bottom at z 1.6.
        double seatFileZ; bool seatFaces;
        int seatIdx = bridge.Seat == null ? -2 : StackExport.SeatPart(bridge.Parts, bridge.Seat.Value, out seatFileZ, out seatFaces);
        Check(bridge.Seat != null && Math.Abs(bridge.Seat.Value - 1.6) < 1e-9, "the page exports the top plate's surface as the seat: " + bridge.Seat);
        Check(seatIdx == 1 && StackExport.SeatPart(bridge.Parts, 1.6, out seatFileZ, out seatFaces) == 1 && Math.Abs(seatFileZ - 1.6) < 1e-9 && seatFaces,
            "the washer under the head is the part on the plate, its file bottom at z 1.6 (index " + seatIdx + ")");
        var flipped = new List<StackPart> { new StackPart { Bolt = true, Z = 0 }, new StackPart { Z = 0, H = 2, Flip = true } };
        Check(StackExport.SeatPart(flipped, 2, out seatFileZ, out seatFaces) == 1 && seatFileZ == 0 && seatFaces, "a flipped part on the plate has its seat at its file's z 0");
        var csk = new List<StackPart> { new StackPart { Bolt = true, Z = 0, Path = "jc/csk/M8x40.step" } };
        var hex = new List<StackPart> { new StackPart { Bolt = true, Z = 0, Path = "std/hex/M8x40.step" } };
        Check(StackExport.SeatPart(csk, 0, out seatFileZ, out seatFaces) == 0 && !seatFaces && StackExport.SeatPart(hex, 0, out seatFileZ, out seatFaces) == 0 && seatFaces,
            "a bolt head on the plate: a hex underside faces the plate, a countersunk head's top faces away");
        double[] xf = StackExport.PlaceAt(new[] { 0.1, 0.2, 0.3 }, new[] { 0.0, -2.0, 0.0 }, 1.6);
        double[] seatPt = Enumerable.Range(0, 3).Select(k => 0.0016 * xf[6 + k] + xf[9 + k]).ToArray();   // (0,0,seat) * R + T
        double det = xf[0] * (xf[4] * xf[8] - xf[5] * xf[7]) - xf[1] * (xf[3] * xf[8] - xf[5] * xf[6]) + xf[2] * (xf[3] * xf[7] - xf[4] * xf[6]);
        Check(Math.Abs(seatPt[0] - 0.1) + Math.Abs(seatPt[1] - 0.2) + Math.Abs(seatPt[2] - 0.3) < 1e-12 && Math.Abs(xf[7] + 1) < 1e-12 && Math.Abs(det - 1) < 1e-12,
            "PlaceAt puts the seat on the edge centre with the bolt axis into the plate (rotation det " + det + ")");

        // 4b. A name already used: the same stack (parts, places, plate thicknesses) is inserted again, any other is refused.
        Check(bridge.Signature != null && bridge.Signature.Contains("\nfastens plate ") && bridge.Signature.Contains("part " + bridge.Parts[0].Path),
            "the stack's signature lists its parts and plate thicknesses: " + (bridge.Signature ?? "").Replace("\n", " / "));
        Func<string, string> sig = plate => { var s = new StackExport(); s.Parts.AddRange(bridge.Parts); s.Plates.Add(plate); return s.Signature(); };
        Check(sig("plate 10") == sig("plate 10") && sig("plate 10") != sig("plate 12"), "a different plate thickness makes a different stack");
        string subFile = Path.Combine(outDir, "Stack file test.SLDASM"), readSig, readSeat;
        StackExport.WriteStackFile(subFile, bridge.Signature, "M8.Plain washer-1");
        Check(StackExport.ReadStackFile(subFile, out readSig, out readSeat) && readSig == bridge.Signature && readSeat == "M8.Plain washer-1"
            && !StackExport.ReadStackFile(Path.Combine(outDir, "No such.SLDASM"), out readSig, out readSeat), "the stack file round-trips the signature and the seat part");
        bridge.Name = null;
        pane.NameBox.Text = "Bracket bolt A";
        insert.PerformClick();   // same name, same stack
        Check(await Until(() => Task.FromResult(bridge.Name != null), 60000) && bridge.Local.Count == 0 && pane.StatusText.Contains("saved sub-assembly of this same stack"),
            "the same name with the same stack inserts the saved sub-assembly again, with no STEP files: " + pane.StatusText);
        bridge.Saved["Bracket bolt A"] = "another stack";
        bridge.Name = null;
        pane.NameBox.Text = "Bracket bolt A";
        insert.PerformClick();
        await Task.Delay(300);
        Check(bridge.Name == null && pane.StatusText.Contains("different stack"), "the same name with a different stack is refused: " + pane.StatusText);

        // 4c. Several hole edges selected: one copy each, all mated.
        bridge.Edges = 3;
        pane.NameBox.Text = "Three holes";
        insert.PerformClick();
        Check(await Until(() => Task.FromResult(bridge.Name == "Three holes"), 60000) && pane.StatusText.Contains("3 copies of Three holes were inserted and mated to the 3 selected edges"),
            "three selected edges: the status reports three mated copies: " + pane.StatusText);
        bridge.Edges = 0;

        // 5. The page's own "Download STEP" requests go through the same handler.
        await Js(pane, "window.__t=null;fetch('step/index.json').then(r=>window.__t=r.status+' '+r.headers.get('content-type')).catch(e=>window.__t='error '+e)");
        await Until(async () => await Js(pane, "window.__t") != "null", 30000);
        string idx = await Js(pane, "window.__t");
        Check(idx.Contains("200 application/json"), "step/index.json is served from the local library: " + idx);
        // ExecuteScriptAsync does not wait for promises, so the result is parked in a global and polled.
        await Js(pane, "window.__t=null;fetch('step/part/n-hex/M8.step').then(r=>r.text().then(x=>window.__t=r.status+' '+x.slice(0,9))).catch(e=>window.__t='error '+e)");
        await Until(async () => await Js(pane, "window.__t") != "null", 30000);
        string code = await Js(pane, "window.__t");
        Check(code.Contains("200 ISO-10303"), "page fetch of step/part/n-hex/M8.step is served: " + code);
        await Js(pane, "window.__t=null;fetch('step/..%2F..%2Fweb%2Findex.html').then(r=>window.__t=r.status).catch(e=>window.__t='error')");
        await Until(async () => await Js(pane, "window.__t") != "null", 30000);
        string escaped = await Js(pane, "window.__t");
        Check(escaped != "200", "an escaping path under step/ is refused (" + escaped + ")");

        // The page's "Download STEP" is an <a download> link: clicking one must start a download of the served file.
        string downloadUri = null;
        EventHandler<CoreWebView2DownloadStartingEventArgs> onDownload = (s, e) => { downloadUri = e.DownloadOperation.Uri; e.Cancel = true; };
        pane.Web.CoreWebView2.DownloadStarting += onDownload;
        await Js(pane, "(function(){var a=document.createElement('a');a.href='step/part/n-hex/M8.step';a.download='M8.hex-nut.step';document.body.appendChild(a);a.click();a.remove();})()");
        await Until(() => Task.FromResult(downloadUri != null), 15000);
        pane.Web.CoreWebView2.DownloadStarting -= onDownload;
        Check(downloadUri != null && downloadUri.EndsWith("/step/part/n-hex/M8.step", StringComparison.Ordinal), "a Download STEP link starts a download (" + downloadUri + ")");

        // Fully offline: a full reload asks nothing of any host but the add-in's own.
        var outside = new List<string>();
        EventHandler<CoreWebView2WebResourceRequestedEventArgs> watch = (s, e) => { if (!e.Request.Uri.StartsWith("https://" + TaskPaneHost.Host + "/", StringComparison.Ordinal)) outside.Add(e.Request.Uri); };
        pane.Web.CoreWebView2.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        pane.Web.CoreWebView2.WebResourceRequested += watch;
        pane.Web.CoreWebView2.Reload();
        await Task.Delay(1000);
        Check(await Until(() => Ready(pane), 30000) && outside.Count == 0, "a reload loads with no request outside the add-in (" + string.Join(", ", outside) + ")");
        pane.Web.CoreWebView2.WebResourceRequested -= watch;
        pane.Web.CoreWebView2.RemoveWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);

        // 6. Screens: light and dark, as the pane shows them.
        await Js(pane, "document.documentElement.setAttribute('data-theme','light')");
        await Task.Delay(500);
        await Shot(pane, "pane_light.png");
        await Js(pane, "document.documentElement.setAttribute('data-theme','dark')");
        await Task.Delay(500);
        await Shot(pane, "pane_dark.png");
        await Js(pane, "document.documentElement.setAttribute('data-theme','light')");

        // 7. Stacks for the library-frame check (tests\frame_check.py): every bolt head, and directional nuts on both sides.
        var cases = new List<object>();
        string[] heads = { "hex", "cap", "low", "button", "flbtn", "flange", "csk", "cskph", "pan", "torx", "cheese", "carriage" };
        var stacks = heads.Select(h => new { head = h, size = "M8", stack = new object[] { W("w-plain"), P(10), P(12), W("w-plain"), W("n-hex") } }).Cast<object>().ToList();
        stacks.Add(new { head = "hex", size = "M10", stack = new object[] { W("n-flange"), P(10), P(12), W("w-cone"), W("n-flange") } });
        stacks.Add(new { head = "cap", size = "M6", stack = new object[] { W("w-spring"), P(6.5), P(10), W("w-plain"), W("w-spring"), W("n-nyloc") } });
        stacks.Add(new { head = "rivet", rivet = "4.8", stack = new object[] { P(3), P(3) } });
        foreach (string h in new[] { "hex", "csk" })   // heads straight on the plate (the mate's seat is the head itself)
            stacks.Add(new { head = h, size = "M8", stack = new object[] { P(10), P(12), W("w-plain"), W("n-hex") } });
        foreach (string h in new[] { "clinch", "weld" })   // studs in place of the bolt: pressed into / welded onto the first plate
            stacks.Add(new { head = h, size = "M6", stack = new object[] { P(2), P(3), W("w-plain"), W("n-hex") } });
        foreach (string h in new[] { "hex", "cap931", "csk", "hex931" })   // JC catalogue: its own set of STEP files
            stacks.Add(new { head = h, size = "M8", jc = true, jcMat = "B4", stack = new object[] { W("w-plain"), P(10), P(12), W("w-plain"), W("n-hex") } });
        foreach (object stack in stacks)
        {
            await Js(pane, "localStorage.setItem('fastener-stack-v3'," + ser.Serialize(ser.Serialize(stack)) + ")");
            pane.Web.CoreWebView2.Reload();
            await Task.Delay(800);
            await Until(() => Ready(pane), 30000);
            cases.Add(ser.DeserializeObject(ser.Deserialize<string>(await Js(pane, "JSON.stringify(fsbExport())"))));
        }
        File.WriteAllText(Path.Combine(outDir, "frames.json"), ser.Serialize(cases));
        Check(cases.Count == stacks.Count, "exported " + cases.Count + " stacks to frames.json for the frame check");
        var studs = cases.Cast<Dictionary<string, object>>().SelectMany(c => ((object[])c["parts"]).Cast<Dictionary<string, object>>()).Where(p => (bool)p["bolt"] && ((string)p["path"]).StartsWith("jcx/E", StringComparison.Ordinal)).Select(p => p["path"] + "@" + p["z"]).ToList();
        Check(studs.Any(s => s.StartsWith("jcx/E15-Clinch-Stud-FH", StringComparison.Ordinal)) && studs.Any(s => s.StartsWith("jcx/E21-ISO-13918", StringComparison.Ordinal)), "clinch and weld studs export as the bolt: " + string.Join(", ", studs));

        // Part names: the page's download name, size.type[-JC part number], usable as a file name as is.
        var files = cases.Cast<Dictionary<string, object>>().Select(c => new { jc = (bool)c["jc"], files = ((object[])c["parts"]).Cast<Dictionary<string, object>>().Select(p => (string)p["file"]).ToList() }).ToList();
        var all = files.SelectMany(c => c.files).ToList();
        Check(all.Count > 0 && all.All(f => !string.IsNullOrEmpty(f) && SubAssemblyName.FileName(f) == f && System.Text.RegularExpressions.Regex.IsMatch(f, @"^[M\d][\d.]*(x\d+)?\.\S")),
            "every part has a file name like the page's download (" + all.Count + " names), e.g. " + all.First());
        var jcFiles = files.Where(c => c.jc).SelectMany(c => c.files).ToList();
        Check(jcFiles.Count > 0 && jcFiles.All(f => System.Text.RegularExpressions.Regex.IsMatch(f, @"-[A-Z0-9]{6,}$")),
            "JC part names end in the JC part number: " + string.Join(" | ", jcFiles.Distinct().Take(4)));
        Check(files.Where(c => !c.jc).SelectMany(c => c.files).All(f => !System.Text.RegularExpressions.Regex.IsMatch(f, @"-[A-Z0-9]{6,}$")),
            "standard-catalogue names have no part number: " + string.Join(" | ", files.Where(c => !c.jc).SelectMany(c => c.files).Distinct().Take(4)));
        // 6. Tabs (UI spec): each page shows only its own blocks; tapping a part in the parts list opens Modify.
        string vis = "(function(){function v(s){var e=document.querySelector(s);return !!e&&e.getClientRects().length>0;}"
            + "return [v('section.sheet'),v('#plates'),v('#catStep'),v('#bom'),v('#specs'),v('#insp'),v('#fsbChips')].map(Number).join('');})()";
        var want = new Dictionary<string, string> { { "build", "1100000" }, { "parts", "0001100" }, { "search", "0010000" }, { "modify", "0000011" } };
        foreach (var kv in want)
        {
            await Js(pane, "fsbTab('" + kv.Key + "')");
            string got = (await Js(pane, vis)).Trim('"');
            Check(got == kv.Value, "tab " + kv.Key + " shows sheet,plates,catalogue,bom,specs,inspector,chips = " + got + " (want " + kv.Value + ")");
            await Shot(pane, "tab-" + kv.Key + ".png");
        }
        await Js(pane, "fsbTab('parts');document.querySelector('#bom .brow').click()");
        string after = (await Js(pane, "document.body.getAttribute('data-fsb-tab')+'|'+document.querySelectorAll('#fsbChips button[data-id]').length+'|'+(document.getElementById('insp').textContent.length>0)")).Trim('"');
        Check(after.StartsWith("modify|", StringComparison.Ordinal) && !after.StartsWith("modify|0") && after.EndsWith("|true"), "a parts-list row opens Modify with the part chips and its inspector: " + after);
        await Shot(pane, "tab-modify-selected.png");

        // 7. Find one part (Search tab): size + words, group filters, and Insert sends just that file to the add-in.
        await Js(pane, "fsbTab('search')");
        string allen = (await Js(pane, "fsbFind('M8x25 allen').map(function(r){return r.path;}).join(' ')")).Trim('"');
        // the page is in whichever catalogue the earlier checks left it (JC here): results come from that library
        Check(allen.Split(' ').Any(p => p == "std/cap/M8x25.step" || p == "jc/cap/M8x25.step") && allen.Split(' ').All(p => System.Text.RegularExpressions.Regex.IsMatch(p, @"/M8x25(-[^/]*)?\.step$")),
            "\"M8x25 allen\" finds the cap screw M8x25 and only M8x25 files: " + allen);
        string nuts = (await Js(pane, "fsbFind('M8','nuts').map(function(r){return r.path;}).join(' ')")).Trim('"');
        Check(nuts.Length > 0 && nuts.Split(' ').Any(p => p.StartsWith("part/n-", StringComparison.Ordinal)) && nuts.Split(' ').All(p => System.Text.RegularExpressions.Regex.IsMatch(p, @"^(part/n-|jcx/C)[^ ]*/M8(-[^/]*)?\.step$")),
            "the Nuts filter shows only M8 nuts: " + nuts);
        string washers = (await Js(pane, "fsbFind('washer m6','washers').map(function(r){return r.path;}).join(' ')")).Trim('"');
        Check(washers.Contains("part/w-plain/M6.step") && washers.Split(' ').All(p => System.Text.RegularExpressions.Regex.IsMatch(p, @"^(part/w-|jcx/(D|_NF))[^ ]*/M6(-[^/]*)?\.step$")),
            "\"washer m6\" with the Washers filter lists the M6 washers: " + washers);
        await Js(pane, "fsbFind('M8x25 allen')");
        await Shot(pane, "tab-search-find.png");
        await Js(pane, "document.querySelector('#fsbRes button[data-i]').click()");
        Check(await Until(() => Task.FromResult(bridge.OneTitle != null), 10000) && bridge.OneTitle.StartsWith("M8x25.Allen bolt", StringComparison.Ordinal)
            && File.Exists(bridge.OneStep) && bridge.OneStep.EndsWith(@"\cap\M8x25.step", StringComparison.OrdinalIgnoreCase),
            "Insert on a result inserts only that part: " + bridge.OneTitle + " <- " + bridge.OneStep);
        Check(bridge.OnePlace && pane.StatusText.Contains("click to place"), "Place with the mouse is on by default and starts Insert Component: " + pane.StatusText);
        await Js(pane, "var c=document.getElementById('fsbPlace');c.checked=false;c.dispatchEvent(new Event('change'))");
        bridge.OneTitle = null;
        await Js(pane, "document.querySelector('#fsbRes button[data-i]').click()");
        Check(await Until(() => Task.FromResult(bridge.OneTitle != null), 10000) && !bridge.OnePlace && pane.StatusText.Contains("inserted at the origin of Frame.SLDASM"),
            "with Place unticked the part goes to the origin: " + pane.StatusText);
        await Js(pane, "localStorage.removeItem('fsb-place')");

        // 8. Materials: one part, then the whole stack; the export, file names and signature follow.
        Func<object, Task> load = async stack =>
        {
            await Js(pane, "localStorage.setItem('fastener-stack-v3'," + ser.Serialize(ser.Serialize(stack)) + ")");
            pane.Web.CoreWebView2.Reload();
            await Task.Delay(800);
            await Until(() => Ready(pane), 30000);
        };
        Func<Task<StackExport>> export = async () => StackExport.Parse(await Js(pane, "JSON.stringify(fsbExport())"));
        Func<string, string, string, Task> choose = async (box, g, f) =>
        {
            foreach (var kv in new[] { new[] { "g", g }, new[] { "f", f } })
                await Js(pane, "(function(){var s=document.querySelector('" + box + " [data-" + kv[0] + "]');s.value='" + kv[1] + "';s.dispatchEvent(new Event('change',{bubbles:true}));})()");
        };
        Func<string, object> it8 = kind => new Dictionary<string, object> { { "t", kind }, { "mm", 10 } };
        await Js(pane, "localStorage.removeItem('fsb-materials')");
        await load(new Dictionary<string, object> { { "head", "hex" }, { "size", "M8" }, { "pitch", 1.25 }, { "lenMode", "auto" }, { "jc", false },
            { "stack", new[] { it8("w-plain"), it8("plate"), it8("w-plain"), it8("n-hex") } } });
        StackExport m0 = await export();
        Check(m0.Parts.Count == 4 && m0.Parts.All(p => p.Material != null && p.Material.Text == "SS 304" && p.Material.SwName == "AISI 304"), "every part starts as SS 304");
        await Js(pane, "fsbTab('modify');document.querySelectorAll('#fsbChips button[data-id]')[2].click()");
        await choose("#fsbPartMat", "s129", "znni");
        StackExport m1 = await export();
        Check(string.Join("|", m1.Parts.Select(p => p.Material.Text)) == "SS 304|SS 304|MS 300 HV Zn-Ni|SS 304", "changing one of two equal washers changes only that one: " + string.Join("|", m1.Parts.Select(p => p.Material.Text)));
        Check(m1.Parts[1].Path == m1.Parts[2].Path && m1.Parts[1].Key != m1.Parts[2].Key && m1.Parts[1].File != m1.Parts[2].File && m1.Signature() != m0.Signature(),
            "the same washer in two materials is two files, and another stack: " + m1.Parts[1].File + " / " + m1.Parts[2].File);
        string rows = await Js(pane, "document.querySelectorAll('#bom .brow').length");
        Check(rows == "4", "the parts list gives each material its own row: " + rows);
        await Shot(pane, "material-one.png");
        await Js(pane, "document.querySelectorAll('#fsbChips button[data-id]')[0].click()");
        await choose("#fsbPartMat", "s129", "znni");
        await Js(pane, "document.getElementById('fsbAll').click()");
        StackExport m2 = await export();
        Check(string.Join("|", m2.Parts.Select(p => p.Material.Text)) == "MS 12.9 Zn-Ni|MS 300 HV Zn-Ni|MS 300 HV Zn-Ni|MS class 12 Zn-Ni", "Apply to whole stack: " + string.Join("|", m2.Parts.Select(p => p.Material.Text)));
        Check(m2.Parts.All(p => p.Material.Finish == "Zinc-nickel (Zn-Ni)") && m2.Parts[0].File.Contains("MS 12.9 Zn-Ni") && await Js(pane, "document.getElementById('fsbAll').disabled") == "true", "names carry it and the button is then off: " + m2.Parts[0].File);
        await Shot(pane, "material-all.png");
        pane.Web.CoreWebView2.Reload();
        await Task.Delay(800);
        await Until(() => Ready(pane), 30000);
        await Until(async () => (await export()).Error == null, 20000);
        string back = (await export()).Signature();
        Check(back == m2.Signature(), "the materials survive a reload" + (back == m2.Signature() ? "" : ": " + back + " WAS " + m2.Signature()));
        await Js(pane, "fsbTab('build')");
        await choose("#fsbMatStep", "ss316", "plain");
        Check((await export()).Parts.All(p => p.Material.Text == "SS 316"), "the Build tab sets every part");

        // 9. New stack parts: a rivet nut's flange sits between the plates; a standoff is turned with its tapped end to the bolt.
        await load(new Dictionary<string, object> { { "head", "hex" }, { "size", "M6" }, { "pitch", 1 }, { "lenMode", "auto" }, { "jc", true }, { "jcMat", "B4" },
            { "stack", new[] { it8("plate"), it8("n-x-C41-Blind-Nut-LF"), it8("plate") } } });
        StackExport rn = await export();
        Check(rn.Error == null && rn.Parts.Count == 2 && rn.Parts[1].Path.StartsWith("jcx/C41-Blind-Nut-LF/M6", StringComparison.Ordinal) && !rn.Parts[1].Flip && rn.Parts[1].Z > 10 && rn.Parts[1].Z < 13,
            "a rivet nut is exported with its flange on the lower plate: " + string.Join(", ", rn.Parts.Select(p => p.Path + "@" + p.Z)) + " " + string.Join("; ", rn.Missing));
        double boltL = double.Parse(System.Text.RegularExpressions.Regex.Match(rn.Parts[0].Path, @"x([\d.]+)\.step$").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Check(boltL >= rn.Parts[1].Z + rn.Parts[1].H - (rn.Parts[1].Z - 10) + 3, "its bolt reaches through the rivet nut: " + boltL + " mm");
        await Js(pane, "fsbTab('build')");
        await Shot(pane, "stack-rivetnut.png");
        await load(new Dictionary<string, object> { { "head", "hex" }, { "size", "M5" }, { "pitch", 0.8 }, { "lenMode", "auto" }, { "jc", false },
            { "stack", new[] { it8("plate"), it8("n-x-C14-Standoff-Thru-SO") } } });
        StackExport so = await export();
        Check(so.Parts.Count == 2 && so.Parts[1].Flip && Math.Abs(so.Parts[1].Z - 10) < 1e-9 && so.Parts[1].H > 1, "a standoff faces the bolt with its tapped end: " + string.Join(", ", so.Parts.Select(p => p.Path + "@" + p.Z + (p.Flip ? " turned" : ""))));
        await Js(pane, "fsbTab('build')");
        string pal = (await Js(pane, "(function(){var o=[],g=null;document.querySelectorAll('#palette .gl,#palette .palb').forEach(function(e){if(e.classList.contains('gl')){g=e.textContent;}else if(/^(Rivet|Spacers)/.test(g)&&!e.disabled){o.push(g.split(' ')[0]+':'+e.textContent);}});document.querySelector('#palette .palb[data-add^=\"n-x-\"]').scrollIntoView();return o.length+' | '+o.filter(function(x){return x.indexOf('Spacers:')===0;}).length+' spacers and standoffs | '+o.filter(function(x){return x.indexOf('Spacers:')===0;}).slice(0,8).join(' | ');})()")).Trim('"');
        Check(int.Parse(pal.Split(' ')[0]) >= 5 && pal.Contains("Spacers:"), "the Build tab's part list offers spacers, standoffs and rivet nuts in M5: " + pal);
        await Shot(pane, "palette-spacers.png");
        string found = (await Js(pane, "(function(){var q=document.getElementById('fsbPalQ');q.value='standoff';q.dispatchEvent(new Event('input',{bubbles:true}));var v=[].filter.call(document.querySelectorAll('#palette .palb'),function(b){return b.style.display!=='none';}).map(function(b){return b.textContent;});q.value='';q.dispatchEvent(new Event('input',{bubbles:true}));return v.length+' | '+v.join(' | ');})()")).Trim('"');
        Check(int.Parse(found.Split(' ')[0]) > 3 && found.Split('|').Skip(1).All(x => x.ToLowerInvariant().Contains("standoff")), "the part list's search box finds the standoffs: " + found);
        await Js(pane, "fsbTab('search');fsbFind('blind nut lf C41 M6','rivetnuts')");
        await choose("#fsbFindMat", "ms", "zinc");
        bridge.OneTitle = null;
        await Js(pane, "document.querySelector('#fsbRes button[data-i]').click()");
        Check(await Until(() => Task.FromResult(bridge.OneTitle != null), 10000) && bridge.OneMaterial != null && bridge.OneMaterial.Text == "MS Zn" && bridge.OneMaterial.PartNumber.StartsWith("A2", StringComparison.Ordinal)
            && bridge.OneStep.EndsWith(".step", StringComparison.Ordinal) && File.ReadAllText(bridge.OneStep).StartsWith("ISO-10303", StringComparison.Ordinal),
            "a rivet nut found by name is unpacked and inserted in its material: " + bridge.OneTitle);
        await Shot(pane, "find-rivetnut.png");
        foreach (string g in new[] { "studs", "weldstuds", "standoffs", "spacers" })
            Check(int.Parse(await Js(pane, "fsbFind('','" + g + "').length")) > 50, "the Search tab lists " + g + ": " + await Js(pane, "fsbFind('','" + g + "').length"));
        await Js(pane, "localStorage.removeItem('fsb-materials')");
        await Js(pane, "fsbFind('','all')");
        await Js(pane, "fsbTab('build')");
        await Js(pane, "localStorage.removeItem('fastener-stack-v3')");
    }

    static object W(string t) { return new { t = t }; }
    static object P(double mm) { return new { t = "plate", mm = mm }; }

    static async Task Shot(TaskPaneHost pane, string name)
    {
        // The page through WebView2's own capture, the native strip through DrawToBitmap, stacked as in the pane.
        string png = Path.Combine(outDir, name);
        using (var ms = new MemoryStream())
        {
            await pane.Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
            using (var page = Image.FromStream(new MemoryStream(ms.ToArray())))
            using (var all = new Bitmap(pane.Width, pane.Height))
            using (var g = Graphics.FromImage(all))
            {
                pane.DrawToBitmap(all, new Rectangle(0, 0, pane.Width, pane.Height));
                g.DrawImage(page, pane.Web.Left, pane.Web.Top, pane.Web.Width, pane.Web.Height);
                all.Save(png, ImageFormat.Png);
            }
        }
        Check(File.Exists(png), "screenshot " + png);
    }
}
