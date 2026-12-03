// AddIn.cs
// The SolidWorks add-in entry point (ISwAddin). SolidWorks creates this class through COM at startup or
// from Tools > Add-Ins, calls ConnectToSW, and calls DisconnectFromSW on exit. Nothing here throws into SolidWorks.
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SolidWorks.Interop.swpublished;

namespace FsbSolidWorksAddin
{
    [ComVisible(true)]
    [Guid("7003A2F4-998D-40C9-852C-B7D220D4D3AD")]
    [ProgId("FsbSolidWorksAddin.SwAddIn")]
    public sealed class SwAddIn : ISwAddin
    {
        /// <summary>Title and description shown in Tools > Add-Ins. No year or version in either.</summary>
        public const string AddinTitle = "Fastener Stack Builder";
        public const string AddinDescription = "The Fastener Stack Builder website in a Task Pane: size a bolted joint and insert its fasteners as a named sub-assembly.";

        /// <summary>
        /// SolidWorks loads this DLL from its own folder by codebase, but resolves other assemblies from the SolidWorks
        /// folder. The WebView2 assemblies ship next to this DLL, so they are resolved from here, and only for a request
        /// whose name and version match the file (another add-in that wants another version is left alone).
        /// Registered before SolidWorks creates the pane, whose type uses them.
        /// </summary>
        static SwAddIn()
        {
            // Diagnostics: SolidWorks exits without a report on an unhandled .NET exception, so log it first.
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("UNHANDLED: " + e.ExceptionObject);
            string dir = Path.GetDirectoryName(typeof(SwAddIn).Assembly.Location);
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                var want = new System.Reflection.AssemblyName(e.Name);
                if (!want.Name.StartsWith("Microsoft.Web.WebView2.", StringComparison.Ordinal)) return null;
                string file = Path.Combine(dir, want.Name + ".dll");
                if (!File.Exists(file)) return null;
                var have = System.Reflection.AssemblyName.GetAssemblyName(file);
                return want.Version == null || want.Version == have.Version ? System.Reflection.Assembly.LoadFrom(file) : null;
            };
        }

        /// <summary>ProgId of the Task Pane control (must match TaskPaneHost's ProgId attribute).</summary>
        private const string TaskPaneProgId = "FsbSolidWorksAddin.TaskPaneHost";

        /// <summary>Icon sizes for the Task Pane tab. Files live in the icons folder next to the DLL.</summary>
        private static readonly int[] IconSizes = { 20, 32, 40, 64, 96, 128 };

        private ISldWorks swApp;
        private int addinCookie;
        private TaskpaneView taskPane;
        private TaskPaneHost paneControl;   // the managed control AddControl created (a .NET object, not a COM proxy)

        /// <summary>
        /// Called by SolidWorks after load. Stores the cookie, registers the callback info, logs the revision and
        /// creates the Task Pane. Returns true even when the pane fails, so the add-in stays listed and the log says why.
        /// </summary>
        public bool ConnectToSW(object ThisSW, int Cookie)
        {
            try
            {
                swApp = (ISldWorks)ThisSW;
                addinCookie = Cookie;
                // Tell SolidWorks about this add-in's callback object and cookie (module handle 0 for managed add-ins).
                swApp.SetAddinCallbackInfo2(0, this, addinCookie);

                string revision = swApp.RevisionNumber();
                Log.Write("Connected. SolidWorks revision " + revision + " (" + VersionHelper.Describe(revision) + ").");

                // The pane reaches SolidWorks only through this bridge, and only on the UI thread.
                TaskPaneHost.PendingBridge = new SwHelper(swApp, revision);
                CreateTaskPane();
            }
            catch (Exception ex)
            {
                Log.Write("ConnectToSW failed: " + ex);
            }
            return swApp != null;
        }

