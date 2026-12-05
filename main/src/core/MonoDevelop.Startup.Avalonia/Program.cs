using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Media;

namespace MonoDevelop.AvaloniaShell;

internal static class Program
{
	// Initialization code. Don't use any Avalonia, third-party APIs or any
	// SynchronizationContext-reliant code before AppMain is called.
	[STAThread]
	public static int Main (string [] args)
	{
		// The current Unix profile is unversioned (<xdg>/MonoDevelop, no "9.0" subfolder).
		// Touching UserProfile runs the one-time migration of the legacy <xdg>/MonoDevelop/9.0
		// data (UserProfile's static ctor) before anything below resolves profile paths —
		// the shell otherwise bypasses UserProfile with its own hardcoded paths. It also
		// covers --old-gui: the migration runs here, and the GTK child's own trigger is then
		// a no-op.
		_ = MonoDevelop.Core.UserProfile.Current;

		// Legacy GTK UI compatibility switch: there is a single project with a
		// single build tree (main/build); the GTK# UI is kept as hidden legacy
		// compatibility during the 9.x branch and only shows up with --old-gui,
		// which relays this invocation to the GTK (net10.0) runtime staged next
		// to the Avalonia shell.
		if (args.Any (a => a == "--old-gui"))
			return LaunchLegacyGtk (args);

		// Keep the SkiaSharp fontconfig font manager from hanging on user
		// web fonts (WOFF/WOFF2) BEFORE any Avalonia/Skia type initializes.
		MonoDevelop.Ide.Services.FontconfigSanitizer.Apply ();

		// UI language from the legacy preference (same MonoDevelopProperties.xml the
		// GTK UI reads), applied before any string is built.
		MonoDevelop.Ide.Services.GettextService.Initialize ();

		// Oleada 1 (command backbone): load the legacy command catalog
		// (main/build/addinxml, the *.addin.xml of MonoDevelop.Ide + add-ins) into
		// the shell's single CommandManager and route catalog commands without a
		// default handler to the main window's menu dispatcher (the same
		// OnMenuCommand the menus and hotkeys already use).
		MonoDevelop.Components.Commands.CommandService.Manager.CommandRouter = (commandId, dataItem) =>
			Views.MainWindow.Instance?.OnMenuCommand (commandId as string ?? commandId.ToString ());
		MonoDevelop.Components.Commands.CommandService.LoadCatalog (AppContext.BaseDirectory);
		if (MonoDevelop.Components.Commands.CommandCatalogLoader.LastError is { } catalogError)
			Console.Error.WriteLine ($"[warn] {catalogError}");
		Console.WriteLine ($"[commands] catalog loaded: {MonoDevelop.Components.Commands.CommandService.LoadedCommands} commands, {MonoDevelop.Components.Commands.CommandCatalogLoader.ResolvedHandlers} with resolvable default handler");

		// Oleada 3 (slice 7): Undo/Redo have no defaultHandler in the shared
		// Commands.addin.xml (the legacy GTK handlers live in the --old-gui-only
		// ViewCommandHandlers.cs, which the shell build does not compile), so the
		// shell binds its own ported handlers to their catalog ids here, after the
		// catalog load. Their Update gates on the active editor's undo/redo stacks
		// (legacy IUndoHandler.EnableUndo/EnableRedo).
		if (MonoDevelop.Components.Commands.CommandService.Manager.GetActionCommand ("MonoDevelop.Ide.Commands.EditCommands.Undo") is { } undoCmd)
			undoCmd.DefaultHandlerType = typeof (MonoDevelop.Ide.Commands.UndoHandler);
		if (MonoDevelop.Components.Commands.CommandService.Manager.GetActionCommand ("MonoDevelop.Ide.Commands.EditCommands.Redo") is { } redoCmd)
			redoCmd.DefaultHandlerType = typeof (MonoDevelop.Ide.Commands.RedoHandler);

		ArmStartupWatchdog ();
		BuildAvaloniaApp ().StartWithClassicDesktopLifetime (StripOldGui (args));
		return 0;
	}

	static string [] StripOldGui (string [] args)
		=> args.Where (a => a != "--old-gui").ToArray ();

