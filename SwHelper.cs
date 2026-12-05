// SwHelper.cs
// The pane's SolidWorks calls (AddIn.cs holds the connect, Task Pane and registration calls).
// Only SolidWorks 2021 (API revision 29) members are called directly.
// Each public method catches its own exceptions and reports them, so no SolidWorks call escapes into the UI thread.
using System;
using System.Collections.Generic;
using System.IO;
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
        /// Where the sub-assembly would be saved, or the reason it cannot be: an existing file or an open document with
        /// that name is never overwritten. A saved parent assembly gets a Fasteners folder beside it; otherwise a cache
        /// folder per SolidWorks major revision, so a file saved by a newer SolidWorks is never opened by an older one.
        /// </summary>
        public string PlanSubAssembly(string assemblyTitle, string name, out string subPath)
        {
            subPath = null;
            try
            {
                IModelDoc2 parent = assemblyTitle == null ? null : FindOpenDocument(assemblyTitle);
                string parentPath = parent == null ? null : parent.GetPathName();
                string folder = !string.IsNullOrEmpty(parentPath)
                    ? Path.Combine(Path.GetDirectoryName(parentPath), "Fasteners")
                    : Path.Combine(SiteFiles.CacheRoot, "parts", "sw" + major);
                subPath = Path.Combine(folder, name + ".SLDASM");
                if (File.Exists(subPath)) return "A sub-assembly called \"" + name + "\" already exists in " + folder + ". Choose another name.";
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
        public InsertReport InsertStack(string assemblyTitle, string name, IList<StackPart> parts, IDictionary<string, string> localSteps)
        {
            var report = new InsertReport();
            var opened = new List<string>(); // titles of documents this call opened and must close
            MathUtility math = null;
            try
            {
                string subPath;
                string problem = PlanSubAssembly(assemblyTitle, name, out subPath);
                if (problem != null) { report.Lines.Add("FAILED  " + problem); return report; }
                IModelDoc2 parent = assemblyTitle == null ? null : FindOpenDocument(assemblyTitle);
                if (assemblyTitle != null && parent == null)
                    report.Lines.Add("NOTE    The assembly " + assemblyTitle + " was closed before the insert; the sub-assembly is created on its own.");
                string folder = Path.GetDirectoryName(subPath);
                Directory.CreateDirectory(folder);
                if (parent != null && string.IsNullOrEmpty(parent.GetPathName()))
                    report.Lines.Add("NOTE    The assembly is not saved yet, so the files go to " + folder + ".");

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
                    if (files.ContainsKey(p.Path)) continue;
                    string title = SubAssemblyName.FileName(p.File);
                    if (title == null || !titles.Add(title)) { title = SiteFiles.LocalTitle(p.Path); titles.Add(title); }
                    files[p.Path] = OpenOrImport(localSteps[p.Path], Path.Combine(folder, title + ".sldprt"), opened);
                }

                // 2. The sub-assembly. NewDocument makes it the active document, which AddComponent5 works on.
                var sub = swApp.NewDocument(template, 0, 0, 0) as IModelDoc2;
                if (sub == null) throw new InvalidOperationException("SolidWorks could not create an assembly from " + template);
                opened.Add(sub.GetTitle());
                var subAsm = (IAssemblyDoc)sub;
                math = (MathUtility)(object)swApp.GetMathUtility();
                foreach (StackPart p in parts)
                {
                    Component2 comp = subAsm.AddComponent5(files[p.Path], (int)swAddComponentConfigOptions_e.swAddComponentConfigOptions_CurrentSelectedConfig, "", false, "", 0, 0, 0);
                    if (comp == null) throw new InvalidOperationException("AddComponent5 returned no component for " + p.Name);
                    Place(sub, subAsm, comp, math, StackExport.Transform(p));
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

                if (parent == null)
                {
                    opened.RemoveAt(opened.Count - 1); // keep the new sub-assembly open: there is no assembly to put it in
                    report.NoAssembly = true;
                    sub.ViewZoomtofit2();
                    return report;
                }

                // 3. Into the parent, at its origin; the user mates it where it belongs.
                int activateErrors = 0;
                var parentModel = swApp.ActivateDoc3(parent.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref activateErrors) as IModelDoc2;
                var parentAsm = parentModel as IAssemblyDoc;
                if (parentAsm == null) throw new InvalidOperationException("could not activate the assembly " + assemblyTitle + " (error " + activateErrors + ")");
                Component2 subComp = parentAsm.AddComponent5(subPath, (int)swAddComponentConfigOptions_e.swAddComponentConfigOptions_CurrentSelectedConfig, "", false, "", 0, 0, 0);
                if (subComp == null) throw new InvalidOperationException("AddComponent5 could not add " + subPath + " to " + assemblyTitle);
                Place(parentModel, parentAsm, subComp, math, new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0 });
                report.Lines.Add("ADDED   " + subComp.Name2 + " to " + assemblyTitle + " at its origin");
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
        public InsertReport InsertPart(string assemblyTitle, string title, string stepPath)
        {
            var report = new InsertReport();
            var opened = new List<string>();
            MathUtility math = null;
            try
            {
                IModelDoc2 parent = assemblyTitle == null ? null : FindOpenDocument(assemblyTitle);
                string parentPath = parent == null ? null : parent.GetPathName();
                string folder = !string.IsNullOrEmpty(parentPath)
                    ? Path.Combine(Path.GetDirectoryName(parentPath), "Fasteners")
                    : Path.Combine(SiteFiles.CacheRoot, "parts", "sw" + major);
                Directory.CreateDirectory(folder);
                string sldprt = OpenOrImport(stepPath, Path.Combine(folder, title + ".sldprt"), opened);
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
        /// Returns the path of a loaded .sldprt for this part, adding the titles it opened to <paramref name="opened"/>.
        /// Reuses a document that is already open (including one with the same file name from another folder, since
        /// SolidWorks cannot hold two documents with one name), then an existing file, and only then imports the STEP.
        /// </summary>
        private string OpenOrImport(string stepPath, string sldprt, List<string> opened)
        {
            string fileName = Path.GetFileName(sldprt);
            foreach (IModelDoc2 d in OpenDocuments())
            {
                string path = d.GetPathName();
                if (!string.IsNullOrEmpty(path) && string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase))
                    return path; // already loaded (maybe as a component): use it as is
            }

            int errors = 0, warnings = 0;
            if (File.Exists(sldprt))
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