        /// <summary>Creates the Task Pane tab with the icon set, then hosts the WinForms control by ProgId.</summary>
        private void CreateTaskPane()
        {
            string iconDir = Path.Combine(Path.GetDirectoryName(typeof(SwAddIn).Assembly.Location), "icons");
            // CreateTaskpaneView3 maps the six paths to 20/32/40/64/96/128 px by position, so all six must exist.
            string[] icons = IconSizes.Select(size => Path.Combine(iconDir, "fsb_" + size + ".png")).ToArray();
            string[] missing = icons.Where(f => !File.Exists(f)).ToArray();
            if (missing.Length > 0)
            {
                Log.Write("No Task Pane icons found: missing " + string.Join(", ", missing) + "; the pane was not created.");
                return;
            }

            // CreateTaskpaneView3 takes the image list (icon file paths) and the tab tool tip.
            taskPane = swApp.CreateTaskpaneView3(icons, AddinTitle);
            if (taskPane == null)
            {
                Log.Write("CreateTaskpaneView3 returned null.");
                return;
            }

            // AddControl creates the managed UserControl through COM using its ProgId.
            object control = taskPane.AddControl(TaskPaneProgId, "");
            if (control == null)
            {
                Log.Write("AddControl(" + TaskPaneProgId + ") returned null. Register the DLL with regasm /codebase.");
                swApp.SendMsgToUser2("Fastener Stack Builder: the Task Pane could not be created. See " + Log.LogPath + ".",
                    (int)swMessageBoxIcon_e.swMbWarning, (int)swMessageBoxBtn_e.swMbOk);
            }
            else
            {
                paneControl = control as TaskPaneHost ?? TaskPaneHost.Current;
                Log.Write("Task Pane created with " + icons.Length + " icon size(s).");
            }
        }

        /// <summary>
        /// Called by SolidWorks on exit or unload. Order: detach the pane from SolidWorks (so anything that finishes
        /// later cannot call the API), dispose the control while its host window still exists, delete the view, release
        /// the COM objects and collect. Never throws: a throw here can hang SolidWorks on exit.
        /// </summary>
        public bool DisconnectFromSW()
        {
            TaskPaneHost.PendingBridge = null;
            TaskPaneHost live = paneControl ?? TaskPaneHost.Current;
            paneControl = null;
            TaskPaneHost.Current = null;
            try
            {
                if (live != null)
                {
                    live.Detach();
                    live.Dispose();
                }
            }
            catch (Exception ex)
            {
                Log.Write("Task Pane dispose: " + ex.Message);
            }
            try
            {
                if (taskPane != null)
                {
                    taskPane.DeleteView();
                    Marshal.ReleaseComObject(taskPane);
                }
            }
            catch (Exception ex)
            {
                Log.Write("Task Pane DeleteView: " + ex.Message);
            }
            finally
            {
                taskPane = null;
                if (swApp != null)
                {
                    try { Marshal.ReleaseComObject(swApp); }
                    catch (Exception ex) { Log.Write("ReleaseComObject(ISldWorks): " + ex.Message); }
                    swApp = null;
                }
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            Log.Write("Disconnected.");
            return true;
        }

        /// <summary>
        /// regasm /codebase runs this. Writes the Tools > Add-Ins entry (machine-wide, Addins\{GUID}) and the
        /// per-user "load at startup" flag (AddInsStartup\{GUID} = 1). Needs an elevated prompt for HKLM.
        /// </summary>
        [ComRegisterFunction]
        public static void RegisterAddIn(Type t)
        {
            string guid = "{" + t.GUID.ToString().ToUpperInvariant() + "}";
            using (RegistryKey addins = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\SolidWorks\Addins\" + guid))
            {
                addins.SetValue("", 0);                     // default value: 0 is the convention for machine-wide add-in entries
                addins.SetValue("Title", AddinTitle);
                addins.SetValue("Description", AddinDescription);
            }
            using (RegistryKey startup = Registry.CurrentUser.CreateSubKey(@"Software\SolidWorks\AddInsStartup\" + guid))
            {
                startup.SetValue("", 1);                    // 1 = load at SolidWorks startup for this user
            }
        }

        /// <summary>regasm /unregister runs this. Removes both keys written above.</summary>
        [ComUnregisterFunction]
        public static void UnregisterAddIn(Type t)
        {
            string guid = "{" + t.GUID.ToString().ToUpperInvariant() + "}";
            // throwOnMissingSubKey = false: a key that is already gone is not an error.
            Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\SolidWorks\Addins\" + guid, false);
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\SolidWorks\AddInsStartup\" + guid, false);
        }
    }
}