	// Startup watchdog (early detection instead of a silent hang): Avalonia
	// init can wedge inside the SkiaSharp fontconfig font manager (a
	// SkFontMgr_fontconfig loop over user WOFF/WOFF2 font directories — see
	// docs/interfaz-plan.md §M16f) burning 100% CPU BEFORE any window
	// exists. If the main window has not opened within the budget (default
	// 30s, MD_STARTUP_WATCHDOG overrides), print the known-cause diagnostic
	// and exit fast.
	public static readonly System.Threading.CancellationTokenSource StartupWatchdogDone
		= new System.Threading.CancellationTokenSource ();

	static void ArmStartupWatchdog ()
	{
		// First sanitizer run builds the private fontconfig cache from scratch
		// (every system + user font is scanned once); give it room by default.
		int fallback = MonoDevelop.Ide.Services.FontconfigSanitizer.FirstRun ? 120 : 30;
		int seconds = int.TryParse (Environment.GetEnvironmentVariable ("MD_STARTUP_WATCHDOG"), out var s) && s > 0 ? s : fallback;
		_ = System.Threading.Tasks.Task.Run (async () => {
			try {
				await System.Threading.Tasks.Task.Delay (seconds * 1000, StartupWatchdogDone.Token);
			} catch (OperationCanceledException) {
				return; // started fine — disarm
			}
			Console.Error.WriteLine ($"[fatal] The UI did not start within {seconds}s.");
			Console.Error.WriteLine ("[fatal] Known cause: user fonts with WOFF/WOFF2 directories (~/.local/share/fonts) trip an infinite loop in SkiaSharp's fontconfig font manager (SkFontMgr_fontconfig::GetFamilyNames -> FcPatternGetString). Upstream fix: bound the family scan / skip non-TT containers.");
			Console.Error.WriteLine ("[fatal] Workaround: run with FONTCONFIG_FILE pointing to a config that only includes system fonts, e.g. the recipe in docs/interfaz-plan.md (M16f).");
			Environment.Exit (2);
		});
	}

	// Runs the GTK legacy UI (MonoDevelop.dll, staged in the same main/build tree
	// as this Avalonia shell) as a child process and forwards its exit code, so the
	// Avalonia binary is the only entrypoint users need to know about.
	static int LaunchLegacyGtk (string [] args)
	{
		string? gtkDll = null;
		var dir = AppContext.BaseDirectory;
		for (int i = 0; i < 6 && dir is not null && gtkDll is null; i++) {
			// Single build tree: the GTK MonoDevelop.dll is staged in the SAME main/build
			// directory as this Avalonia shell.
			var candidate = Path.Combine (dir, "MonoDevelop.dll");
			if (File.Exists (candidate)) {
				gtkDll = candidate;
				break;
			}
			dir = Path.GetDirectoryName (dir);
		}
		if (gtkDll is null) {
			Console.Error.WriteLine ("--old-gui: legacy GTK runtime not found next to the Avalonia build (looked for MonoDevelop.dll under main/build).");
			return 1;
		}
		var dotnet = Environment.ProcessPath;
		if (string.IsNullOrEmpty (dotnet))
			dotnet = "dotnet";
		var psi = new ProcessStartInfo {
			FileName = dotnet,
			UseShellExecute = false,
		};
		psi.ArgumentList.Add (gtkDll);
		// The GTK MonoDevelop.dll refuses to start on its own (hidden legacy UI
		// guard keyed on MONODEVELOP_LEGACY_UI): only this relay, invoked with
		// --old-gui, sets that environment variable for the child process.
		psi.EnvironmentVariables ["MONODEVELOP_LEGACY_UI"] = "1";
		foreach (var a in StripOldGui (args))
			psi.ArgumentList.Add (a);
		using var proc = Process.Start (psi);
		if (proc is null)
			return 1;
		proc.WaitForExit ();
		return proc.ExitCode;
	}

	/// <summary>Folder scanned for Avalonia add-in manifests (*.avaloniaaddon.json).</summary>
	public static string AddonsDirectory {
		get {
			var env = Environment.GetEnvironmentVariable ("MONODEVELOP_AVALONIA_ADDINS");
			if (!string.IsNullOrEmpty (env))
				return env;
			// Add-ins shipped in this repo: first next to the binaries, then the
			// main/src/addins tree when running from the repo (avoids a copy step).
			var inRepo = Path.Combine (AppContext.BaseDirectory, "Addins.Avalonia");
			if (Directory.Exists (inRepo))
				return inRepo;
			var dir = AppContext.BaseDirectory;
			for (int i = 0; i < 8 && dir is not null; i++) {
				var candidate = Path.Combine (dir, "src", "addins");
				if (Directory.Exists (candidate))
					return candidate;
				var parent = Path.GetDirectoryName (dir);
				if (parent is null || parent == dir)
					break;
				dir = parent;
			}
			var home = Environment.GetFolderPath (Environment.SpecialFolder.UserProfile);
			return Path.Combine (home, ".local", "share", "MonoDevelop-Avalonia", "Addins");
		}
	}

