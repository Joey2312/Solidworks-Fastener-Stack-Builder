// SwHelper.cs
// The pane's SolidWorks calls (AddIn.cs holds the connect, Task Pane and registration calls).
// Only SolidWorks 2021 (API revision 29) members are called directly.
// Each public method catches its own exceptions and reports them, so no SolidWorks call escapes into the UI thread.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace FsbSolidWorksAddin
{
    /// <summary>The bridge from the Task Pane to SolidWorks. Created by AddIn on connect; used on the UI thread only.</summary>
    public sealed class SwHelper : ISwBridge
    {
        private readonly ISldWorks swApp;
        private readonly string revision;
        private readonly int major;

        public SwHelper(ISldWorks app, string revisionNumber)
        {
            swApp = app;
            revision = revisionNumber;
            VersionHelper.TryParseRevision(revisionNumber, out major, out _);
        }

        /// <summary>"2022 / 30.1" style text for the pane header.</summary>
        public string VersionText
        {
            get { return VersionHelper.Describe(revision); }
        }

        /// <summary>Reads the active part: file name, feature count, feature names (FirstFeature/GetNextFeature) and material.</summary>
        public PartInfo ReadActivePart()
        {
            var info = new PartInfo();
            try
            {
                var model = swApp.ActiveDoc as IModelDoc2;
                if (model == null)
                {
                    info.Message = "No document is open. Open a part to read its info.";
                    return info;
                }
                if (model.GetType() != (int)swDocumentTypes_e.swDocPART)
                {
                    info.Message = "The active document is not a part (it is an assembly or drawing). Activate a part to read its info.";
                    return info;
                }

                info.IsPart = true;
                string path = model.GetPathName();
                info.FileName = string.IsNullOrEmpty(path) ? model.GetTitle() : Path.GetFileName(path);
                info.FeatureCount = model.GetFeatureCount();

                // Walk the FeatureManager tree at the top level, one feature after the next.
                var feature = model.FirstFeature() as IFeature;
                while (feature != null)
                {
                    info.Features.Add(feature.Name + "  [" + feature.GetTypeName2() + "]");
                    feature = feature.GetNextFeature() as IFeature;
                }

                // Material of the active configuration. Empty when no material is assigned.
                string configName = model.ConfigurationManager.ActiveConfiguration.Name;
                string database;
                string material = ((IPartDoc)model).GetMaterialPropertyName2(configName, out database);
                info.Material = string.IsNullOrEmpty(material) ? "(none assigned)" : material + (string.IsNullOrEmpty(database) ? "" : " (" + database + ")");
            }
            catch (Exception ex)
            {
                info.Message = "Error reading the part: " + ex.Message;
                Log.Write("ReadActivePart: " + ex);
            }
            return info;
        }

        /// <summary>Title of the active assembly, or null. The pane captures it on click.</summary>
        public string ActiveAssemblyTitle()
        {
            try
            {
                var active = swApp.ActiveDoc as IModelDoc2;
                return active != null && active.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY ? active.GetTitle() : null;
            }
            catch (Exception ex)
            {
                Log.Write("ActiveAssemblyTitle: " + ex);
                return null;
            }
        }

        /// <summary>
        /// Where the sub-assembly would be saved, or the reason it cannot be. The files go in a Fasteners folder beside the
        /// assembly, so an unsaved assembly is refused until it is saved; with no assembly open at all, a cache folder per
        /// SolidWorks major revision is used (a file saved by a newer SolidWorks is never opened by an older one).
        /// An existing sub-assembly of that name is reused (<paramref name="reuse"/>) only when its stack file records the
        /// same stack (parts, places and plate thicknesses); otherwise, as an open assembly of that name, it is refused.
        /// </summary>
        public string PlanSubAssembly(string assemblyTitle, string name, string signature, out string subPath, out bool reuse)
        {
            subPath = null; reuse = false;
            try
            {
                IModelDoc2 parent = assemblyTitle == null ? null : FindOpenDocument(assemblyTitle);
                string parentPath = parent == null ? null : parent.GetPathName();
                if (parent != null && string.IsNullOrEmpty(parentPath))
                    return "Save " + parent.GetTitle() + " first: the stack's files are saved in a Fasteners folder beside it.";
                string folder = !string.IsNullOrEmpty(parentPath)
                    ? Path.Combine(Path.GetDirectoryName(parentPath), "Fasteners")
                    : Path.Combine(SiteFiles.CacheRoot, "parts", "sw" + major);
                subPath = Path.Combine(folder, name + ".SLDASM");
                if (File.Exists(subPath))
                {
                    string recorded, seatName;
                    if (!StackExport.ReadStackFile(subPath, out recorded, out seatName))
                        return "A sub-assembly called \"" + name + "\" already exists in " + folder + " without a record of its stack, so it cannot be checked. Choose another name.";
                    if (recorded != signature)
                        return "A sub-assembly called \"" + name + "\" already exists in " + folder + " with a different stack (parts, lengths or plate thicknesses). Choose another name.";
                    reuse = true;   // the same stack: insert the existing sub-assembly again
                    return null;
                }
                foreach (IModelDoc2 d in OpenDocuments())
                {
                    if (d.GetType() == (int)swDocumentTypes_e.swDocASSEMBLY
                        && (string.Equals(d.GetTitle(), name, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(Path.GetFileNameWithoutExtension(d.GetTitle()), name, StringComparison.OrdinalIgnoreCase)))
                        return "An assembly called \"" + name + "\" is already open. Choose another name.";
                }
                return null;
            }
            catch (Exception ex)
            {
                Log.Write("PlanSubAssembly: " + ex);
                return "Could not check the name: " + ex.Message;
            }
        }

        /// <summary>
        /// Builds the stack as its own assembly and inserts it into the parent:
        /// 1. each STEP is imported once and saved as a .sldprt beside the sub-assembly (LoadFile4, SaveAs);
        /// 2. a new assembly from the default assembly template gets every part (AddComponent5 at the origin, then the
        ///    exact place with Transform2) and is saved as &lt;name&gt;.SLDASM;
        /// 3. the sub-assembly is added to the parent at the parent's origin and its window is closed.
        /// With no parent assembly open, the sub-assembly stays open instead. Runs on the UI thread.
        /// </summary>
        public InsertReport InsertStack(string assemblyTitle, string name, IList<StackPart> parts, IDictionary<string, string> localSteps, double? seat, string signature)
        {
            var report = new InsertReport();
            var opened = new List<string>(); // titles of documents this call opened and must close
            MathUtility math = null;
            try
            {
                string subPath; bool reuse;
                string problem = PlanSubAssembly(assemblyTitle, name, signature, out subPath, out reuse);
                if (problem != null) { report.Lines.Add("FAILED  " + problem); return report; }
                IModelDoc2 parent = assemblyTitle == null ? null : FindOpenDocument(assemblyTitle);
                if (assemblyTitle != null && parent == null)
                    report.Lines.Add("NOTE    The assembly " + assemblyTitle + " was closed before the insert; the sub-assembly is created on its own.");
                math = (MathUtility)(object)swApp.GetMathUtility();
                // The circular edges selected in the assembly are read now: opening and saving documents below drops the selection.
                double seatFileZ = 0; bool seatFaces = true;
                int seatIndex = seat == null ? -1 : StackExport.SeatPart(parts, seat.Value, out seatFileZ, out seatFaces);
                List<MateTarget> targets = parent == null ? new List<MateTarget>() : CaptureTargets(parent, math, report);
                if (targets.Count > 0 && seatIndex < 0)
                {
                    report.Lines.Add("NOTE    No part of this stack sits on a plate (" + (seat == null ? "the stack has no plate" : "nothing ends at the top plate") + "), so it is not mated to the selected edges.");
                    targets.Clear();
                }
                string seatName = null;

                if (reuse)
                {
                    // The same stack was built under this name before: insert that sub-assembly again instead of a new one.
                    string recorded;
                    StackExport.ReadStackFile(subPath, out recorded, out seatName);
                    report.SubAssembly = subPath;
                    report.Reused = true;
                    report.Lines.Add("REUSED  " + subPath + " (the same stack)");
                    if (parent == null)
                    {
                        int openErrors = 0, openWarnings = 0;
                        var doc = swApp.OpenDoc6(subPath, (int)swDocumentTypes_e.swDocASSEMBLY, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref openErrors, ref openWarnings) as IModelDoc2;
                        if (doc != null) doc.ViewZoomtofit2();
                        report.NoAssembly = true;
                        return report;
                    }
                }
                else
                {
                    string folder = Path.GetDirectoryName(subPath);
                    Directory.CreateDirectory(folder);

                    string template = swApp.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swDefaultTemplateAssembly);
                    if (string.IsNullOrEmpty(template) || !File.Exists(template))
                        throw new InvalidOperationException("No default assembly template is set (Tools > Options > System Options > Default Templates)"
                            + (string.IsNullOrEmpty(template) ? "." : ": " + template + " does not exist."));

                    // 1. One .sldprt per library file (two washers = one import, two components).
                    // Named as the page names the download ("M6x35.Allen bolt partly threaded-B6A0206035"); if two different
                    // files of one stack would get the same name, or the name is unusable, the library path names it instead.
                    var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var titles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (StackPart p in parts)
                    {
                        if (files.ContainsKey(p.Key)) continue;
                        string title = SubAssemblyName.FileName(p.File);
                        if (title == null || !titles.Add(title)) { title = SiteFiles.LocalTitle(p.Path) + (p.Material == null ? "" : " " + p.Material.Text); titles.Add(title); }
                        files[p.Key] = OpenOrImport(localSteps[p.Path], Path.Combine(folder, title + ".sldprt"), p.Material, opened, report);
                    }

                    // 2. The sub-assembly. NewDocument makes it the active document, which AddComponent5 works on.
                    var sub = swApp.NewDocument(template, 0, 0, 0) as IModelDoc2;
                    if (sub == null) throw new InvalidOperationException("SolidWorks could not create an assembly from " + template);
                    opened.Add(sub.GetTitle());
                    var subAsm = (IAssemblyDoc)sub;
                    for (int i = 0; i < parts.Count; i++)
                    {
                        StackPart p = parts[i];
                        Component2 comp = subAsm.AddComponent5(files[p.Key], (int)swAddComponentConfigOptions_e.swAddComponentConfigOptions_CurrentSelectedConfig, "", false, "", 0, 0, 0);
                        if (comp == null) throw new InvalidOperationException("AddComponent5 returned no component for " + p.Name);
                        Place(sub, subAsm, comp, math, StackExport.Transform(p));
                        if (i == seatIndex) seatName = comp.Name2;
                        report.Lines.Add("OK      " + p.Name + " at " + Math.Round(p.Z, 2).ToString(System.Globalization.CultureInfo.InvariantCulture) + " mm" + (p.Flip ? " (turned over)" : ""));
                    }
                    sub.EditRebuild3();
                    int saveErrors = 0, saveWarnings = 0;
                    bool saved = sub.Extension.SaveAs(subPath, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                        (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref saveErrors, ref saveWarnings);
                    if (!saved) throw new InvalidOperationException("SaveAs " + subPath + " failed (error " + saveErrors + ")");
                    opened[opened.Count - 1] = sub.GetTitle(); // SaveAs renamed the window
                    report.SubAssembly = subPath;
                    report.Lines.Add("SAVED   " + subPath);
                    StackExport.WriteStackFile(subPath, signature, seatName);   // lets the name be reused for this same stack

                    if (parent == null)
                    {
                        opened.RemoveAt(opened.Count - 1); // keep the new sub-assembly open: there is no assembly to put it in
                        report.NoAssembly = true;
                        sub.ViewZoomtofit2();
                        return report;
                    }
                }

                // 3. Into the parent: one copy per selected edge, placed and mated there; with no edge, one copy at its origin.
                int activateErrors = 0;
                var parentModel = swApp.ActivateDoc3(parent.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref activateErrors) as IModelDoc2;
                var parentAsm = parentModel as IAssemblyDoc;
                if (parentAsm == null) throw new InvalidOperationException("could not activate the assembly " + assemblyTitle + " (error " + activateErrors + ")");
                if (targets.Count > 0 && seatName == null)
                    report.Lines.Add("NOTE    " + Path.GetFileName(StackExport.StackFile(subPath)) + " does not name the part on the plate, so the copies are placed on the edges but not mated.");
                for (int k = 0; k < Math.Max(1, targets.Count); k++)
                {
                    MateTarget target = k < targets.Count ? targets[k] : null;
                    Component2 subComp = parentAsm.AddComponent5(subPath, (int)swAddComponentConfigOptions_e.swAddComponentConfigOptions_CurrentSelectedConfig, "", false, "", 0, 0, 0);
                    if (subComp == null) throw new InvalidOperationException("AddComponent5 could not add " + subPath + " to " + assemblyTitle);
                    report.Copies++;
                    if (target != null)
                    {
                        Place(parentModel, parentAsm, subComp, math, StackExport.PlaceAt(target.Centre, target.Down, seat.Value));
                        report.AtEdge++;
                        report.Lines.Add("ADDED   " + subComp.Name2 + " to " + assemblyTitle + " on " + target.Text);
                        if (seatName != null && MateStack(parentModel, parentAsm, subComp, seatName, seatFileZ, seatFaces, target, report)) report.Mated++;
                    }
                    else
                    {
                        Place(parentModel, parentAsm, subComp, math, new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 });
                        report.Lines.Add("ADDED   " + subComp.Name2 + " to " + assemblyTitle + " at its origin");
                    }
                }
                parentModel.GraphicsRedraw2();
            }
            catch (Exception ex)
            {
                report.Lines.Add("FAILED  " + ex.Message);
                Log.Write("InsertStack: " + ex);
            }
            finally
            {
                if (math != null) Marshal.ReleaseComObject(math);
                // Close the windows this call opened. Files the parent uses stay loaded as its components.
                foreach (string title in opened)
                {
                    try { swApp.CloseDoc(title); }
                    catch (Exception ex) { Log.Write("CloseDoc " + title + ": " + ex.Message); }
                }
            }
            return report;
        }

        /// <summary>
        /// One library part on its own (the Search tab's Insert): imported once as &lt;title&gt;.sldprt (beside the
        /// assembly in Fasteners\, as for stacks) and added to the assembly that was active at the click, at its origin.
        /// With no assembly open, the part is opened on its own. report.SubAssembly holds the .sldprt path.
        /// </summary>
        public InsertReport InsertPart(string assemblyTitle, string title, string stepPath, bool place, PartMaterial material)
        {
            var report = new InsertReport();
            var opened = new List<string>();
            MathUtility math = null;
            try
            {
                IModelDoc2 parent = assemblyTitle == null ? null : FindOpenDocument(assemblyTitle);
                string parentPath = parent == null ? null : parent.GetPathName();
                if (parent != null && string.IsNullOrEmpty(parentPath))
                {
                    report.Lines.Add("FAILED  Save " + parent.GetTitle() + " first: the part is saved in a Fasteners folder beside it.");
                    return report;
                }
                string folder = !string.IsNullOrEmpty(parentPath)
                    ? Path.Combine(Path.GetDirectoryName(parentPath), "Fasteners")
                    : Path.Combine(SiteFiles.CacheRoot, "parts", "sw" + major);
                Directory.CreateDirectory(folder);
                string sldprt = OpenOrImport(stepPath, Path.Combine(folder, title + ".sldprt"), material, opened, report);
                report.SubAssembly = sldprt;
                report.Lines.Add("PART    " + sldprt);
                if (parent == null)
                {
                    int openErrors = 0, openWarnings = 0;   // no assembly: show the part itself
                    opened.Clear();
                    var doc = swApp.OpenDoc6(sldprt, (int)swDocumentTypes_e.swDocPART, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref openErrors, ref openWarnings) as IModelDoc2;
                    if (doc != null) doc.ViewZoomtofit2();
                    report.NoAssembly = true;
                    return report;
                }
                int activateErrors = 0;
                var parentModel = swApp.ActivateDoc3(parent.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref activateErrors) as IModelDoc2;
                var parentAsm = parentModel as IAssemblyDoc;
                if (parentAsm == null) throw new InvalidOperationException("could not activate the assembly " + assemblyTitle + " (error " + activateErrors + ")");
                if (place)
                {
                    // SolidWorks' own Insert Component: it lists the open documents and puts the chosen one on the pointer,
                    // so the part stays open in its window (not closed below). 13 = swCommands_InsertComponents.
                    int openErrors = 0, openWarnings = 0;
                    swApp.OpenDoc6(sldprt, (int)swDocumentTypes_e.swDocPART, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref openErrors, ref openWarnings);
                    opened.Clear();
                    parentModel = swApp.ActivateDoc3(parent.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref activateErrors) as IModelDoc2;
                    if (!swApp.RunCommand(13, "")) throw new InvalidOperationException("SolidWorks did not start Insert Component");
                    report.Placing = true;
                    report.Lines.Add("PLACE   Insert Component started in " + assemblyTitle + ": click to place " + Path.GetFileName(sldprt));
                    return report;
                }
                Component2 comp = parentAsm.AddComponent5(sldprt, (int)swAddComponentConfigOptions_e.swAddComponentConfigOptions_CurrentSelectedConfig, "", false, "", 0, 0, 0);
                if (comp == null) throw new InvalidOperationException("AddComponent5 could not add " + sldprt + " to " + assemblyTitle);
                math = (MathUtility)(object)swApp.GetMathUtility();
                Place(parentModel, parentAsm, comp, math, new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 });
                report.Lines.Add("ADDED   " + comp.Name2 + " to " + assemblyTitle + " at its origin");
                parentModel.GraphicsRedraw2();
            }
            catch (Exception ex)
            {
                report.Lines.Add("FAILED  " + ex.Message);
                Log.Write("InsertPart: " + ex);
            }
            finally
            {
                if (math != null) Marshal.ReleaseComObject(math);
                foreach (string t in opened)
                {
                    try { swApp.CloseDoc(t); }
                    catch (Exception ex) { Log.Write("CloseDoc " + t + ": " + ex.Message); }
                }
            }
            return report;
        }

        /// <summary>The circular edge picked in the assembly: where the stack goes (assembly space, metres) and its entities.</summary>
        private sealed class MateTarget
        {
            public double[] Centre, Down;   // circle centre; unit axis pointing into the material (the way the bolt goes)
            public object EdgeRef, FaceRef; // persistent references: selections and window switches do not survive
            public string Text;
        }

        /// <summary>
        /// Reads every selected circular edge of the assembly, one target each (each gets its own copy of the stack). No
        /// selection: an empty list, so one copy goes to the origin as before. Anything else selected is skipped with a NOTE.
        /// </summary>
        private List<MateTarget> CaptureTargets(IModelDoc2 asm, MathUtility math, InsertReport report)
        {
            var targets = new List<MateTarget>();
            ISelectionMgr sm;
            int count;
            try
            {
                sm = (ISelectionMgr)(object)asm.SelectionManager;
                count = sm.GetSelectedObjectCount2(-1);
            }
            catch (Exception ex)
            {
                Log.Write("CaptureTargets: " + ex);
                report.Lines.Add("NOTE    Could not read the selection (" + ex.Message + "), so the stack goes to the origin.");
                return targets;
            }
            for (int i = 1; i <= count; i++)
            {
                MateTarget t = CaptureTarget(asm, sm, i, math, report);
                if (t != null) targets.Add(t);
            }
            return targets;
        }

        /// <summary>Selected item <paramref name="i"/> as a target, or null with a NOTE when it is not a usable circular edge.</summary>
        private MateTarget CaptureTarget(IModelDoc2 asm, ISelectionMgr sm, int i, MathUtility math, InsertReport report)
        {
            try
            {
                var edge = sm.GetSelectedObjectType3(i, -1) == (int)swSelectType_e.swSelEDGES ? (object)sm.GetSelectedObject6(i, -1) as IEdge : null;
                var curve = edge == null ? null : (object)edge.GetCurve() as ICurve;
                if (curve == null || !curve.IsCircle())
                {
                    report.Lines.Add("NOTE    Selected item " + i + " is not a circular edge, so it gets no copy.");
                    return null;
                }
                double[] centre, into; IFace2 planar;
                if (!EdgeSeat(edge, out centre, out into, out planar))
                {
                    report.Lines.Add("NOTE    Could not tell which side of selected edge " + i + " is material, so it gets no copy.");
                    return null;
                }
                // The edge's geometry is in its part's own space: move it into the assembly with the component's transform.
                var comp = (object)sm.GetSelectedObjectsComponent4(i, -1) as IComponent2;
                MathTransform xf = comp == null ? null : (comp.GetTotalTransform(false) as MathTransform ?? comp.Transform2);
                if (xf != null)
                {
                    centre = (double[])(object)((MathPoint)(object)((MathPoint)(object)math.CreatePoint(centre)).MultiplyTransform(xf)).ArrayData;
                    into = (double[])(object)((MathVector)(object)((MathVector)(object)math.CreateVector(into)).MultiplyTransform(xf)).ArrayData;
                }
                var t = new MateTarget
                {
                    Centre = centre, Down = StackExport.Unit(into),
                    EdgeRef = asm.Extension.GetPersistReference3(edge),
                    FaceRef = planar == null ? null : asm.Extension.GetPersistReference3(planar),
                    Text = (comp == null ? "" : comp.Name2 + ", ") + "edge D" + Math.Round(((double[])(object)curve.CircleParams)[6] * 2000, 2).ToString(System.Globalization.CultureInfo.InvariantCulture),
                };
                Log.Write("mate target " + t.Text + " centre " + string.Join(",", t.Centre) + " down " + string.Join(",", t.Down) + (planar == null ? " (no planar face)" : ""));
                return t;
            }
            catch (Exception ex)
            {
                Log.Write("CaptureTarget " + i + ": " + ex);
                report.Lines.Add("NOTE    Could not read selected edge " + i + " (" + ex.Message + "), so it gets no copy.");
                return null;
            }
        }

        /// <summary>
        /// A circular edge's centre, its axis pointing into the material it bounds, and its adjacent planar face (or null),
        /// in the part's own space (metres). The material side is where the adjacent non-planar face (a hole's bore, a
        /// boss's side) reaches along the axis.
        /// </summary>
        private static bool EdgeSeat(IEdge edge, out double[] centre, out double[] into, out IFace2 planar)
        {
            double[] cp = (double[])(object)((ICurve)(object)edge.GetCurve()).CircleParams;   // centre xyz, axis xyz, radius
            centre = new[] { cp[0], cp[1], cp[2] };
            double[] axis = StackExport.Unit(new[] { cp[3], cp[4], cp[5] });
            into = null; planar = null;
            double best = 0;
            foreach (object o in (object[])(object)edge.GetTwoAdjacentFaces2() ?? new object[0])
            {
                var f = o as IFace2;
                if (f == null) continue;
                var surf = (object)f.GetSurface() as ISurface;
                if (surf != null && surf.IsPlane()) { planar = planar ?? f; continue; }
                double[] b = (double[])(object)f.GetBox();
                double s = ((b[0] + b[3]) / 2 - centre[0]) * axis[0] + ((b[1] + b[4]) / 2 - centre[1]) * axis[1] + ((b[2] + b[5]) / 2 - centre[2]) * axis[2];
                if (Math.Abs(s) > Math.Abs(best)) best = s;
            }
            if (Math.Abs(best) < 1e-7) return false;
            into = best > 0 ? axis : new[] { -axis[0], -axis[1], -axis[2] };
            return true;
        }

        /// <summary>
        /// Mates the stack to the target: the face of the seated part that lies on the plate is coincident with the plate's
        /// face (or with the selected edge when it has no flat face), and the part's circular edge there is concentric with
        /// the selected edge. The stack is already in place, so the mates only hold it there. False, with the reason in the
        /// report, when a mate is refused; the stack then stays placed but unmated.
        /// </summary>
        private bool MateStack(IModelDoc2 model, IAssemblyDoc asm, Component2 subComp, string seatName, double fileZ, bool facesPlate, MateTarget target, InsertReport report)
        {
            try
            {
                // The seated part inside the inserted sub-assembly, in the context of this assembly.
                IComponent2 child = null;
                foreach (object o in (object[])(object)subComp.GetChildren() ?? new object[0])
                {
                    var c = o as IComponent2;
                    if (c != null && seatName != null && (c.Name2 == seatName || c.Name2.EndsWith("/" + seatName, StringComparison.OrdinalIgnoreCase))) child = c;
                }
                if (child == null) throw new InvalidOperationException("the part on the plate (" + seatName + ") was not found in the sub-assembly");
                // Its flat face at the seat height and that face's largest circular edge on the axis. The face is looked for in
                // the part's own space (file z, metres) and, should SolidWorks report it there, in this assembly's space, where
                // the stack was just placed with its seat on the target's centre.
                double z = fileZ / 1000.0;
                var seen = new List<string>();
                IFace2 seatFace = null; IEdge seatEdge = null; double seatR = 0;
                object info;
                foreach (object bo in (object[])(object)child.GetBodies3((int)swBodyType_e.swSolidBody, out info) ?? new object[0])
                    foreach (object fo in (object[])(object)((IBody2)bo).GetFaces() ?? new object[0])
                    {
                        var f = (IFace2)fo;
                        var surf = (object)f.GetSurface() as ISurface;
                        if (surf == null || !surf.IsPlane()) continue;
                        double[] pp = (double[])(object)surf.PlaneParams;   // normal xyz, point xyz
                        seen.Add(string.Join(",", pp.Select(v => Math.Round(v, 6))));
                        bool own = Math.Abs(Math.Abs(pp[2]) - 1) < 1e-6 && Math.Abs(pp[5] - z) < 1e-5;
                        bool asmSpace = Math.Abs(Math.Abs(Dot(pp, 0, target.Down)) - 1) < 1e-6
                            && Math.Abs(Dot(new[] { pp[3] - target.Centre[0], pp[4] - target.Centre[1], pp[5] - target.Centre[2] }, 0, target.Down)) < 1e-5;
                        if (!own && !asmSpace) continue;
                        foreach (object eo in (object[])(object)f.GetEdges() ?? new object[0])
                        {
                            var e = (IEdge)eo;
                            var cu = (object)e.GetCurve() as ICurve;
                            if (cu == null || !cu.IsCircle()) continue;
                            double[] cp = (double[])(object)cu.CircleParams;
                            bool onAxis = own ? Math.Abs(cp[0]) < 1e-6 && Math.Abs(cp[1]) < 1e-6
                                : Math.Abs(cp[0] - target.Centre[0]) + Math.Abs(cp[1] - target.Centre[1]) + Math.Abs(cp[2] - target.Centre[2]) < 1e-5;
                            if (!onAxis || cp[6] <= seatR) continue;
                            seatFace = f; seatEdge = e; seatR = cp[6];
                        }
                    }
                if (seatEdge == null)
                {
                    MathTransform t = child.GetTotalTransform(false) as MathTransform;
                    Log.Write("mate seat not found on " + child.Name2 + " at file z " + fileZ + "; planar faces (normal, point): " + string.Join(" | ", seen)
                        + "; transform " + (t == null ? "none" : string.Join(",", ((double[])(object)t.ArrayData).Select(v => Math.Round(v, 6)))));
                    throw new InvalidOperationException("no flat face with a round edge was found on " + child.Name2 + " at the top of the plates");
                }
                // A face that looks down the stack onto the plate is anti-aligned with the plate's face; a countersunk head's
                // flush top looks the same way as the plate's face (aligned).
                Log.Write("mate seat " + child.Name2 + " z " + fileZ + " r " + seatR + (facesPlate ? " faces the plate" : " faces away (flush head)"));

                int err;
                object edgeObj = model.Extension.GetObjectByPersistReference3(target.EdgeRef, out err);
                object faceObj = target.FaceRef == null ? null : model.Extension.GetObjectByPersistReference3(target.FaceRef, out err);
                if (edgeObj == null) throw new InvalidOperationException("the selected edge could not be found again (error " + err + ")");
                var sm = (ISelectionMgr)(object)model.SelectionManager;
                var data = (SelectData)(object)sm.CreateSelectData();
                data.Mark = 1;

                model.ClearSelection2(true);
                bool picked = ((IEntity)(faceObj ?? edgeObj)).Select4(false, data) & ((IEntity)seatFace).Select4(true, data);
                int align = faceObj == null ? (int)swMateAlign_e.swMateAlignCLOSEST
                    : facesPlate ? (int)swMateAlign_e.swMateAlignANTI_ALIGNED : (int)swMateAlign_e.swMateAlignALIGNED;
                int mateErr = 0;
                object coincident = picked ? asm.AddMate5((int)swMateType_e.swMateCOINCIDENT, align, false, 0, 0, 0, 0, 0, 0, 0, 0, false, false, 0, out mateErr) : null;
                if (coincident == null) throw new InvalidOperationException("SolidWorks refused the coincident mate (" + (picked ? "error " + mateErr : "could not select the faces") + ")");
                report.Lines.Add("MATED   coincident: " + child.Name2 + " on " + target.Text + (faceObj == null ? "" : "'s face"));

                model.ClearSelection2(true);
                picked = ((IEntity)edgeObj).Select4(false, data) & ((IEntity)seatEdge).Select4(true, data);
                object concentric = picked ? asm.AddMate5((int)swMateType_e.swMateCONCENTRIC, (int)swMateAlign_e.swMateAlignCLOSEST, false, 0, 0, 0, 0, 0, 0, 0, 0, false, false, 0, out mateErr) : null;
                if (concentric == null) throw new InvalidOperationException("SolidWorks refused the concentric mate (" + (picked ? "error " + mateErr : "could not select the edges") + ")");
                report.Lines.Add("MATED   concentric: " + child.Name2 + " with " + target.Text);
                model.ClearSelection2(true);
                model.EditRebuild3();
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("MateStack: " + ex);
                report.Lines.Add("NOTE    Placed on the selected edge but not mated: " + ex.Message);
                try { model.ClearSelection2(true); } catch (Exception) { }
                return false;
            }
        }

        private static double Dot(double[] a, int offset, double[] b)
        {
            return a[offset] * b[0] + a[offset + 1] * b[1] + a[offset + 2] * b[2];
        }

        /// <summary>
        /// Moves a component to an exact place. AddComponent5's X/Y/Z position the bounding-box centre, not the origin, so
        /// components are added at the origin and then given this transform. The first component of an empty assembly
        /// comes in fixed: it is floated for the move and fixed again, so the assembly keeps its ground.
        /// </summary>
        private static void Place(IModelDoc2 asmModel, IAssemblyDoc asm, Component2 comp, MathUtility math, double[] arrayData)
        {
            var xform = (MathTransform)(object)math.CreateTransform(arrayData);
            bool wasFixed = comp.IsFixed();
            try
            {
                if (wasFixed) SetFixed(asmModel, asm, comp, false);
                comp.Transform2 = xform;
            }
            finally
            {
                if (wasFixed && !comp.IsFixed()) SetFixed(asmModel, asm, comp, true);
                Marshal.ReleaseComObject(xform);
            }
        }

        /// <summary>Fixes or floats one component: FixComponent/UnfixComponent act on the current selection.</summary>
        private static void SetFixed(IModelDoc2 asmModel, IAssemblyDoc asm, Component2 comp, bool fix)
        {
            asmModel.ClearSelection2(true);
            if (!comp.Select4(false, null, false)) throw new InvalidOperationException("could not select " + comp.Name2 + " to " + (fix ? "fix" : "float") + " it");
            if (fix) asm.FixComponent(); else asm.UnfixComponent();
            asmModel.ClearSelection2(true);
        }

        private IEnumerable<IModelDoc2> OpenDocuments()
        {
            object[] docs = swApp.GetDocuments() as object[];
            if (docs == null) yield break;
            foreach (object o in docs)
            {
                var d = o as IModelDoc2;
                if (d != null) yield return d;
            }
        }

        /// <summary>The open document with this title (title to title, so the Explorer extension setting does not matter), or null.</summary>
        private IModelDoc2 FindOpenDocument(string title)
        {
            foreach (IModelDoc2 d in OpenDocuments())
                if (string.Equals(d.GetTitle(), title, StringComparison.OrdinalIgnoreCase)) return d;
            return null;
        }

        /// <summary>
        /// Gives a newly imported part its material: the closest one in SolidWorks' database (mass, appearance), and the exact
        /// grade, coating and JC part number as custom properties for the BOM. Only new imports: a saved part keeps what it has,
        /// and the file name carries the material, so another material is another file.
        /// </summary>
        private static void ApplyMaterial(IModelDoc2 doc, PartMaterial m, string file, InsertReport report)
        {
            string database;
            ((IPartDoc)doc).SetMaterialPropertyName2("", "SOLIDWORKS Materials", m.SwName);
            string got = ((IPartDoc)doc).GetMaterialPropertyName2("", out database);
            bool set = string.Equals(got, m.SwName, StringComparison.OrdinalIgnoreCase);
            if (!set) report.Lines.Add("NOTE    " + file + ": SolidWorks has no material \"" + m.SwName + "\", so its mass uses the default density.");
            ICustomPropertyManager props = doc.Extension.get_CustomPropertyManager("");
            foreach (var kv in new[] { new[] { "Material", m.Text }, new[] { "Grade", m.Grade }, new[] { "Finish", m.Finish }, new[] { "JC Part Number", m.PartNumber } })
                if (!string.IsNullOrEmpty(kv[1])) props.Add3(kv[0], (int)swCustomInfoType_e.swCustomInfoText, kv[1], (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
            report.Lines.Add("MATERIAL " + file + ": " + m.Text + (set ? " (SolidWorks: " + got + ")" : ""));
        }

        /// <summary>
        /// Returns the path of a loaded .sldprt for this part, adding the titles it opened to <paramref name="opened"/>.
        /// Reuses a document that is already open (including one with the same file name from another folder, since
        /// SolidWorks cannot hold two documents with one name), then an existing file, and only then imports the STEP.
        /// An existing file older than its library STEP (the library was updated since) is imported again over it.
        /// </summary>
        private string OpenOrImport(string stepPath, string sldprt, PartMaterial material, List<string> opened, InsertReport report)
        {
            string fileName = Path.GetFileName(sldprt);
            foreach (IModelDoc2 d in OpenDocuments())
            {
                string path = d.GetPathName();
                if (string.IsNullOrEmpty(path) || !string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(path) && File.GetLastWriteTimeUtc(stepPath) > File.GetLastWriteTimeUtc(path))
                    report.Lines.Add("NOTE    " + fileName + " is open in SolidWorks, so its older import is used. Close the documents that use it and insert again for the updated library part.");
                return path; // already loaded (maybe as a component): use it as is
            }

            int errors = 0, warnings = 0;
            bool stale = File.Exists(sldprt) && File.GetLastWriteTimeUtc(stepPath) > File.GetLastWriteTimeUtc(sldprt);
            if (stale) report.Lines.Add("REIMPORT " + fileName + ": the library file is newer than this import");
            if (File.Exists(sldprt) && !stale)
            {
                var existing = swApp.OpenDoc6(sldprt, (int)swDocumentTypes_e.swDocPART, (int)swOpenDocOptions_e.swOpenDocOptions_Silent, "", ref errors, ref warnings);
                if (existing == null) throw new InvalidOperationException("could not open " + sldprt + " (error " + errors + ")");
                opened.Add(existing.GetTitle());
                return sldprt;
            }

            var doc = swApp.LoadFile4(stepPath, "", (object)swApp.GetImportFileData(stepPath), ref errors) as IModelDoc2;
            if (doc == null) throw new InvalidOperationException("SolidWorks could not import " + Path.GetFileName(stepPath) + " (error " + errors + ")");
            if (doc.GetType() != (int)swDocumentTypes_e.swDocPART)
            {
                // A multi-body STEP can come in as an assembly. Close it and report; only single parts are placed.
                try { swApp.CloseDoc(doc.GetTitle()); } catch (Exception ex) { Log.Write("CloseDoc import: " + ex.Message); }
                throw new InvalidOperationException(Path.GetFileName(stepPath) + " imported as an assembly; only single parts are supported");
            }
            if (material != null) ApplyMaterial(doc, material, Path.GetFileName(sldprt), report);
            int saveErrors = 0, saveWarnings = 0;
            bool saved = doc.Extension.SaveAs(sldprt, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref saveErrors, ref saveWarnings);
            // SaveAs renames the open document, so read the title afterwards; the old import title no longer exists.
            opened.Add(doc.GetTitle());
            if (!saved) throw new InvalidOperationException("SaveAs " + sldprt + " failed (error " + saveErrors + ")");
            return sldprt;
        }
    }
}