	/// <summary>Per-user folder where the Add-in Manager installs add-ins (outside the
	/// shipped tree, so installing never writes into the repo/build). MONODEVELOP_AVALONIA_USER_ADDINS
	/// overrides it (automated runs point it at a scratch directory).</summary>
	public static string UserAddinsDirectory {
		get {
			var env = Environment.GetEnvironmentVariable ("MONODEVELOP_AVALONIA_USER_ADDINS");
			if (!string.IsNullOrEmpty (env))
				return env;
			var home = Environment.GetFolderPath (Environment.SpecialFolder.UserProfile);
			return Path.Combine (home, ".local", "share", "MonoDevelop-Avalonia", "UserAddIns");
		}
	}

	// QA hooks: --about | --prefs | --addins open the corresponding dialog at startup
	// so automated runs can validate each migrated dialog without UI navigation.
	// --prefs also accepts a value (--prefs=light|dark|<panelId>) to drive the dialog
	// programmatically in automated runs.
	// Skips value-carrying args like --sln=<path> first so the FIRST QA flag wins.
	public static string QaDialogArg =>
		Environment.GetCommandLineArgs ().SkipWhile (a => a.StartsWith ("--sln=", StringComparison.Ordinal))
			.FirstOrDefault (a =>
				a is "--about" or "--prefs" or "--addins" or "--addin-contrib" or "--find" or "--build" or "--run"
					or "--goto" or "--gototype" or "--editorpad" or "--padmenu" or "--padsqa" or "--padsqa2" or "--tasks" or "--tool" or "--editops" or "--windocs" or "--navhist"
					or "--bookmarks" or "--addref" or "--addref2" or "--brace" or "--buildone" or "--mcaret" or "--fmt" or "--diff" or "--fold" or "--viewcmds" or "--bubbles" or "--compl" or "--tool" or "--ctxmenu" or "--filter" or "--props" or "--dirtyfiles" or "--editqa" or "--totd" or "--progress" or "--encodings" or "--newconfig" or "--newconfig-real" or "--openimport" or "--activeconfig" or "--newproject" or "--newsolution-lang" or "--newsolution-lang-all" or "--newfile-lang" or "--newfile-lang-all" or "--bmkpad" or "--bkpad" or "--locals" or "--attachdlg" or "--watch" or "--condbp" or "--attachreal" or "--step" or "--tree" or "--imm"
						or "--gutterbp" or "--frame" or "--immcompl" or "--persistqa" or "--watchedit" or "--pinwatch" or "--legacyqa" or "--xruncfg" or "--addrefdlg" or "--dispatchaddref" or "--extensionsdlg" or "--collapse" or "--collapsebottom" or "--qaresults" or "--newfolder" or "--exmode" or "--tabscroll" or "--tablist" or "--tabhit" or "--minimap" or "--selpad" or "--searchpopup" or "--rowactivate" or "--ctxnewfolder" or "--newfile" or "--newfile2" or "--newfile-unsaved" or "--ctxnewfile" or "--newfile-visual" or "--ctxmenu-visual" or "--delcsproj" or "--padclose" or "--outline" or "--classes" or "--codeissues" or "--errorspad" or "--dblclick" or "--prefs-tree" or "--prefs-qa-all" or "--addins-qa-all" or "--policies-qa-all" or "--prefs-sourcewrite" or "--prefs-fsharp" or "--prefs-docfood" or "--prefs-uidesigner" or "--prefs-coderules" or "--prefs-csharpformat" or "--prefs-roslynpreview" or "--prefs-codestylepanel" or "--prefs-codeactions" or "--prefs-codegeneration" or "--menudump" or "--menuruntime" or "--dupdocs" or "--instrview" or "--iconsqa" or "--slnmodel" or "--deps" or "--cmdstates" or "--projmodel" or "--runcfg" or "--buildmap" or "--buildclean" or "--managepkgs" or "--managepkgdlg" or "--packageconsole" or "--restoreonopen" or "--autoselectqa" or "--fsi" or "--fsls" or "--tfmcombo" or "--padicons" or "--padresize" or "--padgeo" or "--wingeo" or "--qa-vbdata" or "--qa-vboptions" or "--tierd"
				|| a.StartsWith ("--runcustom=", StringComparison.Ordinal)
				|| a.StartsWith ("--prefs=", StringComparison.Ordinal)
				|| a.StartsWith ("--openmenu=", StringComparison.Ordinal)
				|| a.StartsWith ("--outline=", StringComparison.Ordinal)
				|| a.StartsWith ("--dblclick=", StringComparison.Ordinal)
				|| a.StartsWith ("--newproject=", StringComparison.Ordinal)
				|| a.StartsWith ("--newfile=", StringComparison.Ordinal)
				|| a.StartsWith ("--newfile2=", StringComparison.Ordinal)
				|| a.StartsWith ("--gotoline", StringComparison.Ordinal)
				|| a.StartsWith ("--sessionrec=", StringComparison.Ordinal)
				|| a.StartsWith ("--sessionreplay=", StringComparison.Ordinal)
				|| a.StartsWith ("--unittests", StringComparison.Ordinal)
				|| a.StartsWith ("--themetoggle=", StringComparison.Ordinal)
				|| a is "--helptree" or "--toolbox" or "--themetoggle") ?? "";

	// Optional path of a solution to open at startup (--sln=<path>); the Solution
	// pad is then populated with the real projects of that solution.
	public static string SolutionArg =>
		Environment.GetCommandLineArgs ().FirstOrDefault (a => a.StartsWith ("--sln=", StringComparison.Ordinal)) is { } arg
			? arg.Substring ("--sln=".Length) : "";

	// Optional extra monodoc source directory for the Help pad (--helpsrc=
	// <dir> holding a monodoc.xml); QA runs point it at an isolated fixture.
	public static string HelpSourceArg =>
		Environment.GetCommandLineArgs ().FirstOrDefault (a => a.StartsWith ("--helpsrc=", StringComparison.Ordinal)) is { } arg
			? arg.Substring ("--helpsrc=".Length) : "";

	// Optional user-templates directory for the Toolbox pad (--toolboxsnippets=
	// <dir> with the legacy CodeTemplates v3.0 files); QA runs point it at an
	// isolated fixture so the real profile stays untouched.
	public static string SnippetsDirArg =>
		Environment.GetCommandLineArgs ().FirstOrDefault (a => a.StartsWith ("--toolboxsnippets=", StringComparison.Ordinal)) is { } arg
			? arg.Substring ("--toolboxsnippets=".Length) : "";

	// Avalonia configuration, don't remove; also used by visual designer.
	// WithInterFont was dropped: it embeds a bundled font that Skia must
	// register through the same fontconfig manager that hangs on web fonts —
	// the system fonts (plus the sanitizer rejects) provide coverage.
	public static AppBuilder BuildAvaloniaApp ()
		=> AppBuilder.Configure<App> ()
			.UsePlatformDetect ()
			.With (new FontManagerOptions {
				// Selawik (SIL OFL 1.1, metric-compatible with Segoe UI) as the default
				// UI face — open source, embedded in Assets/Fonts; falls back to fontconfig
				// families when a glyph is missing.
				DefaultFamilyName = "Selawik",
				// Pin the PLAIN "Selawik" name to the EMBEDDED font. DefaultFamilyName
				// resolves through fontconfig (SystemFonts) because it carries no key;
				// a restricted fontconfig (e.g. the QA fixture, /usr/share/fonts only)
				// maps the unknown "Selawik" family to whatever its default face is —
				// "Font Awesome 6 Brands" there, an icon font with no text glyphs — and
				// glyph-typeface creation throws ("Could not create glyphTypeface. Font
				// family: $Default"): the $Default placeholder remaps to this default
				// family, and it reaches any TextPresenter still holding the placeholder
				// (transient, mid-ApplyTemplate, non-zero caret). The embedded avares
				// resource key never touches fontconfig, so pinning the name to it makes
				// the default resolvable in every environment. (App.axaml already ships
				// ContentFontFamily = the same embedded resource for content controls.)
				FontFamilyMappings = new System.Collections.Generic.Dictionary<string, FontFamily> {
					{ "Selawik", new FontFamily ("avares://MonoDevelop.AvaloniaShell/Fonts/selawk.ttf#Selawik") }
				}
			})
			.LogToTrace ();
}
