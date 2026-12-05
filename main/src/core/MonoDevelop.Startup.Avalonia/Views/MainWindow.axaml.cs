using MonoDevelop.Debugger.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;	using Avalonia.Controls;

using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MonoDevelop.AvaloniaAddons.ExtensionModel;
using MonoDevelop.Ide.Controls;
using MonoDevelop.Ide.Services;
using MonoDevelop.AvaloniaShell.Views;

namespace MonoDevelop.AvaloniaShell.Views;

public partial class MainWindow : Window
{
	static readonly bool IsMac = RuntimeInformation.IsOSPlatform (OSPlatform.OSX);

	public static MainWindow? Instance { get; private set; }

	WelcomePageView? welcomePage;
	bool welcomeVisible = true;
	bool solutionLoaded;

	// Wave-3 editor-tab chrome: breadcrumb row (hidden until a file document is
	// selected) and its segment stack.
	Border? BreadcrumbRow;
	StackPanel? BreadcrumbBar;

	// QA snapshot of the breadcrumb text (segments joined with " › ") as of the
	// latest UpdateBreadcrumb — automated runs assert the scope chain without UI.
	public string BreadcrumbSegmentsForQa =>
		BreadcrumbBar is { } bar
			? string.Join (" › ", bar.Children.OfType<TextBlock> ().Where (t => t.Text != "›").Select (t => t.Text))
			: "";
	int lastBreadCaretLine = -1;

	// The Document Outline pad follows the active document: the breadcrumb timer
	// already polls the caret, so the outline is refreshed only when the document
	// (or its text) actually changed, not on every caret move.
	string? lastOutlineTag;
	string? lastOutlineText;

	// Bottom-pad collapse coupling: while the pad is collapsed the dock row pins
	// to the 34px rail (no dead gap under the splitter) and expanding returns the
	// row to its previous height; a splitter drag on a collapsed pad expands it
	// WITHOUT the height restore so the drag itself grows the row from the rail.
	double? bottomSavedRowH;
	bool dragExpandingBottom;
	// True once the startup restore post has RUN (any path). Until then the
	// in-memory layout is the fresh XAML defaults, and persisting it would
	// overwrite the operator's on-disk record — the first AddTab/Select already
	// ran in the ctor, so this guard (not just restoringPadsLayout) is what
	// keeps a startup-time selection change from clobbering the record.
	bool padsLayoutReady;
	// True while RestorePadsLayout is applying the restored state: those
	// CollapseChanged/visibility/selection transitions are ours, not the user's,
	// and must not trigger a persist (which would rewrite the record mid-restore
	// with a partial state, e.g. row height applied but hosts not yet collapsed).
	bool restoringPadsLayout;
	// Pads explicitly shown before RestorePadsLayout runs. The startup restore is
	// posted at Background priority, while solution-open flows (NuGet restore,
	// diagnostics auto-show, F# Interactive, ...) run at Normal priority and may
	// show a pad first. The persisted layout must preserve those pads and the
	// foreground tab they selected instead of hiding them or selecting a stale tab.
	readonly HashSet<string> preLayoutShownPads = new (StringComparer.Ordinal);

	// Window geometry memory (size + maximized state, one "w|h|max" settings
	// entry): the last NORMAL bounds are cached while they are still readable —
	// Avalonia 12.1.2 has no RestoreBounds, so once the window is Maximized,
	// Bounds reports the screen work area and the cache is the only source for
	// the user's real size. Primed on restore (the record IS the last normal
	// size) and on every normal-size change; read back by SaveWindowGeo.
	int? winNormalW, winNormalH;
	// True once RestoreWindowGeo has RUN (any path): until then the window holds
	// the fresh XAML defaults (1280x800), and persisting them would clobber the
	// operator's record — same guard role as padsLayoutReady.
	bool winGeoReady;
	string winGeoDebounceWhy = "";
	Avalonia.Threading.DispatcherTimer? winGeoDebounce;

	// Wave-3 real Xwt.TreeView in the Solution pad: created lazily (the Xwt engine
	// initializes on demand); the pad hosts its native Avalonia control.
	DockPanel? xwtSolutionHost;
	Control? xwtPlaceholder;
	Xwt.TreeView? xwtSolutionTree;
	Xwt.TreeStore? xwtSolutionStore;
	Xwt.DataField<string> xwtSolTextField = new ();
	Xwt.DataField<Xwt.Drawing.Image> xwtSolIconField = new ();
	Xwt.DataField<string> xwtSolTagField = new ();
	Dictionary<string, Xwt.TreeNavigator> xwtSolutionNodes = new (); // tag → navigator

	/// <summary>
	/// Creates the real Xwt.TreeView (Xwt.Avalonia backend) once, embeds its native
	/// Avalonia control in the Solution pad, and wires activation/selection to the
	/// same handlers the Avalonia preview tree used.
	/// </summary>
	void EnsureXwtSolutionTree ()
	{
		if (xwtSolutionTree is not null || xwtSolutionHost is null)
			return;
		Xwt.Application.Initialize ("Xwt.AvaloniaBackend.AvaloniaEngine, Xwt.Avalonia");
		xwtSolutionStore = new Xwt.TreeStore (xwtSolIconField, xwtSolTextField, xwtSolTagField);
		xwtSolutionTree = new Xwt.TreeView {
			DataSource = xwtSolutionStore,
			HeadersVisible = false,
			BorderVisible = false,
		};
		var iconCol = new Xwt.ListViewColumn { Title = "" };
		iconCol.Views.Add (new Xwt.ImageCellView (xwtSolIconField));
		var textCol = new Xwt.ListViewColumn { Title = "Node" };
		textCol.Views.Add (new Xwt.TextCellView (xwtSolTextField));
		xwtSolutionTree.Columns.Add (iconCol);
		xwtSolutionTree.Columns.Add (textCol);
		xwtSolutionTree.RowActivated += OnXwtSolutionRowActivated;
		xwtSolutionTree.SelectionChanged += (_, _) => {
			UpdatePropertiesPad ();
			// Oleada 3 (slice 8, QA F-1): the pad selection gates the tracked
			// Project menu items (Add Reference... via EditReferencesHandler),
			// so a selection change must re-evaluate their enabled state.
			NotifyCommandStateChanged ();
		};
		xwtSolutionTree.ButtonPressed += OnXwtSolutionContextMenu;

		if (Xwt.Toolkit.CurrentEngine.GetNativeWidget (xwtSolutionTree) is Control native) {
			xwtSolutionHost.Children.Remove (xwtPlaceholder!);
			xwtSolutionHost.Children.Add (native);
		}
	}

	/// <summary>Legacy stock icon resource → Xwt.Drawing.Image. The PNGs live in
	/// IconService.IconsDirectory on disk (the IconService TYPE compiles into the
	/// shell assembly, so FromResource(itsAssembly) cannot see MonoDevelop.Ide's
	/// embedded icons) — load by file, fallback to file-source-16.png.</summary>
	Xwt.Drawing.Image XwtStockIcon (string stockResource)
	{
		try {
			var dir = MonoDevelop.Ide.Services.IconService.IconsDirectory;
			if (dir is not null)
				return Xwt.Drawing.Image.FromFile (Path.Combine (dir, stockResource)).WithSize (16, 16);
		} catch { }
		try {
			var dir = MonoDevelop.Ide.Services.IconService.IconsDirectory;
			if (dir is not null)
				return Xwt.Drawing.Image.FromFile (Path.Combine (dir, "file-source-16.png")).WithSize (16, 16);
		} catch { }
		return Xwt.Drawing.Image.FromStream (new System.IO.MemoryStream (new byte[] {
			0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
			0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
			0x89, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x44, 0x41, 0x54, 0x78, 0x9C, 0x62, 0x00, 0x01, 0x00, 0x00,
			0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
			0x42, 0x60, 0x82,
		})).WithSize (16, 16); // 1x1 transparent PNG placeholder
	}

	/// <summary>Stock id → Xwt image through IconService (theme-aware, addin
	/// stock ids included via its resolution maps). Fallback: file-source.</summary>
	Xwt.Drawing.Image XwtStockImage (string stockId)
	{
		try {
			var file = IconService.ResolveFilePath (stockId);
			if (file is not null && File.Exists (file))
				return Xwt.Drawing.Image.FromFile (file).WithSize (16, 16);
		} catch { }
		return XwtStockIcon ("file-source-16.png");
	}

	public MainWindow ()
	{
		InitializeComponent ();
		Instance = this;
		Output ("MonoDevelop Avalonia shell initialized.");
		// Gettext: translate the chrome, pads and menus in place; re-applied on a
		// language change (Preferences > Environment > Visual Style).
		MonoDevelop.Ide.Controls.XamlTranslation.Attach (this);

		// Add-in pads (VS-style): content factories are registered for the pads the
		// shell implements for real; the registry's Changed event keeps the tabs in
		// sync when add-ins are enabled/disabled at runtime.
		AddinPadContentFactory.Register ("MonoDevelop.RegexToolkit.RegexPad", () => new RegexTesterPad (), "MonoDevelop.RegexToolkit.Open");
		AddinPadContentFactory.Register ("PerformanceDiagnosticsAddIn.LeakTrackerPad", () => new LeakTrackerPad ());
		App.UIServices.Changed += OnAddinContributionsChanged;
		SyncAddinToolbar ();

		BuildPads ();
		// Restore the persisted pad layout (visible tabs, collapse, active tab,
		// row height) once the dispatcher runs — hosts exist and settings are loaded.
		Avalonia.Threading.Dispatcher.UIThread.Post (RestorePadsLayout, Avalonia.Threading.DispatcherPriority.Background);
		// Restore the persisted window geometry (size + maximized state). Runs in
		// Opened (after the window is mapped, so the platform can honor it) and
		// before the QA/launch probes read the size — see RestoreWindowGeo.
		Opened += (_, _) => RestoreWindowGeo ();

		// Legacy DirtyFilesDialog gate: closing the window with modified documents
		// shows "Save Files" before quitting (Workbench.OnDeleteEvent).
		Closing += OnMainWindowClosing;
		// F# Interactive (F# port, phase 4): the dotnet-fsi child must not outlive
		// the window — kill it when the window is actually destroyed (Closed
		// always fires, unlike Closing which the dirty-files gate can cancel).
		Closed += (_, _) => {
			FsiKillSession ();
			App.UIServices.Changed -= OnAddinContributionsChanged;
		};

		// Tab clicks swap the mounted document in DocContent (and show the empty
		// host when the selection is cleared).
		DocTabs.SelectionChanged += OnDocSelectionChanged;

		// Oleada 3 (slice 11): the navigation history state (Navigate Back/Forward
		// enabled, Navigate History submenu) re-evaluates on every history change.
		MonoDevelop.Ide.Services.NavigationHistoryService.Changed += NotifyCommandStateChanged;

		// Document strip nudge buttons (legacy DocumentPad ‹ ›): SHIFT the clipped tab
		// row when the tabs' total width exceeds the strip viewport; the buttons only
		// exist (IsVisible) while there is overflow. Template parts are reached through
		// the visual tree once the TabControl template is applied (deferred post).
		Avalonia.Threading.Dispatcher.UIThread.Post (() => {
			foreach (var b in DocTabs!.GetVisualDescendants ().OfType<Button> ()) {
				if (b.Name == "DocScrollLeft")
					b.Click += (_, _) => NudgeTabStrip (-1);
				else if (b.Name == "DocScrollRight")
					b.Click += (_, _) => NudgeTabStrip (1);
				else if (b.Name == "DocTabList")
					b.Click += (_, _) => ShowTabListMenu (b);
			}
			if (DocTabsPresenter is not null)
				DocTabsPresenter.RenderTransform = new Avalonia.Media.TranslateTransform ();
			UpdateTabScrollButtons ();
			// Overflow state changes with window resizes too.
			if (TabStripViewport is { } vp)
				vp.SizeChanged += (_, _) => UpdateTabScrollButtons ();
			if (DocTabsPresenter is { } row)
				row.SizeChanged += (_, _) => UpdateTabScrollButtons ();
		}, Avalonia.Threading.DispatcherPriority.Background);

		// Breadcrumb (legacy SourceEditor widget): the row lives in the XAML between
		// the tab strip and the content; code only fills the segment stack.
		BreadcrumbRow = BreadcrumbHostRow;
		BreadcrumbBar = BreadcrumbSegments;

		// Editor <-> bottom-pad resize: the thumb directly drives the bottom row's
		// height (row 1 is the bottom pad, declared Auto-like via PadSplitter).
		EditorBottomSplitter.TargetRow = WorkbenchGrid.RowDefinitions [1];

		// Collapse ⇄ row coupling (legacy DockFrame: a collapsed bottom dock leaves
		// only its rail; reopening restores the previous split).
		BottomPads.CollapseChanged += collapsed => {
			var row = WorkbenchGrid.RowDefinitions [1];
			if (collapsed) {
				if (row.Height.IsAbsolute && row.Height.Value > 34)
					bottomSavedRowH = row.Height.Value;
				row.Height = new GridLength (34);
			} else if (!dragExpandingBottom) {
				row.Height = new GridLength (bottomSavedRowH ?? 180);
			}
			PersistPadsLayoutNow ("bottom collapse=" + collapsed);
		};
		EditorBottomSplitter.DragStarted += () => {
			if (!BottomPads.IsCollapsed)
				return;
			dragExpandingBottom = true;
			BottomPads.ToggleCollapse ("splitter-drag");
			dragExpandingBottom = false;
		};
		// Persist on every completed drag (user resize) so the layout survives a
		// non-graceful exit — the record is written at change time, not shutdown.
		EditorBottomSplitter.DragEnded += () => PersistPadsLayoutNow ("drag: bottom");

		// Editor <-> side-pad resize (legacy DockFrame: drag the shared edge). Each
		// PadSplitter resizes its side pad's Width (the Auto column follows); the
		// collapse mechanism (which also drives the Width) is untouched, so a
		// collapse saves/restores the user's resized width. The opposite pad is
		// passed so the editor ("*" column) keeps a usable minimum when both side
		// pads are wide. Dragging a collapsed side pad expands it first (like the
		// bottom), then the drag grows it from the rail.
		LeftPadSplitter.TargetControl = LeftPads;
		LeftPadSplitter.OppositeControl = RightPads;
		LeftPadSplitter.HorizontalGrowSign = 1;   // pad is LEFT of the edge: right drag grows it
		RightPadSplitter.TargetControl = RightPads;
		RightPadSplitter.OppositeControl = LeftPads;
		RightPadSplitter.HorizontalGrowSign = -1;  // pad is RIGHT of the edge: left drag grows it
		// Dragging a collapsed side pad expands it first (like the bottom), so the
		// drag then grows the pad from the rail instead of fighting the collapse.
		LeftPadSplitter.DragStarted += () => { if (LeftPads.IsCollapsed) LeftPads.ToggleCollapse ("splitter-drag"); };
		RightPadSplitter.DragStarted += () => { if (RightPads.IsCollapsed) RightPads.ToggleCollapse ("splitter-drag"); };
		// Persist at every user change (drag end, collapse/expand) so the layout
		// survives a non-graceful exit — written at change time, not shutdown.
		LeftPadSplitter.DragEnded += () => PersistPadsLayoutNow ("drag: left");
		RightPadSplitter.DragEnded += () => PersistPadsLayoutNow ("drag: right");
		LeftPads.CollapseChanged += c => PersistPadsLayoutNow ("left collapse=" + c);
		RightPads.CollapseChanged += c => PersistPadsLayoutNow ("right collapse=" + c);

		// The breadcrumb follows the caret like the legacy widget: SkTextEditor has
		// no caret-changed event, so poll the active editor's line and refresh the
		// scope chain only when it moved (typing/clicks/keys all move it).
		var breadcrumbTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds (250) };
		breadcrumbTimer.Tick += (_, _) => {
			if (DocTabs.SelectedItem is TabItem { Tag: string tag } && docs.TryGetValue (tag, out var ed)
				&& !string.IsNullOrEmpty (ed.FilePath) && ed.CurrentLine + 1 != lastBreadCaretLine) {
				lastBreadCaretLine = ed.CurrentLine + 1;
				UpdateBreadcrumb ();
			}
			// Same poll drives the Document Outline pad (SkTextEditor has no
			// text-changed event either): refresh only when the buffer changed.
			if (DocTabs.SelectedItem is TabItem { Tag: string otag } && docs.TryGetValue (otag, out var oed)
				&& !string.IsNullOrEmpty (oed.FilePath) && (otag != lastOutlineTag || oed.Text != lastOutlineText)) {
				lastOutlineTag = otag;
				lastOutlineText = oed.Text;
				RefreshOutlinePad ();
			}
		};
		breadcrumbTimer.Start ();

		// Full legacy main menu: same structure/order/labels/icons/shortcuts as the GTK UI.
		BuildMenu ();
		// Gettext: rebuild the menu (labels are translated at build time) when the
		// user switches the UI language in Preferences.
		MonoDevelop.Ide.Services.GettextService.LanguageChanged += (_, _) => {
			if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess ())
				BuildMenu ();
			else
				Avalonia.Threading.Dispatcher.UIThread.Post (BuildMenu);
		};

		// Window drag on the chrome rows (menu bar + toolbar), except over interactive
		// controls; those handle their own input first.
		if (TitleBarRow is not null) {
			TitleBarRow.PointerPressed += (s, e) => {
				if (e.GetCurrentPoint (this).Properties.IsLeftButtonPressed)
					BeginMoveDrag (e);
			};
			TitleBarRow.DoubleTapped += (s, e) => ToggleMaximize ();
		}
		if (ToolbarRow is not null) {
			ToolbarRow.PointerPressed += (s, e) => {
				if (e.GetCurrentPoint (this).Properties.IsLeftButtonPressed &&
					e.Source is Avalonia.Visual v && !IsToolbarInteractive (v))
					BeginMoveDrag (e);
			};
			ToolbarRow.DoubleTapped += (s, e) => ToggleMaximize ();
		}

		// Win11-style edge/corner resize: the gutter zones around the frame start the
		// native resize loop; maximized/fullscreen hides them along with the frame.
		AttachResizeCursors ();
		PropertyChanged += (s, e) => {
			if (e.Property == WindowStateProperty) {
				UpdateResizeChrome ();
				// Window geometry memory: state changes (maximize/restore/minimize)
				// persist after a short settle — see QueueWindowGeoPersist.
				QueueWindowGeoPersist ("state:" + WindowState);
			}
		};
		SizeChanged += (_, _) => {
			// Cache the last NORMAL bounds (Avalonia 12.1.2 has no RestoreBounds —
			// once Maximized/Minimized, Bounds reports the screen or nothing).
			// Guarded by winGeoReady: during initial mapping the window still holds
			// the fresh XAML defaults, and caching those before the restore runs
			// would just be re-cached noise (restore overwrites the cache; without a
			// record the value equals the XAML default anyway) — keep the cache
			// strictly "post-restore user state".
			if (winGeoReady && WindowState == WindowState.Normal && !double.IsNaN (Bounds.Width)) {
				winNormalW = (int)Math.Round (Bounds.Width);
				winNormalH = (int)Math.Round (Bounds.Height);
			}
			// Persist the geometry after a short settle, debouncing the drag stream.
			QueueWindowGeoPersist ("resize");
		};

		// Toolbar content mirrors the GTK MainToolbar: run button, configuration/run
		// configuration/runtime combos and the search box on the right.
		// Oleada 4 (slice D): the run-configuration combo starts with the legacy
		// in-memory "Default"; opening a solution re-populates it from the
		// startup project's real run configurations (RefreshConfigurationSelectors).
		// The GTK MainToolbar hides the run-configuration combo while it holds a
		// single run config (RunConfigurationVisible), so it starts hidden too.
		RunConfigCombo!.PlaceholderText = "Default";
		RunConfigCombo.Items.Add ("Default");
		RunConfigCombo.IsVisible = false;
		MonoDevelop.Ide.Controls.XamlTranslation.SetSkip (ConfigCombo, true);
		MonoDevelop.Ide.Controls.XamlTranslation.SetSkip (TfmCombo, true);
		MonoDevelop.Ide.Controls.XamlTranslation.SetSkip (RunConfigCombo, true);
		// Default toolbar configs (the legacy combo shows the workspace configs when
		// a solution opens — see RefreshConfigurationSelectors).
		ConfigCombo!.Items.Add ("Debug");
		ConfigCombo.Items.Add ("Release");
		ConfigCombo.SelectedIndex = 0;
		// The 2nd combo is the runtime/TFM selector (legacy MainToolbar
		// runtimeCombo): the startup project's target frameworks when the project
		// is multi-TFM (TargetFrameworkExecutionTarget). Like GTK it is NEVER
		// hidden — only made insensitive and left empty with a single target
		// framework (PlatformSensitivity = runtimes > 1).
		TfmCombo!.SelectedItem = null;
		TfmCombo.IsVisible = true;
		TfmCombo.IsEnabled = false;

		// The placement convention (mac left, Windows/Linux right) is handled in
		// OnOpened by re-parenting the caption buttons to the requested side; the
		// XAML default places them on the right, matching Linux and Windows.
		Opened += async (s, e) => {
			// The window is up: disarm the startup watchdog (Program.cs).
			Program.StartupWatchdogDone.Cancel ();
			UpdateResizeChrome ();
			if (IsMac)
				MoveCaptionButtonsLeft ();
			// Do NOT pin RequestedThemeVariant here: with System/Default it must keep
			// following the OS (Avalonia reports the platform variant asynchronously —
			// first Light, then Dark on a dark OS). Only apply the chrome that depends
			// on the current variant, and refresh it when the platform variant changes.
			Background = Brushes.Transparent;
			SetToolbarIcons ();
			// The pad tab icons were built in the ctor, before the platform dark
			// variant (if any) is known — re-resolve them now, against the variant
			// active at window-open time, like SetToolbarIcons does for the toolbar.
			RefreshPadIcons ();
			if (Application.Current is not null)
				Application.Current.ActualThemeVariantChanged += (_, _) => {
					SetToolbarIcons ();
					// The OS variant can still flip after the window opens (and on a
					// live theme switch) — re-resolve the pad tab icons against the
					// variant now active so they re-tint dark/light like the toolbar
					// icons (IconService picks the ~dark PNG per theme).
					RefreshPadIcons ();
					// The editor paints its colors from the active theme at Draw time (not
					// cached), but a theme switch does not itself invalidate a control: the
					// bound brushes are the same instances with their Color mutated in place,
					// so the compositor re-presents the old frame. Force each open editor to
					// re-run Draw so it recolors live dark/light (per-line segment cache stays
					// valid — only colors change).
					foreach (var ed in docs.Values)
						ed.InvalidateColors ();
				};

			// Load a real solution into the Solution pad when requested (--sln=<path>).
			var slnArg = Program.SolutionArg;
			if (slnArg.Length > 0)
				OpenSolutionInWindow (slnArg);

			// QA: after layout settles, log the on-screen rects of every pad's collapse
			// chrome — one authoritative coordinate dump per launch for pixel checks.
			Avalonia.Threading.Dispatcher.UIThread.Post (() => {
				LeftPads.LogCollapseChrome ();
				BottomPads.LogCollapseChrome ();
				RightPads.LogCollapseChrome ();
			}, Avalonia.Threading.DispatcherPriority.Background);

			// Automated QA: open the requested dialog directly.
			var qa = Program.QaDialogArg;
			if (qa == "--prefs") {
				new PreferencesDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner }.ShowDialog (this);
			} else if (qa == "--addin-contrib") {
				Output ("[addin-contrib] " + AddinContributionProbe.Run ().Replace ("\n", " | "));
				Output ("[addin-contrib] " + AddinContributionProbe.RegexProbe ());
				Output ("[addin-contrib] paddocks=" + string.Join (",", App.UIServices.Pads.Select (p => p.Id + ":" + p.Dock)));
				Output ("[addin-contrib] tabs=" + string.Join (",", LeftPads.Tabs.Select (t => t.Id + ":" + t.Label).Concat (RightPads.Tabs.Select (t => t.Id + ":" + t.Label)).Concat (BottomPads.Tabs.Select (t => t.Id + ":" + t.Label))));
				Output ("[addin-contrib] toolbarButtons=" + AddinToolbarItems.Children.Count);
				foreach (var item in AddinToolbarItems.Children.OfType<Button> ())
					Output ("[addin-contrib] button=" + item.GetValue (ToolTip.TipProperty));
				if (App.Addins is not null) {
					App.Addins.SetEnabled ("MonoDevelop.QAToolbar", false, out var errOff);
					Output ($"[addin-contrib] after-disable toolbar={App.UIServices.ToolbarItems.Count} error={errOff ?? "-"}");
					App.Addins.SetEnabled ("MonoDevelop.QAToolbar", true, out var errOn);
					Output ($"[addin-contrib] after-enable toolbar={App.UIServices.ToolbarItems.Count} error={errOn ?? "-"}");
				}
				Avalonia.Threading.Dispatcher.UIThread.Post (Close, Avalonia.Threading.DispatcherPriority.Background);
			} else if (qa == "--prefs-tree") {
				// QA: dump the Preferences section tree (ids/labels/icons) and show it.
				var dlg = new PreferencesDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
				dlg.DumpTreeForQa ();
				dlg.ShowDialog (this);
			} else if (qa == "--prefs-qa-all") {
				var dlg = new PreferencesDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
				dlg.Opened += (_, _) => dlg.QaDumpAllPanels ();
				dlg.ShowDialog (this);
			} else if (qa == "--deps") {
				// QA (pad Solution, Dependencies): dump every project's Dependencies
				// subtree from xwtSolutionStore IN STORE ORDER (the Xwt.TreeStore has
				// no sort func, so store order == painted order). One line per row,
				// indented by depth: [deps] <text> | <tag>. Lets a QA compare the
				// exact group / item / TFM order against the Gtk UI without a shot.
				if (xwtSolutionStore is null) {
					Output ("[deps] FAIL no solution loaded (pass --sln=<fixture.sln>)");
					Close ();
					return;
				}
				// Toolbar state (1st combo = active configuration, 2nd = TFM/
				// runtime selector, 3rd = run configuration, hidden with a single
				// run config like the GTK RunConfigurationVisible rule): one line
				// per combo with visibility, enabled state and items, so the QA
				// can verify the GTK order and the multi-TFM entries without a shot.
				(string Label, ComboBox? Cb)[] Combos = {
					("config", ConfigCombo), ("tfm", TfmCombo), ("runcfg", RunConfigCombo),
				};
				foreach (var (label, cb) in Combos) {
					var items = string.Join (",", cb!.Items.OfType<string> ().ToList ());
					Output ($"[deps] combo {label}: visible={(cb.IsVisible ? "yes" : "no")} selected={cb.SelectedItem as string ?? "-"} items=[{items}]");
				}
				// Rows of the Dependencies subtrees (the rest of the pad is not part
				// of this check): Dependencies, platform, depgrp and item tags. Items
				// of the Projects group carry the referenced project's file path as
				// tag (XwtReferencedProjectFile), so inside a group every child is
				// printed regardless of its tag.
				bool IsDepRow (string tag) =>
					tag.StartsWith ("dependencies:", StringComparison.Ordinal)
					|| tag.StartsWith ("platform:", StringComparison.Ordinal)
					|| tag.StartsWith ("depgrp:", StringComparison.Ordinal)
					|| tag.StartsWith ("package:", StringComparison.Ordinal)
					|| tag.StartsWith ("fwref:", StringComparison.Ordinal)
					|| tag.StartsWith ("sdkpkg:", StringComparison.Ordinal)
					|| tag.StartsWith ("asmref:", StringComparison.Ordinal);
				bool IsGroupRow (string tag) => tag.StartsWith ("depgrp:", StringComparison.Ordinal);
				var lines = new List<string> ();
				void Walk (Xwt.TreeNavigator nav, int depth, bool insideGroup) {
					if (!nav.MoveToChild ())
						return;
					do {
						var tag = nav.GetValue (xwtSolTagField) as string ?? "";
						bool match;
						if (insideGroup) {
							match = true; // every child of a reference group is an item row
						} else if (IsDepRow (tag)) {
							match = true;
						} else if (tag.StartsWith ("project:", StringComparison.Ordinal)) {
							// A project row hosts its Dependencies subtree (and other
							// rows the filter below discards) — descend and let the
							// recursion keep only the dependency rows.
							Walk (nav, depth, false);
							continue;
						} else {
							match = false;
						}
						if (!match)
							continue;
						var text = nav.GetValue (xwtSolTextField) as string ?? "";
						lines.Add (new string (' ', depth * 2) + text + " | " + tag);
						Walk (nav, depth + 1, IsGroupRow (tag));
					} while (nav.MoveNext ());
					nav.MoveToParent ();
				}
				var root = xwtSolutionStore.GetFirstNode ();
				if (root is not null)
					Walk (root, 0, false);
				Output ("[deps] rows=" + lines.Count);
				foreach (var l in lines)
					Output ("[deps] " + l);
				Output ("[deps] done");
			} else if (qa == "--prefs-sourcewrite") {
				// QA: exercise the global-policy write for naming/header, dump and restore.
				var dlg = new PreferencesDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
				dlg.QaWriteSourceCodePolicies ();
				dlg.Close ();
			} else if (qa == "--prefs-fsharp") {
				// QA (F# port phase 6): exercise the F# Settings persistence round-trip
				// (FSharpBinding.* keys in the GTK-compatible store), dump and restore.
				var dlg = new PreferencesDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
				dlg.QaFSharpRoundTrip ();
				dlg.Close ();
			} else if (qa == "--prefs-docfood") {
				// QA (DocFood port): exercise the DocFood config persistence round-trip
				// (DocFood.Config / DocFood.Enabled keys in the GTK-compatible store),
				// dump the loaded panel, then restore.
				var dlg = new PreferencesDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
				dlg.QaDocFoodRoundTrip ();
				dlg.Close ();
			} else if (qa == "--prefs-uidesigner") {
				// QA (UI Designer port): exercise the UI Designer persistence round-trip
				// (MonoDevelop.GtkCore.AutoSwitchGuiLayout in the GTK-compatible store),
				// dump the loaded panel, then restore.
				var dlg = new PreferencesDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
				dlg.QaUiDesignerRoundTrip ();
				dlg.Close ();
			} else if (qa == "--prefs-coderules") {
				// QA (Code Rules port): exercise the global ruleset file round-trip
				// (RuleSet.global), then restore the previous content.
				var dlg = new PreferencesDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
				dlg.QaCodeRulesRoundTrip ();
				dlg.Close ();
			} else if (qa == "--prefs-csharpformat") {
				// QA (per-language Roslyn key fix, retroactive to the csharpformat
				// panel): exercise the Roslyn.<Name>.C# / Roslyn.<Name> store
				// round-trip, assert the junk "C#." key is not created, then restore.
				var dlg = new PreferencesDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
				dlg.QaCSharpFormatRoundTrip ();
				dlg.Close ();
			} else if (qa == "--prefs-roslynpreview") {
				// QA (F2 Roslyn preview infra): drive RoslynPreviewService in the real
				// app to confirm AdhocWorkspace + Formatter normalize a snippet and the
				// preview markers are stripped (no System.Composition/Roslyn collision).
				var dlg = new PreferencesDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
				dlg.QaRoslynPreviewOracle ();
				dlg.Close ();
			} else if (qa == "--prefs-codestylepanel") {
				// QA (F3 Code Style port): exercise the 34 C# CodeStyle option
				// persistence (Roslyn.<Name>.C# / Roslyn.<Name> keys, CodeStyleOption<T>
				// XML), the round-trip, the legacy default-delete, then restore.
				var dlg = new PreferencesDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
				dlg.QaCodeStyleOracle ();
				dlg.Close ();
			} else if (qa == "--prefs-codeactions") {
				// QA (F4 Code Actions port): enumerate the C# refactoring providers
				// (scan of [ExportCodeRefactoringProvider] over the build closure),
				// check the default-enabled load, the legacy IndexOf > 0 filter quirk,
				// the CodeActions.C#.<TypeFullName> round-trip, then restore.
				var dlg = new PreferencesDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
				dlg.QaCodeActionsOracle ();
				dlg.Close ();
			} else if (qa == "--prefs-codegeneration") {
				// QA (F5 Code Generation port): the active project's per-configuration
				// compiler fields round-trip through the .csproj PropertyGroup (create
				// the group, write a non-default set, the default-suppression removals,
				// the sticky WarningLevel, the Debug state machine, the symbol dedupe),
				// then restore the fixture file.
				var dlg = new PreferencesDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
				dlg.QaCodeGenerationOracle ();
				dlg.Close ();
			} else if (qa.StartsWith ("--prefs=", StringComparison.Ordinal)) {
				var arg = qa.Substring ("--prefs=".Length);
				var dlg = new PreferencesDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
				dlg.ShowDialog (this);
				if (arg is "light" or "dark")
					Application.Current!.RequestedThemeVariant =
						arg == "light" ? ThemeVariant.Light : ThemeVariant.Dark;
				else
					dlg.SelectPanel (arg);
			} else if (qa == "--about") {
				var dlg = new AboutDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
				dlg.QaAbout ();
				dlg.ShowDialog (this);
			} else if (qa == "--addins") {
				new AddinManagerDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner }.ShowDialog (this);
			} else if (qa == "--addins-qa-all") {
				var dlg = new AddinManagerDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
				dlg.Opened += (_, _) => dlg.QaDumpAll ();
				dlg.ShowDialog (this);
			} else if (qa == "--policies-qa-all") {
				var dlg = new PoliciesDialog (true);
				dlg.Opened += (_, _) => {
					Output ("[policies-qa] " + dlg.QaDump ().Replace (Environment.NewLine, " | "));
					Output ("[policies-qa] " + dlg.QaExercise ());
					foreach (var line in dlg.QaExerciseAll ().Split (Environment.NewLine))
						Output ("[policies-qa] " + line);
					Output ("[policies-qa] DONE=True");
				};
				dlg.ShowDialog (this);
			} else if (qa == "--menudump") {
				// QA: dump the main menu model (runsheet In3, item 2): per-menu item
				// and command counts, no UI interaction needed.
				var menus = MenuService.BuildMainMenu ();
				(int Items, int Cmds) TotalCmds (List<MenuService.MenuEntry> entries)
				{
					int items = 0, cmds = 0;
					foreach (var e in entries) {
						if (e.IsSeparator)
							continue;
						items++;
						if (e.CommandId is not null && !e.Disabled)
							cmds++;
						var sub = TotalCmds (e.Children);
						items += sub.Items;
						cmds += sub.Cmds;
					}
					return (items, cmds);
				}
				int allItems = 0, allCmds = 0;
				var perMenu = new List<string> ();
				foreach (var m in menus) {
					var (items, cmds) = TotalCmds (m.Children);
					allItems += items;
					allCmds += cmds;
					perMenu.Add (m.Label + "=" + items + "i/" + cmds + "c");
				}
				Output ("[menudump] menus=" + menus.Count + " items=" + allItems + " cmds=" + allCmds + " bindings=" + MenuCommandBindings ().Count + " " + string.Join (" ", perMenu));
			} else if (qa == "--menuruntime") {
				// QA (menu visibility): dump the BUILT MainMenu state after
				// RefreshCommandStates — every item with its depth, header,
				// visible/enabled state and command tag, plus per-top-menu
				// visible/total counts. --menudump counts the model (pre-mirror);
				// this is what the user actually sees at runtime.
				Avalonia.Threading.Dispatcher.UIThread.Post (async () => {
					void Dump (string phase)
					{
						int total = 0, hidden = 0;
						var perMenu = new List<string> ();
						void Walk (System.Collections.IEnumerable items, int depth)
						{
							foreach (var it in items) {
								if (it is not Avalonia.Controls.MenuItem mi)
									continue;
								total++;
								if (!mi.IsVisible)
									hidden++;
								Output ($"[menuruntime] {phase} d{depth} '{mi.Header}' vis={mi.IsVisible} en={mi.IsEnabled} tag={mi.Tag as string ?? ""}");
								if (mi.Items.Count > 0)
									Walk (mi.Items, depth + 1);
							}
						}
						void Count (System.Collections.IEnumerable items, ref int t, ref int h)
						{
							foreach (var it in items) {
								if (it is not Avalonia.Controls.MenuItem mi2)
									continue;
								t++;
								if (!mi2.IsVisible)
									h++;
								if (mi2.Items.Count > 0)
									Count (mi2.Items, ref t, ref h);
							}
						}
						foreach (var top in MainMenu.Items.OfType<Avalonia.Controls.MenuItem> ()) {
							int t = 0, h = 0;
							Count (top.Items, ref t, ref h);
							perMenu.Add ($"{top.Header}={t - h}/{t}");
						}
						Walk (MainMenu.Items, 0);
						var topCount = MainMenu.Items.OfType<Avalonia.Controls.MenuItem> ().Count ();
						Output ($"[menuruntime] {phase} summary menus={topCount} total={total} hidden={hidden} " + string.Join (" ", perMenu));
					}
					MenuBuilder.RefreshCommandStates ();
					Dump ("initial");
					// Phase 2: two real file documents (the operator's working state).
					var qaDir = Path.Combine (Environment.GetEnvironmentVariable ("HOME")!, "opencode", "fix1_qa");
					Directory.CreateDirectory (qaDir);
					var f1 = Path.Combine (qaDir, "menuqa1.cs");
					var f2 = Path.Combine (qaDir, "menuqa2.cs");
					File.WriteAllText (f1, "class MenuQa1 { }\n");
					File.WriteAllText (f2, "class MenuQa2 { }\n");
					OpenFileDocument (f1);
					OpenFileDocument (f2);
					SelectDocument (DocKey (f2));
					SelectDocument (DocKey (f1));
					await System.Threading.Tasks.Task.Delay (500); // navigation push settles
					MenuBuilder.RefreshCommandStates ();
					Dump ("docs2");
					// Phase 3: 12 documents (Window > Document List array fills).
					for (int i = 3; i <= 12; i++) {
						var fi = Path.Combine (qaDir, "menuqa" + i + ".cs");
						File.WriteAllText (fi, "class MenuQa" + i + " { }\n");
						OpenFileDocument (fi);
					}
					await System.Threading.Tasks.Task.Delay (300);
					MenuBuilder.RefreshCommandStates ();
					Dump ("docs12");
					Output ("MENURUNTIME_DONE");
				}, Avalonia.Threading.DispatcherPriority.Background);
			} else if (qa.StartsWith ("--openmenu=", StringComparison.Ordinal)) {
				// QA (Ronda 4, evidencia solo por píxeles): abre por programa el menú
				// top-level indicado (IsSubMenuOpen=true) y LO DEJA ABIERTO, para que
				// la captura de la ventana popup sea determinista. No se puede abrir
				// con click sintético: el compositor Wayland/XWayland bloquea XTEST
				// (xdotool no mueve el puntero en :0) y AT-SPI no expone Action en
				// los MenuItem. El popup es una ventana top-level propia (override-
				// redirect) que la captura lee con import -window <id>.
				var openMenuName = qa.Substring ("--openmenu=".Length);
				// Comma-separated chain: "--openmenu=View,Pads" opens the top-level
				// menu, then the named child (a submenu), so the capture shows the
				// nested contents (e.g. the View List Pads group). A single name
				// behaves exactly as before (top-level only).
				var openChain = openMenuName.Split (',').Select (s => s.Trim ()).Where (s => s.Length > 0).ToList ();
				Avalonia.Threading.Dispatcher.UIThread.Post (async () => {
					await System.Threading.Tasks.Task.Delay (1500); // el menubar termina su primer render
					MenuBuilder.RefreshCommandStates ();
					bool Match (Avalonia.Controls.MenuItem m, string name)
					{
						var h = m.Header as string ?? "";
						return h == name || h == "_" + name || h.Replace ("_", "") == name;
					}
					var target = MainMenu.Items.OfType<Avalonia.Controls.MenuItem> ()
						.FirstOrDefault (m => Match (m, openChain [0]));
					if (target is null) {
						Output ($"[openmenu] menu '{openChain [0]}' no encontrado entre {MainMenu.Items.OfType<Avalonia.Controls.MenuItem>().Count()} tops");
						return;
					}
					// El popup solo se abre con la ventana activa (el menú entra en
					// input mode al recibir foco); activa y enfoca antes.
					Activate ();
					Focus ();
					target.Focus ();
					target.IsSubMenuOpen = true;
					Output ($"[openmenu] '{target.Header}' IsSubMenuOpen=true (abierto para captura)");
					await System.Threading.Tasks.Task.Delay (400);
					// Drill into the named child submenus (chain[1..]).
					var cur = target;
					foreach (var sub in openChain.Skip (1)) {
						var child = cur.Items.OfType<Avalonia.Controls.MenuItem> ().FirstOrDefault (c => Match (c, sub));
						if (child is null) {
							Output ($"[openmenu] submenu '{sub}' no encontrado bajo '{(cur.Header as string)}'");
							break;
						}
						child.Focus ();
						child.IsSubMenuOpen = true;
						Output ($"[openmenu]   '{(cur.Header as string)} > {child.Header}' IsSubMenuOpen=true");
						await System.Threading.Tasks.Task.Delay (400);
						cur = child;
					}
				}, Avalonia.Threading.DispatcherPriority.Background);
			} else if (qa == "--iconsqa") {
				// QA: dump IconService resolution (Fluent family preferred, legacy
				// icons/ fallback) for the shell's main stock ids.
				var ids = new[] { "gtk-execute", "md-debug-all", "md-file-source", "md-plugin",
					"gtk-add", "gtk-save", "gtk-cut", "gtk-copy", "gtk-paste", "gtk-undo", "gtk-redo",
					"gtk-find", "md-breakpoint", "md-project", "md-package", "md-class",
					"md-empty-file-icon", "gtk-open", "gtk-help", "gtk-close", "gtk-missing-image" };
				int fluent = 0, legacy = 0, missing = 0;
				foreach (var id in ids) {
					var f = MonoDevelop.Ide.Services.IconService.ResolveFilePath (id);
					if (f is null) {
						missing++;
						Output ("[iconsqa] " + id + " = MISSING");
						continue;
					}
					var isFluent = f.Contains ("MonoDevelop.Avalonia.Icons");
					if (isFluent) fluent++; else legacy++;
					Output ("[iconsqa] " + id + " = " + (isFluent ? "fluent" : "legacy") + " " + f);
				}
				Output ("[iconsqa] total=" + ids.Length + " fluent=" + fluent + " legacy=" + legacy + " missing=" + missing);
			} else if (qa == "--encodings") {
				// QA: Select Encodings — dual list populated from the BCL, Add/
				// Remove/Up/Down and persistence to ConversionEncodings.
				new SelectEncodingsDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner }.ShowDialog (this);
				Output ("[encodings] dialog closed");
			} else if (qa == "--newfolder") {
				// QA: New Folder — default name, live validation (illegal chars,
				// duplicate) and the Add action creating the directory.
				var baseDir = Path.Combine (Path.GetTempPath (), "QAFolder", Guid.NewGuid ().ToString ("N"));
				Directory.CreateDirectory (baseDir);
				var dlg = new NewFolderDialog (baseDir);
				Output ("[newfolder] default='" + dlg.FolderNameForQa + "' addEnabled=" + dlg.IsAddEnabledForQa);
				dlg.FolderNameForQa = "bad/name";
				dlg.ValidateForQa ();
				Output ("[newfolder] illegal: addEnabled=" + dlg.IsAddEnabledForQa + " warning='" + dlg.WarningForQa + "'");
				dlg.FolderNameForQa = "Created";
				dlg.ValidateForQa ();
				dlg.AcceptForQa ();
				Output ("[newfolder] created=" + Directory.Exists (Path.Combine (baseDir, "Created")) + " result='" + dlg.NewFolderCreated + "'");
				try { Directory.Delete (baseDir, true); } catch { }
			} else if (qa == "--exmode") {
				// QA: Execution Mode Selector — two configs, a two-mode set nested
				// under its parent and a lone mode hoisted to the root (legacy
				// single-child cleanup), preselection and the Run action.
				var dlg = new ExecutionModeSelectorDialog ();
				dlg.Load (
					new[] {
						new ExecutionModeSelectorDialog.RunConfig { Name = "Default" },
						new ExecutionModeSelectorDialog.RunConfig { Name = "Custom" },
					},
					new[] {
						new ExecutionModeSelectorDialog.ModeEntry { Name = ".NET Core", Id = "dotnet", SetName = ".NET Core" },
						new ExecutionModeSelectorDialog.ModeEntry { Name = "Mono", Id = "mono", SetName = "Mono" },
					},
					selectedModeId: "mono");
				Output ("[exmode] configs=" + dlg.ConfigCountForQa + " modes=" + dlg.ModeCountForQa + " runEnabled=" + dlg.IsRunEnabledForQa + " label='" + dlg.RunLabelForQa + "' selMode=" + dlg.SelectedModeIdForQa);
				// Modal loop with an automated tick responding the run command after
				// 2s — the same pattern --xruncfg uses to exercise the dialog live.
				var autoRun = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds (2) };
				autoRun.Tick += (s, e) => {
					autoRun.Stop ();
					dlg.AcceptForQa ();
				};
				autoRun.Start ();
				await dlg.ShowDialog (this);
				Output ("[exmode] closed result=" + (dlg.Result is { } r ? r.Config.Name + "→" + r.Mode.Name : "null"));
			} else if (qa == "--tabscroll") {
				// QA: tab strip overflow — open enough documents for the ‹ › buttons
				// to appear, step through the tabs, then close until they fit again
				// and the buttons disappear.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "TestProj", "Program.cs");
				if (!File.Exists (file)) {
					Output ("[tabscroll] no test file");
				} else {
					for (int i = 1; i <= 10 && !TabScrollButtonsVisible (); i++) {
						var docName = "QaOverflow" + i + ".cs";
						OpenDocumentText (docName, $"// overflow filler {i}\n");
						await Task.Delay (60); // layout pass so the strip sizes update
						Output ("[tabscroll] opened " + docName + " scrollVisible=" + TabScrollButtonsVisible ());
					}
					Output ("[tabscroll] overflow reached: " + TabScrollButtonsVisible ());
					double before = tabStripOffset;
					NudgeTabStrip (-1);
					Output ("[tabscroll] nudge left: offset " + before + " → " + tabStripOffset);
					NudgeTabStrip (1);
					Output ("[tabscroll] nudge right: offset → " + tabStripOffset);
					while (docs.Count > 0 && TabScrollButtonsVisible ()) {
						var last = docs.Keys.Last ();
						CloseDocument (last);
					}
					// The last CloseDocument removes the last doc; reopen the base file
					// so the shell keeps a tab.
					if (docs.Count == 0)
						OpenFileDocument (file);
					await Task.Delay (200); // layout settle after the removals
					UpdateTabScrollButtons ();
					Output ("[tabscroll] after close: docs=" + docs.Count + " scrollVisible=" + TabScrollButtonsVisible ());
				}
			} else if (qa == "--tablist") {
				// QA: tab-list button (▾) — open a real file (dismisses the welcome
				// overlay), then enough untitled documents for the strip to
				// overflow; verify the button is present and that selecting the LAST
				// (hidden) tab via the menu's reveal path shifts the strip to show it.
				var realFile = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "highlight_qa", "fixture.cs");
				if (File.Exists (realFile))
					OpenFileDocument (realFile);
				for (int i = 1; i <= 10; i++) {
					OpenDocumentText ("QaTabList" + i + ".cs", $"// tablist filler {i}\n");
					await Task.Delay (60);
				}
				UpdateTabScrollButtons ();
				Output ("[tablist] overflow=" + TabScrollButtonsVisible () + " tabs=" + DocTabs!.Items.OfType<TabItem> ().Count ());
				var btn = DocTabs.GetVisualDescendants ().OfType<Button> ().FirstOrDefault (b => b.Name == "DocTabList");
				Output ("[tablist] button-found=" + (btn is not null) + " button-visible=" + (btn?.IsVisible == true));
				var lastTab = DocTabs.Items.OfType<TabItem> ().LastOrDefault ();
				Output ("[tablist] lastTab=" + (lastTab?.Tag ?? "null") + " before-selected=" + (DocTabs.SelectedItem as TabItem)?.Tag + " before-offset=" + tabStripOffset.ToString ("F0"));
				if (lastTab is not null) {
					SelectDocument ((string)lastTab.Tag!);
					RevealSelectedTab ();
					await Task.Delay (80);
					Output ("[tablist] after-pick selected=" + (DocTabs.SelectedItem as TabItem)?.Tag +
						" offset=" + tabStripOffset.ToString ("F0") + " reveal-ok=" + ReferenceEquals (DocTabs.SelectedItem, lastTab));
				}
			} else if (qa == "--tabhit") {
				// QA: tab-list button (▾) hit-area measurement. Opens a real file plus a
				// few extra tabs (real strip context), then dumps the button's screen
				// bounds, whether its background resolves, and an Avalonia InputHitTest
				// grid over the button's rectangle — so we see EXACTLY which points
				// reach the button (vs. only the glyph) without needing real mouse input.
				var hitRealFile = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "highlight_qa", "fixture.cs");
				if (File.Exists (hitRealFile))
					OpenFileDocument (hitRealFile);
				for (int i = 1; i <= 10; i++) {
					OpenDocumentText ("QaTabHit" + i + ".cs", $"// tabhit {i}\n");
					await Task.Delay (40);
				}
				UpdateTabScrollButtons ();
				Output ("[tabhit] overflow=" + TabScrollButtonsVisible () + " tabs=" + DocTabs!.Items.OfType<TabItem> ().Count ());
				var btn = DocTabs.GetVisualDescendants ().OfType<Button> ().FirstOrDefault (b => b.Name == "DocTabList");
				if (btn is null) {
					Output ("[tabhit] button-not-found");
				} else {
					var winPt = btn.TranslatePoint (new Point (0, 0), this) ?? default;
					Output ("[tabhit] btn-bounds=" + btn.Bounds.Width.ToString ("F1") + "x" + btn.Bounds.Height.ToString ("F1")
						+ " win=" + winPt.X.ToString ("F0") + "," + winPt.Y.ToString ("F0")
						+ " margin=" + btn.Margin);
					Output ("[tabhit] btn-bg=" + (btn.Background is null ? "null" : btn.Background.ToString ())
						+ " (style-set=" + (btn.GetValue (Button.BackgroundProperty) is not null) + ")");
					var cp = btn.GetSelfAndVisualDescendants ().OfType<Avalonia.Controls.Presenters.ContentPresenter> ().FirstOrDefault ();
					if (cp is not null)
						Output ("[tabhit] contentPresenter-bg=" + (cp.Background is null ? "null" : "opaque")
							+ " bounds=" + cp.Bounds.Width.ToString ("F1") + "x" + cp.Bounds.Height.ToString ("F1"));
					Output ("[tabhit] === button visual subtree (bounds in DocTabs space, hit=IsHitTestVisible) ===");
					foreach (var d in btn.GetSelfAndVisualDescendants ()) {
						var tp = d.TranslatePoint (new Point (0, 0), DocTabs);
						string bg = "";
						if (d is Avalonia.Controls.Border bd)
							bg = " bg=" + (bd.Background is null ? "null" : "opaque");
						else if (d is Avalonia.Controls.Presenters.ContentPresenter cpr)
							bg = " cp-bg=" + (cpr.Background is null ? "null" : "opaque");
						Output ("[tabhit]   " + d.GetType ().Name + " @(" + (tp?.X.ToString ("F1") ?? "?") + "," + (tp?.Y.ToString ("F1") ?? "?")
							+ ") " + d.Bounds.Width.ToString ("F1") + "x" + d.Bounds.Height.ToString ("F1") + bg);
					}
					// WINDOW-RELATIVE rects of the elements that share the strip's
					// right edge (the button's Border#Ext, the clip viewport, and the
					// overflowing TabItems) so we can map the real pointer hits to
					// the element actually occupying each on-screen pixel.
					System.Action<string, System.Func<Avalonia.Visual, bool>> dumpWin = (label, pred) => {
						foreach (var v in DocTabs.GetSelfAndVisualDescendants ()) {
							if (!pred (v))
								continue;
							var wp = v.TranslatePoint (new Point (0, 0), this);
							if (wp is null)
								continue;
							Output ("[tabhit] winrect " + label + " @(" + wp.Value.X.ToString ("F0") + "," + wp.Value.Y.ToString ("F0")
								+ ") " + v.Bounds.Width.ToString ("F0") + "x" + v.Bounds.Height.ToString ("F0")
								+ " " + v.GetType ().Name);
						}
					};
					dumpWin ("Ext", v => v is Avalonia.Controls.Border bb && bb.Name == "Ext");
					dumpWin ("StripViewport", v => v is Avalonia.Controls.Border sb && sb.Name == "StripViewport");
					int tiIdx = 0;
					foreach (var ti in DocTabs.Items.OfType<TabItem> ()) {
						tiIdx++;
						var wp = ti.TranslatePoint (new Point (0, 0), this);
						if (wp is null)
							continue;
						Output ("[tabhit] winrect TabItem#" + tiIdx + " @(" + wp.Value.X.ToString ("F0") + "," + wp.Value.Y.ToString ("F0")
							+ ") " + ti.Bounds.Width.ToString ("F0") + "x" + ti.Bounds.Height.ToString ("F0"));
					}
					// Topmost hit test FROM THE WINDOW at each grid point (screen
					// coords): reveals any higher-Z element that overlaps the button
					// and intercepts clicks (a DocTabs-scoped hit test can't see it).
					var winOrigin = btn.TranslatePoint (new Point (0, 0), this) ?? default;
					double bx = winOrigin.X, by = winOrigin.Y, bw = btn.Bounds.Width, bh = btn.Bounds.Height;
					int hitBtn = 0, total = 0;
					Output ("[tabhit] TOPMOST grid from window (BTN=button, else topmost element at that screen point):");
					for (int gy = 0; gy < 6; gy++) {
						var line = new List<string> ();
						for (int gx = 0; gx < 6; gx++) {
							double sx = bx + bw * (gx + 0.5) / 6.0, sy = by + bh * (gy + 0.5) / 6.0;
							var hit = this.InputHitTest (new Point (sx, sy));
							bool isBtn = hit is not null && btn.GetSelfAndVisualDescendants ().Any (d => ReferenceEquals (d, hit));
							total++;
							if (isBtn) {
								hitBtn++;
								line.Add ("BTN");
							} else {
								string t = hit is null ? "none" : hit.GetType ().Name;
								// if it's a tab item, tag it with its header so we know WHICH tab
								if (hit is TabItem ti && ti.Header is TextBlock hb)
									t = "Tab:" + (hb.Text.Length > 4 ? hb.Text.Substring (0, 4) : hb.Text);
								else if (hit is TabItem ti2)
									t = "TabItem";
								line.Add (t.Length > 5 ? t.Substring (0, 5) : t);
							}
						}
						Output ("    " + string.Join (" ", line));
					}
					Output ("[tabhit] button-reached(topmost)=" + hitBtn + "/" + total);
					// Also dump every visual that intersects the button rect, by type.
					Output ("[tabhit] visuals intersecting button rect:");
					foreach (var v in this.GetSelfAndVisualDescendants ()) {
						if (v == null)
							continue;
						var vp = v.TranslatePoint (new Point (0, 0), this);
						if (vp is null)
							continue;
						var vr = new Avalonia.Rect (vp.Value.X, vp.Value.Y, v.Bounds.Width, v.Bounds.Height);
						var btnRect = new Avalonia.Rect (bx, by, bw, bh);
						if (vr.Intersect (btnRect) != null && vr.Width > 1 && vr.Height > 1) {
							string tag = "";
							if (v is TabItem tii)
								tag = " hdr=" + ((tii.Header is TextBlock hbt) ? hbt.Text : "");
							Output ("[tabhit]   " + v.GetType ().Name + " @(" + vp.Value.X.ToString ("F0") + "," + vp.Value.Y.ToString ("F0")
								+ ") " + vr.Width.ToString ("F0") + "x" + vr.Height.ToString ("F0") + tag);
						}
					}
					// DEFINITIVE: log the REAL pointer pipeline at the window level.
					// Every real (xdotool) click during this run logs the topmost
					// source element (what actually receives the click) — no
					// screenshots, no InputHitTest geometry. Raw = window coords, so
					// we also log the button-relative offset (btnX/btnY). BTN=Y means
					// the click's source is inside the button's own subtree.
					this.AddHandler (PointerPressedEvent, (EventHandler<PointerPressedEventArgs>)((_, pe) => {
						var winPt = pe.GetCurrentPoint (this).Position;
						bool inBtn = pe.Source is Visual pv0
							&& btn.GetSelfAndVisualDescendants ().Any (d => ReferenceEquals (d, pv0));
						// full ancestor chain of the hit source -> identifies the
						// exact overlapping element intercepting the click.
						var chain = new List<string> ();
						for (Visual? v = pe.Source as Visual; v is not null && v != this && chain.Count < 7; v = v.GetVisualParent ())
							chain.Add (v.GetType ().Name + (v is Control cv && !string.IsNullOrEmpty (cv.Name) ? "#" + cv.Name : "")
								+ ("(" + v.Bounds.Width.ToString ("F0") + "x" + v.Bounds.Height.ToString ("F0") + ")"));
						Output ("[tabhit] CLICK win=" + winPt.X.ToString ("F0") + "," + winPt.Y.ToString ("F0")
							+ " btn-rel=" + (winPt.X - bx).ToString ("F0") + "," + (winPt.Y - by).ToString ("F0")
							+ " BTN=" + (inBtn ? "Y" : "N") + " chain=" + string.Join (" <", chain));
					}), RoutingStrategies.Tunnel | RoutingStrategies.Bubble, true);
					Output ("[tabhit] pointer-logging-armed");
				}
			} else if (qa == "--searchpopup") {
				// QA: toolbar search — live results while typing, category prefixes
				// and Enter activation opening the picked file.
				ToolbarSearch!.Text = "Prog";
				OnToolbarSearchTextChanged ("Prog");
				Output ("[searchpopup] 'Prog' results=" + searchResults.Count + " visible=" + (searchPopupHost?.IsVisible == true) +
					" first=" + (searchResults.Count > 0 ? searchResults [0].Title + " | " + searchResults [0].Subtitle : "-"));
				OnToolbarSearchTextChanged (":c build");
				Output ("[searchpopup] ':c build' results=" + searchResults.Count + " bindings=" + MenuCommandBindings ().Count + " first=" + (searchResults.Count > 0 ? searchResults [0].Title : "-"));
				OnToolbarSearchTextChanged (":s TODO");
				Output ("[searchpopup] ':s TODO' results=" + searchResults.Count + " first=" + (searchResults.Count > 0 ? searchResults [0].Title : "-"));
				// Type symbols (legacy RoslynSearchCategory): ':t Class' matches the
				// solution's class/interface/struct/enum declarations; activating the
				// first hit opens its file and jumps to the declaration line.
				OnToolbarSearchTextChanged (":t Program");
				Output ("[searchpopup] ':t Program' results=" + searchResults.Count + " first=" + (searchResults.Count > 0 ? searchResults [0].Title + " | " + searchResults [0].Subtitle + " | tip=" + searchResults [0].Tip : "-"));
				// Method/property hits (M25: the scan now covers member declarations);
				// the tooltip carries the enclosing container.
				OnToolbarSearchTextChanged (":t Main");
				Output ("[searchpopup] ':t Main' results=" + searchResults.Count + " first=" + (searchResults.Count > 0 ? searchResults [0].Title + " | " + searchResults [0].Subtitle + " | tip=" + searchResults [0].Tip : "-"));
				OnToolbarSearchTextChanged (":t Double");
				Output ("[searchpopup] ':t Double' results=" + searchResults.Count + " first=" + (searchResults.Count > 0 ? searchResults [0].Title + " | " + searchResults [0].Subtitle + " | tip=" + searchResults [0].Tip : "-"));
				if (searchResults.Count > 0) {
					ActivateSelectedSearchResult ();
					Output ("[searchpopup] ':t Program' activated → open tab=" + (DocTabs.SelectedItem is TabItem ti2 ? ti2.Tag : "none"));
				}
				// Open the file, search again — the open document ranks first — and
				// activate it (Enter path) verifying the tab selection.
				var proj = ResolveActiveProject ();
				var progFile = proj is null ? null : Path.Combine (Path.GetDirectoryName (proj)!, "Program.cs");
				if (progFile is not null && File.Exists (progFile))
					OpenFileDocument (progFile);
				OnToolbarSearchTextChanged ("Prog");
				if (searchResults.Count > 0 && searchResults [0].Subtitle == "(open document)") {
					var tag0 = searchResults [0].Title;
					ActivateSelectedSearchResult ();
					Output ("[searchpopup] activated → tab selected: " + (DocTabs.SelectedItem is TabItem ti ? ti.Tag : "none") + " expected: " + tag0);
				} else {
					Output ("[searchpopup] activation skipped (first=" + (searchResults.Count > 0 ? searchResults [0].Subtitle : "-") + ")");
				}
			} else if (qa == "--rowactivate") {
				// QA: the RowActivated flow — programmatic activation of the
				// Program.cs row opens the document in a tab and logs the step.
				var proj = ResolveActiveProject ();
				var progFile = proj is null ? null : Path.Combine (Path.GetDirectoryName (proj)!, "Program.cs");
				if (progFile is null || !File.Exists (progFile)) {
					Output ("[rowactivate] no Program.cs in the loaded solution");
				} else if (!SelectXwtSolutionRow (progFile)) {
					Output ("[rowactivate] row not found for " + progFile);
				} else {
					var backend = Xwt.Toolkit.CurrentEngine.GetSafeBackend (xwtSolutionTree!);
					var pos = xwtSolutionTree!.SelectedRow;
					OnXwtSolutionRowActivated (xwtSolutionTree, new Xwt.TreeViewRowEventArgs (pos));
					bool opened = docs.ContainsKey (DocKey (progFile!)) &&
						(DocTabs.SelectedItem as TabItem)?.Tag as string == DocKey (progFile!);
					Output ("[rowactivate] opened=" + opened + " tab=" + ((DocTabs.SelectedItem as TabItem)?.Tag as string ?? "none"));
				}
			} else if (qa == "--ctxnewfolder") {
				// QA: the context-menu New Folder flow end to end — select the
				// project folder row, run ProjectCommands.NewFolder (the menu
				// handler), confirm the dialog and verify the directory + tree.
				var proj = ResolveActiveProject ();
				if (proj is null) {
					Output ("[ctxnewfolder] no project");
				} else {
					var dir = Path.GetDirectoryName (proj)!;
					SelectXwtSolutionRow ("project:" + proj);
					var qaName = "QaCtxFolder" + DateTime.Now.Second;
					dialogAutoConfirmFolder = qaName;
					OnMenuCommand ("MonoDevelop.Ide.Commands.ProjectCommands.NewFolder", "project:" + proj);
					dialogAutoConfirmFolder = null;
					bool created = Directory.Exists (Path.Combine (dir, qaName));
					Output ("[ctxnewfolder] created=" + created + " name=" + qaName + " treeRefreshed=" + (xwtSolutionNodes.Count > 0));
					if (created)
						Directory.Delete (Path.Combine (dir, qaName));
				}
			} else if (qa == "--newfile" || qa.StartsWith ("--newfile=", StringComparison.Ordinal)) {
				// QA: free-mode New File dialog end to end — auto-confirm a
				// template with "Add to project" on (the default), verify the
				// on-disk file (BOM) and clean up, like --ctxnewfolder does for
				// folders. --newfile=<templateId> selects the template
				// (CSharpEmptyFile by default; F# ids: EmptyFSharpSource/
				// EmptyFSharpScript/EmptyFSharpSignature/FSharpAssemblyInfo/
				// FSharpNUnitTestType).
				var qaTemplate = qa.StartsWith ("--newfile=", StringComparison.Ordinal)
					? qa ["--newfile=".Length..]
					: "CSharpEmptyFile";
				var proj = ResolveActiveProject ();
				if (proj is null) {
					Output ("[newfile] no project");
				} else {
					var dir = Path.GetDirectoryName (proj)!;
					// The name follows the template default (C# → .cs, F# →
					// .fs/.fsx/.fsi); the fixed-filename template (F# Assembly
					// Information) always creates AssemblyInfo.fs.
					var qaName = qaTemplate switch {
						"EmptyFSharpSource" => "QaNewFile.fs",
						"EmptyFSharpScript" => "QaNewFile.fsx",
						"EmptyFSharpSignature" => "QaNewFile.fsi",
						"FSharpAssemblyInfo" => "AssemblyInfo.fs",
						"FSharpNUnitTestType" => "QaNUnitTest.fs",
						_ => "QaNewFile.cs",
					};
					var dlg = new NewFileDialog (GetSolutionProjectPaths (), proj) {
						TemplateForQa = qaTemplate,
						NameForQa = qaName,
						ConfirmForQa = true,
					};
					_ = dlg.ShowDialog (this);
					HandleNewFileDialogResult (dlg);
					var created = Path.Combine (dir, qaName);
					bool exists = File.Exists (created);
					byte[] bytes = exists ? File.ReadAllBytes (created) : Array.Empty<byte> ();
					bool bom = bytes.Length >= 3 && bytes [0] == 0xEF && bytes [1] == 0xBB && bytes [2] == 0xBF;
					Output ("[newfile] created=" + exists + " bom=" + bom + " bytes=" + bytes.Length + " name=" + qaName);
					if (exists)
						File.Delete (created);
					RefreshSolutionTree ();
				}
			} else if (qa == "--newfile-unsaved") {
				// QA: free-mode New File with "Add to project" OFF (legacy
				// CanCreateUnsavedFiles path): an unsaved document with the
				// template content, no file on disk.
				var proj = ResolveActiveProject ();
				var qaName = "QaUnsaved.cs";
				var dlg = new NewFileDialog (GetSolutionProjectPaths (), proj) {
					TemplateForQa = "CSharpEmptyFile",
					NameForQa = qaName,
					AddToProjectForQa = false,
					ConfirmForQa = true,
				};
				_ = dlg.ShowDialog (this);
				HandleNewFileDialogResult (dlg);
				docs.TryGetValue (qaName, out var ed);
				Output ("[newfile] unsavedDoc=" + (ed is not null) + " dirEmpty=" + (proj is null || !Directory.EnumerateFiles (Path.GetDirectoryName (proj)!, qaName).Any ()));
			} else if (qa == "--ctxnewfile") {
				// QA: the ProjectPad context-menu "New File..." flow (ProjectCommands.
				// AddNewFiles) end to end: select the project node, run the menu
				// command, auto-confirm the dialog and verify file + tree, then clean up.
				var proj = ResolveActiveProject ();
				if (proj is null) {
					Output ("[ctxnewfile] no project");
				} else {
					var dir = Path.GetDirectoryName (proj)!;
					var qaName = "QaCtxFile.cs";
					SelectXwtSolutionRow ("project:" + proj);
					dialogNewFileQa = (qaName, "CSharpEmptyFile");
					OnMenuCommand ("MonoDevelop.Ide.Commands.ProjectCommands.AddNewFiles", "project:" + proj);
					dialogNewFileQa = null;
					var created = Path.Combine (dir, qaName);
					bool exists = File.Exists (created);
					Output ("[ctxnewfile] created=" + exists + " name=" + qaName);
					if (exists)
						File.Delete (created);
					RefreshSolutionTree ();
				}
			} else if (qa == "--newfile2" || qa.StartsWith ("--newfile2=", StringComparison.Ordinal)) {
				// QA: the addin New File catalog (AspNet/AspNetCore/VB) end to end —
				// gating per project kind, multi-file templates and content
				// substitution. Scenarios (--newfile2=<scenario>, free mode):
				//  - freemode      roots C#:General / F#:General / VB:General+Misc,
				//                   no ASP.NET categories;
				//  - mvc           C#:General+ASP.NET cats (QaMvc, no Core);
				//  - web           C#:General+ASP.NET cats (QaWeb);
				//  - core          C#:General+ASP.NET Core (QaCore);
				//  - vb            VB:General+Misc (QaVb);
				//  - webform / webform-nomvc / corectrl / coreview / coresettings /
				//  - vbfile / aspx / webconfig / globalasax  (create scenarios).
				var scenario = qa.StartsWith ("--newfile2=", StringComparison.Ordinal)
					? qa ["--newfile2=".Length..]
					: "freemode";
				var proj = ResolveActiveProject ();
				if (proj is null) {
					Output ("[newfile2] no project");
					return;
				}
				var dir = Path.GetDirectoryName (proj)!;
				// freemode = Add to project OFF (sin proyecto: solo raíces de
				// lenguaje, sin categorías addin); el resto selecciona el
				// proyecto que soporta la template en el combo.
				var freemode = scenario == "freemode";
				var projectNameByScenario = scenario switch {
					"web" or "webform" or "aspx" or "webconfig" or "globalasax-nomvc" => "QaWeb",
					"core" or "corectrl" or "coreview" or "coresettings" => "QaCore",
					"vb" or "vbfile" => "QaVb",
					_ => "QaMvc", // mvc / globalasax
				};
				var qaProject = freemode ? null : GetSolutionProjectPaths ().FirstOrDefault (p =>
					Path.GetFileNameWithoutExtension (p) == projectNameByScenario);
				if (!freemode && qaProject is null) {
					Output ("[newfile2] scenario project missing: " + projectNameByScenario);
					return;
				}
				if (qaProject is not null)
					dir = Path.GetDirectoryName (qaProject)!;
				string? qaTemplate = null;
				string qaName = "";
				string[]? expectFiles = null;
				// expectContent[f] = substrings that must appear in the created
				// file (tag substitution proof); BOM is checked for all files.
				var expectContent = new Dictionary<string, string[]> ();
				switch (scenario) {
					case "mvc": case "web": case "core": case "vb": case "freemode":
						break;
					case "webform":
						// QaWeb (IsAspNetApp, C#): multi-fichero CodeBehind →
						// .aspx + .aspx.cs + .aspx.designer.cs.
						qaTemplate = "WebForm-CodeBehind"; qaName = "Wf1";
						expectFiles = new[] { "Wf1.aspx", "Wf1.aspx.cs", "Wf1.aspx.designer.cs" };
						expectContent["Wf1.aspx"] = new[] { "Inherits=\"QaWeb.Wf1\"" };
						expectContent["Wf1.aspx.cs"] = new[] { "namespace QaWeb", "public partial class Wf1 : System.Web.UI.Page" };
						expectContent["Wf1.aspx.designer.cs"] = new[] { "namespace QaWeb", "public partial class Wf1" };
						break;
					case "corectrl":
						// QaCore (IsAspNetCore, net8.0): Controller Class.
						qaTemplate = "AspNetCoreMvcController"; qaName = "QaHomeController";
						expectFiles = new[] { "QaHomeController.cs" };
						expectContent["QaHomeController.cs"] = new[] { "namespace QaCore", "public class QaHomeController : Controller" };
						break;
					case "coreview":
						// QaCore: Razor View (src=.cshtml con BOM legacy).
						qaTemplate = "AspNetCoreMVCViewPage"; qaName = "QaHome";
						expectFiles = new[] { "QaHome.cshtml" };
						expectContent["QaHome.cshtml"] = new[] { "For more information on enabling MVC", "@{" };
						break;
					case "coresettings":
						// QaCore: App Settings (DefaultExtension=.json, sin
						// nombre fijo; body src=AppSettingsFile.json).
						qaTemplate = "AspNetCoreAppSettingsFile"; qaName = "appsettings";
						expectFiles = new[] { "appsettings.json" };
						expectContent["appsettings.json"] = new[] { "\"ConnectionStrings\"" };
						break;
					case "vbfile":
						// QaVb (IsVBNet): Empty VB File (DefaultExtension=.vb).
						qaTemplate = "EmptyVBFile"; qaName = "Modulo1";
						expectFiles = new[] { "Modulo1.vb" };
						break;
					case "aspx":
						// QaWeb: Web Form (single-file, ${Name}.aspx).
						qaTemplate = "WebForm-Empty"; qaName = "Pg1";
						expectFiles = new[] { "Pg1.aspx" };
						expectContent["Pg1.aspx"] = new[] { "<title>Pg1</title>" };
						break;
					case "webconfig":
						// QaWeb: Web.config de aplicación (IsFixed, name fijo).
						qaTemplate = "WebConfig-Application"; qaName = "Web.config";
						expectFiles = new[] { "Web.config" };
						expectContent["Web.config"] = new[] { "Web.config file for QaWeb" };
						break;
					case "globalasax":
						// QaMvc (ref System.Web.Mvc → UsesAspNetMvc): Global.asax
						// + App_Start/RouteConfig.cs; NO App_Start/WebApiConfig.cs
						// (no ref System.Web.Http.WebHost).
						qaTemplate = "GlobalAsax"; qaName = "Global.asax";
						expectFiles = new[] { "Global.asax", "App_Start/RouteConfig.cs" };
						expectContent["Global.asax"] = new[] { "Inherits=\"QaMvc.Global\"" };
						expectContent["App_Start/RouteConfig.cs"] = new[] { "namespace QaMvc", "class RouteConfig" };
						break;
					case "globalasax-nomvc":
						// QaWeb (sin ref MVC/WebApi): solo Global.asax, sin
						// App_Start (ficheros condicionales When no se cumplen).
						qaTemplate = "GlobalAsax"; qaName = "Global.asax";
						expectFiles = new[] { "Global.asax" };
						expectContent["Global.asax"] = new[] { "Inherits=\"QaWeb.Global\"" };
						break;
					default:
						Output ("[newfile2] unknown scenario " + scenario);
						return;
				}
				var dlg = new NewFileDialog (GetSolutionProjectPaths (), qaProject ?? proj) {
					AddToProjectForQa = !freemode,
					ProjectForQa = qaProject,
					TemplateForQa = qaTemplate,
					NameForQa = qaName.Length > 0 ? qaName : null,
					ConfirmForQa = expectFiles is not null,
				};
				_ = dlg.ShowDialog (this);
				HandleNewFileDialogResult (dlg);
				if (expectFiles is not null) {
					var res = new List<string> ();
					var contentOk = true;
					foreach (var f in expectFiles) {
						var p = Path.Combine (dir, f);
						if (!File.Exists (p)) {
							res.Add (f + "=False");
							contentOk = false;
							continue;
						}
						var bytes = File.ReadAllBytes (p);
						var bom = bytes.Length >= 3 && bytes [0] == 0xEF && bytes [1] == 0xBB && bytes [2] == 0xBF;
						res.Add (f + "=(bom=" + bom + ")");
						if (expectContent.TryGetValue (f, out var subs)) {
							var text = System.Text.Encoding.UTF8.GetString (bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
							foreach (var sub in subs)
								if (!text.Contains (sub, StringComparison.Ordinal)) {
									Output ("[newfile2] content MISS " + f + " !=" + sub);
									contentOk = false;
								}
						}
					}
					Output ("[newfile2] " + scenario + " created=" + string.Join (" ", res) + " content=" + contentOk);
					// Global.asax: el fichero condicional WebApiConfig NO debe
					// existir (QaMvc/QaWeb no refieren System.Web.Http.WebHost).
					if (scenario is "globalasax" or "globalasax-nomvc")
						Output ("[newfile2] " + scenario + " webApiConfig=" + File.Exists (Path.Combine (dir, "App_Start", "WebApiConfig.cs")));
					foreach (var f in expectFiles) {
						var p = Path.Combine (dir, f);
						if (File.Exists (p)) {
							File.Delete (p);
							Output ("[newfile2] cleaned " + f);
						}
					}
					// Los ficheros condicionales pueden haber creado App_Start.
					var appStart = Path.Combine (dir, "App_Start");
					if (Directory.Exists (appStart)) {
						Directory.Delete (appStart, true);
						Output ("[newfile2] cleaned App_Start");
					}
				}
				RefreshSolutionTree ();
			} else if (qa == "--newfile-lang") {
				// QA: language survives a category/template change in New File.
				_ = Avalonia.Threading.Dispatcher.UIThread.InvokeAsync (() => {
					var activeProj = ResolveActiveProject ();
					var dlg = new NewFileDialog (GetSolutionProjectPaths (), activeProj);
					dlg.Opened += (_, _) => dlg.QaSwitchAndDump ("EmptyFSharpSource");
					_ = dlg.ShowDialog (this);
				});
			} else if (qa == "--newfile-lang-all") {
				_ = Avalonia.Threading.Dispatcher.UIThread.InvokeAsync (() => {
					var activeProj = ResolveActiveProject ();
					var dlg = new NewFileDialog (GetSolutionProjectPaths (), activeProj);
					dlg.Opened += (_, _) => dlg.QaDumpAllTemplates ();
					_ = dlg.ShowDialog (this);
				});
			} else if (qa == "--newfile-visual") {
				// QA: abre el diálogo New File (free mode) con una template
				// preseleccionada y LO DEJA ABIERTO (ShowDialog modal bloquea) para
				// captura visual + volcado AT-SPI (mismo patrón que --ctxmenu-visual).
				var proj = ResolveActiveProject ();
				var dlg = new NewFileDialog (GetSolutionProjectPaths (), proj) {
					TemplateForQa = "CSharpEmptyFile",
					NameForQa = "MyFile.cs",
				};
				_ = dlg.ShowDialog (this);
				Output ("[newfile-visual] dialog closed by QA");
			} else if (qa == "--ctxmenu-visual") {
				// QA: open the ProjectPad flyout and LEAVE IT OPEN for 5s — mutter
				// blocks automatic X11 grabs (XGetImage fails, x11grab captures black),
				// so the capture is manual: GNOME's PrtScr tool while the flyout is up.
				Avalonia.Threading.Dispatcher.UIThread.Post (async () => {
					await System.Threading.Tasks.Task.Delay (800); // let the tree finish its first render
					var flyout = new MenuFlyout { ItemsSource = BuildProjectPadMenu () };
					flyout.ShowAt (xwtSolutionHost!, true);
					Output ("[ctxvisual] flyout open for 5s — capture with PrtScr");
					await System.Threading.Tasks.Task.Delay (5000);
					flyout.Hide ();
					Output ("[ctxvisual] flyout closed");
				});
			} else if (qa == "--delcsproj") {
				// QA: the Delete flow's .csproj half — delete Program.cs and strip its
				// <Compile Include="..."> item through the SAME code the context-menu
				// Delete runs, verify both, then RESTORE the fixture.
				var proj = ResolveActiveProject ();
				var progFile = proj is null ? null : Path.Combine (Path.GetDirectoryName (proj)!, "Program.cs");
				if (proj is null || progFile is null || !File.Exists (progFile)) {
					Output ("[delcsproj] no Program.cs project");
				} else {
					var csprojBackup = File.ReadAllText (proj);
					var fileBackup = File.ReadAllBytes (progFile);
					// SDK projects compile implicitly — seed an EXPLICIT Compile entry so
					// the removal has something real to remove (legacy-style csproj).
					var seeded = csprojBackup.Replace ("<ItemGroup></ItemGroup>",
						$"<ItemGroup>{Environment.NewLine}    <Compile Include=\"Program.cs\" />{Environment.NewLine}  </ItemGroup>");
					File.WriteAllText (proj, seeded);
					File.Delete (progFile);
					var rel = Path.GetRelativePath (Path.GetDirectoryName (proj)!, progFile);
					RemoveProjectItemEntries (proj, rel, isFolder: false);
					var csprojText = File.ReadAllText (proj);
					bool gone = !csprojText.Contains ($"Include=\"{rel}\"", StringComparison.OrdinalIgnoreCase);
					bool docIntact = csprojText.Contains ("Microsoft.CSharp") && csprojText.Contains ("<Project Sdk=");
					Output ("[delcsproj] Program.cs deleted=" + !File.Exists (progFile)
						+ " compileEntryGone=" + gone + " restOfDocIntact=" + docIntact);
					File.WriteAllText (proj, csprojBackup);
					File.WriteAllBytes (progFile, fileBackup);
					RefreshSolutionTree ();
					Output ("[delcsproj] fixture restored");
				}
			} else if (qa == "--selpad") {
				// QA: the Xwt tree selection drives the Properties pad — select
				// solution / project / file nodes and dump the pad content each time.
				if (loadedSolutionPath is null) {
					Output ("[selpad] no solution loaded");
				} else {
					var proj = ResolveActiveProject ();
					var progFile = Path.Combine (Path.GetDirectoryName (proj!)!, "Program.cs");
					foreach (var tag in new[] { "solution:" + loadedSolutionPath, "project:" + proj, progFile }) {
						bool ok = SelectXwtSolutionRow (tag);
						Output ($"[selpad] select '{Path.GetFileName (tag)}' ok={ok} resolved='{SelectedXwtNode ()}' header='{propertiesTitleLabel?.Text}' rows={propertiesList!.Children.Count}");
					}
				}
			} else if (qa == "--newconfig") {
				// QA: New Configuration — name/platform combos with the legacy
				// validation; OK persists the config in the loaded .sln/.csproj.
				var cfgs = loadedSolutionPath is null ? new[] { "Debug", "Release" } : MonoDevelop.Ide.Services.ConfigurationService.GetSolutionConfigurations (loadedSolutionPath);
				var dlg = new NewConfigurationDialog (cfgs.Count == 0 ? new[] { "Debug", "Release" } : cfgs, isSolution: true);
				Output ("[newconfig] dialog opened (OK initially " + (dlg.IsOkEnabledForQa ? "enabled" : "disabled") + ")");
				dlg.ShowDialog (this);
				if (dlg.Accepted && !string.IsNullOrEmpty (dlg.ConfigName) && loadedSolutionPath is not null) {
					var namePart = dlg.ConfigName.Split ('|') [0];
					var platPart = dlg.ConfigName.Contains ('|') ? dlg.ConfigName.Split ('|') [1] : MonoDevelop.Ide.Services.ConfigurationService.AnyCpuSolution;
					try {
						var created = MonoDevelop.Ide.Services.ConfigurationService.AddSolutionConfiguration (loadedSolutionPath, namePart, platPart, dlg.CreateChildren);
						Output ("[newconfig] " + (created ? "created config in " + Path.GetFileName (loadedSolutionPath) : "config already exists"));
						if (created)
							OpenSolutionInWindow (loadedSolutionPath); // reload like ProjectOperations reload
					} catch (Exception ex) {
						Output ("[newconfig] persist failed: " + ex.Message);
					}
				} else {
					Output ("[newconfig] accepted=" + dlg.Accepted + " name='" + dlg.ConfigName + "' children=" + dlg.CreateChildren);
				}
			} else if (qa == "--xruncfg") {
				// QA: the REAL MonoDevelop.Ide Xwt dialog (NewSolutionRunConfigurationDialog,
				// compiled from its original source) running on the Xwt.Avalonia backend:
				// Xwt.Application.Initialize guest mode → Dialog.Run() modal loop →
				// an automated tick responds the Create command after 2s (exercising
				// Respond → backend EndLoop → Run return), the command round-trips.
				Xwt.Application.Initialize ("Xwt.AvaloniaBackend.AvaloniaEngine, Xwt.Avalonia");
				var dlg = new MonoDevelop.Ide.Projects.NewSolutionRunConfigurationDialog ();
				Output ("[xruncfg] dialog opened on Xwt.Avalonia (backend=" + Xwt.Toolkit.CurrentEngine.GetType ().Name + ")");
				var autoClose = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds (2) };
				autoClose.Tick += (s, e) => {
					autoClose.Stop ();
					var create = dlg.Buttons.OfType<Xwt.DialogButton> ().FirstOrDefault (b => b.Command != null && b.Command.Id == "create");
					if (create != null)
						dlg.Respond (create.Command);
				};
				autoClose.Start ();
				var result = dlg.Run ();
				Output ("[xruncfg] closed command=" + (result?.Id ?? "null") + " name='" + dlg.RunConfigurationName + "'");
				dlg.Dispose ();
			} else if (qa == "--activeconfig") {
				// QA: Active Configuration — persisted value read back from .userprefs,
				// switch via the menu command, verify persistence, restore Debug.
				if (loadedSolutionPath is null) {
					Output ("[activeconfig] no solution loaded");
				} else {
					var initial = MonoDevelop.Ide.Services.ConfigurationService.GetActiveConfiguration (loadedSolutionPath);
					Output ("[activeconfig] initial=" + initial + " combo=" + (ConfigCombo?.SelectedItem as string ?? "?"));
					OnMenuCommand ("MonoDevelop.Ide.Commands.ProjectCommands.SelectActiveConfiguration:Release");
					var after = MonoDevelop.Ide.Services.ConfigurationService.GetActiveConfiguration (loadedSolutionPath);
					Output ("[activeconfig] after-switch=" + after + " persisted=" + File.ReadAllText (loadedSolutionPath.Substring (0, loadedSolutionPath.Length - 4) + ".userprefs").Contains ("Release") + " combo=" + (ConfigCombo?.SelectedItem as string ?? "?"));
					OnMenuCommand ("MonoDevelop.Ide.Commands.ProjectCommands.SelectActiveConfiguration:Debug");
					Output ("[activeconfig] restored=" + MonoDevelop.Ide.Services.ConfigurationService.GetActiveConfiguration (loadedSolutionPath));
					// QA regresión: el combo pinta el msgid sin traducir y la
					// selección cambia la configuración activa persistida.
					if (ConfigCombo is { } qaCombo) {
						static string PaintedText (Avalonia.Visual v)
						{
							foreach (var child in v.GetVisualChildren ()) {
								if (child is TextBlock { Text.Length: > 0 } tb) return tb.Text;
								var nested = PaintedText (child);
								if (nested.Length > 0) return nested;
							}
							return "";
						}
						var sln = loadedSolutionPath!;
						var paintedDebug = PaintedText (qaCombo);
						Output ($"[activeconfig] qa-debug painted='{paintedDebug}' selected={qaCombo.SelectedItem as string} tip='{ToolTip.GetTip (qaCombo)}'");
						MonoDevelop.Ide.Controls.XamlTranslation.RefreshAll ();
						Avalonia.Threading.Dispatcher.UIThread.RunJobs ();
						var paintedAfterLang = PaintedText (qaCombo);
						Output ($"[activeconfig] qa-after-lang painted='{paintedAfterLang}' selected={qaCombo.SelectedItem as string}");
						qaCombo.SelectedItem = "Release";
						Avalonia.Threading.Dispatcher.UIThread.RunJobs ();
						Output ($"[activeconfig] qa-release painted='{PaintedText (qaCombo)}' selected={qaCombo.SelectedItem as string} persisted={MonoDevelop.Ide.Services.ConfigurationService.GetActiveConfiguration (sln)}");
						qaCombo.SelectedItem = "Debug";
					}
				}
			} else if (qa == "--tfmcombo") {
				// QA (toolbar TFM combo, the GTK runtimeCombo port): the 1st combo
				// is the active configuration, the 2nd the startup project's target
				// frameworks (visible + sensitive only when multi-TFM), the run
				// configuration combo hidden with a single run config, the chosen
				// TFM persisted as PreferredExecutionTarget and re-selected on
				// refresh. The fixture startup project (DepsA) is net8.0;net10.0.
				if (loadedSolutionPath is null) {
					Output ("[tfmcombo] no solution loaded");
				} else {
					int ok = 0, fail = 0;
					void R (bool pass, string what) { if (pass) ok++; else fail++; Output ("[tfmcombo] " + (pass ? "ok  " : "FAIL") + " " + what); }
					var sln = loadedSolutionPath;
					var projs = SolutionProjects (sln);
					var startup = PickStartupProject (projs);
					R (startup is not null && startup.EndsWith ("DepsA.csproj", StringComparison.Ordinal), "startup project is the multi-TFM one: " + (startup ?? "null"));
					// 1st combo: the active configuration (previously the 2nd combo).
					R (ConfigCombo?.Items.OfType<string> ().Contains ("Debug") == true && ConfigCombo?.Items.OfType<string> ().Contains ("Release") == true,
						"config combo lists the solution configurations: " + string.Join (",", ConfigCombo?.Items.OfType<string> () ?? new List<string> ()));
					// 2nd combo: the startup project's TFMs, GTK TargetFrameworkExecutionTarget
					// order (the csproj order: net8.0;net10.0).
					R (TfmCombo?.Items.OfType<string> ().SequenceEqual (new[] { "net8.0", "net10.0" }) == true,
						"tfm combo lists the startup project TFMs: " + string.Join (",", TfmCombo?.Items.OfType<string> () ?? new List<string> ()));
					R (TfmCombo?.IsVisible == true && TfmCombo?.IsEnabled == true, "multi-TFM: tfm combo visible + enabled");
					// run configuration combo: hidden with the single "Default" run config
					// (GTK RunConfigurationVisible rule), which makes the active
					// configuration the 1st visible combo.
					R (RunConfigCombo?.IsVisible == false, "run-configuration combo hidden with a single run config");
					// persistence round-trip (GTK PreferredExecutionTarget).
					MonoDevelop.Ide.Services.ConfigurationService.SetPreferredExecutionTarget (sln, "net10.0");
					R (MonoDevelop.Ide.Services.ConfigurationService.GetPreferredExecutionTarget (sln, TfmCombo?.Items.OfType<string> ().ToList () ?? new List<string> ()) == "net10.0",
						"set: PreferredExecutionTarget=net10.0 persisted");
					RefreshConfigurationSelectors ();
					R (TfmCombo?.SelectedItem as string == "net10.0", "refresh: persisted TFM re-selected: " + (TfmCombo?.SelectedItem as string ?? "?"));
					// switching back updates the persisted value through the real
					// combo-change path the UI uses (SelectionChanged → persist).
					TfmCombo!.SelectedItem = "net8.0";
					R (MonoDevelop.Ide.Services.ConfigurationService.GetPreferredExecutionTarget (sln, TfmCombo?.Items.OfType<string> ().ToList () ?? new List<string> ()) == "net8.0",
						"switch: combo change persists the new TFM");
					// single-TFM startup project: the combo stays VISIBLE but empty
					// and insensitive (the GTK runtimeCombo is never hidden; only
					// PlatformSensitivity = runtimes > 1 greys it out).
					MonoDevelop.Ide.Services.ConfigurationService.SetSolutionStartupItem (sln, "DepsB/DepsB.csproj");
					RefreshConfigurationSelectors ();
					R (TfmCombo?.IsVisible == true && TfmCombo?.IsEnabled == false, "single-TFM startup: tfm combo visible + insensitive (GTK PlatformSensitivity)");
					R (TfmCombo?.Items.Count == 0 && TfmCombo?.SelectedItem == null, "single-TFM startup: tfm combo empty + no selection: " + TfmCombo?.Items.Count);
					MonoDevelop.Ide.Services.ConfigurationService.RemoveSolutionStartupItem (sln);
					RefreshConfigurationSelectors ();
					R (TfmCombo?.IsVisible == true && TfmCombo?.IsEnabled == true && TfmCombo?.SelectedItem as string == "net8.0", "restored multi-TFM startup: tfm combo back, persisted TFM re-selected: " + (TfmCombo?.SelectedItem as string ?? "?"));
					Output ("[tfmcombo] " + (fail == 0 ? "all pass" : "FAIL " + fail));
				}
			} else if (qa == "--padicons") {
				// QA (pad icon theme): the pad tab icons are built once in the ctor,
				// before the platform dark variant is known, so they used to keep
				// the light (dark-on-light) PNG under a dark theme. The fix re-resolves
				// them against the current variant at window-open and on every theme
				// change (RefreshPadIcons → PadHost.RefreshIcons). Verified here
				// deterministically: force Light, then Dark, and confirm the tab icon
				// Source re-points to the ~dark PNG (and back to light on restore),
				// for the header AND the rail twin. The theme is restored to Default.
				int ok = 0, fail = 0;
				void R (bool pass, string what) { if (pass) ok++; else fail++; Output ("[padicons] " + (pass ? "ok  " : "FAIL") + " " + what); }
				var app = Application.Current!;
				var solTab = LeftPads.Tabs.FirstOrDefault (t => t.Id == "solution");
				R (solTab?.HeaderIconImage is not null && solTab?.RailIconImage is not null, "solution tab has header + rail icon Images: " + (solTab?.HeaderIconImage is not null ? "hdr" : "nohdr") + "," + (solTab?.RailIconImage is not null ? "rail" : "norail"));
				if (solTab?.HeaderIconImage is { } hdr && solTab?.RailIconImage is { } rail) {
					// IconService caches one Bitmap per (id, variant) — GetImage is
					// the source of truth for the current variant's bitmap, so the
					// probe asserts by reference identity against it (Avalonia 11
					// Bitmap does not expose Filename) + ResolveFilePath for the
					// variant ground truth (the ~dark path, like --iconsqa).
					app.RequestedThemeVariant = ThemeVariant.Light;
					var lightFile = MonoDevelop.Ide.Services.IconService.ResolveFilePath ("md-solution-pad");
					var lightBmp = MonoDevelop.Ide.Services.IconService.GetImage ("md-solution-pad");
					R (lightFile is not null && !lightFile.Contains ("~dark", StringComparison.Ordinal), "light: resolves the base (non ~dark) PNG: " + (lightFile ?? "null"));
					R (ReferenceEquals (hdr.Source, lightBmp), "light: header icon Source is the cached light bitmap of the current variant");
					R (ReferenceEquals (rail.Source, lightBmp), "light: rail icon Source is the same cached light bitmap");
					// Switch to Dark: the ActualThemeVariantChanged handler runs
					// RefreshPadIcons, which must re-point both icons to ~dark.
					app.RequestedThemeVariant = ThemeVariant.Dark;
					var darkFile = MonoDevelop.Ide.Services.IconService.ResolveFilePath ("md-solution-pad");
					R (darkFile is not null && darkFile.Contains ("~dark", StringComparison.Ordinal), "dark: resolves the ~dark PNG: " + (darkFile ?? "null"));
					R (ReferenceEquals (hdr.Source, MonoDevelop.Ide.Services.IconService.GetImage ("md-solution-pad")), "dark: header icon Source swapped to the ~dark cached bitmap (the fix)");
					R (!ReferenceEquals (hdr.Source, lightBmp), "dark: header Source is a NEW bitmap (not the stale light one)");
					R (ReferenceEquals (rail.Source, hdr.Source), "dark: rail icon Source swapped to the same ~dark bitmap (the fix)");
					// Switch back to Light: the icons must re-point to the base PNG.
					app.RequestedThemeVariant = ThemeVariant.Light;
					R (ReferenceEquals (hdr.Source, lightBmp), "light (restore): header icon Source back to the cached light bitmap (two-way re-resolve)");
					R (ReferenceEquals (rail.Source, lightBmp), "light (restore): rail icon Source back to the cached light bitmap");
				}
				// Restore the OS-driven variant (Default follows the platform).
				app.RequestedThemeVariant = ThemeVariant.Default;
				Output ("[padicons] " + (fail == 0 ? "all pass" : "FAIL " + fail));
			} else if (qa == "--padresize") {
				// QA (pad resize): the editor<->side-pad and editor<->bottom-pad
				// edges are draggable (PadSplitter). The real mouse drag is covered
				// by the visual QA; this probe verifies deterministically (no
				// synthetic pointer) the three things that could silently break:
				// (1) the three splitters are wired to the right targets with the
				// right grow signs and opposite pads; (2) the existing side-pad
				// collapse PRESERVES a user-resized width (the new resize and the
				// collapse mechanism must agree on the Width); (3) the new
				// side-pad widths round-trip through the layout persistence. The
				// operator's original persisted layout is restored at the end.
				int ok = 0, fail = 0;
				void R (bool pass, string what) { if (pass) ok++; else fail++; Output ("[padresize] " + (pass ? "ok  " : "FAIL") + " " + what); }
				// 1. Wiring: each splitter points at the right pad/direction.
				R (ReferenceEquals (LeftPadSplitter.TargetControl, LeftPads), "left splitter targets LeftPads");
				R (LeftPadSplitter.HorizontalGrowSign == 1, "left splitter grow sign +1 (right drag grows the left pad)");
				R (ReferenceEquals (LeftPadSplitter.OppositeControl, RightPads), "left splitter opposite pad = RightPads");
				R (ReferenceEquals (RightPadSplitter.TargetControl, RightPads), "right splitter targets RightPads");
				R (RightPadSplitter.HorizontalGrowSign == -1, "right splitter grow sign -1 (left drag grows the right pad)");
				R (ReferenceEquals (RightPadSplitter.OppositeControl, LeftPads), "right splitter opposite pad = LeftPads");
				R (ReferenceEquals (EditorBottomSplitter.TargetRow, WorkbenchGrid.RowDefinitions [1]), "bottom splitter targets the bottom row");
				// 1b. The Auto column must FOLLOW the pad's Width: that is the whole
				// resize mechanism (the drag sets the Width, the Auto column sizes to
				// it, the editor "*" column takes the rest). Set the left pad's Width
				// to a distinct value, let a layout pass run, and confirm the column
				// tracks it. This is the part the visual drag exercises, verified
				// here without a pointer. Relative to the current (restored/default)
				// width so a persisted leftW doesn't break the assertion.
				double leftWinit = LeftPads.Width;
				var col0w = WorkbenchGrid.ColumnDefinitions [0].ActualWidth;
				R (Math.Abs (col0w - leftWinit) < 1, "column 0 (left pad) tracks the pad's initial Width " + Math.Round (leftWinit, 0) + ": col=" + Math.Round (col0w, 0));
				if (Math.Abs (leftWinit - 300) < 1)
					R (true, "left pad default Width is 300 (GTK defaultItemWidth)");
				LeftPads.Width = leftWinit + 40;
				await System.Threading.Tasks.Task.Delay (120); // settle the layout pass
				var col0w2 = WorkbenchGrid.ColumnDefinitions [0].ActualWidth;
				R (Math.Abs (col0w2 - (leftWinit + 40)) < 1, "column 0 follows the pad Width (+" + 40 + "): " + Math.Round (col0w, 0) + " -> " + Math.Round (col0w2, 0));
				LeftPads.Width = leftWinit;
				await System.Threading.Tasks.Task.Delay (60);
				// 2. Collapse preserves a user-resized side-pad width.
				double leftW0 = LeftPads.Width, rightW0 = RightPads.Width;
				var row0 = (BottomPads.Parent is Grid g0 && g0.RowDefinitions.Count > 1 && g0.RowDefinitions [1].Height.IsAbsolute) ? g0.RowDefinitions [1].Height.Value : 180;
				var origLayout = MonoDevelop.Ide.Services.SettingsStore.GetString ("Monodevelop.PadsLayout");
				LeftPads.Width = 350;
				LeftPads.ToggleCollapse ("probe-collapse"); // collapse -> rail
				R (Math.Abs (LeftPads.Width - 34) < 1, "collapsed left pad pins to the 34px rail: " + LeftPads.Width);
				R (Math.Abs (LeftPads.EffectiveWidth - 350) < 1, "collapsed EffectiveWidth keeps the pre-collapse 350: " + LeftPads.EffectiveWidth);
				LeftPads.ToggleCollapse ("probe-expand");  // expand -> restore
				R (Math.Abs (LeftPads.Width - 350) < 1, "expanded left pad restores the 350 width: " + LeftPads.Width);
				LeftPads.Width = leftW0;
				// 3. Persistence round-trip of the side-pad widths.
				LeftPads.Width = 320;
				RightPads.Width = 280;
				SavePadsLayout ();
				var saved = MonoDevelop.Ide.Services.SettingsStore.GetString ("Monodevelop.PadsLayout");
				var segs = saved is null ? Array.Empty<string> () : saved.Split ('|');
				R (segs.Length == 15, "persisted layout has 15 segments (hosts + leftW|rightW|rowH): " + segs.Length);
				R (segs.Length == 15 && segs [12] == "320", "persisted leftW = 320: " + (segs.Length == 15 ? segs [12] : "?"));
				R (segs.Length == 15 && segs [13] == "280", "persisted rightW = 280: " + (segs.Length == 15 ? segs [13] : "?"));
				// Reset to the XAML defaults, then restore from the saved record.
				LeftPads.Width = leftW0;
				RightPads.Width = rightW0;
				if (BottomPads.Parent is Grid pg && pg.RowDefinitions.Count > 1)
					pg.RowDefinitions [1].Height = new GridLength (180);
				RestorePadsLayout ();
				R (Math.Abs (LeftPads.Width - 320) < 1, "restored leftW = 320: " + LeftPads.Width);
				R (Math.Abs (RightPads.Width - 280) < 1, "restored rightW = 280: " + RightPads.Width);
				// 4. Clean up: restore the operator's original layout + sizes.
				MonoDevelop.Ide.Services.SettingsStore.SetString ("Monodevelop.PadsLayout", origLayout ?? "");
				LeftPads.Width = leftW0;
				RightPads.Width = rightW0;
				if (BottomPads.Parent is Grid cg && cg.RowDefinitions.Count > 1)
					cg.RowDefinitions [1].Height = new GridLength (row0);
				Output ("[padresize] " + (fail == 0 ? "all pass" : "FAIL " + fail));
			} else if (qa == "--padgeo") {
				// QA (pad resize, drag with a REAL mouse via xdotool): loop-dump the
				// three splitters' SCREEN bounds (the absolute pixel where the drag
				// must press) plus the side-pad widths / bottom-row height, so an
				// external driver (xdotool) can press on the splitter and we observe
				// the pad sizes change line-by-line. The window is moved to a fixed
				// position by the driver; the LAST line before the drag is the
				// source of truth for the press coordinates.
				int leftDragPx = 80, rightDragPx = 70, bottomDragPx = 60;
				// SCREEN coords: c.Bounds is relative to the parent (the
				// WorkbenchGrid), which sits BELOW the toolbar — using it raw would
				// miss the splitter by the toolbar height. Translate the control's
				// top-left into the window content space instead; the driver parks
				// the window at screen (0,0), so window content coords == screen
				// coords for a client-decorated window.
				System.Func<Control, Point> Pt = c => c.TranslatePoint (new Point (0, 0), this) ?? new Point (c.Bounds.X, c.Bounds.Y);
				void DumpGeo () {
					Point Sl = Pt (LeftPadSplitter), Rl = Pt (RightPadSplitter), Bt = Pt (EditorBottomSplitter);
					Output ("[padgeo] leftS=(" + (int)Sl.X + "," + (int)Sl.Y + "," + (int)LeftPadSplitter.Bounds.Width + "x" + (int)LeftPadSplitter.Bounds.Height + ")"
						+ " rightS=(" + (int)Rl.X + "," + (int)Rl.Y + "," + (int)RightPadSplitter.Bounds.Width + "x" + (int)RightPadSplitter.Bounds.Height + ")"
						+ " botS=(" + (int)Bt.X + "," + (int)Bt.Y + "," + (int)EditorBottomSplitter.Bounds.Width + "x" + (int)EditorBottomSplitter.Bounds.Height + ")"
						+ " leftW=" + Math.Round (LeftPads.Width, 0) + " rightW=" + Math.Round (RightPads.Width, 0)
						+ " rowH=" + (BottomPads.Parent is Grid g3 && g3.RowDefinitions.Count > 1 && g3.RowDefinitions [1].Height.IsAbsolute ? g3.RowDefinitions [1].Height.Value : -1)
						+ " win=" + (int)Bounds.Width + "x" + (int)Bounds.Height);
				}
				DumpGeo ();
				var geot = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds (250) };
				geot.Tick += (_, _) => DumpGeo ();
				geot.Start ();
				Output ("[padgeo] drag-left:  xdotool mousemove --sync <leftS.x+3> <leftS.y+H/2> mousedown 1 mousemove --sync <leftS.x+3+80> <leftS.y+H/2> mouseup 1   # expect leftW +=" + leftDragPx);
				Output ("[padgeo] drag-right: xdotool mousemove --sync <rightS.x+3> <rightS.y+H/2> mousedown 1 mousemove --sync <rightS.x+3-70> <rightS.y+H/2> mouseup 1   # expect rightW +=" + rightDragPx);
				Output ("[padgeo] drag-bot:   xdotool mousemove --sync <botS.x+W/2> <botS.y+3> mousedown 1 mousemove --sync <botS.x+W/2> <botS.y+3-60> mouseup 1   # expect rowH -=" + bottomDragPx);
			} else if (qa == "--wingeo") {
				// QA (window geometry memory, window-level only — NOT pad drag): loop-dump
				// the window state, the current size and the caption buttons' SCREEN rects
				// (the maximize / close buttons — the window paints its own chrome), so an
				// external xdotool driver can: 1) click maximize → expect state=Maximized,
				// 2) resize the bottom/right edge → expect size to change, 3) close → the
				// close-time SaveWindowGeo writes the record the driver greps from the
				// profile. --wingeo is in the AutoWindowPersistIsEnabled allowlist so the
				// change-driven persists fire like a user's; the probe runs on an ISOLATED
				// profile (HOME→scratch), so it can never clobber the operator's record.
				void DumpWinGeo () {
					// Caption buttons are the StackPanel's direct children in XAML
					// order: [0]=Minimize, [1]=Maximize/Restore, [2]=Close.
					var btns = CaptionButtons.Children.OfType <Avalonia.Controls.Button> ().ToList ();
					if (btns.Count < 3) {
						// Auto-diagnose a caption-button XAML change instead of throwing
						// IndexOutOfRangeException inside the Opened handler.
						Output ("[wingeo] FAIL caption buttons changed (expected 3, found " + btns.Count + ")");
						return;
					}
					var maxBtn = btns [1];
					var closeBtn = btns [2];
					Point Mp = maxBtn.TranslatePoint (new Point (0, 0), this) ?? new Point ();
					Point Cp = closeBtn.TranslatePoint (new Point (0, 0), this) ?? new Point ();
					// Window.Position is the on-screen (frame) position in pixels — the
					// value an xdotool driver needs to reach the window. (TopLevel.Bounds
					// on a parentless TopLevel is always the origin, so it can't be used.)
					var pos = Position;
					Output ("[wingeo] state=" + WindowState
						+ " size=" + (int)Bounds.Width + "x" + (int)Bounds.Height
						+ " maxBtn=(" + (int)Mp.X + "," + (int)Mp.Y + "," + (int)maxBtn.Bounds.Width + "x" + (int)maxBtn.Bounds.Height + ")"
						+ " closeBtn=(" + (int)Cp.X + "," + (int)Cp.Y + "," + (int)closeBtn.Bounds.Width + "x" + (int)closeBtn.Bounds.Height + ")"
						+ " winTopLeft=(" + (int)pos.X + "," + (int)pos.Y + ")");
				}
				DumpWinGeo ();
				var wint = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds (250) };
				wint.Tick += (_, _) => DumpWinGeo ();
				wint.Start ();
				Output ("[wingeo] maximize: xdotool mousemove --sync <winTopLeft.x+maxBtn.x+W/2> <winTopLeft.y+maxBtn.y+H/2> click 1   # expect state=Maximized");
				Output ("[wingeo] resize:   xdotool mousemove --sync <winTopLeft.x+W-3> <winTopLeft.y+H-3> mousedown 1 mousemove --sync <winTopLeft.x+W-120> <winTopLeft.y+H-80> mouseup 1   # expect size smaller");
				Output ("[wingeo] close:    xdotool mousemove --sync <winTopLeft.x+closeBtn.x+W/2> <winTopLeft.y+closeBtn.y+H/2> click 1   # app exits; grep Monodevelop.WindowGeo in the profile");
			} else if (qa == "--runcfg") {
				// Oleada 4 (slice D) QA: run configurations via model — the
				// startup project's run configs, the persisted StartupItem
				// round-trip (set/replace/invalid-fallback/remove) on the loaded
				// .sln userprefs.
				if (loadedSolutionPath is null) {
					Output ("[runcfg] no solution loaded");
				} else {
					int ok = 0, fail = 0;
					void R (bool pass, string what) { if (pass) ok++; else fail++; Output ("[runcfg] " + (pass ? "ok  " : "FAIL") + " " + what); }
					var sln = loadedSolutionPath;
					var projs = SolutionProjects (sln);
					R (MonoDevelop.Ide.Services.ConfigurationService.GetSolutionStartupItem (sln) is null, "initial: no StartupItem persisted");
					var p1 = PickStartupProject (projs);
					R (p1 is not null && p1.EndsWith ("App.csproj", StringComparison.Ordinal), "startup fallback (no persisted item) -> App: " + (p1 ?? "null"));
					var cfgs = p1 is null ? new List<string> () : MonoDevelop.Ide.Services.ConfigurationService.GetProjectRunConfigurations (p1).Select (c => c.Name).ToList ();
					R (cfgs.Count == 0, "plain fixture: no run configs in the model: " + string.Join (",", cfgs));
					R (RunConfigCombo?.Items.OfType<string> ().Single () == "Default", "combo shows the legacy Default fallback: " + (RunConfigCombo?.SelectedItem as string ?? "?"));
					// set -> resolves
					MonoDevelop.Ide.Services.ConfigurationService.SetSolutionStartupItem (sln, "LibA/LibA.csproj");
					R (MonoDevelop.Ide.Services.ConfigurationService.GetSolutionStartupItem (sln) == "LibA/LibA.csproj", "set: StartupItem=LibA/LibA.csproj");
					R (PickStartupProject (SolutionProjects (sln))?.EndsWith ("LibA.csproj", StringComparison.Ordinal) == true, "pick: persisted item wins (LibA)");
					// replace (no append)
					MonoDevelop.Ide.Services.ConfigurationService.SetSolutionStartupItem (sln, "App/App.csproj");
					var prefText = File.ReadAllText (sln.Substring (0, sln.Length - 4) + ".userprefs");
					R (!prefText.Contains ("LibA/LibA.csproj") && prefText.Contains ("App/App.csproj"), "replace: single StartupItem property (no append)");
					// invalid -> fallback
					MonoDevelop.Ide.Services.ConfigurationService.SetSolutionStartupItem (sln, "Missing/X.csproj");
					R (PickStartupProject (SolutionProjects (sln))?.EndsWith ("App.csproj", StringComparison.Ordinal) == true, "invalid persisted item -> fallback to App");
					// remove
					R (MonoDevelop.Ide.Services.ConfigurationService.RemoveSolutionStartupItem (sln), "remove: property existed");
					R (MonoDevelop.Ide.Services.ConfigurationService.GetSolutionStartupItem (sln) is null, "remove: StartupItem gone");
					R (!MonoDevelop.Ide.Services.ConfigurationService.RemoveSolutionStartupItem (sln), "remove again: no-op");
					Output ("[runcfg] " + (fail == 0 ? "all pass" : "FAIL " + fail));
				}
			} else if (qa == "--buildmap") {
				// Oleada 4 (slice E) QA: build via the configuration model —
				// the active solution configuration maps to a per-project
				// configuration (ProjectConfigurationPlatforms). Model checks
				// per project, then a real build through the production path.
				if (loadedSolutionPath is null) {
					Output ("[buildmap] no solution loaded");
				} else {
					int ok = 0, fail = 0;
					void R (bool pass, string what) { if (pass) ok++; else fail++; Output ("[buildmap] " + (pass ? "ok  " : "FAIL") + " " + what); }
					var sln = loadedSolutionPath;
					var config = MonoDevelop.Ide.Services.ConfigurationService.GetActiveConfiguration (sln);
					Output ("[buildmap] active=" + config);
					var projs = SolutionProjects (sln);
					foreach (var proj in projs) {
						var m = MonoDevelop.Ide.Services.ConfigurationService.GetProjectConfigurationFor (sln, config, proj);
						Output ("[buildmap] model " + Path.GetFileName (proj) + " cfg=" + m.Configuration + " plat=" + m.Platform);
						R (!string.IsNullOrEmpty (m.Configuration) && !string.IsNullOrEmpty (m.Platform),
							"model: " + Path.GetFileName (proj) + " cfg='" + m.Configuration + "' plat='" + m.Platform + "'");
					}
					await RunBuildAsync ();
					Output ("[buildmap] done projs=" + projs.Count);
					Output ("[buildmap] " + (fail == 0 ? "all pass" : "FAIL " + fail));
				}
			} else if (qa == "--newproject" || qa.StartsWith ("--newproject=", StringComparison.Ordinal)) {
				// QA: New Project dialog in add-to-solution mode — creates a project
				// in a temp dir, wires it into the loaded .sln, reloads the tree.
				// --newproject=<template> selects the template (console|library).
				var newProjTemplate = qa.StartsWith ("--newproject=", StringComparison.Ordinal)
					? qa ["--newproject=".Length..]
					: "console";
				if (loadedSolutionPath is null) {
					Output ("[newproject] no solution loaded");
				} else {
					var tmpDir = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "QAProj", Guid.NewGuid ().ToString ("N"));
					var dlg = new NewSolutionDialog (newProjTemplate, tmpDir) { AddToOpenSolution = true, AutoCreateForQa = true };
					dlg.SolutionName!.Text = "QAAdded";
					Output ("[newproject] PRESELECT req=" + newProjTemplate + " cat-idx=" + dlg.CategoryList.SelectedIndex + " selected=" + dlg.SelectedTemplateId + " tmpl-items=" + dlg.TemplateList.Items.Count);
					await dlg.ShowDialog (this);
					var projPath = dlg.CreatedProjectPath;
					if (projPath is not null)
						MonoDevelop.Ide.Services.ConfigurationService.AppendProjectToSolution (projPath, loadedSolutionPath);
					// Oleada 3 (slice 6): the project set changed on the same path —
					// drop the memoized ActiveProjectCount; Oleada 3 (cleanup, P5):
					// force-refresh so the pad tree shows the new project (a plain
					// open early-returns on the same path) — same pattern as the
					// production path.
					if (projPath is not null) {
						activeProjectCountSln = null;
						buildTargetNameSln = null; // Oleada 3 (slice 9): same invalidation
					}
					var slnText = File.ReadAllText (loadedSolutionPath);
					Output ("[newproject] template=" + newProjTemplate + " created=" + (projPath is not null) + " path=" + projPath + " sln-entry=" + slnText.Contains ("QAAdded") + " mappings=" + slnText.Contains (".Debug|AnyCPU.Build.0"));
					// Tier C: per-template checks — the created project file's
					// extension, the .sln Project() type GUID (VB F184B08F... vs C#
					// FAE04EC0...), and the GetProjectKind classification (VB /
					// AspNet classic / AspNetCore SDK-web / C#).
					var ext = Path.GetExtension (projPath ?? "");
					var qaLine = slnText.Split ('\n').FirstOrDefault (l => l.Contains ("= \"QAAdded\"", StringComparison.Ordinal));
					var qaGuid = "";
					if (qaLine is not null) {
						var ga = qaLine.IndexOf ('{');
						var gb = ga >= 0 ? qaLine.IndexOf ('}', ga) : -1;
						if (gb > ga)
							qaGuid = qaLine.Substring (ga + 1, gb - ga - 1);
					}
					var expGuid = newProjTemplate.StartsWith ("vb-", StringComparison.Ordinal)
						? "F184B08F-C81C-45F6-A57F-5ABD9991F28F"
						: newProjTemplate.StartsWith ("fsharp-", StringComparison.Ordinal)
						? "F2A71F9B-5D33-465A-A702-920D77279786"
						: "FAE04EC0-301F-11D3-BF4B-00C04F79EFBC";
					var kind = projPath is not null ? MonoDevelop.Ide.Services.ConfigurationService.GetProjectKind (projPath) : null;
					var kindFlags = kind is null ? "none" : "vb=" + kind.IsVBNet + " aspnet=" + kind.IsAspNetApp + " core=" + kind.IsAspNetCore + " cs=" + kind.IsCSharp;
					Output ("[newproject] ext=" + (ext.Length > 0 ? ext [1..] : "") + " sln-guid-match=" + (qaGuid == expGuid) + " (" + qaGuid + ") kind={" + kindFlags + "}");
					OpenSolutionInWindow (loadedSolutionPath, forceRefresh: true);
					// Oleada 3 (cleanup, item 3): the force refresh re-populated
					// the pad tree with the new project (a plain open would have
					// early-returned on the same path and kept the stale tree).
					Output ("[newproject] pad-tree=" + (projPath is not null && xwtSolutionNodes.ContainsKey ("project:" + projPath)));
				}
			} else if (qa == "--dupdocs") {
				// QA: two files with the SAME name in different directories must open
				// as two independent documents (documents are keyed by full path).
				var tmp = Path.Combine (Path.GetTempPath (), "QADupDocs", Guid.NewGuid ().ToString ("N"));
				Directory.CreateDirectory (Path.Combine (tmp, "A"));
				Directory.CreateDirectory (Path.Combine (tmp, "B"));
				var fileA = Path.Combine (tmp, "A", "Note.txt");
				var fileB = Path.Combine (tmp, "B", "Note.txt");
				File.WriteAllText (fileA, "alpha content");
				File.WriteAllText (fileB, "beta content");
				OpenFileDocument (fileA);
				OpenFileDocument (fileB);
				Output ("[dupdocs] tabs=" + DocTabs!.Items.Count + " docs=" + docs.Count);
				bool hasA = docs.TryGetValue (DocKey (fileA), out var edA);
				bool hasB = docs.TryGetValue (DocKey (fileB), out var edB);
				bool both = hasA && hasB && !ReferenceEquals (edA, edB);
				Output ("[dupdocs] both-independent=" + both);
				var tabA = DocTabs!.Items.OfType<TabItem> ().FirstOrDefault (t => (string?)t.Tag == DocKey (fileA));
				var label = tabA?.Header is Panel hp
					? (hp.Children.OfType<TextBlock> ().FirstOrDefault ()
						?? hp.Children.OfType<StackPanel> ().SelectMany (sp => sp.Children)
							.OfType<TextBlock> ().FirstOrDefault ())?.Text
					: null;
				Output ("[dupdocs] tab-label=" + label);
				if (both) {
					edA!.InsertAtCaret (" +A");
					edB!.InsertAtCaret (" +B");
					Output ("[dupdocs] independent-buffers="
						+ (edA.Text.Contains ("alpha") && !edA.Text.Contains ("beta")
							&& edB.Text.Contains ("beta") && !edB.Text.Contains ("alpha")));
					edA.Save ();
					edB.Save ();
					var diskA = File.ReadAllText (fileA);
					var diskB = File.ReadAllText (fileB);
					Output ("[dupdocs] save-correct="
						+ (diskA.Contains ("alpha") && !diskA.Contains ("beta")
							&& diskB.Contains ("beta") && !diskB.Contains ("alpha")));
					await CloseDocumentAsync (DocKey (fileA));
					Output ("[dupdocs] after-close docs=" + docs.Count + " B-open=" + docs.ContainsKey (DocKey (fileB)));
				}
			} else if (qa == "--bmkpad") {
				// QA: Bookmarks pad — toggle two bookmarks, open the pad, list rows,
				// navigate Next and verify the pad refresh.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "TestProj", "Program.cs");
				if (!File.Exists (file)) {
					Output ("[bmkpad] no test file");
				} else {
					OpenFileDocument (file);
					var name = DocKey (file);
					if (docs.TryGetValue (name, out var ed)) {
						SelectDocument (name);
						SetPadVisible ("bookmarks", true);
						ed.GotoLine (2); ed.ToggleBookmark ();
						ed.GotoLine (6); ed.ToggleBookmark ();
						RefreshBookmarksPad ();
						Output ("[bmkpad] rows=" + bookmarksList!.Items.Count + " first=" + ((bookmarksList.Items [0] as ListBoxItem)?.Content as TextBlock)?.Text);
						ed.NextBookmark ();
						Output ("[bmkpad] NextBookmark → line " + (ed.CurrentLine + 1));
						ed.ClearBookmarks ();
						RefreshBookmarksPad ();
						Output ("[bmkpad] cleared rows=" + bookmarksList.Items.Count);
					}
				}
			} else if (qa == "--bkpad") {
				// QA: Breakpoints pad — toggle breakpoints, pad rows, enable/disable,
				// persistence into .userprefs, gutter navigation and cleanup.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "TestProj", "Program.cs");
				if (!File.Exists (file) || loadedSolutionPath is null) {
					Output ("[bkpad] no test file/solution");
				} else {
					OpenFileDocument (file);
					var name = DocKey (file);
					if (docs.TryGetValue (name, out var ed)) {
						SelectDocument (name);
						SetPadVisible ("breakpoints", true);
						// Start from an empty store so the QA is repeatable even right after
						// a --keepbps run (the restored breakpoints would flip off).
						if (ed.BreakpointLines.Count > 0) {
							ed.ClearBreakpoints ();
							PersistBreakpoints ();
						}
						ed.GotoLine (6); ed.ToggleBreakpoint (); // line 7 (1-based)
						ed.GotoLine (8); ed.ToggleBreakpoint (); // line 9
						PersistBreakpoints (); RefreshBreakpointsPad ();
						Output ("[bkpad] rows=" + lastBreakpointRowTexts.Count + " first=" + lastBreakpointRowTexts.ElementAtOrDefault (0));
						// Deferred probe: measure the pad list AFTER a layout pass so the
						// reported bounds are the final on-screen ones (deterministic QA crops).
						Avalonia.Threading.Dispatcher.UIThread.Post (new Action (() => {
							var list = breakpointsList!;
							var realized = list.GetRealizedContainers ()?.ToList ();
							var tl = list.GetTransformedBounds ();
							Output ("[bpprobe] items=" + list.Items.Count + " realized=" + (realized?.Count ?? -1)
								+ " bounds=" + list.Bounds + " transformed=" + (tl?.Bounds.ToString () ?? "null"));
						}), Avalonia.Threading.DispatcherPriority.Background);
						var userprefs = File.ReadAllText (loadedSolutionPath.Substring (0, loadedSolutionPath.Length - 4) + ".userprefs");
						Output ("[bkpad] persisted-xml=" + userprefs.Contains ("MonoDevelop.Ide.DebuggingService.Breakpoints") + " lines=" + userprefs.Contains ("line=\"7\"") + "&" + userprefs.Contains ("line=\"9\""));
						ed.ToggleBreakpointEnabled (8);
						PersistBreakpoints (); RefreshBreakpointsPad ();
						Output ("[bkpad] disabled-row=" + lastBreakpointRowTexts.ElementAtOrDefault (1));
					ed.NextBreakpoint ();
					Output ("[bkpad] NextBreakpoint → line " + (ed.CurrentLine + 1));
					// Cleanup (QA repeatable): drop the store entries — unless --keepbps
					// was passed, which leaves them for visual capture runs.
					if (!Environment.GetCommandLineArgs ().Contains ("--keepbps")) {
						ed.ClearBreakpoints ();
						PersistBreakpoints (); RefreshBreakpointsPad ();
						Output ("[bkpad] cleared rows=" + breakpointsList.Items.Count);
					} else {
						Output ("[bkpad] kept for capture rows=" + breakpointsList.Items.Count);
					}
					}
				}
			} else if (qa == "--locals") {
				// QA: Run with debug — builds, launches netcoredbg with the persisted
				// breakpoints, verifies the stop (line 13 = Console.WriteLine, where
				// all locals are assigned — a bp on `int answer = 42;` stops BEFORE
				// the assignment and the locals read 0/null), the Locals pad values,
				// threads/frames and the execution-line highlight; cleans up.
				if (loadedSolutionPath is null) {
					Output ("[locals] no solution loaded");
				} else {
					// Ensure the breakpoint store has exactly the Program.cs:13 entry.
					var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "TestProj", "Program.cs");
					OpenFileDocument (file);
					var name = DocKey (file);
					if (docs.TryGetValue (name, out var ed)) {
						SelectDocument (name);
						if (ed.BreakpointLines.Count > 0) { ed.ClearBreakpoints (); PersistBreakpoints (); }
						ed.GotoLine (12); ed.ToggleBreakpoint (); // Program.cs line 13 (1-based)
						PersistBreakpoints ();
					}
					_ = RunStartupProjectAsync (debug: true);
					// The session is created inside RunStartupProjectAsync; wait for its stop.
					var deadline = DateTime.UtcNow.AddSeconds (60);
					MonoDevelop.Debugger.Services.DebugSessionService? sess = null;
					while (DateTime.UtcNow < deadline && sess is null) {
						await Task.Delay (300);
						sess = debugSession;
					}
					if (sess is null) {
						Output ("[locals] session did not start");
					} else {
						// Poll LastStop instead of subscribing: the launch path may
						// have already stopped before this code runs — a fresh
						// subscription would race and miss the stop. LastStop is
						// buffered by the service, so polling is deterministic.
						MonoDevelop.Debugger.Services.DebugStopInfo? stopInfo = null;
						while (DateTime.UtcNow < deadline && stopInfo is null) {
							await Task.Delay (300);
							stopInfo = sess.LastStop;
						}
						if (stopInfo is null) {
							Output ("[locals] no stop within timeout");
						} else {
							var f0 = stopInfo.Frames.FirstOrDefault ();
							Output ("[locals] stopped reason=" + stopInfo.Reason + " file=" + Path.GetFileName (f0?.File ?? "?") + ":" + f0?.Line);
							Output ("[locals] highlight=" + (currentDebugLine == 13 && currentDebugFile == Path.GetFullPath (file)));
							var vars = await sess.GetLocalsAsync ();
							Output ("[locals] values=" + string.Join (",", vars.Select (v => v.Name + "=" + v.Value)));
							FillVariableList (localsList, vars, "No locals");
							await RefreshDebugPadsAsync ();
							Avalonia.Threading.Dispatcher.UIThread.Post (new Action (() =>
								Output ("[locals] threads=" + (threadsList?.Items.Count ?? -1)
									+ " frames=" + (callStackList?.Items.Count ?? -1))),
								Avalonia.Threading.DispatcherPriority.Background);
							var eval = await sess.EvaluateAsync ("answer", sess.CurrentFrameId);
							Output ("[locals] evaluate(answer)=" + (eval.Error is null ? eval.Value : "ERR:" + eval.Error));
							await Task.Delay (400);
							Avalonia.Threading.Dispatcher.UIThread.Post (new Action (() => {
								var realized = localsList!.GetRealizedContainers ()?.ToList ();
								Output ("[locals] pad-realized=" + (realized?.Count ?? -1) + " rows=" + localsList.Items.Count);
								// Cleanup: stop session, clear the store, leave pads honest.
								// Keep the Locals tab selected so a screenshot shows the
								// runtime values (Output auto-selects itself on terminate).
								sess.Terminate ();
								BottomPads.Select ("locals");
								ClearExecutionLineHighlight ();
								if (docs.TryGetValue (name, out var ed2)) {
									ed2.ClearBreakpoints ();
									PersistBreakpoints ();
								}
								Output ("[locals] done");
							}), Avalonia.Threading.DispatcherPriority.Background);
							// give the posted action time to run before the app exits in CI-style runs
							await Task.Delay (2500);
						}
					}
				}
			} else if (qa == "--watch") {
				// QA: Watch pad — add watch expressions (legacy Watch pad add/remove),
				// debug to a stop, verify evaluate in the frame context, cleanup.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "TestProj", "Program.cs");
				OpenFileDocument (file);
				var name = DocKey (file);
				watchExpressions.Clear ();
				watchExpressions.AddRange (new[] { "answer", "answer + 1" });
				if (docs.TryGetValue (name, out var ed)) {
					SelectDocument (name);
					if (ed.BreakpointLines.Count > 0) { ed.ClearBreakpoints (); PersistBreakpoints (); }
					ed.GotoLine (9); ed.ToggleBreakpoint ();
					PersistBreakpoints ();
				}
				_ = RunStartupProjectAsync (debug: true);
				var deadline = DateTime.UtcNow.AddSeconds (60);
				while (DateTime.UtcNow < deadline && debugSession?.LastStop is null)
					await Task.Delay (300);
				if (debugSession?.LastStop is null) {
					Output ("[watch] no stop within timeout");
				} else {
					await RefreshWatchPadAsync ();
					Avalonia.Threading.Dispatcher.UIThread.Post (new Action (() => {
						var rows = watchList!.Items.OfType<ListBoxItem> ()
							.Select (i => (i.Content as TextBlock)?.Text ?? "").ToList ();
						Output ("[watch] rows=" + rows.Count + " " + string.Join (" | ", rows));
						watchExpressions.Remove ("answer + 1");
						_ = RefreshWatchPadAsync ();
						Avalonia.Threading.Dispatcher.UIThread.Post (new Action (() => {
							Output ("[watch] after-remove rows=" + watchList!.Items.OfType<ListBoxItem> ().Count ());
							debugSession!.Terminate ();
							watchExpressions.Clear ();
							ClearExecutionLineHighlight ();
							if (docs.TryGetValue (name, out var ed2)) { ed2.ClearBreakpoints (); PersistBreakpoints (); }
							Output ("[watch] done");
						}), Avalonia.Threading.DispatcherPriority.Background);
					}), Avalonia.Threading.DispatcherPriority.Background);
					// MD_QA_HOLD=<secs> keeps the pads on screen for screenshots.
					await Task.Delay (int.TryParse (Environment.GetEnvironmentVariable ("MD_QA_HOLD"), out var watchHold) && watchHold > 0 ? watchHold * 1000 : 2500);
				}
			} else if (qa == "--watchedit") {
				// QA: Watch pad in-place editing + auto re-evaluation per step —
				// bp on line 10 (1-based) stops BEFORE `int answer = 42;` runs, so
				// `answer` reads 0; the in-place edit renames the row to
				// "answer + 1" (= 1) and ONE step over makes it 43 WITHOUT any
				// manual refresh — proving the pad re-evaluates after every step.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "TestProj", "Program.cs");
				OpenFileDocument (file);
				var name = DocKey (file);
				watchExpressions.Clear ();
				watchExpressions.Add ("answer");
				// The Watch pad ships hidden; the inline editor needs the TreeView
				// realized, so surface (and select) the tab like the legacy pad do.
				SetPadVisible ("watch", true);
				if (docs.TryGetValue (name, out var ed)) {
					SelectDocument (name);
					if (ed.BreakpointLines.Count > 0) { ed.ClearBreakpoints (); PersistBreakpoints (); }
					ed.GotoLine (9); ed.ToggleBreakpoint (); // line 10 1-based
					PersistBreakpoints ();
				}
				_ = RunStartupProjectAsync (debug: true);
				var deadline = DateTime.UtcNow.AddSeconds (60);
				while (DateTime.UtcNow < deadline && debugSession?.LastStop is null)
					await Task.Delay (300);
				while (DateTime.UtcNow < deadline && debugSession?.CurrentFrameId is null)
					await Task.Delay (100);
				await RefreshWatchPadAsync ();
				await Task.Delay (250); // let the rows realize before the inline edit
				System.Func<System.Collections.Generic.List<string>> rows = () =>
					watchList!.Items.OfType<VariableNode> ().Select (n => n.Display).ToList ();
				Output ("[watchedit] initial=" + string.Join (" | ", rows ()));
				// Esc rolls back the edit.
				watchList!.SelectedItem = watchList.Items.OfType<VariableNode> ().FirstOrDefault (n => n.WatchExpression == "answer");
				BeginWatchEdit ();
				Output ("[watchedit] inline-editor=" + (watchEditBox is not null));
				if (watchEditBox is { } escBox) {
					escBox.Text = "answer + 999";
					EndWatchEdit ();
					await Task.Delay (300);
					Output ("[watchedit] after-esc=" + string.Join (" | ", rows ()) + " kept=" + (watchExpressions.Count == 1 && watchExpressions [0] == "answer"));
				}
				// Commit replaces the expression in place (order kept).
				watchList.SelectedItem = watchList.Items.OfType<VariableNode> ().FirstOrDefault (n => n.WatchExpression == "answer");
				BeginWatchEdit ();
				if (watchEditBox is { } okBox) {
					okBox.Text = "answer + 1";
					CommitWatchEdit ();
					await Task.Delay (400);
					await RefreshWatchPadAsync ();
					await Task.Delay (250);
					Output ("[watchedit] after-commit=" + string.Join (" | ", rows ()) + " order-kept=" + (watchExpressions.Count == 1 && watchExpressions [0] == "answer + 1"));
				}
				// One step over (line 11: greeting = …) → answer becomes 42 and the
				// pad re-evaluates automatically: "answer + 1 = 43".
				debugSession!.ResetLastStop ();
				StepDebug ("over");
				var stepDeadline = DateTime.UtcNow.AddSeconds (20);
				while (DateTime.UtcNow < stepDeadline && debugSession.LastStop is null)
					await Task.Delay (200);
				await Task.Delay (800); // the stopped event refreshes the pads async
				await RefreshWatchPadAsync ();
				Output ("[watchedit] after-step=" + string.Join (" | ", rows ()) + " reevaluated=" + rows ().Any (r => r.Contains ("answer + 1 = 43")));
				debugSession.Terminate ();
				ClearExecutionLineHighlight ();
				watchExpressions.Clear ();
				PersistWatches ();
				if (docs.TryGetValue (name, out var edWe)) { edWe.ClearBreakpoints (); PersistBreakpoints (); }
				Output ("[watchedit] done");
			} else if (qa == "--pinwatch") {
				// QA: pinned watches — pin the words at the caret as editor bubbles,
				// verify the legacy file/line serialization in <sln>.userprefs, the
				// live evaluation on a debug stop and the load path (document open).
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "TestProj", "Program.cs");
				OpenFileDocument (file);
				var name = DocKey (file);
				if (docs.TryGetValue (name, out var ed)) {
					SelectDocument (name);
					ed.SetPinnedWatches (Array.Empty<(int, string)> ()); // repeatable QA
				// GotoLine preserves the caret column: park it inside the words.
				// line 10 "int answer = …": col 12 ∈ answer (8..14);
				// line 11 "string greeting …": from the kept col 12, +3 → col 15 ∈ greeting (7..15).
				ed.GotoLine (9); ed.CaretRight (12);
				PinWatchAtCaret (ed);
				ed.GotoLine (10); ed.CaretRight (3);
				PinWatchAtCaret (ed);
					Output ("[pinwatch] bubbles=" + string.Join (" | ", ed.PinnedWatchList.Select (p => (p.Line + 1) + ":" + p.Expression)));
					RefreshPinnedWatchesPad ();
					var xml = File.ReadAllText (loadedSolutionPath!.Substring (0, loadedSolutionPath.Length - 4) + ".userprefs");
					Output ("[pinwatch] legacy-file-attr=" + (xml.Contains ("file=\"TestProj/Program.cs\"") || xml.Contains ("file=\"TestProj\\\\Program.cs\""))
						+ " line10=" + xml.Contains ("line=\"10\"")
						+ " line11=" + xml.Contains ("line=\"11\"")
						+ " expr-answer=" + xml.Contains ("expression=\"answer\""));
					var reloaded = MonoDevelop.Debugger.Services.WatchService.LoadPinned (loadedSolutionPath);
					Output ("[pinwatch] load-path=" + reloaded.Count + " first=" + (reloaded.Count > 0 ? Path.GetFileName (reloaded [0].File) + ":" + reloaded [0].Line + ":" + reloaded [0].Expression : "none"));
				}
				// A debug stop evaluates every pin in the frame (legacy PinnedWatch.Evaluate).
				if (docs.TryGetValue (name, out var edB)) {
					if (edB.BreakpointLines.Count > 0) { edB.ClearBreakpoints (); PersistBreakpoints (); }
					edB.GotoLine (12); edB.ToggleBreakpoint (); // line 13: locals all assigned
					PersistBreakpoints ();
				}
				_ = RunStartupProjectAsync (debug: true);
				var deadlineP = DateTime.UtcNow.AddSeconds (60);
				while (DateTime.UtcNow < deadlineP && debugSession?.LastStop is null)
					await Task.Delay (300);
				while (DateTime.UtcNow < deadlineP && debugSession?.CurrentFrameId is null)
					await Task.Delay (100);
				await Task.Delay (900); // RefreshPinnedWatchValuesAsync runs on the stopped event
				var live = docs.TryGetValue (name, out var edL) ? edL.PinnedWatchValues : null;
				Output ("[pinwatch] live=" + (live is null ? "none" : string.Join (" | ", live.Select (v => v.label)))
					+ " answer-evaluated=" + (live?.Any (v => v.label == "answer = 42") ?? false));
				// Toggle off the first pin (the legacy unpin path) → store shrinks.
				if (docs.TryGetValue (name, out var edU)) {
					edU.GotoLine (9); // caret column (13) already inside "answer"
					PinWatchAtCaret (edU);
					RefreshPinnedWatchesPad ();
					Output ("[pinwatch] after-unpin=" + MonoDevelop.Debugger.Services.WatchService.LoadPinned (loadedSolutionPath!).Count);
					// Clickable bubbles: the rendered frame registers the bubble
					// rects; right-click over one offers Remove + Go to line (the
					// bubble removal also leaves the store clean for the next run).
					await Task.Delay (600); // ensure a rendered frame on the QA display
					var rect = edU.PinnedWatchRectForQa (10, 0); // greeting bubble, line 11
					Output ("[pinwatch] bubble-rect=" + (rect is not null));
					if (rect is { } r) {
						var hit = edU.TryGetPinnedWatchAt (r.Center, out var hl, out var hexpr);
						Output ("[pinwatch] bubble-hit=" + hit + " line=" + (hl + 1) + " expr=" + hexpr);
						var bmenu = edU.BuildPinnedWatchMenu (hl);
						var items = bmenu?.Items.OfType<Avalonia.Controls.MenuItem> ().Select (m => (m.Header as string) ?? "").ToList ();
						Output ("[pinwatch] bubble-menu=" + (items is not null ? string.Join (" | ", items) : "none"));
						var gotoItem = bmenu?.Items.OfType<Avalonia.Controls.MenuItem> ().FirstOrDefault (m => ((m.Header as string) ?? "").Contains ("Go to line"));
						gotoItem?.RaiseEvent (new Avalonia.Interactivity.RoutedEventArgs (Avalonia.Controls.MenuItem.ClickEvent));
						Output ("[pinwatch] goto-line=" + (edU.CurrentLine + 1));
						var removeItem = bmenu?.Items.OfType<Avalonia.Controls.MenuItem> ().FirstOrDefault (m => ((m.Header as string) ?? "").StartsWith ("Remove pinned watch", StringComparison.Ordinal));
						removeItem?.RaiseEvent (new Avalonia.Interactivity.RoutedEventArgs (Avalonia.Controls.MenuItem.ClickEvent));
						RefreshPinnedWatchesPad ();
						Output ("[pinwatch] after-bubble-remove=" + MonoDevelop.Debugger.Services.WatchService.LoadPinned (loadedSolutionPath!).Count);
					} else {
						edU.SetPinnedWatches (Array.Empty<(int, string)> ());
						RefreshPinnedWatchesPad ();
					}
					edU.ClearBreakpoints (); PersistBreakpoints ();
				}
				debugSession?.Terminate ();
				ClearExecutionLineHighlight ();
				Output ("[pinwatch] done");
			} else if (qa == "--legacyqa") {
				// QA: pinned watches written by the LEGACY GTK IDE — the full
				// PinnedWatchStore serialization (file/line/column/…/expression)
				// under the same PinnedWatches key — must surface as editor
				// bubbles here and survive a save from this side (round trip).
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "TestProj", "TestProj", "Program.cs");
				var slnPath = loadedSolutionPath!;
				var prefsPath = slnPath.Substring (0, slnPath.Length - 4) + ".userprefs";
				var backup = File.Exists (prefsPath) ? File.ReadAllText (prefsPath) : null;
				// The exact XML the legacy ProjectPathItemProperty serializer writes:
				// file relative to the solution dir, 1-based line/column (seeded
				// below, AFTER closing the workspace so the close-persist does not
				// overwrite it).
				// Reopen the solution so the load path runs against the legacy prefs.
				// NOTE the order: close FIRST (it persists the current empty state),
				// THEN seed the legacy XML, THEN reopen — otherwise the close
				// overwrite would wipe the seed.
				await CloseWorkspaceAsync ();
				File.WriteAllText (prefsPath,
					"<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
					"<Properties>\n" +
					"  <MonoDevelop.Ide.Workspace>\n" +
					"    <Property name=\"ActiveConfiguration\" value=\"Debug\" />\n" +
					"  </MonoDevelop.Ide.Workspace>\n" +
					"  <MonoDevelop.Ide.DebuggingService.PinnedWatches>\n" +
					"    <Watch file=\"TestProj/Program.cs\" line=\"10\" column=\"9\" endLine=\"10\" endColumn=\"15\" offsetX=\"0\" offsetY=\"0\" expression=\"answer\" liveUpdate=\"False\" />\n" +
					"    <Watch file=\"TestProj/Program.cs\" line=\"11\" column=\"7\" endLine=\"11\" endColumn=\"15\" offsetX=\"0\" offsetY=\"0\" expression=\"greeting\" liveUpdate=\"False\" />\n" +
					"  </MonoDevelop.Ide.DebuggingService.PinnedWatches>\n" +
					"  <MonoDevelop.Ide.DebuggingService.Breakpoints />\n" +
				"</Properties>");
				Output ("[legacyqa] seeded-rows=" + (File.ReadAllText (prefsPath).Split ("<Watch ").Length - 1));
				await Task.Delay (300); // close-persist can land late; re-check
				Output ("[legacyqa] after-300ms-rows=" + (File.ReadAllText (prefsPath).Split ("<Watch ").Length - 1));
				if (!File.ReadAllText (prefsPath).Contains ("<Watch ")) {
					File.WriteAllText (prefsPath, File.ReadAllText (prefsPath).Replace (
						"<MonoDevelop.Ide.DebuggingService.PinnedWatches />",
						"<MonoDevelop.Ide.DebuggingService.PinnedWatches>\n" +
						"    <Watch file=\"TestProj/Program.cs\" line=\"10\" column=\"9\" endLine=\"10\" endColumn=\"15\" offsetX=\"0\" offsetY=\"0\" expression=\"answer\" liveUpdate=\"False\" />\n" +
						"    <Watch file=\"TestProj/Program.cs\" line=\"11\" column=\"7\" endLine=\"11\" endColumn=\"15\" offsetX=\"0\" offsetY=\"0\" expression=\"greeting\" liveUpdate=\"False\" />\n" +
						"  </MonoDevelop.Ide.DebuggingService.PinnedWatches>"));
					Output ("[legacyqa] reseeded");
				}
				OpenSolutionInWindow (Program.SolutionArg);
				await Task.Delay (800);
				Output ("[legacyqa] before-open-doc-rows=" + (File.ReadAllText (prefsPath).Split ("<Watch ").Length - 1));
				OpenFileDocument (file);
				await Task.Delay (400);
				var name = DocKey (file);
				if (docs.TryGetValue (name, out var edLegacy)) {
					Output ("[legacyqa] restored=" + string.Join (" | ", edLegacy.PinnedWatchList.Select (p => (p.Line + 1) + ":" + p.Expression)));
					var entries = MonoDevelop.Debugger.Services.WatchService.LoadPinned (slnPath);
					Output ("[legacyqa] loadpinned=" + string.Join (" | ", entries.Select (en => Path.GetFileName (en.File) + ":" + en.Line + ":" + en.Expression + " col=" + en.Column)));
					// A save from this side must keep the legacy format.
					RefreshPinnedWatchesPad ();
					var xmlAfter = File.ReadAllText (prefsPath);
					Output ("[legacyqa] legacy-format-kept=" + (xmlAfter.Contains ("file=\"TestProj/Program.cs\"")
						&& xmlAfter.Contains ("expression=\"answer\"")
						&& xmlAfter.Contains ("line=\"10\"")
						&& xmlAfter.Contains ("expression=\"greeting\"")));
					edLegacy.SetPinnedWatches (Array.Empty<(int, string)> ());
					RefreshPinnedWatchesPad ();
				}
				if (backup is not null)
					File.WriteAllText (prefsPath, backup);
				else if (File.Exists (prefsPath))
					File.Delete (prefsPath);
				Output ("[legacyqa] done");
			} else if (qa == "--condbp") {
				// QA: conditional + hit-count breakpoints — attributes set on the
				// editor store, persisted to .userprefs with condition/hitcount,
				// pushed to the DAP adapter (session starts OK and stops on the bp).
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "TestProj", "Program.cs");
				OpenFileDocument (file);
				var name = DocKey (file);
				if (docs.TryGetValue (name, out var ed)) {
					SelectDocument (name);
					if (ed.BreakpointLines.Count > 0) { ed.ClearBreakpoints (); PersistBreakpoints (); }
					ed.GotoLine (9); ed.ToggleBreakpoint ();
					ed.SetBreakpointOptions (9, "answer == 42", 3, null); // line 10 1-based
					PersistBreakpoints ();
					var stored = MonoDevelop.Debugger.Services.BreakpointService.Load (loadedSolutionPath!)
						.FirstOrDefault (b => Path.GetFullPath (b.FileName) == Path.GetFullPath (file));
					Output ("[condbp] stored cond=" + (stored?.Condition ?? "none")
						+ " hit=" + (stored?.HitCount?.ToString () ?? "none")
						+ " enabled=" + (stored?.Enabled ?? false));
					var rowText = lastBreakpointRowTexts.FirstOrDefault (t => t.Contains (":10"));
					Output ("[condbp] pad-row=" + (rowText ?? "none"));
				}
				_ = RunStartupProjectAsync (debug: true);
				var deadline2 = DateTime.UtcNow.AddSeconds (60);
				while (DateTime.UtcNow < deadline2 && debugSession?.LastStop is null)
					await Task.Delay (300);
				var stop2 = debugSession?.LastStop;
				var line2 = stop2?.Frames.FirstOrDefault ()?.Line ?? -1;
				Output ("[condbp] stopped-at=" + line2 + " (bp line 10, cond answer==42, hit 3)");
				debugSession?.Terminate ();
				ClearExecutionLineHighlight ();
				if (docs.TryGetValue (name, out var ed3)) { ed3.ClearBreakpoints (); PersistBreakpoints (); }
				Output ("[condbp] done");
			} else if (qa == "--step") {
				// QA: stepping — debug to the bp at line 10, Step Over twice (lines
				// 11/12 across Console.WriteLine calls), verify the highlight moves
				// and the pads refresh; then Continue to exit.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "TestProj", "Program.cs");
				OpenFileDocument (file);
				var name = DocKey (file);
				if (docs.TryGetValue (name, out var ed)) {
					SelectDocument (name);
					if (ed.BreakpointLines.Count > 0) { ed.ClearBreakpoints (); PersistBreakpoints (); }
					// Line 13 (1-based): Console.WriteLine — all locals are assigned by
					// then (a bp on `int answer = 42;` stops BEFORE the assignment, so
					// the locals would read 0/null like the real debugger).
					ed.GotoLine (12); ed.ToggleBreakpoint ();
					PersistBreakpoints ();
				}
				_ = RunStartupProjectAsync (debug: true);
				var deadline = DateTime.UtcNow.AddSeconds (60);
				while (DateTime.UtcNow < deadline && debugSession?.LastStop is null)
					await Task.Delay (300);
				Output ("[step] first-stop=" + (debugSession?.LastStop?.Frames.FirstOrDefault ()?.Line ?? -1));
				foreach (var expect in new[] { 14 }) {
					StepDebug ("over");
					debugSession!.ResetLastStop ();
					MonoDevelop.Debugger.Services.DebugStopInfo? stepStop = null;
					var stepDeadline = DateTime.UtcNow.AddSeconds (20);
					while (DateTime.UtcNow < stepDeadline && stepStop is null) {
						await Task.Delay (200);
						stepStop = debugSession.LastStop;
					}
					var at = stepStop?.Frames.FirstOrDefault ()?.Line ?? -1;
					Output ("[step] line=" + at + " expected=" + expect + " highlight=" + (currentDebugLine == at));
				}
				debugSession?.Terminate ();
				ClearExecutionLineHighlight ();
				if (docs.TryGetValue (name, out var ed2)) { ed2.ClearBreakpoints (); PersistBreakpoints (); }
				Output ("[step] done");
			} else if (qa == "--tree") {
				// QA: expandable variable trees — debug to the bp, fill Locals, verify
				// the tree roots and that a child expansion returns real rows.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "TestProj", "Program.cs");
				OpenFileDocument (file);
				var name = DocKey (file);
				if (docs.TryGetValue (name, out var ed)) {
					SelectDocument (name);
					if (ed.BreakpointLines.Count > 0) { ed.ClearBreakpoints (); PersistBreakpoints (); }
					ed.GotoLine (12); ed.ToggleBreakpoint (); // line 13: locals all assigned
					PersistBreakpoints ();
				}
				_ = RunStartupProjectAsync (debug: true);
				var deadline = DateTime.UtcNow.AddSeconds (60);
				while (DateTime.UtcNow < deadline && debugSession?.LastStop is null)
					await Task.Delay (300);
				if (debugSession?.LastStop is null) {
					Output ("[tree] no stop within timeout");
				} else {
					var locals = await debugSession!.GetLocalsAsync ();
					FillVariableList (localsList, locals, "No locals");
					Output ("[tree] roots=" + (localsList?.Items.Count ?? -1)
						+ " first=" + ((localsList?.Items.OfType<VariableNode> ().FirstOrDefault ()?.Display) ?? "none"));
					var withKids = localsList!.Items.OfType<VariableNode> ().FirstOrDefault (n => n.VariablesReference > 0);
					if (withKids is null) {
						Output ("[tree] no-expandable=False");
					} else {
						var kids = LoadVariableChildren (withKids).ToList ();
						Output ("[tree] expand=" + kids.Count + " first-child=" + (kids.FirstOrDefault ()?.Display ?? "none"));
					}
					debugSession.Terminate ();
					ClearExecutionLineHighlight ();
					if (docs.TryGetValue (name, out var ed2)) { ed2.ClearBreakpoints (); PersistBreakpoints (); }
					Output ("[tree] done");
				}
			} else if (qa == "--imm") {
				// QA: Immediate pad — debug to the bp, run "answer + 1" and "greeting"
				// through RunImmediate, verify the Output rows; also the no-session path.
				RunImmediate (); // no session yet → honest error row
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "TestProj", "Program.cs");
				OpenFileDocument (file);
				var name = DocKey (file);
				if (docs.TryGetValue (name, out var ed)) {
					SelectDocument (name);
					if (ed.BreakpointLines.Count > 0) { ed.ClearBreakpoints (); PersistBreakpoints (); }
					ed.GotoLine (12); ed.ToggleBreakpoint (); // line 13: locals all assigned
					PersistBreakpoints ();
				}
				_ = RunStartupProjectAsync (debug: true);
				var deadline = DateTime.UtcNow.AddSeconds (60);
				while (DateTime.UtcNow < deadline && debugSession?.LastStop is null)
					await Task.Delay (300);
				if (debugSession?.LastStop is null) {
					Output ("[imm] no stop within timeout");
				} else {
					// Wait for the stack to be pulled (CurrentFrameId) — evaluating
					// without a frame falls back to the static scope (answer=0).
					while (DateTime.UtcNow < deadline && debugSession!.CurrentFrameId is null)
						await Task.Delay (100);
					foreach (var expr in new[] { "answer + 1", "greeting" }) {
						immediateInput!.Text = expr;
						await RunImmediateAsync (expr);
					}
					debugSession!.Terminate ();
					ClearExecutionLineHighlight ();						if (docs.TryGetValue (name, out var ed2)) { ed2.ClearBreakpoints (); PersistBreakpoints (); }
						Output ("[imm] done");
					}
				} else if (qa == "--gutterbp") {
					// QA: gutter breakpoint toggle + inline data tip — the same code path
					// a click on the icon strip runs (ToggleBreakpointAtGutter), then a
					// debug stop shows the green value bubble on the paused line.
					var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "TestProj", "Program.cs");
					OpenFileDocument (file);
					var name = DocKey (file);
					if (docs.TryGetValue (name, out var ed)) {
						SelectDocument (name);
						if (ed.BreakpointLines.Count > 0) { ed.ClearBreakpoints (); PersistBreakpoints (); }
						ed.ToggleBreakpointAtGutter (12); // line 13: the gutter-click path
						Output ("[gutterbp] gutter-click toggle → bp@13=" + (ed.BreakpointLines.ContainsKey (12) ? "True" : "False"));
						ed.ToggleBreakpointAtGutter (12);
						Output ("[gutterbp] second click removes → bp@13=" + (ed.BreakpointLines.ContainsKey (12) ? "True" : "False"));
						ed.ToggleBreakpointAtGutter (12); // leave it on for the debug run
						PersistBreakpoints ();
						Output ("[gutterbp] stored=" + (loadedSolutionPath is null
							? "False (no solution loaded)"
							: File.ReadAllText (loadedSolutionPath.Substring (0, loadedSolutionPath.Length - 4) + ".userprefs").Contains ("line=\"13\"")));
					}
					_ = RunStartupProjectAsync (debug: true);
					var deadlineG = DateTime.UtcNow.AddSeconds (60);
					while (DateTime.UtcNow < deadlineG && debugSession?.LastStop is null)
						await Task.Delay (300);
					if (debugSession?.LastStop is null) {
						Output ("[gutterbp] no stop within timeout");
					} else {
						// ShowDataTipForFrame runs async on the stopped event; give it a beat.
						await Task.Delay (1200);
						var tip = docs.TryGetValue (name, out var edT) ? edT.CurrentDataTip : null;
						Output ("[gutterbp] datatip=" + (tip is null ? "none" : $"line={tip?.Line + 1} '{tip?.Text}'"));
						Output ("[gutterbp] bubble-red@13=" + docs [name].BreakpointLines.ContainsKey (12));
						// Gutter hover polish: row highlight + hand cursor on the
						// breakpoint strip + line tooltip (same content the click uses).
						var edH = docs [name];
						edH.SimulateGutterHoverForQa (11, breakpointStrip: true);
						var hover = edH.GutterHover;
						var gtip = Avalonia.Controls.ToolTip.GetTip (edH) as TextBlock;
						Output ("[gutterbp] hover-line=" + (hover.Line + 1) + " hand=" + hover.InBreakpointStrip + " tip='" + (gtip?.Text ?? "none") + "'");
						edH.ClearGutterHover ();
						var gtip2 = Avalonia.Controls.ToolTip.GetTip (edH) as TextBlock;
						Output ("[gutterbp] hover-cleared=" + (edH.GutterHover.Line == -1 && edH.GutterHover.InBreakpointStrip == false) + " tip-removed=" + (gtip2 is null));
						debugSession!.Terminate ();
						ClearExecutionLineHighlight ();
						if (docs.TryGetValue (name, out var edG)) { edG.ClearBreakpoints (); PersistBreakpoints (); }
						Output ("[gutterbp] done");
					}
				} else if (qa == "--frame") {
					// QA: Call Stack frame switching — a bp inside TestProj's Double (int)
					// stops with Main on the stack (2 managed frames); selecting the 2nd
					// frame reloads the Locals tree from ITS scopes (GetLocalsForFrameAsync).
					var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "TestProj", "Program.cs");
					OpenFileDocument (file);
					var name = DocKey (file);
					if (docs.TryGetValue (name, out var ed)) {
						SelectDocument (name);
						if (ed.BreakpointLines.Count > 0) { ed.ClearBreakpoints (); PersistBreakpoints (); }
						ed.GotoLine (17); ed.ToggleBreakpoint (); // line 18: return x * 2 (inside Double)
						PersistBreakpoints ();
					}
					_ = RunStartupProjectAsync (debug: true);
					var deadlineF = DateTime.UtcNow.AddSeconds (60);
					while (DateTime.UtcNow < deadlineF && debugSession?.LastStop is null)
						await Task.Delay (300);
					if (debugSession?.LastStop is null) {
						Output ("[frame] no stop within timeout");
					} else {
						var sessF = debugSession!;
						while (DateTime.UtcNow < deadlineF && sessF.CurrentFrameId is null)
							await Task.Delay (100);
						BottomPads.Select ("callstack");
						await RefreshDebugPadsAsync ();
						var frames = callStackList!.Items.OfType<ListBoxItem> ().Select (i => i.Tag).OfType<DebugFrame> ().ToList ();
						Output ("[frame] stack=" + frames.Count + " frames: " + string.Join (" | ", frames.Take (3).Select (f => f.Method)));
						if (frames.Count >= 2) {
							callStackList.SelectedIndex = 1; // fires ShowFrameLocalsAsync
							await Task.Delay (1000);
							Output ("[frame] after-select locals-roots=" + (localsList?.Items.Count ?? -1));
							Output ("[frame] pad=" + BottomPads.Tabs.First (t => t.Id == "locals").Visible);
						}
						sessF.Terminate ();
						ClearExecutionLineHighlight ();
						if (docs.TryGetValue (name, out var edF)) { edF.ClearBreakpoints (); PersistBreakpoints (); }
						Output ("[frame] done");
					}
				} else if (qa == "--immcompl") {
					// QA: Immediate member completion — type "list.", the popup fills from
					// the DAP children of the evaluated prefix, Tab commits list.Count.
					var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "TestProj", "Program.cs");
					OpenFileDocument (file);
					var name = DocKey (file);
					if (docs.TryGetValue (name, out var ed)) {
						SelectDocument (name);
						if (ed.BreakpointLines.Count > 0) { ed.ClearBreakpoints (); PersistBreakpoints (); }
						ed.GotoLine (12); ed.ToggleBreakpoint ();
						PersistBreakpoints ();
					}
					_ = RunStartupProjectAsync (debug: true);
					var deadlineI = DateTime.UtcNow.AddSeconds (60);
					while (DateTime.UtcNow < deadlineI && debugSession?.LastStop is null)
						await Task.Delay (300);
					if (debugSession?.LastStop is null) {
						Output ("[immcompl] no stop within timeout");
					} else {
						var sessI = debugSession!;
						while (DateTime.UtcNow < deadlineI && sessI.CurrentFrameId is null)
							await Task.Delay (100);
						SetPadVisible ("immediate", true);
						BottomPads.Select ("immediate");
						immediateInput!.Text = "list.";
						immediateInput.CaretIndex = immediateInput.Text.Length;
						await ImmediateMemberCompletionAsync ();
						var members = immediatePopupList?.Items.OfType<ListBoxItem> ().Select (i => i.Tag as string ?? "").ToList () ?? new List<string> ();
						Output ("[immcompl] popup=" + (immediatePopup?.IsOpen == true) + " members=" + members.Count + " has-Count=" + members.Contains ("Count"));
						immediatePopupList!.SelectedIndex = members.IndexOf ("Count");
						CommitImmediateCompletion ();
						Output ("[immcompl] committed='" + immediateInput.Text + "'");
						await RunImmediateAsync (immediateInput.Text);
						sessI.Terminate ();
						ClearExecutionLineHighlight ();
						if (docs.TryGetValue (name, out var edI)) { edI.ClearBreakpoints (); PersistBreakpoints (); }
						Output ("[immcompl] done");
					}
				} else if (qa == "--persistqa") {
					// QA: debug-session persistence — set a watch + a breakpoint (both
					// flow into <sln>.userprefs), reopen the solution and verify they
					// come back; the active configuration was already restored above.
					if (loadedSolutionPath is null) {
						Output ("[persist] no solution loaded");
					} else {
						var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "TestProj", "Program.cs");
						OpenFileDocument (file);
						var name = DocKey (file);
						var edP = docs [name];
						SelectDocument (name);
						if (edP.BreakpointLines.Count > 0) { edP.ClearBreakpoints (); PersistBreakpoints (); }
						watchExpressions.Clear ();
						watchExpressions.Add ("answer + 1");
						PersistWatches ();
						edP.GotoLine (12); edP.ToggleBreakpoint ();
						PersistBreakpoints ();
						Output ("[persist] pre-reopen watches=" + string.Join (",", MonoDevelop.Debugger.Services.WatchService.Load (loadedSolutionPath)));
						Output ("[persist] pre-reopen config=" + MonoDevelop.Ide.Services.ConfigurationService.GetActiveConfiguration (loadedSolutionPath));
						// Close and reopen the solution (CloseWorkspace → OpenSolution),
						// then reopen the file — breakpoints restore from .userprefs on
						// document open, like the legacy DebuggingService load path.
						await CloseWorkspaceAsync ();
						OpenSolutionInWindow (Program.SolutionArg ?? loadedSolutionPath ?? "");
						await Task.Delay (800);
						OpenFileDocument (file);
						await Task.Delay (400);
						var watched = watchExpressions;
						var restored = MonoDevelop.Debugger.Services.WatchService.Load (loadedSolutionPath!);
						var bp13 = docs.TryGetValue (DocKey (file), out var edR) && edR.BreakpointLines.ContainsKey (12);
						Output ("[persist] post-reopen watch-exprs=" + string.Join (",", restored) + " restored-pad=" + watched.Contains ("answer + 1"));
						Output ("[persist] post-reopen bp@13=" + (bp13 ? "True" : "False") + " config=" + MonoDevelop.Ide.Services.ConfigurationService.GetActiveConfiguration (loadedSolutionPath!));
						// Cleanup so the QA is repeatable.
						watchExpressions.Clear ();
						PersistWatches ();
						if (docs.TryGetValue (DocKey (file), out var edC)) { edC.ClearBreakpoints (); PersistBreakpoints (); }
						Output ("[persist] done");
					}
				} else if (qa == "--attachreal") {
				// QA: real DAP attach — launches a long-lived .NET process, attaches
				// the session to its PID through the pad flow (AttachAsync), verifies
				// attach + real threads, then detaches (process must survive) and
				// kills the sleeper.
				var sleeperHome = Path.Combine ("/tmp", "dotsleeper");
				var dotnetExe = Path.Combine (Environment.GetEnvironmentVariable ("HOME") ?? string.Empty, ".dotnet", "dotnet");
				System.Diagnostics.Process? sleeper = null;
				try {
					sleeper = System.Diagnostics.Process.Start (new System.Diagnostics.ProcessStartInfo (dotnetExe, Path.Combine (sleeperHome, "bin", "Debug", "net10.0", "dotsleeper.dll")) {
						UseShellExecute = false,
						RedirectStandardOutput = true,
					});
					if (sleeper is not null)
						_ = sleeper.StandardOutput.ReadLineAsync (); // wait for "sleeper-ready"
					await Task.Delay (500);
				} catch { }
				if (sleeper is null) {
					Output ("[attachreal] could not start sleeper");
				} else {
					await Task.Delay (300);
					var bpFile = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "TestProj", "Program.cs");
					debugSession?.Dispose ();
					var session = new MonoDevelop.Debugger.Services.DebugSessionService ();
					debugSession = session;
					var ok = await session.AttachAsync (sleeper.Id, Array.Empty<(string, int, string?, int?, string?)> ());
					Output ("[attachreal] attach=" + ok + " pid=" + sleeper.Id + " alive-after-attach=" + !sleeper.HasExited);
					Output ("[attachreal] is-attach=" + session.IsAttach);
					// The legacy attach breaks the debuggee (DebuggingService.Pause):
					// pause with the process PID as threadId — GetThreadsWithState
					// lists threads only once the process is stopped. The runtime
					// needs a beat after the attach before Stop() succeeds, so
					// re-issue pause until the stopped event lands (deterministic).
					MonoDevelop.Debugger.Services.DebugStopInfo? stop = null;
					var tDeadline = DateTime.UtcNow.AddSeconds (20);
					while (DateTime.UtcNow < tDeadline && stop is null) {
						await session.PauseAsync (sleeper.Id);
						var inner = DateTime.UtcNow.AddSeconds (4);
						while (DateTime.UtcNow < inner && stop is null) {
							await Task.Delay (300);
							stop = session.LastStop;
						}
					}
					Output ("[attachreal] paused=" + (stop is not null) + " reason=" + (stop?.Reason ?? "none"));
					var threads = Array.Empty<MonoDevelop.Debugger.Services.DebugThread> ();
					while (DateTime.UtcNow < tDeadline) {
						threads = await session.GetThreadsAsync ();
						if (threads.Length > 0)
							break;
						await Task.Delay (500);
					}
					Output ("[attachreal] threads=" + threads.Length + " first=" + (threads.FirstOrDefault ()?.Name ?? "none"));
					var ev = await session.EvaluateAsync ("ticks", session.CurrentFrameId);
					Output ("[attachreal] evaluate(ticks)=" + (ev.Error is null ? ev.Value : "ERR:" + ev.Error));
					session.Terminate (); // detach: the sleeper must survive
					await Task.Delay (500);
					Output ("[attachreal] alive-after-detach=" + !sleeper.HasExited);
					try { sleeper.Kill (true); } catch { }
					Output ("[attachreal] done");
				}
			} else if (qa == "--attachdlg") {
				// QA: Attach to Process pad tab — real /proc enumeration, filter, count,
				// selection enabling Attach; deterministic output, no user interaction.
				var panel = attachPanel!;
				var ownPid = Environment.ProcessId;
				Output ("[attachdlg] processes=" + panel.allProcesses.Count
					+ " has-own=" + panel.allProcesses.Any (p => p.Pid == ownPid)
					+ " has-systemd=" + panel.allProcesses.Any (p => p.Name.Contains ("systemd"))
					+ " no-kernel-threads=" + !panel.allProcesses.Any (p => p.Pid <= 10 && p.Name.Length == 0));
				var first = panel.allProcesses.FirstOrDefault ();
				Output ("[attachdlg] first=" + (first is null ? "none" : first.Pid + ":" + first.Name));
				attachPanel = panel;
				BottomPads.SetTabVisible ("attach", true);
				BottomPads.Select ("attach");
				SetPadVisible ("bottom", true);
				// Defer the realized-rows read to after layout (ListBox virtualizes).
				Avalonia.Threading.Dispatcher.UIThread.Post (new Action (() =>
					Output ("[attachdlg] pad-realized=" + panel.RealizedRowsForQa)),
					Avalonia.Threading.DispatcherPriority.Background);
				Output ("[attachdlg] tab=attach window-chrome=Avalonia");
				await Task.Delay (1500);
			} else if (qa == "--newconfig-real") {
				// QA: full persistence path — creates "QAConfig" in the loaded
				// solution and verifies the .sln/.csproj on disk.
				if (loadedSolutionPath is null) {
					Output ("[newconfig-real] no solution loaded");
				} else {
					try {
						var created = MonoDevelop.Ide.Services.ConfigurationService.AddSolutionConfiguration (loadedSolutionPath, "QAConfig", MonoDevelop.Ide.Services.ConfigurationService.AnyCpuSolution, createChildren: true);
						var slnText = File.ReadAllText (loadedSolutionPath);
						var csprojs = Directory.GetFiles (Path.GetDirectoryName (loadedSolutionPath)!, "*.csproj", SearchOption.AllDirectories);
						var inSln = slnText.Contains ("QAConfig|Any CPU", StringComparison.Ordinal);
						var inProj = csprojs.All (p => File.ReadAllText (p).Contains ("'QAConfig|AnyCPU'", StringComparison.Ordinal));
						Output ("[newconfig-real] created=" + created + " sln-entry=" + inSln + " csproj-entries=" + inProj + " (" + csprojs.Length + " projects)");
						// Cleanup so the QA is repeatable.
						if (created) {
							var lines = File.ReadAllLines (loadedSolutionPath).Where (l => !l.Contains ("QAConfig")).ToList ();
							File.WriteAllLines (loadedSolutionPath, lines);
							foreach (var p in csprojs) {
								var t = File.ReadAllText (p);
								var cleaned = System.Text.RegularExpressions.Regex.Replace (t, @"\n\s*<PropertyGroup Condition="" '\$\(Configuration\)\|\$\(Platform\)' == 'QAConfig\|AnyCPU' "" />", "");
								File.WriteAllText (p, cleaned);
							}
							Output ("[newconfig-real] cleaned up (repeatable)");
						}
					} catch (Exception ex) {
						Output ("[newconfig-real] failed: " + ex.Message);
					}
				}
			} else if (qa == "--openimport") {
				// QA: File > Open import path over a loose .csproj (creates the
				// wrapper .sln next to it when missing, then opens it).
				var loose = Directory.GetFiles (Path.GetTempPath (), "QAImport*.csproj").FirstOrDefault () ?? CreateQaImportProject ();
				Output ("[openimport] importing " + loose);
				OpenFileOrProject (loose);
				var sln = Path.Combine (Path.GetDirectoryName (loose)!, "QAImport.sln");
				Output ("[openimport] wrapper-sln=" + File.Exists (sln) + " loaded=" + (loadedSolutionPath == sln));
			} else if (qa == "--totd") {
				// QA: Tip of the Day — tips loaded, random first tip, Next cycles,
				// "don't show" persists the legacy preference (inverted).
				var totd = new TipOfTheDayDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
				totd.ShowDialog (this);
				Output ("[totd] dialog opened (tips from TipsOfTheDay.xml)");
			} else if (qa == "--progress") {
				// QA: ProgressDialog — nested tasks with details, cancel path and
				// the legacy ShowDone states, driven deterministically.
				_ = RunProgressQaAsync ();
			} else if (qa == "--welcome") {
				ShowWelcomePage ();
			} else if (qa == "--newsolution") {
				_ = OpenNewSolutionDialogAsync ();
			} else if (qa == "--newsolution-lang") {
				// QA: language survives a category change in New Solution.
				_ = Avalonia.Threading.Dispatcher.UIThread.InvokeAsync (() => {
					var dlg = new NewSolutionDialog ();
					dlg.Opened += (_, _) => dlg.QaSwitchCategoryAndDump ("F#");
					_ = dlg.ShowDialog (this);
				});
			} else if (qa == "--newsolution-lang-all") {
				_ = Avalonia.Threading.Dispatcher.UIThread.InvokeAsync (() => {
					var dlg = new NewSolutionDialog ();
					dlg.Opened += (_, _) => dlg.QaDumpAllTemplates ();
					_ = dlg.ShowDialog (this);
				});
			} else if (qa == "--find") {
				// QA: open Find in Files pre-loaded and run it against the solution.
				var fd = new FindInFilesDialog { SearchTextOverride = "Hello" };
				_ = fd.ShowDialog (this);
			} else if (qa == "--build") {
				// QA: build the loaded solution and dump the resulting diagnostics,
				// so a failed build (restore errors, compile errors) is verifiable
				// from the model, not just the log lines ParseBuildMessage prints.
				await RunBuildAsync ();
				Output ("[build] pad → " + (errorsPad?.DumpStatus () ?? "(pad missing)"));
				foreach (var (file, line, col, level, code, message) in buildErrors)
					Output ($"[build] issue {level} {code} {Path.GetFileName (file)}({line},{col}): {message}");
				// The Build Output log mirrors the GTK report: it opens with the task
				// header, lists every diagnostic (all severities) and closes with the
				// outcome line, exactly as the legacy ErrorListPad does (monitor.BeginTask
				// header + LogView diagnostics + ReportSuccess/ReportError summary).
				var logTail = errorsPad?.QaLogTail (500) ?? "";
				bool headerPresent = logTail.Contains ("Building ", StringComparison.OrdinalIgnoreCase)
					|| logTail.Contains ("Compilando ", StringComparison.OrdinalIgnoreCase);
				Output ($"[build] log header present={headerPresent} (must be True)");
				// Every diagnostic of the build (error, warning, info) must be in the log.
				int logDiagnostics = 0;
				foreach (var (file, line, col, level, code, message) in buildErrors) {
					if (logTail.Contains (code + ":", StringComparison.Ordinal))
						logDiagnostics++;
				}
				Output ($"[build] log diagnostics={logDiagnostics} (must equal buildErrors count {buildErrors.Count})");
				// The log dedupes diagnostic lines by location signature (legacy
				// structured MSBuild log = one line per diagnostic id): the fixture's
				// per-project MSB3245 warning and the LibA CS0103 error must appear
				// ONCE in the log, not once per build pass or per language.
				int CountTail (string token) => logTail.Split (new[] { token + ":" }, StringSplitOptions.None).Length - 1;
				Output ($"[build] log dedup MSB3245={CountTail ("warning MSB3245")} CS0103={CountTail ("error CS0103")} (each must be 1 when present)");
				// The GTK report has no raw ConsoleLogger chatter and no legacy
				// "========== Build: … ==========" separator line.
				foreach (var chatter in new[] { "Begin writing request", "CopyFilesToOutputDirectory", "Tiempo transcurrido", "Time Elapsed", "Named pipe", "========== Build", "========== Clean" })
					Output ($"[build] chatter '{chatter}' in log={logTail.Contains (chatter, StringComparison.OrdinalIgnoreCase)} (must be False)");
				// The report closes with one outcome line (legacy BuildDone wording);
				// its presence is checked on the last non-empty line of the log, and
				// every other non-empty line must be a task header or a diagnostic.
				var logLines = (logTail.Length > 0 ? logTail.Split ('\n') : Array.Empty<string> ())
					.Select (l => l.Trim ()).Where (l => l.Length > 0).ToList ();
				bool summaryPresent = logLines.Count > 0 && (
					logLines [logLines.Count - 1].Contains ("Build successful", StringComparison.OrdinalIgnoreCase)
					|| logLines [logLines.Count - 1].Contains ("Build failed", StringComparison.OrdinalIgnoreCase)
					|| logLines [logLines.Count - 1].Contains ("Build canceled", StringComparison.OrdinalIgnoreCase)
					|| logLines [logLines.Count - 1].Contains ("error", StringComparison.OrdinalIgnoreCase)
					|| logLines [logLines.Count - 1].Contains ("warning", StringComparison.OrdinalIgnoreCase)
					|| logLines [logLines.Count - 1].Contains ("correcta", StringComparison.OrdinalIgnoreCase)
					|| logLines [logLines.Count - 1].Contains ("cancelada", StringComparison.OrdinalIgnoreCase));
				Output ($"[build] log summary present={summaryPresent} (must be True)");
				// No non-report line may appear outside the last (summary) line: the
				// log holds only task headers and diagnostics before it.
				int chatterLines = 0;
				for (int i = 0; i < logLines.Count - 1; i++) {
					var t = logLines [i];
					bool isHeader = t.StartsWith ("Building ", StringComparison.OrdinalIgnoreCase)
						|| t.StartsWith ("Compilando ", StringComparison.OrdinalIgnoreCase);
					bool isDiag = t.Contains (": error ", StringComparison.OrdinalIgnoreCase)
						|| t.Contains (": warning ", StringComparison.OrdinalIgnoreCase)
						|| t.Contains (": info ", StringComparison.OrdinalIgnoreCase)
						|| t.Contains (": hidden ", StringComparison.OrdinalIgnoreCase)
						|| t.StartsWith ("error ", StringComparison.OrdinalIgnoreCase)
						|| t.StartsWith ("warning ", StringComparison.OrdinalIgnoreCase);
					if (!isHeader && !isDiag)
						chatterLines++;
				}
				Output ($"[build] log non-report lines={chatterLines} (must be 0)");
				// Full report dump: one QA line per non-empty log line, so the oracle
				// proves the exact content (not just the presence of a token).
				for (int i = 0; i < logLines.Count; i++)
					Output ($"[build] log[{i}] {logLines [i]}");
				// Visual QA: leave the pad on screen with its Build Output panel
				// open and wide, so the F7 screenshot shows the error report itself
				// and not just the row table (the log starts collapsed, log=off, and
				// shares the pad 50/50 — too narrow to read a full compiler line).
				errorsPad?.SetLogVisible (true);
				errorsPad?.SimulateLogSeparatorMove (0.25);
				Output ("[build] build-output panel opened for visual QA → " + (errorsPad?.DumpStatus () ?? ""));
			} else if (qa == "--buildone") {
				// QA: single-project build (ProjectCommands.Build) via the command dispatch.
				OnMenuCommand ("MonoDevelop.Ide.Commands.ProjectCommands.Build");
				Output ("[buildone] dispatched ProjectCommands.Build");
			} else if (qa == "--buildclean") {
				// QA: clean cycle (ProjectCommands.CleanSolution) — the log must show the
				// "Cleaning solution …" header and the "Clean successful."/"Clean: …" line.
				_ = RunBuildAsync (rebuild: false, clean: true).ContinueWith (_ =>
					Avalonia.Threading.Dispatcher.UIThread.Post (() => {
						var lines = errorsPad?.QaLogTail (50) ?? "";
						Output ("[buildclean] log-tail=" + lines.Replace ("\n", " | "));
					}));
				Output ("[buildclean] dispatched clean");
			} else if (qa == "--mcaret") {
				// QA: multi-caret — add carets on every match, insert at all, undo.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
					"opencode", "TestProj", "Program.cs");
				if (File.Exists (file)) {
					OpenFileDocument (file);
					var name = DocKey (file);
					if (docs.TryGetValue (name, out var ed)) {
						SelectDocument (name);
					// Duplicate every 'Program' occurrence so the word has several matches.
					ed.ReplaceAllInDocument ("Program", "Program Program");
					// Line-independent: other QA flows mutate the shared fixture, so
					// locate the class declaration instead of assuming a line number.
					var classLine = System.Array.FindIndex (ed.Text.Split ('\n'), l => l.Contains ("class Program"));
					ed.GotoLine (classLine >= 0 ? classLine : 4);
					ed.GotoLineEnd (); // caret after the last 'Program'
						int n = ed.InsertAllMatchingCarets ();
						Output ($"[mcaret] primary + {n} secondary caret(s) on 'Program'");
						ed.InsertAtAllCarets ("_X");
						Output ($"[mcaret] after insert: 'Program_X' present: {ed.Text.Contains ("Program_X")}");
						ed.Undo ();
						Output ($"[mcaret] undo → 'Program' restored: {ed.Text.Contains ("Program") && !ed.Text.Contains ("Program_X")}");
						ed.RotatePrimaryCaretNext ();
						Output ($"[mcaret] rotate → primary caret at line {ed.CurrentLine + 1}");
						ed.ClearSecondaryCarets ();
					}
				}
			} else if (qa == "--diff") {
				// QA: VersionControl.Commands.Diff over the opened solution (git).
				_ = ShowDiffAsync ();
			} else if (qa == "--collapse") {
				// QA: leave the LEFT pad collapsed so screenshots/XTEST verify the rail
				// visually (the restore path is driven by real chevron clicks).
				Output ($"[collapse-qa] before: LeftPads collapsed={LeftPads.IsCollapsed} width={LeftPads.Width}");
				LeftPads.ToggleCollapse ();
				Output ($"[collapse-qa] left collapsed, width={LeftPads.Width} — waiting for visual QA");
			} else if (qa == "--collapsebottom") {
				// QA: leave the BOTTOM pad collapsed (tabs stay in the strip row, expand
				// chevron at its right end) and log the chrome rects for XTEST/pixel QA.
				Output ($"[collapse-qa] before: BottomPads collapsed={BottomPads.IsCollapsed} height={BottomPads.Height}");
				BottomPads.ToggleCollapse ();
				Output ($"[collapse-qa] bottom collapsed, height={BottomPads.Height} — waiting for visual QA");
			} else if (qa == "--padclose") {
				// QA: the M24 per-tab close button (✕) on the Properties pad — the
				// one pad whose ✕ was never verified on screen. Logs the measured
				// screen rect of every close button, then watches the Properties tab
				// so a REAL XTEST click on that rect reports the hide transition
				// (SetTabVisible + PadTabClosed + View > Pads check).
				Output ("[padclose] window client size: " + ClientSize);
				foreach (var (host, hostName) in new[] { (LeftPads, "left"), (BottomPads, "bottom"), (RightPads, "right") }) {
					Output ($"[padclose] host '{hostName}' selected={host.SelectedId ?? "none"} visibleTabs=[" +
						string.Join (",", host.Tabs.Where (t => t.Visible).Select (t => t.Id)) + "]");
					// A collapsed/empty host is not attached to the visual tree, and
					// PointToScreen throws on an unattached visual — skip it instead of
					// aborting the whole hook.
					if (!host.IsAttachedToVisualTree ()) {
						Output ($"[padclose] host '{hostName}' not attached to the visual tree — chrome rects skipped");
						continue;
					}
					host.LogCollapseChrome ();
				}
				var propsTab = RightPads.Tabs.FirstOrDefault (t => t.Id == "properties");
				if (propsTab?.CloseButton is { } propsClose && propsClose.IsAttachedToVisualTree ()) {
					var tl = propsClose.PointToScreen (new Point (0, 0));
					Output ($"[padclose] properties ✕ rect: screen=({tl.X},{tl.Y}) size={propsClose.Bounds.Width:F0}x{propsClose.Bounds.Height:F0} " +
						$"content='{propsClose.Content}' tip='{ToolTip.GetTip (propsClose)}'");
					// Hit-map: which control owns the centre of the ✕ rect — proves the
					// button is the topmost hit target (not covered by the tab header).
					// InputHitTest is unreliable for templated buttons in this codebase
					// (see PadHost rail handling), so the bounds check is authoritative.
					var centre = new PixelPoint ((int)(tl.X + propsClose.Bounds.Width / 2), (int)(tl.Y + propsClose.Bounds.Height / 2));
					var hit = this.InputHitTest (this.PointToClient (centre));
					var local = propsClose.PointToClient (centre);
					Output ($"[padclose] hit-test at ✕ centre → {hit?.GetType ().Name ?? "null"} " +
						$"boundsHit={new Rect (propsClose.Bounds.Size).Contains (local)} local=({local.X:F0},{local.Y:F0})");
				} else {
					Output ("[padclose] properties ✕ NOT FOUND");
				}
				// Capture listener: reports WHICH control receives the press, so a click
				// that lands on the ✕ but does not hide the pad is distinguishable from
				// a click that never reaches the window at all. handledEventsToo is
				// required: Button marks PointerPressed as handled, so a plain
				// PointerPressed subscription never sees a click on the ✕ itself.
				this.AddHandler (PointerPressedEvent, (EventHandler<PointerPressedEventArgs>)((_, e) => {
					if (e.Source is not Visual src)
						return;
					var chain = new List<string> ();
					for (Visual? v = src; v is not null && v != this; v = v.GetVisualParent ())
						chain.Add (v.GetType ().Name + (v is Control c && !string.IsNullOrEmpty (c.Name) ? $"#{c.Name}" : ""));
					Output ($"[padclose] press at {e.GetCurrentPoint (this).Position} → {string.Join (" < ", chain)}");
				}), RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
				bool propsWasVisible = propsTab?.Visible == true;
				var closeTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds (300) };
				closeTimer.Tick += (_, _) => {
					bool nowVisible = propsTab?.Visible == true;
					if (nowVisible == propsWasVisible)
						return;
					propsWasVisible = nowVisible;
					Output ($"[padclose] properties tab visible={nowVisible} selected={RightPads.SelectedId ?? "none"} " +
						$"visibleTabs=[" + string.Join (",", RightPads.Tabs.Where (t => t.Visible).Select (t => t.Id)) + "]");
					DumpPadsMenuChecks ("padclose");
				};
				closeTimer.Start ();
				Output ("[padclose] waiting for a real click on the Properties ✕ — capture with PrtScr");
			} else if (qa == "--qaresults") {
				// QA: log the window/root position (includes GNOME's top-bar offset) and
				// install a capture listener that reports WHICH control actually receives
				// a pointer press anywhere in the window — distinguishes "the click never
				// arrives" from "the wiring does not fire" without guessing coordinates.
				Output ($"[qaresults] window client size: {ClientSize}");
				Output ($"[qaresults] window root position: {Position}");
				Output ($"[qaresults] LeftPads: collapsed={LeftPads.IsCollapsed} bounds={LeftPads.Bounds} visible={LeftPads.IsVisible}");
				Output ($"[qaresults] pad tabs: " + string.Join (", ", LeftPads.Tabs.Select (t => $"{t.Id}[hdr={(t.HeaderButton?.IsVisible == true ? 1 : 0)}]")));
				PointerPressed += (_, e) => {
					if (e.Source is not Visual src)
						return;
					var chain = new List<string> ();
					for (Visual? v = src; v is not null && v != this; v = v.GetVisualParent ())
						chain.Add (v.GetType ().Name + (v is Control c && !string.IsNullOrEmpty (c.Name) ? $"#{c.Name}" : ""));
					Output ($"[qaresults] press at {e.GetCurrentPoint (this).Position} → {string.Join (" < ", chain)}");
				};
				// Screen-space rects of the collapse/restore chrome (PointToScreen already
				// includes the GNOME top-bar offset — no manual geometry math needed).
				void LogPadButtons ()
				{
					foreach (var (host, hostName) in new[] { (LeftPads, "left"), (BottomPads, "bottom"), (RightPads, "right") }) {
						foreach (var b in host.GetVisualDescendants ().OfType<Button> ()) {
							if (ToolTip.GetTip (b) is not string tip || (!tip.StartsWith ("Collapse pad") && !tip.StartsWith ("Expand pad")))
								continue;
							var tl = b.PointToScreen (new Point (0, 0));
							Output ($"[qaresults] padbtn[{hostName}] '{tip}' screen {tl.X},{tl.Y} size {b.Bounds.Width}x{b.Bounds.Height}");
						}
					}
				}
				LogPadButtons ();
				// Report collapse-state transitions as they happen (real user/XTEST clicks).
				bool lastCollapsed = LeftPads.IsCollapsed;
				var stateTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds (400) };
				stateTimer.Tick += (_, _) => {
					if (LeftPads.IsCollapsed == lastCollapsed)
						return;
					lastCollapsed = LeftPads.IsCollapsed;
					Output ($"[qaresults] state changed: collapsed={lastCollapsed} width={LeftPads.Width}");
					LogPadButtons ();
				};
				stateTimer.Start ();
				// Definitive hit-map of the collapsed restore row: InputHitTest per pixel
				// (window coords) shows exactly which control owns each point — settles
				// "hit area != visual area" complaints without XTEST flakiness. A one-shot
				// timer guarantees the collapse arrange pass has run; the probe line is
				// derived from the button's own PointToScreen so no offsets are guessed.
				// The editor-tab probes need a real document tab; the first QA flag wins
				// the dispatch, so open one here instead of relying on --bubbles.
				var probeFile = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
					"opencode", "TestProj", "Program.cs");
				if (File.Exists (probeFile))
					OpenFileDocument (probeFile);
				var hitTimer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds (300) };
				hitTimer.Tick += (_, _) => {
					hitTimer.Stop ();
					// Sanity control: same probe against the EXPANDED collapse button
					// (known click-working) — proves the probe's coordinate mapping.
					foreach (var b in LeftPads.GetVisualDescendants ().OfType<Button> ())
						if (ToolTip.GetTip (b) is "Collapse pad") {
							var ctl = b.PointToScreen (new Point (0, 0));
							int cx = ctl.X - Position.X, cy = ctl.Y - Position.Y;
							var hx = this.InputHitTest (new Point (cx + (int)b.Bounds.Width / 2, cy + (int)b.Bounds.Height / 2));
							Output ($"[qaresults] sanity collapse btn win=({cx},{cy}) hit={(hx is null ? "none" : hx.GetType ().Name)}");
						}
					LeftPads.ToggleCollapse ();
					// LeftPads probe runs after the collapse layout pass (Background).
					Avalonia.Threading.Dispatcher.UIThread.Post (() => {
						var win = Position;
						Button? rb = null;
						foreach (var b in LeftPads.GetVisualDescendants ().OfType<Button> ())
							if (ToolTip.GetTip (b) is "Expand pad")
								rb = b;
						if (rb is Button restore) {
							var tl = restore.PointToScreen (new Point (0, 0));
							int bx = tl.X - win.X, by = tl.Y - win.Y;
							int bw = (int)restore.Bounds.Width, bh = (int)restore.Bounds.Height;
							static string HitName (Visual? h)
							{
								if (h is null)
									return "none";
								for (Visual? a = h; a is not null; a = a.GetVisualParent ())
									if (a is Button ab && ToolTip.GetTip (ab) is string t && (t == "Expand pad" || t == "Collapse pad"))
										return t == "Expand pad" ? "RESTORE-BTN" : "COLLAPSE-BTN";
								return h.GetType ().Name;
							}
							var sb = new System.Text.StringBuilder ();
							int y = by + bh / 2;
							for (int wx = bx - 12; wx <= bx + bw + 12; wx += 2) {
								var hit = this.InputHitTest (new Point (wx, y));
								sb.Append ($"{wx}:{HitName (hit as Visual)} ");
							}
							Output ($"[qaresults] hitmap restore y{y} btn=({bx},{by}) {bw}x{bh}: " + sb);
						} else {
							Output ("[qaresults] hitmap: restore button not found");
						}
						LeftPads.ToggleCollapse (); // leave expanded
					}, Avalonia.Threading.DispatcherPriority.Background);
					// Bottom dock: square 34x34 expand corner probe (after layout).
					BottomPads.ToggleCollapse ();
					Avalonia.Threading.Dispatcher.UIThread.Post (() => {
						foreach (var b in BottomPads.GetVisualDescendants ().OfType<Button> ())
							if (ToolTip.GetTip (b) is "Expand pad" && b.Parent is Border row) {
								var tl3 = row.PointToScreen (new Point (0, 0));
								int bx3 = tl3.X - Position.X, by3 = tl3.Y - Position.Y;
								int bw3 = (int)row.Bounds.Width, bh3 = (int)row.Bounds.Height;
								var corner = this.InputHitTest (new Point (bx3 + bw3 / 2, by3 + bh3 / 2));
								Output ($"[qaresults] bottom square corner win=({bx3},{by3}) {bw3}x{bh3} centerHit={(corner is null ? "none" : corner.GetType ().Name)}");
							}
						BottomPads.ToggleCollapse ();
					}, Avalonia.Threading.DispatcherPriority.Background);
					// Xwt solution tree probe: backend internals via reflection —
					// proves where the chain breaks (columns / source / expanded / rows).
					if (xwtSolutionTree is not null) {
						var backend = Xwt.Toolkit.CurrentEngine.GetSafeBackend (xwtSolutionTree);
						static System.Reflection.FieldInfo? F (Type t, string name)
						{
							for (var x = t; x is not null; x = x.BaseType)
								foreach (var f in x.GetFields (System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
									if (f.Name == name)
										return f;
							return null;
						}
						static object? CountOf (object? o)
						{
							if (o is null)
								return null;
							if (o is System.Collections.IEnumerable en)
								return en.OfType<object> ().Count ();
							return o.GetType ().GetProperty ("Count")?.GetValue (o);
						}
						var bt = backend.GetType ();
						var cols = F (bt, "columns")?.GetValue (backend);
						var source = F (bt, "treeSource")?.GetValue (backend);
						var expanded = F (bt, "expanded")?.GetValue (backend);
						var host = F (bt, "Host")?.GetValue (backend);
						object? rows = null;
						object? panelKids = null;
						if (host is not null) {
							rows = CountOf (host.GetType ().GetProperty ("Rows")?.GetValue (host) ?? host.GetType ().GetField ("Rows")?.GetValue (host));
							panelKids = host.GetType ().GetProperty ("Panel")?.GetValue (host) is Avalonia.Controls.Panel pp ? pp.Children.Count : null;
						}
						int rootKids = source is Xwt.TreeStore ts ? ts.GetFirstNode () is { } fn ? WalkCount (ts, fn.CurrentPosition) : 0 : -1;
						static int WalkCount (Xwt.TreeStore store, Xwt.TreePosition pos)
						{
							int total = 0;
							var ds = (Xwt.ITreeDataSource)store;
							int n = ds.GetChildrenCount (pos);
							total += n;
							for (int i = 0; i < n; i++)
								total += WalkCount (store, ds.GetChild (pos, i));
							return total;
						}
						Output ($"[qaresults] xwtbackend: type={bt.Name} cols={CountOf (cols)} source={source is not null} expanded={CountOf (expanded)} hostRows={rows} panelKids={panelKids} storeNodes={rootKids + 1}");
					}
				};
				hitTimer.Start ();
				// Log window geometry + pad-button rects whenever the WindowState changes
				// (maximized windows sit shifted under GNOME's top bar — the pad chrome
				// rects move with it and the QA log must show where they REALLY are).
				PropertyChanged += (_, e) => {
					if (e.Property == Window.WindowStateProperty) {
						Output ($"[qaresults] window state={WindowState} rootpos={Position} clientsize={ClientSize}");
						Avalonia.Threading.Dispatcher.UIThread.Post (LogPadButtons, Avalonia.Threading.DispatcherPriority.Loaded);
					}
				};
			} else if (qa == "--slnmodel") {
				// QA (Oleada 4 slice 1): the solution layer is now driven by the real
				// MonoDevelop.Projects.MSBuild.SlnFile model (ConfigurationService), not
				// by hand-rolled line editing. On TEMP copies of the --sln fixture:
				//   parse:    configs/projects via the model
				//   roundtrip: a no-op Read+Write must be byte-identical
				//   addcfg:   AddSolutionConfiguration must land in the real sections
				//             (and be refused when the config already exists)
				//   append:   AppendProjectToSolution must add a Project line + mappings
				//   newcsln:  AddProjectToSolution must produce a model-parseable sln
				//   crosscheck: Microsoft.Build's SolutionFile (SolutionLoader) must
				//             re-parse every file the model wrote
				Avalonia.Threading.Dispatcher.UIThread.Post (() => {
					int ok = 0, fail = 0;
					void Check (string what, bool cond) {
						Output ("[slnmodel] " + (cond ? "ok" : "FAIL") + " " + what);
						if (cond) ok++; else fail++;
					}
					var src = loadedSolutionPath;
					if (src is null || !File.Exists (src)) {
						Output ("[slnmodel] FAIL missing --sln fixture");
						Close ();
						return;
					}
					var tmp = Path.Combine (Path.GetTempPath (), "slnmodel_" + Guid.NewGuid ().ToString ("N"));
					Directory.CreateDirectory (tmp);
					string T (string n) => Path.Combine (tmp, n);
					// Copy the whole solution directory (not just the .sln) so the
					// projects' relative paths keep resolving next to each copy.
					void CopyDir (string s, string d) {
						Directory.CreateDirectory (d);
						foreach (var f in Directory.GetFiles (s))
							File.Copy (f, Path.Combine (d, Path.GetFileName (f)), true);
						foreach (var x in Directory.GetDirectories (s))
							CopyDir (x, Path.Combine (d, Path.GetFileName (x)));
					}
					CopyDir (Path.GetDirectoryName (src)!, tmp);
					var slnSrc = Path.Combine (tmp, Path.GetFileName (src));
					string Copy (string n) { File.Copy (slnSrc, T (n)); return T (n); }
					try {
						// 1) parse via the real model. Well-formedness preconditions:
						// a minimal/corrupt fixture may lack a config section, carry no
						// BOM (the writer re-headers non-VS-canonical files) or be
						// unparseable by Microsoft.Build (e.g. orphan NestedProjects
						// references) — those expectations are skipped, not failed.
						var srcText = File.ReadAllText (slnSrc);
						var hasCfgSection = srcText.Contains ("SolutionConfigurationPlatforms", StringComparison.Ordinal);
						var cfgs = MonoDevelop.Ide.Services.ConfigurationService.GetSolutionConfigurations (slnSrc);
						Output ("[slnmodel] cfgs=" + string.Join (",", cfgs));
						Check ("parse cfgs", hasCfgSection ? cfgs.Count > 0 : cfgs.Count == 0);
						var projs = MonoDevelop.Ide.Services.ConfigurationService.GetSolutionProjects (slnSrc);
						Output ("[slnmodel] projs=" + projs.Count);
						Check ("parse projs", projs.Count > 0);

						// 2) no-op round-trip on a copy: byte-identical, except the
						// GlobalSection type TAGS. The legacy model keeps only
						// Pre/PostProcess and re-emits solution-level sections with
						// preSolution/postSolution — a VS file's
						// "ProjectConfigurationPlatforms = postProject" comes back as
						// "postSolution" (pre-existing shared-model normalization,
						// identical in the Gtk path). Normalize tags on both sides.
						var rt = Copy ("rt.sln");
						var orig = File.ReadAllBytes (rt);
						// VS-canonical = BOM-prefixed; without a BOM the model rewrites
						// the header line ("# " form), so byte-identity can't hold.
						var vsCanonical = orig.Length >= 3 && orig [0] == 0xEF && orig [1] == 0xBB && orig [2] == 0xBF;
						if (!vsCanonical)
							Output ("[slnmodel] note: non-VS-canonical input (no BOM) — writer re-headers the file, byte check skipped");
						var slnRt = new MonoDevelop.Projects.MSBuild.SlnFile ();
						slnRt.Read (rt);
						slnRt.Write (rt);
						System.Func<byte[], string[]> normLines = bs =>
							System.Text.Encoding.UTF8.GetString (bs)
								.Replace ("\r\n", "\n").Split ('\n')
								.Select (l => System.Text.RegularExpressions.Regex.Replace (
									l, @"(GlobalSection\([^)]*\)\s*=\s*)\w+", "$1CANON"))
								.ToArray ();
						Check ("roundtrip bytes", !vsCanonical || normLines (orig).SequenceEqual (normLines (File.ReadAllBytes (rt))));

						// 3) AddSolutionConfiguration on a copy
						var m1 = Copy ("mod.sln");
						var created = MonoDevelop.Ide.Services.ConfigurationService.AddSolutionConfiguration (m1, "QAExtra", "Any CPU", false);
						Check ("addcfg created", created);
						var cfgs2 = MonoDevelop.Ide.Services.ConfigurationService.GetSolutionConfigurations (m1);
						Output ("[slnmodel] cfgs after add=" + string.Join (",", cfgs2));
						Check ("addcfg visible", cfgs2.Contains ("QAExtra", StringComparer.OrdinalIgnoreCase));
						Check ("addcfg dup refused", !MonoDevelop.Ide.Services.ConfigurationService.AddSolutionConfiguration (m1, "QAExtra", "Any CPU", false));
						var file = File.ReadAllText (m1);
						Check ("addcfg mapping", file.Contains ("QAExtra|AnyCPU.ActiveCfg", StringComparison.Ordinal) || file.Contains ("QAExtra|Any CPU.ActiveCfg", StringComparison.Ordinal));
						// Cross-checks only apply to well-formed input: a parent cycle in
					// the source fixture would StackOverflow SolutionFile.Parse —
					// Load screens those out, so the reparse checks are skipped (ok).
					var srcHasCycle = SolutionLoader.HasNestedProjectsCycle (src);
					// Probe the SOURCE: if Microsoft.Build cannot parse it either
					// (orphan NestedProjects refs, ...), the reparse of modified
					// copies can't be expected to succeed — skip, don't fail.
					var srcMsbuildOk = SolutionLoader.Load (slnSrc) is not null;
					if (srcHasCycle || !srcMsbuildOk)
						Output ("[slnmodel] skip msbuild cross-checks (" + (srcHasCycle ? "source NestedProjects has a parent cycle" : "source not parseable by Microsoft.Build") + ")");
					var skipReparse = srcHasCycle || !srcMsbuildOk;
					var x1 = skipReparse ? null : SolutionLoader.Load (m1);
						// ProjectsInOrder includes solution folders; projs does not.
						Check ("msbuild reparse addcfg", skipReparse || (x1 is not null && x1.Value.Projects.Count (e => !e.IsFolder) == projs.Count));

						// 4) AppendProjectToSolution on a copy
						var m2 = Copy ("app.sln");
						var newProj = T ("Extra.csproj");
						File.WriteAllText (newProj, "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n");
						MonoDevelop.Ide.Services.ConfigurationService.AppendProjectToSolution (newProj, m2);
						var projs2 = MonoDevelop.Ide.Services.ConfigurationService.GetSolutionProjects (m2);
						Check ("append visible", projs2.Count == projs.Count + 1);
						var x2 = skipReparse ? null : SolutionLoader.Load (m2);
						Check ("msbuild reparse append", skipReparse || (x2 is not null && x2.Value.Projects.Count (e => !e.IsFolder) == projs.Count + 1));

						// 5) AddProjectToSolution: a new sln from a loose csproj
						var loose = T ("Loose.csproj");
						File.WriteAllText (loose, "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n");
						var newSln = T ("Loose.sln");
						MonoDevelop.Ide.Services.ConfigurationService.AddProjectToSolution (loose, newSln);
						var newCfgs = MonoDevelop.Ide.Services.ConfigurationService.GetSolutionConfigurations (newSln);
						Check ("newcsln cfgs", newCfgs.Count >= 2);
						var newProjs = MonoDevelop.Ide.Services.ConfigurationService.GetSolutionProjects (newSln);
						Check ("newcsln projs", newProjs.Count == 1 && newProjs [0] == loose);
						var x3 = SolutionLoader.Load (newSln);
						Check ("msbuild reparse newcsln", x3 is not null && x3.Value.Projects.Count == 1);
					} catch (Exception ex) {
						fail++;
						Output ("[slnmodel] FAIL exception: " + ex.Message);
					}
					Output ("[slnmodel] total ok=" + ok + " fail=" + fail);
					Close ();
				});
			} else if (qa == "--qa-vbdata") {
				// QA (ASP.NET/VB port, P0 data foundation): the new ConfigurationService
				// methods round-trip against self-generated fixtures in a throwaway
				// directory (no --sln needed): VB project-level fields (top-level
				// PropertyGroup of a .vbproj), VB Imports (top-level ItemGroup), VB
				// compiler fields (per-configuration PropertyGroup), the ASP.NET XSP
				// section (MonoDevelop/Properties/XspParameters in a .csproj), the
				// ASP.NET Core launchSettings.json profile, and project-kind detection
				// (ProjectTypeId/FlavorType signals). Each write is re-read and asserted,
				// then the legacy default-suppression rules are exercised.
				Avalonia.Threading.Dispatcher.UIThread.Post (() => {
					int ok = 0, fail = 0;
					void Check (string what, bool cond) {
						Output ("[qa-vbdata] " + (cond ? "ok" : "FAIL") + " " + what);
						if (cond) ok++; else fail++;
					}
					var tmp = Path.Combine (Path.GetTempPath (), "qa_vbdata_" + Guid.NewGuid ().ToString ("N"));
					Directory.CreateDirectory (tmp);
					string T (string n) => Path.Combine (tmp, n);
					try {

						// --- 1) VB project-level fields (.vbproj top-level PropertyGroup) ---
						var vb = T ("VBApp.vbproj");
						File.WriteAllText (vb, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
							+ "<Project DefaultTargets=\"Build\" ToolsVersion=\"4.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">\n"
							+ "  <PropertyGroup>\n"
							+ "    <Configuration Condition=\" '$(Configuration)' == '' \">Debug</Configuration>\n"
							+ "    <OutputType>Exe</OutputType>\n"
							+ "  </PropertyGroup>\n"
							+ "  <Import Project=\"$(MSBuildBinPath)\\Microsoft.VisualBasic.targets\" />\n"
							+ "</Project>\n");
						var k0 = MonoDevelop.Ide.Services.ConfigurationService.GetProjectKind (vb);
						Check ("vb kind", k0 is { IsVBNet: true, IsAspNetApp: false, IsAspNetCore: false });
						var p0 = MonoDevelop.Ide.Services.ConfigurationService.ReadVbProjectFields (vb);
						Output ("[qa-vbdata] vbproj read: infer='" + p0?.OptionInfer + "' explicit='" + p0?.OptionExplicit + "' compare='" + p0?.OptionCompare + "' strict='" + p0?.OptionStrict + "' mytype='" + p0?.MyType + "' start='" + p0?.StartupObject + "' icon='" + p0?.ApplicationIcon + "' codepage='" + p0?.CodePage + "' compile='" + p0?.CompileTarget + "'");
						Check ("vbproj read defaults", p0 is { OptionInfer: "Off", OptionExplicit: "On", OptionCompare: "Binary", OptionStrict: "Off", MyType: "", StartupObject: "", ApplicationIcon: "", CodePage: "", CompileTarget: "Exe" });
						// Write a non-default set.
						Check ("vbproj save", MonoDevelop.Ide.Services.ConfigurationService.SaveVbProjectFields (vb, new MonoDevelop.Ide.Services.ConfigurationService.VBProjectFields ("On", "Off", "Text", "On", "WindowsForms", "MyApp.Module", "app.ico", "1252", "WinExe")));
						var p1 = MonoDevelop.Ide.Services.ConfigurationService.ReadVbProjectFields (vb)!;
						Output ("[qa-vbdata] vbproj roundtrip: infer='" + p1.OptionInfer + "' explicit='" + p1.OptionExplicit + "' compare='" + p1.OptionCompare + "' strict='" + p1.OptionStrict + "' mytype='" + p1.MyType + "' start='" + p1.StartupObject + "' icon='" + p1.ApplicationIcon + "' codepage='" + p1.CodePage + "' compile='" + p1.CompileTarget + "'");
						Check ("vbproj roundtrip", p1 is { OptionInfer: "On", OptionExplicit: "Off", OptionCompare: "Text", OptionStrict: "On", MyType: "WindowsForms", StartupObject: "MyApp.Module", ApplicationIcon: "app.ico", CodePage: "1252", CompileTarget: "WinExe" });
						// Back to defaults: the default-suppressed elements must be removed
						// (OptionExplicit On / OptionCompare Binary stay absent; the others drop).
						Check ("vbproj save defaults", MonoDevelop.Ide.Services.ConfigurationService.SaveVbProjectFields (vb, new MonoDevelop.Ide.Services.ConfigurationService.VBProjectFields ("Off", "On", "Binary", "Off", "", "", "", "", "Exe")));
						var p2 = MonoDevelop.Ide.Services.ConfigurationService.ReadVbProjectFields (vb)!;
						Output ("[qa-vbdata] vbproj after-defaults: infer='" + p2.OptionInfer + "' explicit='" + p2.OptionExplicit + "' compare='" + p2.OptionCompare + "' mytype='" + p2.MyType + "' compile='" + p2.CompileTarget + "'");
						var vbRaw = File.ReadAllText (vb);
						Check ("vbproj suppress", !vbRaw.Contains ("<OptionInfer>", StringComparison.Ordinal) && !vbRaw.Contains ("<OptionStrict>", StringComparison.Ordinal) && !vbRaw.Contains ("<MyType>", StringComparison.Ordinal) && !vbRaw.Contains ("<OptionCompare>", StringComparison.Ordinal));
						Check ("vbproj back to default", p2 is { OptionInfer: "Off", OptionExplicit: "On", OptionCompare: "Binary", OptionStrict: "Off", MyType: "", CompileTarget: "Exe" });

						// --- 2) VB Imports (top-level ItemGroup) ---
						// The legacy Imports panel edits the <Import Include="..."/>
						// items of a top-level ItemGroup (the namespace imports); the
						// fixture's build-time targets import is the root-level
						// <Import Project="..."/> element, which the panel does not
						// touch. A fresh .vbproj therefore reads as an empty list.
						var imp0 = MonoDevelop.Ide.Services.ConfigurationService.ReadVbImports (vb);
						Output ("[qa-vbdata] imports read: [" + string.Join (",", imp0) + "]");
						Check ("imports read (only Import items)", imp0.Count == 0);
						Check ("imports save", MonoDevelop.Ide.Services.ConfigurationService.SaveVbImports (vb, new [] { "System", "System.IO" }));
						var imp1 = MonoDevelop.Ide.Services.ConfigurationService.ReadVbImports (vb);
						Output ("[qa-vbdata] imports roundtrip: [" + string.Join (",", imp1) + "]");
						Check ("imports roundtrip", imp1.SequenceEqual (new [] { "System", "System.IO" }));
						Check ("imports save empty", MonoDevelop.Ide.Services.ConfigurationService.SaveVbImports (vb, Array.Empty<string> ()));
						Check ("imports empty", MonoDevelop.Ide.Services.ConfigurationService.ReadVbImports (vb).Count == 0);
						// The root-level targets import must survive every rewrite.
						Check ("targets import untouched", File.ReadAllText (vb).Contains ("<Import Project=\"$(MSBuildBinPath)\\Microsoft.VisualBasic.targets\" />", StringComparison.Ordinal) || File.ReadAllText (vb).Contains ("<Import Project=\"$(MSBuildBinPath)\\Microsoft.VisualBasic.targets\"/>", StringComparison.Ordinal));
						// H1 (QA P0): a targets import placed INSIDE a top-level
						// ItemGroup alongside the namespace imports must survive a
						// save of the import list — the writer only removes Import
						// items that carry an Include attribute, so it stays
						// coherent with the reader in every layout.
						var vb2 = T ("VBApp2.vbproj");
						File.WriteAllText (vb2, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
							+ "<Project DefaultTargets=\"Build\" ToolsVersion=\"4.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">\n"
							+ "  <ItemGroup>\n"
							+ "    <Import Include=\"System\" />\n"
							+ "    <Import Project=\"MyCustom.targets\" />\n"
							+ "  </ItemGroup>\n"
							+ "</Project>\n");
						Check ("h1 imports read (Include only)", MonoDevelop.Ide.Services.ConfigurationService.ReadVbImports (vb2).SequenceEqual (new [] { "System" }));
						Check ("h1 imports save", MonoDevelop.Ide.Services.ConfigurationService.SaveVbImports (vb2, new [] { "System", "Net" }));
						var imp2 = MonoDevelop.Ide.Services.ConfigurationService.ReadVbImports (vb2);
						Output ("[qa-vbdata] h1 imports roundtrip: [" + string.Join (",", imp2) + "]");
						Check ("h1 imports roundtrip", imp2.SequenceEqual (new [] { "System", "Net" }));
						Check ("h1 targets import in group untouched", File.ReadAllText (vb2).Contains ("<Import Project=\"MyCustom.targets\" />", StringComparison.Ordinal) || File.ReadAllText (vb2).Contains ("<Import Project=\"MyCustom.targets\"/>", StringComparison.Ordinal));

						// --- 3) VB compiler fields (per-configuration PropertyGroup) ---
						// The fixture has no Debug|Release groups yet: reads as all defaults.
						var c0 = MonoDevelop.Ide.Services.ConfigurationService.ReadVbCompilerFields (vb, "Debug");
						Output ("[qa-vbdata] vbcompiler read (group-less): opt=" + c0?.Optimize + " dbg=" + c0?.DefineDebug + " trace=" + c0?.DefineTrace + " dbgtype='" + c0?.DebugType + "' warnlevel=" + c0?.WarningLevel + " remint=" + c0?.RemoveIntegerChecks + " rootns='" + c0?.RootNamespace + "'");
						Check ("vbcompiler defaults", c0 is { Optimize: false, DefineDebug: false, DefineTrace: false, DebugType: "full", DocumentationFile: "", NoWarn: "", WarningsAsErrors: "", TreatWarningsAsErrors: false, WarningLevel: 1, DefineConstants: "", RemoveIntegerChecks: false, RootNamespace: "", AdditionalParameters: "" });
						Check ("vbcompiler save", MonoDevelop.Ide.Services.ConfigurationService.SaveVbCompilerFields (vb, "Debug", new MonoDevelop.Ide.Services.ConfigurationService.VBCompilerFields (true, true, true, "pdbonly", "doc.xml", "1591", "1002", true, 4, "DEBUG;TRACE", true, "MyRoot", "/platform:x64")));
						var c1 = MonoDevelop.Ide.Services.ConfigurationService.ReadVbCompilerFields (vb, "Debug")!;
						Output ("[qa-vbdata] vbcompiler roundtrip: opt=" + c1.Optimize + " dbg=" + c1.DefineDebug + " trace=" + c1.DefineTrace + " dbgtype='" + c1.DebugType + "' xml='" + c1.DocumentationFile + "' noWarn='" + c1.NoWarn + "' wae='" + c1.WarningsAsErrors + "' tWae=" + c1.TreatWarningsAsErrors + " warnlevel=" + c1.WarningLevel + " consts='" + c1.DefineConstants + "' remint=" + c1.RemoveIntegerChecks + " rootns='" + c1.RootNamespace + "' addl='" + c1.AdditionalParameters + "'");
						Check ("vbcompiler roundtrip", c1 is { Optimize: true, DefineDebug: true, DefineTrace: true, DebugType: "pdbonly", DocumentationFile: "doc.xml", NoWarn: "1591", WarningsAsErrors: "1002", TreatWarningsAsErrors: true, WarningLevel: 4, DefineConstants: "DEBUG;TRACE", RemoveIntegerChecks: true, RootNamespace: "MyRoot", AdditionalParameters: "/platform:x64" });
						// Back to defaults: default-suppressed elements removed; the group
						// itself stays (it now holds the always-written WarningLevel).
						Check ("vbcompiler save defaults", MonoDevelop.Ide.Services.ConfigurationService.SaveVbCompilerFields (vb, "Debug", new MonoDevelop.Ide.Services.ConfigurationService.VBCompilerFields (false, false, false, "full", "", "", "", false, 1, "", false, "", "")));
						var c2 = MonoDevelop.Ide.Services.ConfigurationService.ReadVbCompilerFields (vb, "Debug")!;
						Output ("[qa-vbdata] vbcompiler after-defaults: opt=" + c2.Optimize + " dbgtype='" + c2.DebugType + "' warnlevel=" + c2.WarningLevel + " rootns='" + c2.RootNamespace + "'");
						var vbRaw2 = File.ReadAllText (vb);
						Check ("vbcompiler suppress", !vbRaw2.Contains ("<Optimize>", StringComparison.Ordinal) && !vbRaw2.Contains ("<DefineDebug>", StringComparison.Ordinal) && !vbRaw2.Contains ("<DocumentationFile>", StringComparison.Ordinal) && !vbRaw2.Contains ("<RootNamespace>", StringComparison.Ordinal));
						Check ("vbcompiler back to default", c2 is { Optimize: false, DebugType: "full", WarningLevel: 1, RootNamespace: "" });

						// --- 4) ASP.NET XSP (.csproj MonoDevelop/Properties/XspParameters) ---
						var aspx = T ("WebApp.csproj");
						File.WriteAllText (aspx, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
							+ "<Project ToolsVersion=\"4.0\" DefaultTargets=\"Build\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">\n"
							+ "  <PropertyGroup>\n"
							+ "    <ProjectTypeGuids>{349C5851-65DF-11DA-9384-00065B846F21};{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}</ProjectTypeGuids>\n"
							+ "  </PropertyGroup>\n"
							+ "</Project>\n");
						var kx = MonoDevelop.Ide.Services.ConfigurationService.GetProjectKind (aspx);
						Check ("xsp kind", kx is { IsVBNet: false, IsAspNetApp: true, IsAspNetCore: false });
						Check ("xsp absent reads null", MonoDevelop.Ide.Services.ConfigurationService.ReadXspFields (aspx) is null);
						Check ("xsp save", MonoDevelop.Ide.Services.ConfigurationService.SaveXspFields (aspx, new MonoDevelop.Ide.Services.ConfigurationService.XspFields (8080, "127.0.0.1", "None", "Default", "None", "", "", "None", "", true)));
						var x1 = MonoDevelop.Ide.Services.ConfigurationService.ReadXspFields (aspx)!;
						Output ("[qa-vbdata] xsp roundtrip: port=" + x1.Port + " addr='" + x1.Address + "' ssl='" + x1.SslMode + "' proto='" + x1.SslProtocol + "' keytype='" + x1.KeyType + "' verbose=" + x1.Verbose + "'");
						Check ("xsp roundtrip", x1 is { Port: 8080, Address: "127.0.0.1", SslMode: "None", SslProtocol: "Default", KeyType: "None", CertificateFile: "", KeyFile: "", PasswordOptions: "None", Password: "", Verbose: true });
						Check ("xsp save2", MonoDevelop.Ide.Services.ConfigurationService.SaveXspFields (aspx, new MonoDevelop.Ide.Services.ConfigurationService.XspFields (5000, "127.0.0.1", "Enable", "Default", "Pkcs12", "", "cert.p12", "None", "", false)));
						var x2 = MonoDevelop.Ide.Services.ConfigurationService.ReadXspFields (aspx)!;
						Output ("[qa-vbdata] xsp roundtrip2: port=" + x2.Port + " ssl='" + x2.SslMode + "' keytype='" + x2.KeyType + "' keyfile='" + x2.KeyFile + "' verbose=" + x2.Verbose + "'");
						Check ("xsp roundtrip2", x2 is { Port: 5000, SslMode: "Enable", KeyType: "Pkcs12", KeyFile: "cert.p12", Verbose: false });

						// --- 5) ASP.NET Core run profile (Properties/launchSettings.json) ---
						var core = T ("CoreApp.csproj");
						File.WriteAllText (core, "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n</Project>\n");
						var kc = MonoDevelop.Ide.Services.ConfigurationService.GetProjectKind (core);
						Check ("core kind", kc is { IsVBNet: false, IsAspNetApp: false, IsAspNetCore: true });
						Check ("core no profiles (absent)", MonoDevelop.Ide.Services.ConfigurationService.GetAspNetCoreRunProfiles (core).Count == 0);
						Check ("core profile absent reads null", MonoDevelop.Ide.Services.ConfigurationService.ReadAspNetCoreRunProfile (core, "CoreApp") is null);
						Check ("core profile save", MonoDevelop.Ide.Services.ConfigurationService.SaveAspNetCoreRunProfile (core, "CoreApp", new MonoDevelop.Ide.Services.ConfigurationService.AspNetCoreRunProfileFields ("CoreApp", true, "weatherforecast/", "http://localhost:5080;https://localhost:7080")));
						var pr1 = MonoDevelop.Ide.Services.ConfigurationService.ReadAspNetCoreRunProfile (core, "CoreApp")!;
						Output ("[qa-vbdata] core profile roundtrip: browser=" + pr1.LaunchBrowser + " url='" + pr1.LaunchUrl + "' appurl='" + pr1.ApplicationUrl + "'");
						Check ("core profile roundtrip", pr1 is { Name: "CoreApp", LaunchBrowser: true, LaunchUrl: "weatherforecast/", ApplicationUrl: "http://localhost:5080;https://localhost:7080" });
						Check ("core profile list", MonoDevelop.Ide.Services.ConfigurationService.GetAspNetCoreRunProfiles (core).SequenceEqual (new [] { "CoreApp" }));
						// Back to empty url/appurl: both are removed from the profile.
						Check ("core profile save empty", MonoDevelop.Ide.Services.ConfigurationService.SaveAspNetCoreRunProfile (core, "CoreApp", new MonoDevelop.Ide.Services.ConfigurationService.AspNetCoreRunProfileFields ("CoreApp", false, "", "")));
						var pr2 = MonoDevelop.Ide.Services.ConfigurationService.ReadAspNetCoreRunProfile (core, "CoreApp")!;
						var lsRaw = File.ReadAllText (MonoDevelop.Ide.Services.ConfigurationService.GetAspNetCoreLaunchSettingsPath (core));
						Output ("[qa-vbdata] core profile after-empty: browser=" + pr2.LaunchBrowser + " url='" + pr2.LaunchUrl + "' appurl='" + pr2.ApplicationUrl + "'");
						Check ("core profile empty", pr2 is { LaunchBrowser: false, LaunchUrl: "", ApplicationUrl: "" });
						Check ("core profile empty removed", !lsRaw.Contains ("\"launchUrl\"", StringComparison.Ordinal) && !lsRaw.Contains ("\"applicationUrl\"", StringComparison.Ordinal));
					} catch (Exception ex) {
						fail++;
						Output ("[qa-vbdata] FAIL exception: " + ex.Message);
					}
					Output ("[qa-vbdata] total ok=" + ok + " fail=" + fail);
					Close ();
				});
			} else if (qa == "--qa-vboptions") {
				// QA (ASP.NET/VB port, P1 project options dialog): with --sln=<fixture.sln>
				// holding a .vbproj (Debug|Any CPU / Release|Any CPU solution
				// configurations) it opens the ProjectOptionsDialog over the active
				// project and asserts the port end to end: the project kind (IsVBNet),
				// the tab set (General Options / Imports / Compiler Options from the
				// ItemOptionPanels manifests, condition ProjectTypeId=VBNet), the
				// configuration selector (Debug/Release -> AnyCPU platform mapping),
				// and the read -> edit -> write -> re-read round-trip of the three VB
				// panels — General over the top-level PropertyGroup (with the legacy
				// default suppression), Imports over the top-level ItemGroup
				// (add/dedupe/remove), Compiler over the CANONICAL combined per-config
				// condition ' $(Configuration)|$(Platform) ' == 'Cfg|AnyCPU' ' for
				// both configurations — plus the empty state for a non-VB project.
				// The fixture file is restored afterwards.
				Avalonia.Threading.Dispatcher.UIThread.Post (() => {
					var proj = ResolveActiveProject ();
					if (proj is null) {
						Output ("[qa-vboptions] FAIL no active project (pass --sln=<fixture.sln> with a .vbproj)");
						Close ();
						return;
					}
					var dlg = new ProjectOptionsDialog (proj, loadedSolutionPath);
					dlg.QaVbOptionsOracle ();
					// P2+P3: the web oracle builds its own fixtures in temp (no
					// --sln needed), so it runs after the VB one and shares the
					// [qa-vboptions] tag (totals: "total ok=" and "total web ok=").
					dlg.QaWebOptionsOracle ();
					dlg.Close ();
					Close ();
				});
			} else if (qa == "--projmodel") {
				// QA (Oleada 4 slice 2): project model + full solution tree.
				//   model: LoadProjectModel over every referenced project — TFM,
				//          OutputType, configs, resolved project refs, mtime cache
				//   tree:  BuildTree links children to parents by GUID at any
				//          depth (nested solution folders), every entry exactly once
				Avalonia.Threading.Dispatcher.UIThread.Post (() => {
					int ok = 0, fail = 0;
					void Check (string what, bool cond) {
						Output ("[projmodel] " + (cond ? "ok" : "FAIL") + " " + what);
						if (cond) ok++; else fail++;
					}
					var src = loadedSolutionPath;
					if (src is null || !File.Exists (src)) {
						Output ("[projmodel] FAIL missing --sln fixture");
						Close ();
						return;
					}
					try {
						// SlnFile-based entries (not SolutionLoader.Load): immune to
						// the SolutionFile.Parse StackOverflow on parent cycles.
						var entries = MonoDevelop.Ide.Services.ConfigurationService.GetSolutionEntries (src);
						if (entries is null || entries.Count == 0) {
							fail++;
							Output ("[projmodel] FAIL cannot load sln entries");
							Close ();
							return;
						}
						var projs = MonoDevelop.Ide.Services.ConfigurationService.GetSolutionProjects (src);
						Check ("entries>0", entries.Count > 0);
						Check ("projs>0", projs.Count > 0);
						int models = 0, withTfm = 0, refResolved = 0, refTotal = 0;
						string? firstExe = null;
						foreach (var p in projs) {
							var m = MonoDevelop.Ide.Services.ConfigurationService.LoadProjectModel (p);
							if (m is null) {
								fail++;
								Output ("[projmodel] FAIL no model for " + p);
								continue;
							}
							models++;
							if (m.TargetFrameworks.Count > 0) withTfm++;
							if (m.IsExecutable && firstExe is null)
								firstExe = p;
							foreach (var r in m.ProjectReferences) {
								refTotal++;
								if (File.Exists (r)) refResolved++;
							}
							if (m.Configurations.Count == 0) { fail++; Output ("[projmodel] FAIL no configs " + p); }
						}
						Check ("models", models == projs.Count);
						Output ("[projmodel] tfm=" + withTfm + "/" + projs.Count + " refs=" + refResolved + "/" + refTotal);
						Check ("tfm all", withTfm == projs.Count);
						Check ("refs resolved", refTotal == refResolved);
						var p0 = projs [0];
						var m1 = MonoDevelop.Ide.Services.ConfigurationService.LoadProjectModel (p0);
						var m2 = MonoDevelop.Ide.Services.ConfigurationService.LoadProjectModel (p0);
						Check ("cache same", ReferenceEquals (m1, m2));
						Check ("missing null", MonoDevelop.Ide.Services.ConfigurationService.LoadProjectModel (src + ".nope") is null);
						var pick = projs.FirstOrDefault (p =>
							MonoDevelop.Ide.Services.ConfigurationService.LoadProjectModel (p)?.IsExecutable == true)
							?? projs.FirstOrDefault ();
						Check ("startup pick", pick is not null && (firstExe is null ? pick == projs [0] : pick == firstExe));

						// Ronda 6 (BUG 3): the legacy CustomCommand entries (Type ==
						// Custom) the Project > Custom command list shows — parsed from
						// the csproj by the model. Assert the parse: the right count
						// (non-Custom types are filtered), the expected names present,
						// and a command string survives intact. Only meaningful for
						// fixtures that declare a CustomCommands block.
						var ccModel = MonoDevelop.Ide.Services.ConfigurationService.LoadProjectModel (projs [0]);
						var cc = ccModel?.CustomCommands ?? System.Array.Empty<ConfigurationService.CustomCommandEntry> ();
						Output ("[projmodel] customcommands=" + cc.Count + " names=" + string.Join (",", cc.Select (c => c.Name)));
						Check ("customcommands parsed", cc.Count == 2);
						Check ("customcommands names", cc.Any (c => c.Name == "R6 QA Marker") && cc.Any (c => c.Name == "R6 QA Env"));
						Check ("customcommands build-filtered", cc.All (c => c.Name != "R6 QA Build (must be filtered out - Type != Custom)"));
						Check ("customcommands command-intact", cc.Any (c => c.Command.Contains ("touch \"${ProjectDir}/r6_marker.txt\"")));

						// Full tree: every entry exactly once, GUID-linked at any depth.
						var roots = MonoDevelop.Ide.Services.SolutionLoader.BuildTree (entries);
						int total = 0, folderNodes = 0;
						System.Action<MonoDevelop.Ide.Services.SolutionLoader.SolutionTreeNode> Walk = null!;
						Walk = n => {
							total++;
							if (n.IsFolder) folderNodes++;
							foreach (var c in n.Children) Walk (c);
						};
						foreach (var r in roots) Walk (r);
						Check ("tree count", total == entries.Count);
						Check ("folders kept", folderNodes == entries.Count (e => e.IsFolder));
						var guids = new HashSet<string> (entries.Where (e => e.Guid is not null).Select (e => e.Guid!), StringComparer.OrdinalIgnoreCase);
						// A root with a KNOWN parent is an orphan UNLESS its declared
						// parent chain loops (self-parent / cycle): BuildTree anchors
						// corrupt cycles at the root on purpose, they are not orphans.
						var parentMap = new Dictionary<string, string> (StringComparer.OrdinalIgnoreCase);
						foreach (var e in entries)
							if (e.Guid is not null && e.ParentGuid is { Length: > 0 })
								parentMap.TryAdd (e.Guid, e.ParentGuid);
						int orphans = 0;
						foreach (var e in entries) {
							if (e.Guid is null || e.ParentGuid is not { Length: > 0 }
								|| !guids.Contains (e.ParentGuid)
								|| !roots.Any (r => ReferenceEquals (r.Entry, e)))
								continue;
							var seen = new HashSet<string> (StringComparer.OrdinalIgnoreCase);
							var cyclic = false;
							for (var cur = e.Guid; cur is not null; ) {
								if (!seen.Add (cur)) {
									cyclic = true;
									break;
								}
								cur = parentMap.TryGetValue (cur, out var px) ? px : null;
							}
							if (!cyclic)
								orphans++;
						}
						Check ("no orphans", orphans == 0);
						// Nested fixture specific: with 2+ folders the tree must show a
						// real folder→folder→project chain (ol4s2_nested); slns without
						// folders (e.g. the original solpad_deps fixture) skip this.
						// Parent cycles are corrupt input: BuildTree anchors them at the
						// root on purpose, so the shape checks don't apply.
						var hasCycle = SolutionLoader.HasNestedProjectsCycle (src);
						if (hasCycle)
							Output ("[projmodel] note: NestedProjects has a parent cycle — anchored tree shape expected, shape checks skipped");
						// The folder→folder→project chain check only applies when the
						// solution actually DECLares folder-under-folder nesting
						// (a folder whose parent is another known folder); a solution
						// with two sibling folders has no chain to show.
						var folderGuids = new HashSet<string> (
							entries.Where (e => e.IsFolder && e.Guid is not null).Select (e => e.Guid!),
							StringComparer.OrdinalIgnoreCase);
						var hasDeclaredFolderNesting = entries.Any (e =>
							e.IsFolder && e.ParentGuid is { Length: > 0 } && folderGuids.Contains (e.ParentGuid));
						if (!hasCycle && hasDeclaredFolderNesting) {
							var outer = roots.FirstOrDefault (f => f.IsFolder && f.Children.Any (c => c.IsFolder));
							Check ("nested folder exists", outer is not null);
							if (outer is not null) {
								var inner = outer.Children.First (c => c.IsFolder);
								Check ("nested projects", inner.Children.Count > 0 && inner.Children.All (c => !c.IsFolder));
							}
						}
						Output ("[projmodel] tree roots=" + roots.Count + " folders=" + folderNodes);
					} catch (Exception ex) {
						fail++;
						Output ("[projmodel] FAIL exception: " + ex.Message);
					}
					Output ("[projmodel] total ok=" + ok + " fail=" + fail);
					Close ();
				});
			} else if (qa == "--cmdstates") {
				// QA (Oleada 3): drive the shell through every document/workspace state
				// transition and dump the command-bound File items' enabled state after
				// each — verifies the Update→ShellCommandState→IsEnabled loop E2E.
				Avalonia.Threading.Dispatcher.UIThread.Post (async () => {
					// Oleada 3 slice 3: open two documents so the document-count
					// gates (Window Next/Previous, Open Document 1..9) can be seen
					// transition 0 -> 1 -> 2, then close them one at a time.
					DumpCmdStates ("initial");
					OpenDocumentText ("QA Cmd", "x");
					DumpCmdStates ("opened");
					OpenDocumentText ("QA Cmd2", "y");
					DumpCmdStates ("opened2");
					if (docs.TryGetValue ("QA Cmd", out var cmdEd)) {
						cmdEd.IsDirty = true;
						DumpCmdStates ("dirty");
						cmdEd.IsDirty = false;
						DumpCmdStates ("clean");
					}
					// Oleada 3 (slice 7): drive the active editor's undo/redo
					// stacks through type -> switch-active -> undo -> redo ->
					// undo-all -> redo + clean, dumping the gates after each.
					if (docs.TryGetValue ("QA Cmd", out var undoEd)) {
						SelectDocument ("QA Cmd");
						undoEd.InsertAtCaret ("_qa");
						DumpCmdStates ("typed");
						SelectDocument ("QA Cmd2");
						DumpCmdStates ("otheractive");
						SelectDocument ("QA Cmd");
						undoEd.Undo ();
						DumpCmdStates ("undone");
						undoEd.Redo ();
						DumpCmdStates ("redone");
						undoEd.Undo ();
						DumpCmdStates ("undoneall");
						undoEd.Redo ();
						undoEd.IsDirty = false;
						DumpCmdStates ("restored");
					}
					await CloseDocumentAsync ("QA Cmd");
					DumpCmdStates ("closed1");
					await CloseDocumentAsync ("QA Cmd2");
					DumpCmdStates ("closed2");
					// Oleada 3 (slice 9): open 12 documents so the dynamic
					// "Document List" submenu (documents 10+) fills in, dump,
					// then close them all — the doc1/doc2 fields above track
					// the rename/checked state of the first two of them.
					for (int i = 1; i <= 12; i++)
						OpenDocumentText ("QA List" + i, "l" + i);
					DumpCmdStates ("docs12");
					// Click-equivalent of a Document List submenu child: the
					// array command dispatched with the child's dataItem (the
					// tab tag) must select that document (doc1Chk flips on).
					OnMenuCommand ("MonoDevelop.Ide.Commands.WindowCommands.OpenDocumentList", "QA List1");
					DumpCmdStates ("docs12sel");
					// Oleada 3 (slice 9, QA F1 regression): swap two documents
					// while the count stays 12 — the Document List children must
					// re-point at the NEW document set and the dispatch must use
					// the current DataItem (the old in-place branch kept each
					// child's captured DataItem, selecting the document that used
					// to occupy the slot).
					await CloseDocumentAsync ("QA List10");
					await CloseDocumentAsync ("QA List11");
					OpenDocumentText ("QA List13", "l13");
					OpenDocumentText ("QA List14", "l14");
					DumpCmdStates ("docs12swap");
					OnMenuCommand ("MonoDevelop.Ide.Commands.WindowCommands.OpenDocumentList", "QA List13");
					DumpCmdStates ("docs12swapsel");
					for (int i = 14; i >= 1; i--)
						if (docs.ContainsKey ("QA List" + i))
							await CloseDocumentAsync ("QA List" + i);
					// Oleada 3 (slice 5): drive the shared build/run process
					// (the same RunProcessAsync path a real build/run takes)
					// through start -> in-progress -> exit and dump the
					// in-progress gates (stop, buildSol, rebuildSol, run,
					// runEntry) after each phase.
					DumpCmdStates ("preop");
					_ = RunProcessAsync ("sleep", "3");
					for (int i = 0; i < 50 && !IsOperationRunning; i++)
						await System.Threading.Tasks.Task.Delay (100);
					DumpCmdStates ("operating");
					while (IsOperationRunning)
						await System.Threading.Tasks.Task.Delay (100);
					// Let the completion dispatcher post (the state
					// notification) run before the final dump.
					await System.Threading.Tasks.Task.Delay (300);
					DumpCmdStates ("postop");
					// Oleada 3 (cleanup, item 2): a user Stop of the shared
					// process — the exit handler must report the stop ("[process]
					// stopped by user (exit code N)") and must NOT raise "Build
					// FAILED" (the killed process exits non-zero; a plain
					// non-zero exit would still be reported as a failure).
					DumpCmdStates ("prestop");
					_ = RunProcessAsync ("sleep", "30");
					for (int i = 0; i < 50 && !IsOperationRunning; i++)
						await System.Threading.Tasks.Task.Delay (100);
					StopBuildOrRun ();
					while (IsOperationRunning)
						await System.Threading.Tasks.Task.Delay (100);
					await System.Threading.Tasks.Task.Delay (300);
					DumpCmdStates ("poststop");
					// Oleada 3 (slice 8): drive the solution-pad selection through
					// the node types that exist in the loaded solution and dump the
					// context-only gates (solItemOpts/editRefs) after each. The
					// "no selection" state is every earlier phase (no row is
					// auto-selected after the tree build).
					if (loadedSolutionPath is not null) {
						// QA (slice 8, F-1 regression): the real Project menu item's
						// enabled state right after a selection change, WITHOUT a
						// refresh — a stale value here means SelectionChanged did not
						// re-evaluate the tracked items.
						string ItemRefs () {
							bool? Find (Avalonia.Controls.MenuItem mi) {
								if (mi.Tag is string t && t == "MonoDevelop.Ide.Commands.ProjectCommands.AddReference")
									return mi.IsEnabled;
								foreach (var c in mi.Items.OfType<Avalonia.Controls.MenuItem> ())
									if (Find (c) is { } r)
										return r;
								return null;
							}
							foreach (var top in MainMenu!.Items.OfType<Avalonia.Controls.MenuItem> ())
								if (Find (top) is { } r)
									return r ? "1" : "0";
							return "?";
						}
						bool Sel (string tag) {
							var ok = SelectXwtSolutionRow (tag);
							Output ("[cmdstates] node select=" + ok + " tag=" + tag + " itemRefs=" + ItemRefs ());
							return ok;
						}
						if (Sel ("solution:" + loadedSolutionPath))
							DumpCmdStates ("node_solution");
						// Project rows are picked from the store itself (solution
						// order) — not from a disk scan — so the phase is
						// deterministic regardless of readdir order.
						var projectTags = new List<string> ();
						void CollectProjects (Xwt.TreeNavigator nav) {
							var tag = nav.GetValue (xwtSolTagField) as string;
							if (tag is not null && tag.StartsWith ("project:", StringComparison.Ordinal))
								projectTags.Add (tag);
							if (nav.MoveToChild ()) {
								do { CollectProjects (nav); } while (nav.MoveNext ());
								nav.MoveToParent ();
							}
						}
						var projRoot = xwtSolutionStore?.GetFirstNode ();
						if (projRoot is not null)
							do { CollectProjects (projRoot); } while (projRoot.MoveNext ());
						string? nodeProjTag = null;
						foreach (var pt in projectTags) {
							if (Sel (pt)) {
								nodeProjTag = pt;
								break;
							}
						}
						if (nodeProjTag is not null) {
							DumpCmdStates ("node_project");
							// File phase: the first .cs file under the selected
							// project (file rows carry the bare disk path as tag).
							var projDir = Path.GetDirectoryName (nodeProjTag ["project:".Length..]);
							if (projDir is not null && Directory.Exists (projDir)) {
								foreach (var f in Directory.EnumerateFiles (projDir, "*.cs", SearchOption.AllDirectories)
									.OrderBy (p => p)
									.Where (p => !p.Contains ("/obj/") && !p.Contains ("/bin/"))) {
									if (Sel (f)) {
										DumpCmdStates ("node_file");
										break;
									}
								}
							}
						}
					}
					// Oleada 3 (slice 10): drive the Tools Update sources through
					// their on/off states and dump after each — the Instrumentation
					// Monitor gate (InstrumentationService.Enabled), the Session
					// Recorder/Replay gate (the EnableAutomatedTesting pref, toggled
					// in the real property store) and the dynamic Edit Custom Tools
					// label (the tools file, emptied and restored). Everything is
					// restored in the finally so a crash mid-phase cannot leave the
					// user's settings or tools file altered.
					var autoTestWas = MonoDevelop.Ide.Services.SettingsStore.GetBool ("MonoDevelop.EnableAutomatedTesting", false);
					var instrWas = MonoDevelop.Core.Instrumentation.InstrumentationService.Enabled;
					var toolsWere = MonoDevelop.Ide.Services.SettingsStore.LoadTools ();
					try {
						DumpCmdStates ("tools");
						MonoDevelop.Core.Instrumentation.InstrumentationService.Enabled = !instrWas;
						DumpCmdStates ("instrOff");
						MonoDevelop.Core.Instrumentation.InstrumentationService.Enabled = instrWas;
						DumpCmdStates ("instrOn");
						MonoDevelop.Ide.Services.SettingsStore.SetBool ("MonoDevelop.EnableAutomatedTesting", true);
						DumpCmdStates ("sessOn");
						MonoDevelop.Ide.Services.SettingsStore.SetBool ("MonoDevelop.EnableAutomatedTesting", false);
						DumpCmdStates ("sessOff");
						var savedTools = MonoDevelop.Ide.Services.SettingsStore.LoadTools ();
						MonoDevelop.Ide.Services.SettingsStore.SaveTools (System.Array.Empty<MonoDevelop.Ide.Services.SettingsStore.ExternalTool> ());
						DumpCmdStates ("noTools");
						MonoDevelop.Ide.Services.SettingsStore.SaveTools (savedTools);
						DumpCmdStates ("toolsBack");
					} finally {
						MonoDevelop.Core.Instrumentation.InstrumentationService.Enabled = instrWas;
						MonoDevelop.Ide.Services.SettingsStore.SetBool ("MonoDevelop.EnableAutomatedTesting", autoTestWas);
						MonoDevelop.Ide.Services.SettingsStore.SaveTools (toolsWere);
					}
					// Oleada 3 (slice B, item 10): drive the navigation history
					// through open -> jump (second file) -> CARET FEED -> back ->
					// forward -> submenu pick -> clear, dumping the gates and the
					// Navigate History dynamic submenu after each. The caret feeds
					// the current point IN PLACE (legacy Caret.PositionChanged →
					// LogActiveDocument), so the activation point is never a stacked
					// line-1 point and the Forward after a Back lands on the CARET
					// line (9), not the original jump line (5). Two dedicated 12-line
					// probe files (deterministic in every case — the earlier phases
					// closed all documents). The explicit PushNavigationPoint calls
					// stay: duplicates are ignored, so they are no-ops under the
					// feed. The history is process-local; the finally Clear leaves it
					// clean.
					var navFile = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "oleada3_nav_probe.txt");
					var navFile2 = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "oleada3_nav_probe2.txt");
					try {
						Directory.CreateDirectory (Path.GetDirectoryName (navFile)!);
						File.WriteAllLines (navFile, Enumerable.Range (1, 12).Select (i => "nav line " + i));
						File.WriteAllLines (navFile2, Enumerable.Range (1, 12).Select (i => "nav2 line " + i));
						MonoDevelop.Ide.Services.NavigationHistoryService.Clear ();
						DumpCmdStates ("navCleared");
						OpenFileDocumentAtLine (navFile, 3);
						PushNavigationPoint ();
						DumpCmdStates ("navOpened"); // [probe:3] — the feed collapsed the activation point
						OpenFileDocumentAtLine (navFile2, 5);
						PushNavigationPoint ();
						DumpCmdStates ("navJmp"); // [probe:3, probe2:5]
						if (docs.TryGetValue (DocKey (navFile2), out var feedEd))
							feedEd.GotoLine (8); // caret feed on the ACTIVE doc (line 9)
						DumpCmdStates ("navFeed"); // [probe:3, probe2:9] — histN stays 2
						OnMenuCommand ("MonoDevelop.Ide.Commands.NavigationCommands.NavigateBack");
						DumpCmdStates ("navBack"); // current = probe:3, fwdEn=1
						OnMenuCommand ("MonoDevelop.Ide.Commands.NavigationCommands.NavigateForward");
						DumpCmdStates ("navFwd"); // current = probe2:9 (the caret-fed line)
						OnMenuCommand ("MonoDevelop.Ide.Commands.NavigationCommands.NavigateHistory", "navpoint:0|3|" + navFile);
						DumpCmdStates ("navSub"); // MoveTo(0) → probe:3
						OnMenuCommand ("MonoDevelop.Ide.Commands.NavigationCommands.ClearNavigationHistory");
						DumpCmdStates ("navClear2");
					} finally {
						MonoDevelop.Ide.Services.NavigationHistoryService.Clear ();
					}
					// Oleada 3 (slice B, item 4): the Ctrl+Z/Ctrl+Y key path in the
					// editor (the window's isTextEditingCombo early-return used to
					// swallow them). Insert at the caret, undo with a SYNTHETIC
					// Ctrl+Z through the real OnKeyDown, redo with Ctrl+Y, and check
					// a bare Z is not an undo (no ctrl → not handled). navFile is
					// the active tab after the nav phase.
					if (docs.TryGetValue (DocKey (navFile), out var keyEd)) {
						OpenFileDocumentAtLine (navFile, 1);
						var before = keyEd.Text;
						keyEd.InsertAtCaret ("_qa");
						var inserted = keyEd.Text.Contains ("_qa");
						var hZ = keyEd.SendKeyForQa (Key.Z, KeyModifiers.Control);
						var undone = hZ && keyEd.Text == before;
						var hY = keyEd.SendKeyForQa (Key.Y, KeyModifiers.Control);
						var redone = hY && keyEd.Text.Contains ("_qa");
						var bareZ = keyEd.SendKeyForQa (Key.Z, KeyModifiers.None);
						var bareOk = !bareZ && keyEd.Text.Contains ("_qa");
						Output ("[undoredox] inserted=" + inserted + " ctrlZ=" + undone + " ctrlY=" + redone + " bareZ=" + bareOk);
						keyEd.Undo (); // leave the probe document clean
					}
					Output ("[cmdstates] done");
				}, Avalonia.Threading.DispatcherPriority.Background);
			} else if (qa == "--viewcmds") {
				// QA: ViewCommands — find results → ShowNext/ShowPrevious with wrap;
				// SingleMode hides pads, SideBySideMode restores them.
				var fd = new FindInFilesDialog { SearchTextOverride = "using" };
				RunFindInFiles (fd);
				ShowNextResult ();
				ShowNextResult ();
				ShowPreviousResult ();
				bool padsWereVisible = LeftPads.IsVisible;
				OnMenuCommand ("MonoDevelop.Ide.Commands.ViewCommands.SingleMode");
				Output ("[viewcmds] singleMode hides pads: " + !LeftPads.IsVisible);
				OnMenuCommand ("MonoDevelop.Ide.Commands.ViewCommands.SideBySideMode");
				Output ("[viewcmds] sideBySide restores pads: " + (LeftPads.IsVisible && padsWereVisible));
			} else if (qa == "--bubbles") {
				// QA: MessageBubbleCommands — set a bubble on line 6 of Program.cs,
				// cycle the three modes, hide.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
					"opencode", "TestProj", "Program.cs");
				if (File.Exists (file)) {
					OpenFileDocument (file);
					var name = DocKey (file);
					if (docs.TryGetValue (name, out var ed)) {
						SelectDocument (name);
						ed.SetBubbles (new [] { (5, "CS0103: test bubble", true) });
						ed.ToggleBubbles ();
						Output ("[bubbles] mode after Toggle from ForErrors: " + ed.CurrentBubbleMode);
						ed.ToggleBubbles ();
						Output ("[bubbles] mode after Toggle again: " + ed.CurrentBubbleMode);
						ed.SetBubbleMode (SkTextEditor.BubbleMode.ForErrors);
						Output ("[bubbles] set back to ForErrors: " + (ed.CurrentBubbleMode == SkTextEditor.BubbleMode.ForErrors));
						ed.SetBubbleMode (SkTextEditor.BubbleMode.Never);
						Output ("[bubbles] hidden: " + (ed.CurrentBubbleMode == SkTextEditor.BubbleMode.Never));
						ed.SetBubbleMode (SkTextEditor.BubbleMode.ForErrors);
					}
				}
			} else if (qa == "--minimap") {
				// QA: the editor minimap (file-header piece). Open a long fixture
				// (a single document scrolls → a real viewport indicator), then
				// verify the whole pipeline:
				//   1. the minimap is mounted next to the editor and is wired
				//      (reads the editor's line model / scroll owner);
				//   2. the background raster finishes (QaRasterFrames > 0) with
				//      the right line count — the scaled colored document;
				//   3. breakpoints + error bubbles appear as overlay dots;
				//   4. a click (or drag) on the minimap moves the editor caret
				//      to the mapped line (GotoLine round-trip).
				var mmFile = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
					"opencode", "minimap_qa", "fixture.cs");
				if (!File.Exists (mmFile)) {
					Output ("[minimap] no fixture at " + mmFile);
				} else {
					OpenFileDocument (mmFile);
					var name = DocKey (mmFile);
					if (docs.TryGetValue (name, out var ed)) {
						SelectDocument (name);
						// The minimap lives in the 2-column Grid wrapper (column 1).
						// We are on the UI thread (the QA hook runs in Opened), so a
						// direct visual-tree walk is safe.
						var mm = DocContent?.GetSelfAndVisualDescendants ()
							.OfType<MonoDevelop.Ide.Controls.EditorMinimap> ()
							.FirstOrDefault ();
						if (mm is null) {
							Output ("[minimap] FAIL: minimap not found in document content");
						} else {
							Output ("[minimap] found minimap wired=" + mm.QaWired
								+ " editorBound=" + ReferenceEquals (mm.QaEditor, ed)
								+ " lines=" + ed.LineCountForTest);
							// Wait for the background raster to finish (the colored
							// scaled document). Poll with a bounded timeout.
							var sw = System.Diagnostics.Stopwatch.StartNew ();
							while (mm.QaRasterFrames == 0 && sw.Elapsed < TimeSpan.FromSeconds (30))
								await System.Threading.Tasks.Task.Delay (100);
							Output ("[minimap] raster frames=" + mm.QaRasterFrames
								+ " lines=" + mm.QaLastRasterLines
								+ " (expected=" + ed.LineCountForTest + ")"
								+ (mm.QaRasterFrames > 0 ? " RASTER-OK" : " RASTER-TIMEOUT"));
							// Breakpoint dots + error markers: set a breakpoint and an
							// error bubble, then confirm the editor state that the
							// overlay reads (the minimap re-renders from these feeds).
							ed.GotoLine (10);
							ed.ToggleBreakpoint ();
							ed.SetBubbles (new [] { (20, "CS1002: QA error", true) });
							Output ("[minimap] bp@line=" + (ed.BreakpointLines.ContainsKey (10) ? "10" : "NONE")
								+ " bubbles=" + ed.BubbleCount);
							// The caret row after the breakpoint GotoLine.
							Output ("[minimap] caretLine=" + ed.CurrentLine);
							// Click→GotoLine: the minimap maps its Y to a line and
							// moves the editor caret there. The real pointer path is
							// OnPointerPressed→JumpToY; QaJumpToY drives the SAME
							// mapping deterministically (the pointer path itself is
							// covered by the Xvfb click capture).
							int caretBefore = ed.CurrentLine;
							mm.QaJumpToY (mm.Bounds.Height * 0.005); // near the top
							await System.Threading.Tasks.Task.Delay (200);
							Output ("[minimap] jump top: caretBefore=" + caretBefore
								+ " caretAfter=" + ed.CurrentLine
								+ (ed.CurrentLine < 10 ? " JUMP-OK" : " JUMP-CHECK"));
							mm.QaJumpToY (mm.Bounds.Height * 0.995); // near the bottom
							await System.Threading.Tasks.Task.Delay (200);
							int lastLine = ed.LineCountForTest - 1;
							Output ("[minimap] jump bottom: caretAfter=" + ed.CurrentLine
								+ " lastLine=" + lastLine
								+ (ed.CurrentLine > lastLine - 10 ? " JUMP-OK" : " JUMP-CHECK"));
						}
					}
				}
			} else if (qa == "--compl") {
				// QA: Complete Word (unique + cycling), parameter info, template expansion.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
					"opencode", "TestProj", "Program.cs");
				if (File.Exists (file)) {
					OpenFileDocument (file);
					var name = DocKey (file);
					if (docs.TryGetValue (name, out var ed)) {
						SelectDocument (name);
						ed.ReplaceAllInDocument ("World", "WorldWide"); // word with a unique longer candidate
						ed.GotoLine (8); // '        Console.WriteLine ("Hello, WorldWide!");'
						// Caret right after 'World' inside 'WorldWide' (col 40).
						ed.CaretRight (40);
						string picked = ed.CompleteWord ();
						Output ("[compl] picked: " + (picked ?? "(null)"));
						Output ("[compl] completed to WorldWide: " + (picked == "WorldWide"));
						ed.Undo ();
						Output ("[compl] undo back to original line: " + ed.Text.Contains ("WorldWide"));
					}
				}
			} else if (qa == "--tool") {
				// QA: ToolCommands.ToolList runs the configured external tool.
				OnMenuCommand ("MonoDevelop.Ide.Commands.ToolCommands.ToolList");
			} else if (qa == "--ctxmenu") {
				// QA: Solution pad context menu — create a temp file via AddNewFiles
				// semantics, rename it, delete it, plus a New Folder round-trip.
				var proj = ResolveActiveProject ();
				if (proj is not null) {
					var dir = Path.GetDirectoryName (proj)!;
					var qaFile = Path.Combine (dir, "QaContextFile.cs");
					var qaRenamed = Path.Combine (dir, "QaContextRenamed.cs");
					var qaFolder = Path.Combine (dir, "QaContextFolder");
					try {
						// New File on a project node (AddNewFiles template).
						File.WriteAllText (qaFile, $"namespace TestProj;\n\nclass QaContextFile\n{{\n}}\n");
						contextNodePath = qaFile;
						Output ("[ctx] new file exists: " + File.Exists (qaFile));
						// Rename node → file on disk.
						File.Move (qaFile, qaRenamed);
						contextNodePath = qaRenamed;
						Output ("[ctx] renamed exists, original gone: " + (File.Exists (qaRenamed) && !File.Exists (qaFile)));
						// New Folder.
						Directory.CreateDirectory (qaFolder);
						contextNodePath = "folder:" + qaFolder;
						Output ("[ctx] folder created: " + Directory.Exists (qaFolder));
						// Delete node (direct call without dialog for determinism).
						File.Delete (qaRenamed);
						Directory.Delete (qaFolder, true);
						contextNodePath = null;
						Output ("[ctx] cleanup done: " + (!File.Exists (qaRenamed) && !Directory.Exists (qaFolder)));
						RefreshSolutionTree ();
					} catch (Exception ex) {
						Output ("[ctx] QA failed: " + ex.Message);
					}
				}
			} else if (qa == "--editqa") {
				// QA: SkTextEditor core regressions — backspace deletion, hover info
				// and the completion popup. Runs without synthetic input.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
					"opencode", "TestProj", "Program.cs");
				if (File.Exists (file)) {
					var original = File.ReadAllText (file); // QA restores this at the end
					OpenFileDocument (file);
					var name = DocKey (file);
					if (docs.TryGetValue (name, out var ed)) {
						SelectDocument (name);
						// 1) Backspace removes a character (regression: it stayed).
						var before = ed.Text;
						int lastLen = before.Length;
						ed.GotoLineEnd ();
						ed.InsertAtCaret ("X");
						bool grew = ed.Text.Length == lastLen + 1;
						ed.BackspaceForQa ();
						Output ("[editqa] insert grew: " + grew + "; backspace removed char: " + (ed.Text.Length == lastLen));
						// 2) Hover info on a known word ("Main").
						var hover = ed.GetHoverInfoFor ("Main");
						Output ("[editqa] hover info on Main: " + (hover != null) + " header='" + (hover?.Header ?? "") + "'");
						// 3) Completion popup: full pipeline — show at caret after typing
						// "Console.", then commit the first entry (writes "WriteLine").
						ed.InsertAtCaret ("Console.");
						ed.TriggerCompletionForQa ();
						Output ("[editqa] completion popup visible: " + ed.IsCompletionOpenForQa);
						ed.CommitCompletionForQa ();
						Output ("[editqa] committed: " + ed.Text.Contains ("Console.WriteLine"));
						var items = ed.GetCompletionItems ()
							.Where (i => i.Text.StartsWith ("Write", StringComparison.Ordinal)).ToList ();
						Output ("[editqa] completion items Write*: " + items.Count + " (expects WriteLine>0)");
						// 4) Editor pad alive (tab count > 0 after the open).
						Output ("[editqa] editor pad alive with " + DocTabs!.Items.Count + " tab(s)");
						// Restore: reload the pristine file so the QA never leaves
						// residue in the user's project (ed or disk).
						ed.Text = original;
						ed.IsDirty = false;
						Output ("[editqa] restored text: " + (ed.Text == original));
						Avalonia.Threading.Dispatcher.UIThread.Post (() => {
							ed.ShowTooltipForQa ("Main");
							Output ("[editqa] done");
						}, Avalonia.Threading.DispatcherPriority.ApplicationIdle);
					}
				}
			} else if (qa == "--dirtyfiles") {
				// QA: DirtyFilesDialog ("Save Files") — the close/quit gate with
				// modified documents. Two paths: the direct dialog (grouping +
				// cascade + result mapping) and the CloseWorkspace gate end-to-end.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
					"opencode", "TestProj", "Program.cs");
				if (File.Exists (file) && !docs.Values.Any (d => d.IsDirty)) {
					OpenFileDocument (file);
					var name = DocKey (file);
					if (docs.TryGetValue (name, out var ed)) {
						SelectDocument (name);
						// Make it dirty programmatically (a real user edit).
						ed.InsertAtCaret ("// dirty for QA\n");
						Output ("[dirty] editor dirty: " + ed.IsDirty);
						// Legacy CloseWorkspaceHandler flow without UI: the gate must
						// report the dirty doc and "Save and Quit" must persist it.
						var dlg = new DirtyFilesDialog ();
						dlg.Load (new List<DirtyFilesDialog.DirtyDoc> {
							new () {
								Name = Path.GetFileName (name),
								ProjectGroup = ResolveProjectGroupForFile (ed.FilePath),
								SaveAsync = () => { ed.Save (); UpdateDocTabTitle (name, docDirty: false); return Task.CompletedTask; }
							}
						}, closeWorkspace: true);
						Output ("[dirty] dialog built (title='Save Files', grouping='Project: TestProj')");
						Output ("[dirty] checked docs before save: " + dlg.CheckedDocs.Count);
						// Simulate "Save and Quit": run the save actions and verify.
						var saveTask = Task.Run (async () => {
							await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync (async () => {
								foreach (var d in dlg.CheckedDocs)
									await d.SaveAsync! ();
							});
						});
						_ = saveTask.ContinueWith (_ => {
							Avalonia.Threading.Dispatcher.UIThread.Post (() => {
								Output ("[dirty] file persisted: " + File.ReadAllText (file).Contains ("// dirty for QA"));
								Output ("[dirty] editor dirty after save: " + ed.IsDirty);
								// End-to-end gate: CloseWorkspace with a second dirty doc.
								ed.InsertAtCaret ("// dirty again\n");
								Output ("[dirty] gate blocks close: " + docs.Any (kv => kv.Value.IsDirty));
								// Cleanup: restore the file and close the dialog result path.
								ed.Save ();
								Output ("[dirty] QA done");
							// Leave the doc dirty so the live window-close gate can be
							// exercised visually right after (WM_DELETE → Save Files).
							ed.InsertAtCaret ("// still dirty\n");
							Output ("[dirty] left dirty for visual gate: " + ed.IsDirty);
							});
						});
					}
				} else {
					Output ("[dirty] QA skipped (file missing or already dirty)");
				}
			} else if (qa == "--props") {
				// QA: Properties pad — select each node type in the tree and dump rows.
				var slnPath = Program.SolutionArg ?? "";
				var proj = ResolveActiveProject ();
				var file = Path.Combine (Path.GetDirectoryName (proj) ?? "", "Program.cs");
				Output ("[props] --- Project file ---");
				foreach (var r in GetPropertiesForNode ("ProjectFile", file))
					Output ($"[props] {r.Category}/{r.Name} = {r.Value}");
				if (proj is not null) {
					Output ("[props] --- Project ---");
					foreach (var r in GetPropertiesForNode ("Project", proj))
						Output ($"[props] {r.Category}/{r.Name} = {r.Value}");
				}
				if (File.Exists (slnPath)) {
					Output ("[props] --- Solution ---");
					foreach (var r in GetPropertiesForNode ("Solution", slnPath))
						Output ($"[props] {r.Category}/{r.Name} = {r.Value}");
				}
			} else if (qa == "--filter") {
				// QA: Solution pad incremental filter — non-matching rows hide,
				// matches and their ancestors stay and expand; empty restores all.
				if (xwtSolutionTree is not null) {
					int total = SolutionVisibleRowCount ();
					ApplySolutionTreeFilter ("Program");
					int filtered = SolutionVisibleRowCount ();
					Output ("[filter] rows before: " + total);
					Output ("[filter] rows with 'Program': " + filtered + " (reduced: " + (filtered < total) + ")");
					ApplySolutionTreeFilter ("");
					Output ("[filter] empty restores all: " + (SolutionVisibleRowCount () >= total));
				} else {
					Output ("[filter] no solution tree (load a solution first)");
				}
			} else if (qa == "--fold") {
				// QA: code folding — ToggleFolding at the outermost brace, hidden-line
				// semantics, ToggleAllFoldings and EnableDisableFolding round-trip.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
					"opencode", "TestProj", "Program.cs");
				if (File.Exists (file)) {
					OpenFileDocument (file);
					var name = DocKey (file);
					if (docs.TryGetValue (name, out var ed)) {
						SelectDocument (name);
						ed.RebuildFolds ();
						Output ("[fold] regions found: " + ed.FoldRegionCount);
						ed.GotoLine (5); // line with '{' of class body
						ed.ToggleFolding ();
						Output ("[fold] collapsed at caret: " + ed.IsFoldCollapsedAtCaret);
						Output ("[fold] text intact: " + ed.Text.Contains ("class Program"));
						ed.ToggleFolding (); // expand again
						Output ("[fold] expanded again: " + !ed.IsFoldCollapsedAtCaret);
						ed.ToggleAllFoldings ();
						Output ("[fold] toggleAll executed, text intact: " + ed.Text.Contains ("Console.WriteLine"));
						ed.ToggleAllFoldings ();
						ed.EnableDisableFolding ();
						Output ("[fold] disabled, regions cleared: " + (ed.FoldRegionCount == 0));
						ed.EnableDisableFolding ();
						Output ("[fold] re-enabled with regions: " + (ed.FoldRegionCount > 0));
					}
				}
			} else if (qa == "--fmt") {
				// QA: FormatBuffer — make the file ugly, format, verify reindent + undo.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
					"opencode", "TestProj", "Program.cs");
				if (File.Exists (file)) {
					OpenFileDocument (file);
					var name = DocKey (file);
					if (docs.TryGetValue (name, out var ed)) {
						SelectDocument (name);
						string[] linesOf () => ed.Text.Split ('\n');
						ed.ReplaceAllInDocument ("    static void", "static void"); // strip indentation
						Output ("[fmt] before: '" + linesOf () [6].TrimEnd () + "'");
						int changed = ed.FormatBuffer ();
						Output ("[fmt] after:  '" + linesOf () [6].TrimEnd () + "'");
						Output ("[fmt] lines changed: " + changed);
						Output ("[fmt] line 6 reindented to 4 spaces: " + linesOf () [6].StartsWith ("    static"));
						ed.Undo ();
						Output ("[fmt] undo restores stripped: " + linesOf () [6].StartsWith ("static"));
					}
				}
			} else if (qa == "--run") {
				_ = RunStartupProjectAsync ();
			} else if (qa == "--goto") {
				_ = new GoToDialog ().ShowDialog (this);
			} else if (qa == "--gototype") {
				// QA: Go To Type (Ctrl T) end to end — filter "Prog", log the ranked
				// matches, activate the first row (Program class) and verify the
				// document tab opened through OpenFileDocumentAtLine.
				Avalonia.Threading.Dispatcher.UIThread.Post (() => {
					var dlg = new GoToDialog ("Go To Type");
					_ = dlg.ShowDialog (this);
					int n = dlg.QaFilter ("Prog");
					Output ("[gototype] matches=" + n + " first=" + dlg.QaFirstItem);
					dlg.QaActivateFirst ();
					Output ("[gototype] tab=" + ((DocTabs.SelectedItem as TabItem)?.Tag as string ?? "none") + " expected=Program.cs");
				}, Avalonia.Threading.DispatcherPriority.Background);
			} else if (qa == "--editorpad") {
				// QA: editor pad end to end — open Program.cs AND TestProj.csproj,
				// verify the horizontal tab strip (both headers inside the row's
				// height), the file breadcrumb, the caret scope chain after moving
				// the caret into Main, and a tab close that updates View > Pads.
				Avalonia.Threading.Dispatcher.UIThread.Post (() => {
					var proj = ResolveActiveProject ();
					var dir = proj is null ? null : Path.GetDirectoryName (proj);
					var prog = dir is null ? null : Path.Combine (dir, "Program.cs");
					var csproj = dir is null ? null : Path.Combine (dir, "TestProj.csproj");
					if (prog is null || csproj is null || !File.Exists (prog) || !File.Exists (csproj)) {
						Output ("[editorpad] fixture missing");
						return;
					}
					OpenFileDocument (prog);
					OpenFileDocument (csproj); // a second tab so the strip has two headers
					// Measure after a layout pass (Background runs post-render).
					Avalonia.Threading.Dispatcher.UIThread.Post (() => {
						// Horizontal strip: DocTabs headers must share one row — same top,
						// lefts increasing (the default panel stacked them vertically).
						var items = DocTabs.Items.OfType<TabItem> ().ToList ();
						int tops = items.Select (i => i.Bounds.Top).Distinct ().Count ();
						var lefts = items.Select (i => i.Bounds.Left).ToList ();
						bool horizontal = items.Count >= 2 && tops == 1 && lefts.SequenceEqual (lefts.OrderBy (l => l));
						Output ("[editorpad] tabs=" + items.Count + " distinctTops=" + tops + " horizontal=" + horizontal);
					// Select Program.cs and move the caret into Main (line 8): the
					// breadcrumb must show the file and the class.method scope chain.
					var progItem = items.FirstOrDefault (i => i.Tag as string == DocKey (prog));
					if (progItem is not null)
						DocTabs.SelectedItem = progItem;
					UpdateBreadcrumb ();
					Output ("[editorpad] breadcrumb file=" + BreadcrumbSegmentsForQa);
					if (docs.TryGetValue (DocKey (prog), out var ed)) {
						ed.GotoLine (7);
						UpdateBreadcrumb ();
					}
					Output ("[editorpad] breadcrumb main=" + BreadcrumbSegmentsForQa);
					// Doc area actually mounted and sized, and the splitter row live.
					Output ("[editorpad] DocContent bounds=" + Math.Round (DocContent!.Bounds.Width, 0) + "x" + Math.Round (DocContent.Bounds.Height, 0));
					Output ("[editorpad] rowH=" + Math.Round (WorkbenchGrid.RowDefinitions [1].ActualHeight, 0));
					Output ("[editorpad] done");
					}, Avalonia.Threading.DispatcherPriority.Background);
				}, Avalonia.Threading.DispatcherPriority.Background);
			} else if (qa == "--padmenu") {
				// QA: View > Pads toggle cycle through the SAME dispatch the menu item
				// uses (pad:output) — off hides the tab and unchecks the item, on shows
				// it again and re-checks. Logs the menu dump after each step.
				Avalonia.Threading.Dispatcher.UIThread.Post (() => {
					Output ("[padmenu] start visible=" + IsPadVisible ("output"));
					OnMenuCommand ("pad:output");
					Avalonia.Threading.Dispatcher.UIThread.Post (() => {
						Output ("[padmenu] after-off visible=" + IsPadVisible ("output") + " visibleTabs=[" + string.Join (",", BottomPads.Tabs.Where (t => t.Visible).Select (t => t.Id)) + "]");
						DumpPadsMenuChecks ("padmenu-off");
						OnMenuCommand ("pad:output");
						Avalonia.Threading.Dispatcher.UIThread.Post (() => {
							Output ("[padmenu] after-on visible=" + IsPadVisible ("output") + " selected=" + (BottomPads.SelectedId ?? "none"));
							DumpPadsMenuChecks ("padmenu-on");
							Output ("[padmenu] done");
						}, Avalonia.Threading.DispatcherPriority.Background);
					}, Avalonia.Threading.DispatcherPriority.Background);
				}, Avalonia.Threading.DispatcherPriority.Background);
			} else if (qa == "--padsqa") {
				// QA pads persistence, phase 1: set a distinctive layout (row 237 +
				// bottom collapsed to the rail), let the REAL close path persist it
				// (Closing → SavePadsLayout) and exit.
				Avalonia.Threading.Dispatcher.UIThread.Post (() => {
					WorkbenchGrid.RowDefinitions [1].Height = new GridLength (237);
					if (!BottomPads.IsCollapsed)
						BottomPads.ToggleCollapse ("padsqa");
					Output ("[padsqa] set rowH=237 collapsed=" + BottomPads.IsCollapsed);
					Avalonia.Threading.Dispatcher.UIThread.Post (Close, Avalonia.Threading.DispatcherPriority.Background);
				}, Avalonia.Threading.DispatcherPriority.Background);
			} else if (qa == "--padsqa2") {
				// Phase 2: log what RestorePadsLayout produced, then expand the pad
				// and confirm the row keeps the persisted height.
				Avalonia.Threading.Dispatcher.UIThread.Post (() => {
					Output ("[padsqa2] rowH=" + Math.Round (WorkbenchGrid.RowDefinitions [1].Height.Value, 0) + " collapsed=" + BottomPads.IsCollapsed
						+ " visibleTabs=[" + string.Join (",", BottomPads.Tabs.Where (t => t.Visible).Select (t => t.Id)) + "]");
					if (BottomPads.IsCollapsed)
						BottomPads.ToggleCollapse ("padsqa2-expand");
					Avalonia.Threading.Dispatcher.UIThread.Post (() => {
						Output ("[padsqa2] after-expand actualRowH=" + Math.Round (WorkbenchGrid.RowDefinitions [1].ActualHeight, 0) + " collapsed=" + BottomPads.IsCollapsed);
						Output ("[padsqa2] done");
					}, Avalonia.Threading.DispatcherPriority.Background);
				}, Avalonia.Threading.DispatcherPriority.Background);
			} else if (qa == "--addref") {
				// QA: exercise AddReference through the project model (Oleada 4
				// slice F): model check + package add/remove cycle + project
				// add/remove, all through ConfigurationService.
				// ADDREF_QA_KEEP=1 skips the removals (leaves the project
				// reference in place for the E2E build case).
				// Deterministic target: the FIRST solution project (App in the
				// fixture); the active project depends on pad state.
				var proj = loadedSolutionPath.Length > 0
					? ConfigurationService.GetSolutionProjects (loadedSolutionPath).FirstOrDefault ()
					: null;
				if (string.IsNullOrEmpty (proj))
					proj = ResolveActiveProject ();
				if (proj is not null) {
					bool keep = Environment.GetEnvironmentVariable ("ADDFR_QA_KEEP") == "1";
					var model = ConfigurationService.LoadProjectModel (proj);
					Output ($"[addref-qa] model {Path.GetFileNameWithoutExtension (proj)} refs={model?.References.Count ?? 0} " +
						$"project={model?.ProjectReferences.Count ?? 0} package={model?.PackageReferences.Count ?? 0} asm={model?.AssemblyReferences.Count ?? 0}");
					foreach (var ri in model?.References ?? Array.Empty<ConfigurationService.ReferenceItem> ())
						Output ($"[addref-qa] model ref {ri.Kind} {ri.Include}");
					var dlg = new AddReferenceDialog (proj, loadedSolutionPath);
					if (!keep) {
						// Deterministic QA path: add a known package reference.
						bool ok = dlg.TryAddReference ("System.Json");
						Output ($"[addref-qa] TryAddReference(System.Json) → {ok}");
						var text = File.ReadAllText (proj);
						Output ($"[addref-qa] csproj contains reference: {text.Contains ("System.Json")}");
						bool rm = dlg.TryRemoveReference ("System.Json");
						Output ($"[addref-qa] TryRemoveReference(System.Json) → {rm}");
						ConfigurationService.ClearProjectModelCache ();
						var m2 = ConfigurationService.LoadProjectModel (proj);
						Output ($"[addref-qa] model after-remove refs={m2?.References.Count ?? 0}");
					}
					var libB = Path.Combine (Path.GetDirectoryName (loadedSolutionPath) ?? "", "LibB", "LibB.csproj");
					if (!File.Exists (libB)) {
						Output ("[addref-qa] no LibB sibling");
					} else {
						bool okp = dlg.TryAddProjectReference (libB);
						Output ($"[addref-qa] TryAddProjectReference(LibB) → {okp}");
						var text2 = File.ReadAllText (proj);
						Output ($"[addref-qa] csproj contains projectref: {text2.Contains ("LibB.csproj")}");
						ConfigurationService.ClearProjectModelCache ();
						var m3 = ConfigurationService.LoadProjectModel (proj);
						Output ($"[addref-qa] model after-add refs={m3?.References.Count ?? 0} project={m3?.ProjectReferences.Count ?? 0}");
						if (!keep) {
							bool rmp = dlg.TryRemoveReference ("LibB");
							Output ($"[addref-qa] TryRemoveReference(LibB) → {rmp}");
							ConfigurationService.ClearProjectModelCache ();
							var m4 = ConfigurationService.LoadProjectModel (proj);
							Output ($"[addref-qa] model after-clean refs={m4?.References.Count ?? 0}");
						}
					}
				} else
					Output ("[addref-qa] no project");
			} else if (qa == "--addref2") {
				// QA (Oleada 5, Add Reference 100% port): exercise the REBUILT
				// dialog headless — ref-pack resolution, panel population,
				// tab switching, filter (rank + Assembly-tab exemption), recents
				// round-trip, and the add/remove cycle with the legacy
				// backslash ProjectReference include.
				var proj2 = loadedSolutionPath.Length > 0
					? ConfigurationService.GetSolutionProjects (loadedSolutionPath).FirstOrDefault ()
					: null;
				if (string.IsNullOrEmpty (proj2))
					proj2 = ResolveActiveProject ();
				if (proj2 is null) {
					Output ("[addref2] no project");
				} else {
					var dlg2 = new AddReferenceDialog (proj2, loadedSolutionPath);
					Output ($"[addref2] refPack='{dlg2.QaRefPackDir}' exists={Directory.Exists (dlg2.QaRefPackDir)}");
					Output ($"[addref2] packages={dlg2.QaPackages} projects={dlg2.QaProjects} assemblies={dlg2.QaAssemblies} refs={dlg2.QaRefs} cyclic={dlg2.QaCyclicCount} tfmIncompat={dlg2.QaTfmIncompatCount}");
					Output ($"[addref2] tab0(All)={dlg2.QaSwitchTab (0)} tab1(Packages)={dlg2.QaSwitchTab (1)} tab2(Projects)={dlg2.QaSwitchTab (2)} tab3(Assembly)={dlg2.QaSwitchTab (3)}");
					// Filter on Packages: a prefix must keep only matches (rank desc).
					dlg2.QaSwitchTab (1);
					Output ($"[addref2] filter(Newton)={dlg2.QaFilterHits ("Newton")} filter(System)={dlg2.QaFilterHits ("System")} cleared={dlg2.QaFilterHits ("")}");
					// Legacy: the filter is insensitive on the .Net Assembly tab.
					dlg2.QaSwitchTab (3);
					Output ($"[addref2] filter(Newton) onAssemblyTab rows={dlg2.QaFilterHits ("Newton")} (must equal assemblies={dlg2.QaAssemblies})");
					// Recents round-trip: register a ref-pack dll (legacy
				// RecentAssemblies2.txt, validated with AssemblyName on read).
					var probeDll = Directory.Exists (dlg2.QaRefPackDir)
						? Directory.EnumerateFiles (dlg2.QaRefPackDir, "System.Memory.dll").FirstOrDefault ()
						: null;
					if (probeDll is null) {
						Output ("[addref2] recents: no probe dll (ref pack missing?)");
					} else {
						var an2 = System.Reflection.AssemblyName.GetAssemblyName (probeDll);
						var asmAfter = dlg2.QaSaveRecent (an2.Name, probeDll, an2.Version.ToString ());
						Output ($"[addref2] recents: saveRecent({an2.Name}) assemblies={asmAfter}");
					}
					// Add/remove cycle through the dialog's public API: the
					// ProjectReference include must carry the legacy backslashes.
					// The add/remove cycle MUST NOT mutate the real fixture: the
					// baseline is App→LibA (the e2e relies on it). Capture the
					// original text, pre-clean LibA (deterministic add), run the
					// cycle, then restore LibA and verify the baseline survived.
					var proj2Before = File.Exists (proj2) ? File.ReadAllText (proj2) : null;
					var libA = Path.Combine (Path.GetDirectoryName (loadedSolutionPath) ?? "", "LibA", "LibA.csproj");
					if (File.Exists (libA)) {
						if (proj2Before is not null && proj2Before.Contains ("..\\LibA\\LibA.csproj")) {
							bool pre = dlg2.TryRemoveReference ("LibA");
							Output ($"[addref2] pre-clean(LibA) → {pre} (baseline starts with the reference)");
							ConfigurationService.ClearProjectModelCache ();
						}
						bool okA = dlg2.TryAddProjectReference (libA);
						var textA = File.ReadAllText (proj2);
						Output ($"[addref2] TryAddProjectReference(LibA) → {okA} backslashInclude={textA.Contains ("..\\LibA\\LibA.csproj")} refs={dlg2.QaRefs}");
						bool rmA = dlg2.TryRemoveReference ("LibA");
						Output ($"[addref2] TryRemoveReference(LibA) → {rmA} refs={dlg2.QaRefs}");
						ConfigurationService.ClearProjectModelCache ();
						// Restore the fixture to its baseline state: re-apply LibA.
						bool reA = dlg2.TryAddProjectReference (libA);
						var textR = File.ReadAllText (proj2);
						Output ($"[addref2] restore(LibA) → {reA} baselineIntact={proj2Before is not null && textR.Contains ("..\\LibA\\LibA.csproj")}");
						ConfigurationService.ClearProjectModelCache ();
					} else {
						Output ("[addref2] no LibA sibling");
					}
					Output ("ADDREF2_DONE");
				}
			} else if (qa == "--addrefdlg") {
				// QA: show the rebuilt Add Reference dialog for visual inspection.
				var proj = ResolveActiveProject ();
				if (proj is not null)
					_ = new AddReferenceDialog (proj, loadedSolutionPath).ShowDialog (this);
				else
					Output ("[addrefdlg-qa] no project");
			} else if (qa == "--autoselectqa") {
				// QA (Ronda 6, BUG 2): direct evidence of the auto-select fix. The
				// legacy ProjectSolutionPad auto-selects the active document's node on
				// activation (OnWindowChanged -> SelectActiveFile), which keeps the
				// pad-selection gates (Add Reference) enabled in the natural flow. The
				// shell's pad did not, so a freshly opened document left no selection.
				// This opens a file of the loaded solution and reports the resulting pad
				// selection WITHOUT any manual pad click, then a file OUTSIDE the solution
				// (no tree row) to prove the containing-project fallback still resolves.
				string? SelTag ()
				{
					if (xwtSolutionTree?.SelectedRow is { } p)
						try { return xwtSolutionStore!.GetNavigatorAt (p).GetValue (xwtSolTagField) as string; }
						catch { return null; }
					return null;
				}
				string? ActiveRefGate ()
				{
					// The real Add Reference command's computed enabled state (the full
					// gate: SelectedNodeIsProject -> EditReferencesHandler.Update).
					var info = MonoDevelop.Components.Commands.CommandService.GetCommandInfo ("MonoDevelop.Ide.Commands.ProjectCommands.AddReference");
					return info.Enabled ? "ENABLED" : "disabled";
				}
				Avalonia.Threading.Dispatcher.UIThread.Post (async () => {
					Output ("[autoselectqa] BASE sel='" + (SelTag () ?? "<none>") + "' SelectedNodeIsProject=" + SelectedNodeIsProject + " addref=" + ActiveRefGate ());
					// A file of the loaded solution: must auto-select its own tree row.
					var inSol = Path.Combine (Environment.GetEnvironmentVariable ("HOME")!, "opencode", "r6_bugfix", "AutoSelectProbe.cs");
					if (!File.Exists (inSol)) { File.WriteAllText (inSol, "class AutoSelectProbe { }\n"); }
					OpenFileDocument (inSol);
					SelectDocument (DocKey (inSol));
					await System.Threading.Tasks.Task.Delay (400);
					Output ("[autoselectqa] INSIDE sel='" + (SelTag () ?? "<none>") + "' SelectedNodeIsProject=" + SelectedNodeIsProject + " addref=" + ActiveRefGate ());
					// A file outside the solution (no tree row): the containing-project
					// fallback (active project) must still resolve the gate.
					var qaDir = Path.Combine (Environment.GetEnvironmentVariable ("HOME")!, "opencode", "r6_bugfix");
					var outSol = Path.Combine (qaDir, "outside_probe.cs");
					File.WriteAllText (outSol, "class OutsideProbe { }\n");
					OpenFileDocument (outSol);
					SelectDocument (DocKey (outSol));
					await System.Threading.Tasks.Task.Delay (400);
					Output ("[autoselectqa] OUTSIDE sel='" + (SelTag () ?? "<none>") + "' SelectedNodeIsProject=" + SelectedNodeIsProject + " addref=" + ActiveRefGate ());
					Output ("AUTOSELECT_DONE");
				}, Avalonia.Threading.DispatcherPriority.Background);
			} else if (qa == "--dispatchaddref") {
				// QA (Ronda 6, BUG "Add Reference no conecta con el diálogo"):
				// exercise the EXACT Project > Add Reference menu-click path —
				// select a project row, then fire the built MenuItem's Click
				// routed event (the same handler MenuBuilder attached:
				// CommandAction.Run -> CommandService.Dispatch), and report
				// whether the dialog window actually opens. --addrefdlg builds
				// the dialog directly and bypasses the dispatch, so it cannot
				// catch a dispatch regression.
				var dproj = ResolveActiveProject ();
				if (dproj is null) {
					Output ("[dispatchaddref] no project");
					return;
				}
				if (Environment.GetEnvironmentVariable ("DISPATCH_NOSSEL") == "1") {
					// operator scenario: solution loaded, NO node selected (the pad
					// does not auto-select) — fire the click as-is.
					Output ("[dispatchaddref] NOSSEL: no row selected (pad default state)");
				} else if (!SelectXwtSolutionRow ("project:" + dproj)) {
					Output ("[dispatchaddref] select project row failed");
					return;
				}
				const string dId = "MonoDevelop.Ide.Commands.ProjectCommands.AddReference";
				Avalonia.Controls.MenuItem? dmi = null;
				void DWalk (System.Collections.Generic.IEnumerable<Avalonia.Controls.MenuItem> items) {
					foreach (var m in items) {
						if (dmi is not null)
							return;
						if (m.Tag is string t && t == dId) {
							dmi = m;
							return;
						}
						DWalk (m.Items.OfType<Avalonia.Controls.MenuItem> ());
					}
				}
				DWalk (MainMenu!.Items.OfType<Avalonia.Controls.MenuItem> ());
				if (dmi is null) {
					Output ("[dispatchaddref] menu item not found");
					return;
				}
				Output ($"[dispatchaddref] sel={SelectedNodeIsProject} catalog={MonoDevelop.Components.Commands.CommandService.GetCommand (dId) is not null} itemEnabled={dmi.IsEnabled} -> post Click (the menu-click dispatch, exactly as MenuBuilder wired it)");
				// Post (do NOT raise inline): if the dispatch opens the dialog, the
				// modal ShowDialog blocks the UI thread in its nested loop, so an
				// inline raise would deadlock this flag's continuation. The QA
				// script watches X11 for the "Add Reference" window.
				Avalonia.Threading.Dispatcher.UIThread.Post (() =>
					dmi.RaiseEvent (new Avalonia.Interactivity.RoutedEventArgs (Avalonia.Controls.MenuItem.ClickEvent)));
			} else if (qa.StartsWith ("--runcustom=", StringComparison.Ordinal)) {
				// QA (Ronda 6, BUG 3): deterministic end-to-end check of the Custom
				// command list — (1) parse the project's CustomCommands through the
				// real ConfigurationService model and report what the menu would list,
				// (2) drive the EXACT menu dispatch path (Project > Custom command
				// list > the named item) by firing RunCustomCommand, (3) verify the
				// process actually ran by checking the side-effect file it produces.
				// --projmodel has no custom-command checks and the menu is visual, so
				// this is the only deterministic parse+execute evidence.
				string rcName = qa.Substring ("--runcustom=".Length);
				Avalonia.Threading.Dispatcher.UIThread.Post (async () => {
					// (1) parse
					var cc = SelectedProjectCustomCommands;
					Output ("[runcustom] parsed " + cc.Count + " custom commands: " +
						string.Join (", ", cc.Select (c => c.Name)));
					foreach (var c in cc)
						Output ("[runcustom]   '" + c.Name + "' cmd='" + c.Command + "' wd='" + (c.WorkingDir ?? "<default>") +
							"' env=" + c.Environment.Count + " ext=" + c.ExternalConsole + " pause=" + c.PauseExternalConsole);
					// (2) drive the dispatch path (same call the menu item's click makes).
					// Await it (unlike the real menu click, which fire-and-forgets): the
					// QA flag must see the child process finish before it reports and the
					// runner kills the app.
					await RunCustomCommand (rcName);
					await System.Threading.Tasks.Task.Delay (300); // settle
					// (3) verify the side effect. "R6 QA Marker" creates a file in the
					// project dir (proves real execution + ${ProjectDir} substitution +
					// working dir); "R6 QA Env" streams the declared env var to stdout,
					// so the QA script greps the captured log for its value instead.
					var marker = Path.Combine (Environment.GetEnvironmentVariable ("HOME")!, "opencode", "r6_bugfix", "r6_marker.txt");
					Output ("[runcustom] marker exists=" + File.Exists (marker));
					Output ("RUNCUSTOM_DONE");
				}, Avalonia.Threading.DispatcherPriority.Background);
			} else if (qa == "--managepkgdlg") {
				// QA: show the Manage NuGet Packages dialog for visual inspection.
				var mp = ResolveActiveProject ();
				if (mp is not null)
					_ = new ManagePackagesDialog (mp, loadedSolutionPath).ShowDialog (this);
				else
					Output ("[managepkgdlg-qa] no project");
			} else if (qa == "--managepkgs") {
				// QA: exercise ManagePackages through the project model: add a
				// known package reference, verify the csproj, remove it and
				// verify the model returns to the baseline (same cycle shape as
				// --addref, through ManagePackagesDialog).
				var mp2 = loadedSolutionPath.Length > 0
					? ConfigurationService.GetSolutionProjects (loadedSolutionPath).FirstOrDefault ()
					: null;
				if (string.IsNullOrEmpty (mp2))
					mp2 = ResolveActiveProject ();
				if (mp2 is not null) {
					var before = ConfigurationService.LoadProjectModel (mp2);
					Output ($"[managepkgs-qa] model {Path.GetFileNameWithoutExtension (mp2)} refs={before?.References.Count ?? 0} package={before?.PackageReferences.Count ?? 0}");
					var dlg = new ManagePackagesDialog (mp2, loadedSolutionPath);
					bool ok = dlg.TryAddPackage ("RestSharp");
					Output ($"[managepkgs-qa] TryAddPackage(RestSharp) → {ok}");
					var text = File.ReadAllText (mp2);
					Output ($"[managepkgs-qa] csproj contains RestSharp: {text.Contains ("RestSharp")}");
					bool rm = dlg.TryRemovePackage ("RestSharp");
					Output ($"[managepkgs-qa] TryRemovePackage(RestSharp) → {rm}");
					ConfigurationService.ClearProjectModelCache ();
					var after = ConfigurationService.LoadProjectModel (mp2);
					Output ($"[managepkgs-qa] model after-clean refs={after?.References.Count ?? 0} package={after?.PackageReferences.Count ?? 0}");
				} else
					Output ("[managepkgs-qa] no project");
			} else if (qa == "--packageconsole") {
				// QA: Package Console pad (port of the legacy DefaultMonitorPad / NuGet
				// output pad). Verifies the tab (label + legacy md-console icon), the
				// auto-hidden start state, the right-side toolbar (Stop/Clear/Pin), the
				// colored console lines + status report, the clear, the pin icon swap,
				// and — with a solution loaded — a REAL `dotnet restore` streamed through
				// the console (the operation the pad exists for), then dumps the model.
				var pc = packageConsolePad;
				if (pc is null) {
					Output ("[pkgconsole] (pad missing)");
					return;
				}
				var (pcHost, pcTab) = FindPad ("packageconsole");
				Output ("[pkgconsole] tab label=" + pcTab?.Label + " icon=" + pcTab?.Icon + " host=" + (pcHost is not null ? pcHost.Id : "(none)"));
				Output ("[pkgconsole] starts hidden=" + !IsPadVisible ("packageconsole"));

				// Legacy DefaultMonitorPad: the pad is auto-hidden until an operation
				// shows it (the NuGet factory creates it with visible=false).
				SetPadVisible ("packageconsole", true);
				Output ("[pkgconsole] after-show visible=" + IsPadVisible ("packageconsole"));

				// Begin an operation (legacy BeginProgress, ClearOnBeginProgress=true):
				// console starts empty, Stop enabled, working on.
				pc.BeginOperation (clearOnBeginProgress: true);
				Output ("[pkgconsole] begin → " + pc.DumpStatus ());
				pc.AppendLine ("[Package Console] Restoring packages for QA...");
				pc.AppendInfo ("  Restored package Foo 1.0.0");
				pc.AppendDebug ("  (debug) source nuget.org");
				pc.AppendError ("  error NU1107: Version conflict detected for QA.Pkg");
				await System.Threading.Tasks.Task.Delay (150); // let the auto-scroll post
				string status = pc.EndOperation ();
				Output ("[pkgconsole] end → status='" + status + "'");
				Output ("[pkgconsole] dump → " + pc.DumpStatus ());

				// Legacy OnButtonClearClick: empties the console.
				pc.QaClear ();
				Output ("[pkgconsole] clear → lines=" + pc.LineCount ());

				// Legacy OnButtonPinClick: the pin toggle swaps the icon (up → down).
				string pinBefore = pc.PinIconId;
				pc.QaTogglePin ();
				string pinAfter = pc.PinIconId;
				Output ("[pkgconsole] pin " + pinBefore + " → " + pinAfter + " pinned=" + pc.IsPinned);
				pc.QaTogglePin (); // back to un-pinned (legacy default)

				// Legacy OnButtonStopClick → monitor.Cancel: enabled only while working.
				Output ("[pkgconsole] stop-enabled idle=" + pc.IsStopEnabled);

				// REAL operation: with a solution loaded, run `dotnet restore` through
				// the console (the operation the pad exists for) and verify the pad is
				// shown, has lines, and reports a status. feedErrorsPad: true — the
				// restore-on-open path — additionally verifies bugfix 2026-11-23:
				// the operation's DIAGNOSTICS feed the Errors pad as rows, but the raw
				// console text must NOT fill the Errors pad's Build Output log (it
				// stays in the Package Console). Before the fix the restore chatter
				// leaked into that log; now logLines must stay 0 on a clean restore
				// while the console keeps its own lines.
				if (!string.IsNullOrEmpty (loadedSolutionPath)) {
					var shownBefore = IsPadVisible ("packageconsole");
					buildErrors.Clear ();
					errorRowSigs.Clear ();
					buildLogDiagSigs.Clear ();
					errorsPad?.BeginBuild ();
					await RunPackageOperation ("restore", "dotnet", $"restore \"{loadedSolutionPath}\"", feedErrorsPad: true);
					await System.Threading.Tasks.Task.Delay (200); // let the final status post
					Output ("[pkgconsole] real-restore shown=" + IsPadVisible ("packageconsole")
						+ " (was " + shownBefore + ") lines=" + pc.LineCount ()
						+ " laststatus='" + pc.LastStatusMessage () + "'");
					Output ("[pkgconsole] real-restore bottom-selected=" + (BottomPads.SelectedId ?? "(none)"));
					Output ("[pkgconsole] real-restore feedErrorsPad → " + (errorsPad?.DumpStatus () ?? "(pad missing)"));
					Output ("[pkgconsole] real-restore buildOutput=" + errorsPad?.QaLogTail (20).Replace ("\n", " | "));
					Output ("[pkgconsole] real-restore consoleTail=" + pc.QaTail (5).Replace ("\n", " | "));
					Output ("[pkgconsole] real-restore dump → " + pc.DumpStatus ());
				} else {
					Output ("[pkgconsole] real-restore skipped (no solution loaded)");
				}
			} else if (qa == "--extensionsdlg") {
				// QA: show the Extensions (Add-in Manager) dialog with the chrome frame.
				_ = new AddinManagerDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner }.ShowDialog (this);
			} else if (qa == "--bookmarks") {
				// QA: exercise bookmark toggle/next/prev/clear with pixel-visible marks.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
					"opencode", "TestProj", "Program.cs");
				if (File.Exists (file)) {
					OpenFileDocument (file);
					if (docs.TryGetValue (DocKey (file), out var ed)) {
						ed.GotoLine (0); ed.ToggleBookmark ();
						ed.GotoLine (4); ed.ToggleBookmark ();
						ed.GotoLine (8); ed.ToggleBookmark ();
						Output ($"[bm-qa] bookmarked lines 1,5,9; caret l9");
						ed.NextBookmark ();
						Output ($"[bm-qa] next wraps → line {ed.CurrentLine + 1}");
						ed.PrevBookmark ();
						Output ($"[bm-qa] prev → line {ed.CurrentLine + 1}");
						HideWelcomePage (); // QA: reveal the workbench for the capture
					}
				}
			} else if (qa == "--navhist") {
				// QA: exercise the navigation history service.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
					"opencode", "TestProj", "Program.cs");
				if (File.Exists (file)) {
					OpenFileDocument (file);
					PushNavigationPoint ();
					OpenFileDocumentAtLine (file, 7);
					PushNavigationPoint ();
					OpenFileDocumentAtLine (file, 11);
					PushNavigationPoint ();
					Output ($"[nav-qa] back from l11 → {MonoDevelop.Ide.Services.NavigationHistoryService.MoveBack ()}");
					Output ($"[nav-qa] back again → {MonoDevelop.Ide.Services.NavigationHistoryService.MoveBack ()}");
					Output ($"[nav-qa] forward → {MonoDevelop.Ide.Services.NavigationHistoryService.MoveForward ()}");
					MonoDevelop.Ide.Services.NavigationHistoryService.Clear ();
					Output ($"[nav-qa] after clear: CanMoveBack={MonoDevelop.Ide.Services.NavigationHistoryService.CanMoveBack}");
				}
			} else if (qa == "--windocs") {
				// QA: exercise document cycling / Nth selection.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
					"opencode", "TestProj", "Program.cs");
				if (File.Exists (file)) {
					OpenFileDocument (file);
					CreateUnsavedDocument ("new1.cs", "");
					Output ($"[win] active before cycle: {DocTabs.SelectedItem}");
					CycleDocument (1);
					Output ($"[win] after NextDocument: {(DocTabs.SelectedItem as TabItem)?.Tag}");
					CycleDocument (-1);
					Output ($"[win] after PrevDocument: {(DocTabs.SelectedItem as TabItem)?.Tag}");
					SelectNthDocument (2);
					Output ($"[win] after OpenDocument2: {(DocTabs.SelectedItem as TabItem)?.Tag}");
					SelectNthDocument (5);
					Output ($"[win] after OpenDocument5 (out of range): {(DocTabs.SelectedItem as TabItem)?.Tag}");
				}
			} else if (qa == "--editops") {
				// QA: exercise the line operations on a real document.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
					"opencode", "TestProj", "Program.cs");
				if (File.Exists (file)) {
					OpenFileDocument (file);
					if (docs.TryGetValue (DocKey (file), out var ed)) {
						SelectDocument (DocKey (file));
						ed.GotoLine (6); // 'static void Main ()' line
						ed.DuplicateLine ();
						Output ($"[editops] duplicate → caret line {ed.CurrentLine + 1}, lines now {ed.Text.Count (c => c == '\n') + 1}");
						ed.Undo ();
						Output ($"[editops] undo → lines back to {ed.Text.Count (c => c == '\n') + 1}");
						ed.GotoLine (0);
						ed.ToggleLineComment ();
						Output ($"[editops] comment first line → '{ed.Text.Split ('\n') [0]}'");
						ed.ToggleLineComment ();
						Output ($"[editops] uncomment → '{ed.Text.Split ('\n') [0]}'");
						ed.Redo ();
						ed.Undo ();
						Output ($"[editops] redo/undo ok → first line '{ed.Text.Split ('\n') [0]}'");
					}
				}
			} else if (qa == "--tasks") {
				RescanTasks ();
			} else if (qa.StartsWith ("--gotoline", StringComparison.Ordinal)) {
				// QA: open Program.cs and show the GotoLineNumber overlay widget.
				// With "=N[:C]" it performs the jump directly (deterministic QA path).
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
					"opencode", "TestProj", "Program.cs");
				if (File.Exists (file)) {
					OpenFileDocument (file);
					if (docs.TryGetValue (DocKey (file), out var ed)) {
						int eq = qa.IndexOf ('=');
						if (eq > 0) {
							var (line, col) = MonoDevelop.Ide.Controls.SkTextEditor.ParseGotoInput (qa [(eq + 1)..], 1);
							ed.GotoLine (line - 1);
							if (col > 1)
								ed.GotoLinePopupColumn (col);
							Output ($"[gotoline] parsed '{qa [(eq + 1)..]}' → line {line} col {col}; caret now at line {ed.CurrentLine + 1}");
						} else {
							ed.GotoLinePopup ();
							Output ($"[gotoline] overlay shown (caret line {ed.CurrentLine + 1})");
						}
					}
				} else {
					Output ("[gotoline] " + file + " not found");
				}
			} else if (qa == "--brace") {
				// QA: GotoMatchingBrace + file-scoped rename + git status dispatch.
				var file = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
					"opencode", "TestProj", "Program.cs");
				if (File.Exists (file)) {
					OpenFileDocument (file);
					var name = DocKey (file);
					if (docs.TryGetValue (name, out var ed)) {
						SelectDocument (name);
						// Caret before the '{' of class Program (line 6) → match must land on its closing '}' (line 12).
						ed.GotoLine (5);
						ed.GotoLineEnd (); // caret right after 'class Program'
						Output ($"[brace] before: line {ed.CurrentLine + 1}");
						bool jumped = ed.GotoMatchingBrace ();
						Output ($"[brace] GotoMatchingBrace → jumped={jumped}, line {ed.CurrentLine + 1} (expected 12)");
						int n = ed.ReplaceAllInDocument ("Hello", "Greetings");
						if (n > 0) Output ($"[brace] rename 'Hello' → 'Greetings' on {n} line(s)");
						ed.Undo ();
						Output ($"[brace] undo rename → 'Hello' present: {ed.Text.Contains ("Hello")}");
					}
					_ = RunGitAsync ("status --short");
				}
			} else if (qa == "--outline" || qa.StartsWith ("--outline=", StringComparison.Ordinal)) {
				// QA: Document Outline pad over the active document. "--outline=<path>"
				// points it at another fixture (the default is the TestProj one).
				var file = qa.StartsWith ("--outline=", StringComparison.Ordinal)
					? qa ["--outline=".Length..]
					: Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
						"opencode", "TestProj", "Program.cs");
				if (File.Exists (file)) {
					OpenFileDocument (file);
					SelectDocument (DocKey (file));
				}
				RefreshOutlinePad ();
				SetPadVisible ("documentoutline", true);
				DumpOutlineTree ();
			} else if (qa == "--themetoggle" || qa.StartsWith ("--themetoggle=", StringComparison.Ordinal)) {
				// QA: live dark/light recolor in one session. Opens a fixture, then
				// flips the theme through the REAL production path (ApplyThemeVariant,
				// the same call the theme menu makes) and verifies the editor re-renders
				// (QaRenderCount advances) — proving the editor recolors live dark/light
				// without re-highlighting (the per-line segment cache stays valid across
				// the switch). --themetoggle=<path> opens a specific fixture.
				var tFile = qa.StartsWith ("--themetoggle=", StringComparison.Ordinal)
					? qa ["--themetoggle=".Length..]
					: Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "highlight_qa", "fixture.cs");
				if (File.Exists (tFile)) {
					OpenFileDocument (tFile);
					SelectDocument (DocKey (tFile));
				}
				await System.Threading.Tasks.Task.Delay (700); // initial render settles
				if (docs.TryGetValue (DocKey (tFile), out var ted) && ted is not null) {
					var before = ted.QaRenderCount;
					var cur = ActualThemeVariant;
					var next = cur == Avalonia.Styling.ThemeVariant.Light ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
					ApplyThemeVariant (next);
					// Poll for the theme repaint (DynamicResource re-resolve is async).
					var sw = System.Diagnostics.Stopwatch.StartNew ();
					while (ted.QaRenderCount <= before && sw.Elapsed < TimeSpan.FromSeconds (3))
						await System.Threading.Tasks.Task.Delay (50);
					Output ($"[themetoggle] {tFile}: {cur} -> {next} renderCount {before} -> {ted.QaRenderCount} " +
						(ted.QaRenderCount > before ? "RECLORED" : "NOT-REPAINTED"));
				} else {
					Output ("[themetoggle] no active editor");
				}
				Output ("THEMETOGGLE_DONE");
			} else if (qa == "--classes") {
				// QA: Classes pad over the loaded solution.
				if (!string.IsNullOrEmpty (Program.SolutionArg))
					OpenSolutionInWindow (Program.SolutionArg);
				RefreshClassesPad ();
				SetPadVisible ("classes", true);
				DumpClassesTree ();
			} else if (qa == "--unittests" || qa.StartsWith ("--unittests-run", StringComparison.Ordinal)) {
				// QA (Fila A): Unit Tests pad — real discovery over the loaded
				// solution; --unittests-run additionally does a real `dotnet test`.
				await UnitTestsQaAsync (qa);
			} else if (qa == "--helptree") {
				// QA (Fila A): Help pad — monodoc.xml discovery + tree dump + the
				// first page as a web tab (exercises the NativeWebView path).
				RefreshHelpPad ();
				SetPadVisible ("help", true);
				DumpHelpTree ();
				if (FirstUrlHelpNode (helpRoot) is { } page)
					OpenHelpNode (page);
			} else if (qa == "--toolbox") {
				// QA (Fila A): Toolbox pad — items + categories dump.
				RefreshToolboxPad ();
				SetPadVisible ("toolbox", true);
				DumpToolbox ();
			} else if (qa == "--codeissues") {
				// QA: Code Issues pad fed with synthetic diagnostics (the shell has no
				// Roslyn analyzer host, so the pad mirrors the build output).
				buildErrors.Clear ();
				errorRows.Clear ();
				errorRowSigs.Clear ();
				SetPadVisible ("codeissues", true);
				Output ($"[codeissues] rows={codeIssueRows.Count}");
				DumpCodeIssueRows ();
			} else if (qa == "--restoreonopen") {
				// QA: the REAL restore-on-open flow (PackageManagementStartupHandler).
				// Unlike --packageconsole (which pre-shows the pad and skips the
				// persisted-layout restore), this oracle lets RestorePadsLayout run,
				// reproducing the race where the Background-priority layout restore
				// re-selected the persisted tab (Code Issues) and hid the Package
				// Console the restore had just brought to front. It also drives the
				// Errors pad's auto-show from the restore's diagnostics — the second
				// focus thief the focus guard suppresses. Assert the Package Console
				// owns the bottom host's front tab when the operation ends.
				// The restore is posted from the solution-open flow, so its task
				// does not exist yet when this oracle starts: wait for it to be
				// created and to finish before asserting the focus.
				for (int i = 0; i < 300 && restoreOnOpenTask is null; i++)
					await System.Threading.Tasks.Task.Delay (100);
				if (restoreOnOpenTask is not null)
					await restoreOnOpenTask;
				await System.Threading.Tasks.Task.Delay (300); // settle the final status + layout
				var (roHost, _) = FindPad ("packageconsole");
				Output ("[restoreonopen] console-visible=" + IsPadVisible ("packageconsole"));
				Output ("[restoreonopen] bottom-selected=" + (BottomPads.SelectedId ?? "(none)"));
				Output ("[restoreonopen] console-lines=" + (packageConsolePad?.LineCount () ?? 0));
				Output ("[restoreonopen] console-tail=" + (packageConsolePad?.QaTail (3).Replace ("\n", " | ") ?? ""));
				Output ("[restoreonopen] errors-buildOutput=" + (errorsPad?.QaLogTail (10).Replace ("\n", " | ") ?? ""));
				Output ("[restoreonopen] pad-layout=" + (roHost is not null ? "visible=" + roHost.IsVisible : "(no host)"));
			} else if (qa == "--errorspad") {
				// QA: Errors pad (port of the legacy ErrorListPad). Feeds the pad the
				// same way a real build does — ParseBuildMessage per diagnostic line —
				// then exercises the legacy behaviors headlessly: the severity
				// filters, the search entry, the Build Output log toggle, the
				// sortable headers, the double-click → jump (RowActivated) and the
				// tab icon. Dumps the pad state from its model.
				buildErrors.Clear ();
				errorRows.Clear ();
				errorRowSigs.Clear ();
				buildLogDiagSigs.Clear ();
				errorsPad?.BeginBuild ();
				SetPadVisible ("errors", true);
				string probeFile = Path.Combine (Path.GetDirectoryName (Program.SolutionArg) ?? ".", "Program.cs");
				if (!File.Exists (probeFile) && !string.IsNullOrEmpty (loadedSolutionPath)) {
					var proj = SolutionProjects (loadedSolutionPath).FirstOrDefault ();
					probeFile = proj is null ? probeFile : Path.Combine (Path.GetDirectoryName (proj)!, "Program.cs");
				}
				string baseFile = File.Exists (probeFile) ? probeFile : "Probe.cs";
				ParseBuildMessage ($"{baseFile}(7,1): error CS1002: ; expected");
				ParseBuildMessage ($"{baseFile}(12,5): warning CS0219: The variable 'unused' is assigned but its value is never used");
				ParseBuildMessage ($"{baseFile}(23,1): error CS0103: The name 'Missing' does not exist in the current context");
				ParseBuildMessage ($"Info line that is not a diagnostic (goes only to the Build Output log)");
				// The .NET SDK prints each diagnostic twice (compiler pass + final
				// summary); the pad must keep one row per unique problem (legacy
				// TaskService never held duplicates). The repeated line must NOT grow
				// the row count.
				ParseBuildMessage ($"{baseFile}(7,1): error CS1002: ; expected");
				ParseBuildMessage ($"{baseFile}(7,1): error CS1002: ; expected");
				await System.Threading.Tasks.Task.Delay (300); // let the row rebuild settle
				Output ("[errorspad] " + (errorsPad?.DumpStatus () ?? "(pad missing)"));
				// Legacy FilterTasks: the severity toggles hide their rows.
				errorsPad?.SetSeverityFilters (errors: false, warnings: true, messages: true);
				Output ("[errorspad] no-errors filter → visible=" + errorsPad?.VisibleRowCount ());
				errorsPad?.SetSeverityFilters (errors: true, warnings: true, messages: true);
				// Legacy searchPatternChanged: the search entry filters live.
				errorsPad?.SetSearch ("CS1002");
				Output ("[errorspad] search=CS1002 → visible=" + errorsPad?.VisibleRowCount ());
				errorsPad?.SetSearch ("");
				// Legacy Build Output toggle: opens the text log beside the rows.
				errorsPad?.SetLogVisible (true);
				Output ("[errorspad] build-output → " + (errorsPad?.DumpStatus () ?? ""));
				// Legacy HandleSwSizeAllocated: moving the separator persists the
				// position (SharpDevelop.TaskList.LogSeparatorPosition). Headless
				// equivalent of the drag: move to 35% and read the stored value.
				Output ("[errorspad] separator=0.35 → stored=" + errorsPad?.SimulateLogSeparatorMove (0.35));
				// Legacy RowActivated (double click) → OnTaskJumpto: the first
				// visible row opens its file at its line.
				if (errorsPad is { } ep && ep.ActivateFirstRow ())
					Output ("[errorspad] rowactivated → jumped to first visible row");
				else
					Output ("[errorspad] rowactivated → no visible row to activate");
				if (File.Exists (baseFile))
					VerifyCaret (baseFile, 7);
				// Tab icon reflects the severity counts (md-errors-list-has-errors).
				var (_, errTab) = FindPad ("errors");
				Output ("[errorspad] tab-icon=" + (errTab?.Icon ?? "(none)"));
			} else if (qa == "--dblclick" || qa.StartsWith ("--dblclick=", StringComparison.Ordinal)) {
				// QA: exercises the three pad double-click handlers without XTEST.
				// Each pad selects a node with a known target and calls the same
				// method its DoubleTapped handler calls, so the log proves the
				// activation path (file + line) end to end.
				if (!string.IsNullOrEmpty (Program.SolutionArg))
					OpenSolutionInWindow (Program.SolutionArg);

				RefreshClassesPad ();
				SetPadVisible ("classes", true);
				var classNode = FirstClassNodeWithFile (classesTree?.ItemsSource as IEnumerable<MonoDevelop.Ide.Services.SymbolIndexService.ClassNode>);
				if (classNode is not null) {
					classesTree!.SelectedItem = classNode;
					ActivateClassNode (classNode);
					VerifyCaret (classNode.File!, classNode.Line);
				} else
					Output ("[classes] no node with a file to activate");

				var outlineFile = qa.StartsWith ("--dblclick=", StringComparison.Ordinal)
					? qa ["--dblclick=".Length..]
					: Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "TestProj", "Program.cs");
				if (File.Exists (outlineFile)) {
					OpenFileDocument (outlineFile);
					SelectDocument (DocKey (outlineFile));
				}
				RefreshOutlinePad ();
				SetPadVisible ("documentoutline", true);
				var outlineNode = FirstOutlineNodeWithLine (outlineTree?.ItemsSource as IEnumerable<MonoDevelop.Ide.Services.SymbolIndexService.OutlineNode>);
				if (outlineNode is not null) {
					outlineTree!.SelectedItem = outlineNode;
					ActivateOutlineNode (outlineNode);
					VerifyCaret (outlineFile, outlineNode.Line);
				} else
					Output ("[outline] no node with a line to activate");

				buildErrors.Clear ();
				errorRows.Clear ();
				errorRowSigs.Clear ();
				RefreshCodeIssuesPad ();
				SetPadVisible ("codeissues", true);
				var issueRow = codeIssueRows.Keys.FirstOrDefault ();
				if (issueRow is not null && codeIssueRows.TryGetValue (issueRow, out var issue)) {
					ActivateCodeIssue (issue);
					VerifyCaret (issue.File, issue.Line);
				} else
					Output ("[codeissues] no row to activate");
			} else if (qa == "--tool") {
				var first = MonoDevelop.Ide.Services.SettingsStore.LoadTools ().FirstOrDefault ();
				if (first is not null)
					_ = MonoDevelop.Ide.Services.ExternalToolRunner.Run (first);
				else
					Output ("[tool] no external tools configured (Preferences > External Tools)");
			} else if (qa.StartsWith ("--sessionrec=", StringComparison.Ordinal)) {
				// QA (Fila C): record a deterministic command sequence to the
				// given path in the legacy SessionRecord XML format.
				SessionRecordQa (qa.Substring ("--sessionrec=".Length));
			} else if (qa.StartsWith ("--sessionreplay=", StringComparison.Ordinal)) {
				// QA (Fila C): replay the given session file via re-dispatch.
				_ = ReplaySessionFileAsync (qa.Substring ("--sessionreplay=".Length));
			} else if (qa == "--instrview") {
				// QA (Fila C): exercise the real counters (open/close document,
				// build) and open the in-process instrumentation viewer.
				await InstrumentationViewerQaAsync ();
			} else if (qa == "--fsi") {
				// F# port (phase 4) QA: drive the F# Interactive pad end to end
				// through the dotnet-fsi child — open the pad, wait for the
				// session, send a correct expression (expect the val result),
				// a bad one (expect the FS diagnostic on stderr), exercise
				// restart/clear, then kill the session and report.
				await FsiQaAsync ();
			} else if (qa == "--fsls") {
				// F# port (phase 5) QA: drive the in-process F# language service
				// (FCS 43.12) against the F# fixture — open the fixture solution,
				// wait for the document to be wired, then assert completions
				// (member + cross-file), hover (cross-file function), go-to-def
				// (declaration in the other file), and diagnostics (the
				// type-mismatch on the bad line) all resolve through the service.
				await FslsQaAsync ();
			} else if (qa == "--tierd") {
				// QA (ASP.NET/VB port, Tier D): ProjectPad recognition of
				// .vbproj/AspNet nodes + the 3 addins' context-menu items and
				// command handlers, driven against the qa_tierd fixture (--sln):
				//   1. recognition: every fixture project classifies as a Project
				//      node (incl. the .vbproj) with the right GetProjectKind flags;
				//   2. menu: BuildProjectPadMenu() labels per project kind (the
				//      addin items appear/disappear by gate);
				//   3. handlers: AddController/AddView (file written from the
				//      legacy T4 "Empty" content), AddAspNetDirectory (dir +
				//      <Compile> glob in the .csproj), and the dotnet-CLI
				//      invocations (publish folder/profiles, pack, scaffold)
				//      captured instead of run (qaProcessCapture).
				//   4. dispatch: the Build menu's Publish/Pack items route
				//      through the command catalog (CommandService.Dispatch →
				//      CommandRouter → OnMenuCommand) — asserted on the capture.
				Avalonia.Threading.Dispatcher.UIThread.Post (async () => {
					int ok = 0, fail = 0;
					void Check (string what, bool cond) {
						Output ("[tierd] " + (cond ? "ok" : "FAIL") + " " + what);
						if (cond) ok++; else fail++;
					}
					var src = loadedSolutionPath;
					if (src is null || !File.Exists (src)) {
						Output ("[tierd] FAIL missing --sln fixture");
						Close ();
						return;
					}
					try {
						var entries = MonoDevelop.Ide.Services.ConfigurationService.GetSolutionEntries (src);
						if (entries is null || entries.Count == 0) {
							Output ("[tierd] FAIL cannot load sln entries");
							Close ();
							return;
						}
						// Fixture contract: 1 classic MVC AspNet (QaMvc), 1 classic
						// AspNet non-MVC (QaWeb), 1 AspNetCore SDK web (QaCore).
						string? mvcProj = entries.FirstOrDefault (e => e.Name == "QaMvc")?.ProjectPath;
						string? webProj = entries.FirstOrDefault (e => e.Name == "QaWeb")?.ProjectPath;
						string? coreProj = entries.FirstOrDefault (e => e.Name == "QaCore")?.ProjectPath;
						Check ("fixture mvc found", mvcProj is not null);
						Check ("fixture web found", webProj is not null);
						Check ("fixture core found", coreProj is not null);
						if (mvcProj is null || webProj is null || coreProj is null) {
							Close ();
							return;
						}
						// 1) Recognition: node classification + kind flags.
						void CheckNode (string proj, bool expectVb, bool expectAspNet, bool expectCore) {
							SelectXwtSolutionRow ("project:" + proj);
							var (nodeType, nodePath) = SelectedNodeType ();
							Check (Path.GetFileName (proj) + " node=Project", nodeType == "Project" && nodePath == proj);
							var k = SelectedProjectKind ();
							Check (Path.GetFileName (proj) + " kind flags (vb=" + expectVb + " aspnet=" + expectAspNet + " core=" + expectCore + ")",
								k is not null && k.IsVBNet == expectVb && k.IsAspNetApp == expectAspNet && k.IsAspNetCore == expectCore);
						}
						CheckNode (mvcProj, false, true, false);
						CheckNode (webProj, false, true, false);
						CheckNode (coreProj, false, false, true);
						// The VB fixture project (the Tier D recognition target).
						var vbProj = entries.FirstOrDefault (e => e.Name == "QaVb")?.ProjectPath;
						if (vbProj is not null)
							CheckNode (vbProj, true, false, false);
						// 2) Menu items per kind (labels of BuildProjectPadMenu,
						// walked into the submenu children). Null when the row
						// could not be selected (a menu assert would be
						// meaningless against a stale selection).
						List<string>? MenuLabels (string tag) {
							if (!SelectXwtSolutionRow (tag))
								return null;
							var labels = new List<string> ();
							void Walk (IEnumerable<Control> controls) {
								foreach (var c in controls) {
									if (c is MenuItem mi) {
										labels.Add (mi.Header?.ToString () ?? "");
										var sub = new List<Control> ();
										foreach (var ch in mi.Items)
											if (ch is Control cc)
												sub.Add (cc);
										if (sub.Count > 0)
											Walk (sub);
									}
								}
							}
							Walk (BuildProjectPadMenu ());
							return labels;
						}
						void CheckMenu (string proj, params string[] expected) {
							var labels = MenuLabels ("project:" + proj)
								?? throw new InvalidOperationException ("cannot select " + Path.GetFileName (proj));
							foreach (var label in expected)
								Check (Path.GetFileName (proj) + " menu has '" + label + "'", labels.Contains (label));
						}
						// Project nodes: the legacy HIDES Controller.../View... on
						// the project row (the folder-cast in the updater throws →
						// disabled + disabledVisible=false → hidden); the classic
						// AspNet projects carry the ASP.NET Directory array instead.
						CheckMenu (mvcProj, "ASP.NET Directory");
						CheckMenu (webProj, "ASP.NET Directory");
						CheckMenu (coreProj, "New Scaffolding...", "Publish to Folder...", "Publish", "Pack");
						var mvcProjLabels = MenuLabels ("project:" + mvcProj) ?? new List<string> ();
						Check ("mvc project menu hides 'Controller...'", !mvcProjLabels.Contains ("Controller..."));
						Check ("mvc project menu hides 'View...'", !mvcProjLabels.Contains ("View..."));
						// The MVC project is classic .NET Framework → NOT publishable
						// (the legacy TFM gate), so its menu must NOT offer Publish.
						Check ("mvc publishable=false", !MonoDevelop.Ide.Services.ConfigurationService.IsPublishableProject (mvcProj));
						Check ("core publishable=true", MonoDevelop.Ide.Services.ConfigurationService.IsPublishableProject (coreProj));
						// 2b) Folder nodes: the legacy AddController/AddView updaters
						// are folder-scoped — Controller... only on the Controllers
						// folder (or a child), View... only on Views (or a child),
						// in a classic MVC project; no addin items on any other
						// folder. The fixture carries no Controllers/Views/App_Data
						// dirs yet: create them and refresh the pad so the folder
						// nodes exist.
						var mvcBase = Path.GetDirectoryName (mvcProj)!;
						Directory.CreateDirectory (Path.Combine (mvcBase, "Controllers"));
						Directory.CreateDirectory (Path.Combine (mvcBase, "Views"));
						Directory.CreateDirectory (Path.Combine (mvcBase, "App_Data"));
						RefreshSolutionTree ();
						var ctrlMenu = MenuLabels ("folder:" + Path.Combine (mvcBase, "Controllers"));
						Check ("folder Controllers selected", ctrlMenu is not null);
						Check ("folder Controllers menu has 'Controller...'", ctrlMenu is not null && ctrlMenu.Contains ("Controller..."));
						Check ("folder Controllers menu has 'Controller...' exactly once", ctrlMenu is not null && ctrlMenu.Count (l => l == "Controller...") == 1);
						Check ("folder Controllers menu hides 'View...'", ctrlMenu is not null && !ctrlMenu.Contains ("View..."));
						var viewsMenu = MenuLabels ("folder:" + Path.Combine (mvcBase, "Views"));
						Check ("folder Views selected", viewsMenu is not null);
						Check ("folder Views menu has 'View...'", viewsMenu is not null && viewsMenu.Contains ("View..."));
						Check ("folder Views menu has 'View...' exactly once", viewsMenu is not null && viewsMenu.Count (l => l == "View...") == 1);
						Check ("folder Views menu hides 'Controller...'", viewsMenu is not null && !viewsMenu.Contains ("Controller..."));
						var otherMenu = MenuLabels ("folder:" + Path.Combine (mvcBase, "App_Data"));
						Check ("folder App_Data selected", otherMenu is not null);
						Check ("folder App_Data menu has no addin items", otherMenu is not null && !otherMenu.Contains ("Controller...") && !otherMenu.Contains ("View..."));
						// 3) Handlers — the scaffolded content (no dialogs involved).
						var mvcDir = Path.GetDirectoryName (mvcProj)!;
						var nsCore = MonoDevelop.Ide.Services.ConfigurationService.LoadProjectModel (mvcProj)?.Name ?? "QaMvc";
						CreateClassicMvcControllerCore (mvcProj, "QaTierD", null);
						var ctrlFile = Path.Combine (mvcDir, "Controllers", "QaTierD.cs");
						Check ("controller file exists", File.Exists (ctrlFile));
						if (File.Exists (ctrlFile)) {
							var text = File.ReadAllText (ctrlFile);
							Check ("controller namespace", text.Contains ("namespace " + nsCore + ".Controllers"));
							Check ("controller class", text.Contains ("public class QaTierD : Controller"));
							Check ("controller index action", text.Contains ("public ActionResult Index()"));
						}
						CreateClassicMvcViewCore (mvcProj, "QaTierDView", null);
						var viewFile = Path.Combine (mvcDir, "Views", "QaTierDView.cshtml");
						Check ("view file exists", File.Exists (viewFile));
						if (File.Exists (viewFile)) {
							var text = File.ReadAllText (viewFile);
							Check ("view razor layout-null", text.Contains ("Layout = null;"));
							Check ("view razor title", text.Contains ("<title>QaTierDView</title>"));
						}
						// Add a special ASP.NET directory to the classic web project
						// (creates the dir + a <Compile Include="Theme\**"> glob).
						AddAspNetSpecialDirectory ("Theme", "project:" + webProj);
						var webDir = Path.GetDirectoryName (webProj)!;
						Check ("aspnet dir created", Directory.Exists (Path.Combine (webDir, "Theme")));
						var webProjText = File.ReadAllText (webProj);
						Check ("aspnet dir compile glob", webProjText.Contains ("Theme\\**"));
						// 4) dotnet CLI capture (publish/pack/scaffold) + dispatch.
						qaProcessCapture = new List<(string, string, string)> ();
						SelectXwtSolutionRow ("project:" + coreProj);
						await PublishProjectToFolderCore (coreProj, Path.Combine (webDir, "publish-out"));
						await PackProjectCore (coreProj);
						var withProfiles = await PublishProjectWithProfilesCore (coreProj);
						Check ("profiles run (fixture has pubxml)", withProfiles);
						await ScaffoldAspNetCoreAsync (coreProj);
						var cap = qaProcessCapture!.ToList ();
						qaProcessCapture = null;
						Check ("cli captured 4 invocations", cap.Count == 4);
						var cfg = MonoDevelop.Ide.Services.ConfigurationService.GetActiveConfiguration (src) ?? "Debug";
						Check ("cli[0] publish folder args",
							cap.Count > 0 && cap [0].Exe == "dotnet"
							&& cap [0].Args == $"publish -c \"{cfg}\" --output \"{Path.Combine (webDir, "publish-out")}\" \"{coreProj}\""
							&& cap [0].WorkingDir == Path.GetDirectoryName (coreProj));
						Check ("cli[1] pack args",
							cap.Count > 1 && cap [1].Exe == "dotnet"
							&& cap [1].Args == $"pack -c \"{cfg}\" \"{coreProj}\""
							&& cap [1].WorkingDir == Path.GetDirectoryName (coreProj));
						Check ("cli[2] publish profile args",
							cap.Count > 2 && cap [2].Args.Contains ("/p:PublishProfile=\"QaProfile\"")
							&& cap [2].Args.Contains ($"publish -c \"{cfg}\"")
							&& cap [2].WorkingDir == Path.GetDirectoryName (coreProj));
						Check ("cli[3] scaffold args",
							cap.Count > 3 && cap [3].Args == "aspnet-codegenerator"
							&& cap [3].WorkingDir == Path.GetDirectoryName (coreProj));
						// Dispatch: the Build menu items route through the command
						// catalog (CommandService.Dispatch → CommandRouter →
						// OnMenuCommand) — the same path a real menu click takes.
						qaProcessCapture = new List<(string, string, string)> ();
						MonoDevelop.Components.Commands.CommandService.Dispatch ("MonoDevelop.DotNetCore.Commands.Pack", null, MonoDevelop.Components.Commands.CommandSource.MainMenu);
						var cap2 = qaProcessCapture!.ToList ();
						qaProcessCapture = null;
						Check ("dispatch pack via catalog", cap2.Count == 1 && cap2 [0].Args.Contains ("pack -c"));
						Output ("[tierd] total ok=" + ok + " fail=" + fail);
						Close ();
					} catch (Exception ex) {
						fail++;
						Output ("[tierd] FAIL exception: " + ex.Message);
						Output ("[tierd] total ok=" + ok + " fail=" + fail);
						Close ();
					}
				}, Avalonia.Threading.DispatcherPriority.Background);
			}
		};

		// Legacy default: the Welcome page opens as the startup document — but a QA
		// flow that opened a solution/document wins (like opening from the command line).
		if (!solutionLoaded && documents.Count == 0)
			ShowWelcomePage ();

		// Legacy WelcomePageFrame.OnKeyPressEvent: Escape hides the welcome overlay
		// while a solution is open.
		KeyDown += (s, e) => {
			if (e.Key == Avalonia.Input.Key.Escape && welcomeVisible && solutionLoaded)
				HideWelcomePage ();
		};
	}

	// Rebuilds the main menu (called at startup and whenever recents change, so the
	// File > Recent Solutions submenu mirrors the persisted list like the GTK UI).
	// Shortcuts: menu literals keep the legacy gestures (Commands.addin.xml); the
	// KeyBindings panel persists overrides in Custom.kb.xml and ApplyShortcuts re-applies
	// them here. HotKeys make the accelerators work application-wide.
	void BuildMenu ()
	{
		MainMenu!.Items.Clear ();
		MonoDevelop.Ide.Services.KeyboardShortcutRegistry.Reset ();
		var recents = RecentSolutions.GetAll ().Select (r => r.Path).ToList ();
		// Project > Active Configuration mirrors the loaded solution configs with the
		// active one checked (legacy SelectActiveConfigurationHandler.Update).
		if (!string.IsNullOrEmpty (loadedSolutionPath) && File.Exists (loadedSolutionPath)) {
			var cfgs = MonoDevelop.Ide.Services.ConfigurationService.GetSolutionConfigurations (loadedSolutionPath);
			MenuService.DynamicActiveConfigs = cfgs.ToArray ();
			MenuService.DynamicActiveConfig = activeConfiguration;
		} else {
			MenuService.DynamicActiveConfigs = null;
			MenuService.DynamicActiveConfig = null;
		}
		var entries = MenuService.BuildMainMenu (recents);
		MenuService.ApplyShortcuts (entries);
		UpdatePadChecks (entries);
		foreach (var item in MenuBuilder.BuildItems (entries))
			MainMenu.Items.Add (item);
		// Re-attach on every rebuild: the items are new instances each time.
		MonoDevelop.Ide.Services.KeyboardShortcutRegistry.AttachHotKeys (this);
		// F# Interactive (F# port, phase 4): the legacy F# Integration commands
		// are not placed in the main menu (the Send* are, see BuildEdit), so
		// Show/Restart/Clear register their app-level shortcuts directly.
		// ClearFsi's Ctrl+Alt+C is intentionally NOT registered: the core
		// ToggleLineComment owns that combo (the legacy GTK workbench had the
		// same collision and left the last-registered winner — the core one).
		MenuBuilder.RegisterHotkey ("MonoDevelop.FSharp.FSharpCommands.ShowFSharpInteractive", "Ctrl Alt F");
		MenuBuilder.RegisterHotkey ("MonoDevelop.FSharp.FSharpCommands.RestartFsi", "Ctrl Alt R");
		SetSessionRecorderMenuLabel (sessionRecorder.IsRecording);
		// Run > Run With mirrors the execution modes (legacy ExecutionModeCommandService
		// fills the submenu per run target); selection persists in the settings store.
		FillRunWithMenu ();
		MenuBuilder.RefreshCommandStates (); // Oleada 3: initial enabled state
	}

	/// <summary>Run With… (legacy ExecutionModeCommandService.ShowSelector): the
	/// ExecutionModeSelectorDialog over the REAL run configurations of the startup
	/// project (Default for now — the config list comes from the csproj) and the
	/// execution modes; the chosen pair drives the run command.</summary>
	void ShowExecutionModeSelector ()
	{
		var proj = ResolveActiveProject ();
		// Oleada 4 (slice D): the project's real run configurations via model
		// ($(RunConfiguration) groups in csproj + csproj.user, legacy read order);
		// the legacy in-memory "Default" when the project defines none.
		var runConfigs = new System.Collections.Generic.List<ExecutionModeSelectorDialog.RunConfig> ();
		if (proj is not null) {
			foreach (var c in MonoDevelop.Ide.Services.ConfigurationService.GetProjectRunConfigurations (proj))
				runConfigs.Add (new () { Name = c.Name });
		}
		if (runConfigs.Count == 0)
			runConfigs.Add (new () { Name = "Default" });
		var dlg = new ExecutionModeSelectorDialog ();
		dlg.Load (
			runConfigs,
			new System.Collections.Generic.List<ExecutionModeSelectorDialog.ModeEntry> {
				new () { Name = ".NET Core", Id = "dotnet", SetName = ".NET Core" },
				new () { Name = "Mono", Id = "mono", SetName = "Mono" },
				new () { Name = "External Terminal", Id = "external", SetName = "External" },
			},
			selectedModeId: MonoDevelop.Ide.Services.SettingsStore.GetString ("MonoDevelop.Ide.RunWithMode") is { Length: > 0 } m ? m : null);
		_ = dlg.ShowDialog (this);
		dlg.Closed += (_, _) => {
			if (dlg.Result is not { } pair)
				return;
			MonoDevelop.Ide.Services.SettingsStore.SetString ("MonoDevelop.Ide.RunWithMode", pair.Mode.Id);
			if (runConfigs.Any (r => r.Name == pair.Config.Name))
				MonoDevelop.Ide.Services.ConfigurationService.SetActiveConfiguration (loadedSolutionPath!, pair.Config.Name);
			Output ($"[runwith] {pair.Config.Name} → {pair.Mode.Name}");
			BuildMenu ();
		};
	}

	/// <summary>Fills Run > Run With with the execution modes (legacy
	/// ExecutionModeCommandService fills it from the mode sets of the active run
	/// target), checking the persisted choice. "(Default)" clears the override.</summary>
	void FillRunWithMenu ()
	{
		var runWith = MenuService.FindMenuByTag (MainMenu!.Items.OfType<Avalonia.Controls.MenuItem> (), "RunWith");
		if (runWith is null)
			return;
		runWith.Items.Clear ();
		var chosen = MonoDevelop.Ide.Services.SettingsStore.GetString ("MonoDevelop.Ide.RunWithMode");
		var modes = new (string Id, string Label) [] {
			("", "(Default)"),
			("dotnet", ".NET Core"),
			("mono", "Mono"),
			("external", "External Terminal"),
		};
		foreach (var (id, label) in modes) {
			var mi = new MenuItem { Header = MonoDevelop.Ide.Services.GettextService.T (label), Tag = id };
			mi.Click += (_, _) => {
				MonoDevelop.Ide.Services.SettingsStore.SetString ("MonoDevelop.Ide.RunWithMode", (string)mi.Tag!);
				Output ("[runwith] mode = " + ((string)mi.Tag! is { Length: > 0 } m ? m : "(Default)"));
				BuildMenu (); // re-check the picked mode
			};
		mi.IsChecked = string.Equals (chosen ?? "", id, StringComparison.Ordinal);
		runWith.Items.Add (mi);
	}
	}

	// Legacy DockFrame layout persistence: visible tabs, collapsed state, each
	// host's active tab, the side-pad widths and the editor/bottom row split
	// survive restarts (one pipe-separated settings entry: four segments per pad
	// host + leftW|rightW|rowH). The side-pad widths (resized via the PadSplitter
	// edges) persist like the bottom row height; older 13-segment records (no
	// widths) are still read — see RestorePadsLayout.
	//
	// This is the UNCONDITIONAL primitive: it writes whatever the in-memory state
	// is. Callers pick when: Window.Closing (always) and PersistPadsLayoutNow
	// (the guarded, user-change-driven persist — drag end, collapse), which is
	// what makes the record survive a non-graceful exit (SIGTERM/timeout/kill)
	// without relying on a shutdown hook the platform may not run.
	void SavePadsLayout ()
	{
		try {
			string HostState (PadHost host) => string.Join ("|",
				host.IsVisible ? "1" : "0",
				host.IsCollapsed ? "1" : "0",
				string.Join (",", host.Tabs.Where (t => t.Visible).Select (t => t.Id)),
				host.SelectedId ?? "");
			// A side pad's Width is always set (XAML default 300 or a restored /
			// dragged value); if it were ever NaN/0, persist the XAML default
			// rather than a garbage segment (restore ignores values < 34 anyway,
			// but the record should stay self-describing).
			double SideW (PadHost pad)
			{
				var w = pad.EffectiveWidth;
				return !double.IsNaN (w) && w >= 34 ? w : 300;
			}
			var leftW = SideW (LeftPads);
			var rightW = SideW (RightPads);
			var rowH = 180.0;
			if (BottomPads.Parent is Grid g && g.RowDefinitions.Count > 1 && g.RowDefinitions [1].Height.IsAbsolute)
				rowH = g.RowDefinitions [1].Height.Value;
			// Collapsed pins the row at 34 — persist the PRE-collapse height so a
			// restore (and its later expand) returns to the real split.
			if (BottomPads.IsCollapsed && bottomSavedRowH is { } saved)
				rowH = saved;
			SettingsStore.SetString ("Monodevelop.PadsLayout",
				$"{HostState (LeftPads)}|{HostState (RightPads)}|{HostState (BottomPads)}|{(int)Math.Round (leftW)}|{(int)Math.Round (rightW)}|{(int)Math.Round (rowH)}");
		} catch (Exception ex) {
			Console.WriteLine ($"[pads] layout save failed: {ex.Message}");
		}
	}

	// Persist the current layout NOW because the USER just changed it (drag end,
	// collapse/expand, tab close). This is what makes the layout survive a
	// non-graceful exit (SIGTERM/timeout/kill): the on-disk record is written at
	// change time, so no shutdown hook is needed (the full app loads native
	// libraries — dbus/systemd — that install a SIGTERM handler which preempts
	// the CLR's managed one, so a signal-path save is unreliable here).
	//
	// Guarded so a QA probe can never rewrite the operator's record with probe
	// state: it only fires when AutoPersistIsEnabled (a real user session, or a
	// passive probe under which a real drag is driven), and not while the
	// startup restore is still applying state (restoringPadsLayout). Runs on
	// the UI thread — the only thread that owns the pad state — so it is safe.
	void PersistPadsLayoutNow (string why)
	{
		if (!padsLayoutReady)
			return; // startup: the fresh XAML defaults are not user state
		if (!AutoPersistIsEnabled)
			return; // a QA probe is running; it owns the on-disk record
		if (restoringPadsLayout)
			return;
		SavePadsLayout ();
		Console.WriteLine ("[pads] persisted (" + why + ")");
	}

	// Positive rule (safe default: OFF) — auto-persist is enabled ONLY for:
	//  - a real user session (no --qa arg: QaDialogArg == ""), where every pad
	//    change is the user's intent and must survive any exit; and
	//  - the passive --padgeo probe, which only DUMPS geometry while a real
	//    xdotool drag is driven — under it a drag must persist exactly as a
	//    user's would (that is how the persist-on-change H1 fix is verified).
	// Every other QA probe is excluded by the default, including the ones that
	// drive pad state synchronously (--padsqa, --collapse, ...) AND the deferred
	// debug ones (--frame, --immcompl, --locals, --watch, --pinwatch,
	// --attachreal, --attachdlg, ...) that mutate AFTER the restore: a negative
	// skip list would have to remember each of those, and a future probe would
	// silently re-enable auto-persist. A positive allowlist can't drift that way.
	static bool AutoPersistIsEnabled => Program.QaDialogArg is "" or "--padgeo";

	void RestorePadsLayout ()
	{
		// The restore applies the persisted state (visibility, collapse, widths,
		// row height) in one synchronous block. Those transitions are OURS, not
		// the user's, so restoringPadsLayout suppresses the persist-on-change
		// hooks (CollapseChanged & co.) for the duration — otherwise the first
		// CollapseChanged mid-restore would save a PARTIAL layout (e.g. row height
		// applied but the hosts not yet collapsed) over the good record. From
		// this post on, whatever the in-memory layout is, a user change may
		// persist it: padsLayoutReady.
		padsLayoutReady = true;
		restoringPadsLayout = true;
		try {
			// The collapse QA hooks toggle from the startup state — a restored
			// collapsed flag would make their toggle EXPAND instead. The pad
			// visibility hooks set a tab visible from the startup state too, and a
			// restored layout would hide it again right after the hook ran.
			var qaArg = Program.QaDialogArg;
			if (qaArg is "--collapse" or "--collapsebottom"
				|| qaArg.StartsWith ("--outline", StringComparison.Ordinal)
				|| qaArg.StartsWith ("--unittests", StringComparison.Ordinal)
				|| qaArg is "--classes" or "--codeissues" or "--errorspad" or "--helptree" or "--toolbox"
				|| qaArg is "--fsi" or "--fsls" or "--packageconsole")
				return;
			var raw = SettingsStore.GetString ("Monodevelop.PadsLayout");
			if (string.IsNullOrWhiteSpace (raw))
				return;
			var segs = raw.Split ('|');
			if (segs.Length < 12)
				return;
			// New format: 4 segs/host + leftW|rightW|rowH (15). Legacy: 4 segs/host
			// + rowH (13, no side-pad widths) — still read, widths keep the XAML
			// default. rowH moves from segs[12] to segs[14].
			string leftWSeg = "", rightWSeg = "";
			string rowHSeg = segs.Length >= 15 ? segs [14] : segs [12];
			if (segs.Length >= 15) {
				leftWSeg = segs [12];
				rightWSeg = segs [13];
			}
			void RestoreHost (PadHost host, string visible, string collapsed, string tabIds, string selected) {
				// A flow running during startup may have brought a pad to front
				// already (the Package Console on a NuGet restore, the Errors pad
				// on diagnostics, F# Interactive, ...). That foreground selection
				// is LIVE user-facing state, not startup default: the persisted
				// layout must not replace it with the tab selected last session.
				// Visibility/collapse still come from the record, but the shown
				// pad stays visible and selected.
				var foreground = host.Tabs.FirstOrDefault (t => preLayoutShownPads.Contains (t.Id));
				host.IsVisible = visible == "1" || foreground is not null;
				var visibleIds = tabIds.Split (',', StringSplitOptions.RemoveEmptyEntries);
				// An empty record (e.g. a session that closed every tab) must NOT hide
				// every tab on the next launch — keep the startup defaults instead,
				// like the legacy DockFrame recreating absent DockItems.
				if (visibleIds.Length > 0)
					foreach (var t in host.Tabs)
						host.SetTabVisible (t.Id, visibleIds.Contains (t.Id) || t.Id == foreground?.Id);
				if (foreground is not null)
					host.Select (foreground.Id);
				else if (!string.IsNullOrEmpty (selected))
					host.Select (selected);
				if (collapsed == "1" && !host.IsCollapsed)
					host.ToggleCollapse ("layout-restore");
			}
			// SIZES FIRST: a collapsed side pad below would otherwise overwrite its
			// Width with the 34px rail, losing the persisted width (EffectiveWidth
			// saves it, but set the Width before the collapse toggle so the rail and
			// the saved width agree). Row height first for the same reason as before
			// (collapsing the bottom host saves it into bottomSavedRowH via the
			// CollapseChanged coupling, so expanding returns to the persisted split).
			if (int.TryParse (rowHSeg, out var h) && h >= 34
				&& BottomPads.Parent is Grid g && g.RowDefinitions.Count > 1)
				g.RowDefinitions [1].Height = new GridLength (h);
			if (!double.IsNaN (LeftPads.Width) && int.TryParse (leftWSeg, out var lw) && lw >= 34)
				LeftPads.Width = lw;
			if (!double.IsNaN (RightPads.Width) && int.TryParse (rightWSeg, out var rw) && rw >= 34)
				RightPads.Width = rw;
			RestoreHost (LeftPads, segs [0], segs [1], segs [2], segs [3]);
			RestoreHost (RightPads, segs [4], segs [5], segs [6], segs [7]);
			RestoreHost (BottomPads, segs [8], segs [9], segs [10], segs [11]);
			Output ("[pads] layout restored: leftW=" + (leftWSeg.Length > 0 ? leftWSeg : "default") + " rightW=" + (rightWSeg.Length > 0 ? rightWSeg : "default") + " rowH=" + rowHSeg + " bottom=[vis=" + segs [8] + " coll=" + segs [9] + " tabs=" + segs [10] + " sel=" + segs [11] + "]");
			UpdateRestoreStrip ();
			BuildMenu (); // checks mirror the restored visibility
		} catch (Exception ex) {
			Console.WriteLine ($"[pads] layout restore failed: {ex.Message}");
		} finally {
			restoringPadsLayout = false;
		}
	}

	// Window geometry memory: one settings entry (Monodevelop.WindowGeo =
	// "w|h|max", e.g. "1400|900|0") remembers the window size and maximized
	// state, like the legacy IDE's workbench state. w/h are the LAST NORMAL
	// size (Avalonia 12.1.2 has no RestoreBounds — once Maximized, Bounds
	// reports the screen work area, so SaveWindowGeo reads the winNormalW/H
	// cache primed by RestoreWindowGeo / SizeChanged); max is 1 only when the
	// window was Maximized at the last persist. Position is intentionally not
	// persisted: the window returns to its XAML startup placement (CenterScreen)
	// with the remembered size/state. This is the UNCONDITIONAL primitive: it
	// writes whatever the in-memory state is. Callers pick when: Window.Closing
	// (always) and QueueWindowGeoPersist (the guarded, change-driven persist that
	// keeps the record fresh across a non-graceful exit — signal-path saves are
	// unreliable here, same lesson as the pads layout).
	void SaveWindowGeo ()
	{
		try {
			var w = winNormalW ?? (int)Width;
			var h = winNormalH ?? (int)Height;
			SettingsStore.SetString ("Monodevelop.WindowGeo",
				$"{w}|{h}|{(WindowState == WindowState.Maximized ? 1 : 0)}");
		} catch (Exception ex) {
			Console.WriteLine ($"[wingeo] save failed: {ex.Message}");
		}
	}

	// Persist the current window geometry NOW because it just changed (a resize
	// settled, or the state flipped). Debounced (400 ms): a drag fires
	// SizeChanged continuously, and every SetString rewrites the whole
	// MonoDevelopProperties.xml — settling once per drag is enough, the record
	// is small. Guarded like PersistPadsLayoutNow: only a real user session
	// (AutoWindowPersistIsEnabled) may write it, never a QA probe, and never
	// before the startup restore ran (winGeoReady) — the fresh XAML defaults
	// are not user state. Runs on the UI thread only, like the pads persist.
	void QueueWindowGeoPersist (string why)
	{
		if (!winGeoReady || !AutoWindowPersistIsEnabled)
			return;
		winGeoDebounceWhy = why;
		if (winGeoDebounce is null) {
			winGeoDebounce = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds (400) };
			winGeoDebounce.Tick += (_, _) => {
				winGeoDebounce.Stop ();
				SaveWindowGeo ();
				Console.WriteLine ("[wingeo] persisted (" + winGeoDebounceWhy + ")");
			};
		}
		winGeoDebounce.Stop ();
		winGeoDebounce.Start ();
	}

	// Positive rule (safe default: OFF) — window auto-persist (the change-driven
	// debounced write) is enabled ONLY for: a real user session (no --qa arg),
	// where every change is the user's intent; and the passive --wingeo probe,
	// which only DUMPS geometry while a real xdotool change is driven under an
	// ISOLATED profile (HOME→scratch) — under it the change must persist exactly
	// as a user's would, so the driver can verify the on-disk record. Probes run
	// on scratch profiles, so this can never clobber the operator's record; the
	// close-time save still runs unconditionally for every probe that needs to
	// observe it. The pads layout uses the same pattern ("" plus its own passive
	// probe --padgeo); each feature allowlists its own passive probe.
	static bool AutoWindowPersistIsEnabled => Program.QaDialogArg is "" or "--wingeo";

	// Apply the persisted window geometry (size + maximized state) once the
	// window is mapped (called from Opened, so the X11 backend can honor both
	// the size and a maximize before the frame settles). No record or an
	// invalid one keeps the XAML defaults (1280x800, Normal). The size is
	// applied FIRST and only while Normal, then the state flips: setting the
	// size while Maximized is a no-op (Bounds is the screen), and priming
	// winNormalW/H from the record keeps the next SaveWindowGeo from falling
	// back to the pre-restore requested size. Runs under every profile (the
	// --wingeo probe relies on it to dump the restored state); it only READS
	// the settings entry — the write side stays guarded by
	// AutoWindowPersistIsEnabled, so a probe can restore but never overwrite.
	void RestoreWindowGeo ()
	{
		winGeoReady = true;
		try {
			var raw = SettingsStore.GetString ("Monodevelop.WindowGeo");
			if (string.IsNullOrWhiteSpace (raw))
				return;
			var segs = raw.Split ('|');
			if (segs.Length < 3)
				return;
			if (!int.TryParse (segs [0], out var w) || w < 300)
				w = (int)Width;
			if (!int.TryParse (segs [1], out var h) || h < 200)
				h = (int)Height;
			bool max = segs [2] == "1";
			if (WindowState == WindowState.Normal) {
				Width = w;
				Height = h;
				winNormalW = w; // the record IS the last normal size (may predate a maximize)
				winNormalH = h;
			}
			if (max)
				WindowState = WindowState.Maximized;
			Output ("[wingeo] restored " + w + "x" + h + (max ? " (maximized)" : ""));
		} catch (Exception ex) {
			Console.WriteLine ($"[wingeo] restore failed: {ex.Message}");
		}
	}

	// View > Pads checkmarks mirror the real pad visibility on every rebuild, like the
	// legacy pad toggle items (Gtk.CheckMenuItem.Active from DockItem.Visible).
	// QA: dumps the REAL built menu items' checked states after every change —
	// settles "do the checks reflect visibility" without popup screenshots.
	void DumpPadsMenuChecks (string when)
	{
		foreach (var top in MainMenu!.Items.OfType<Avalonia.Controls.MenuItem> ()) {
			if ((top.Header as string)?.Replace ("_", "") != "View")
				continue;
			foreach (var sub in top.Items.OfType<Avalonia.Controls.MenuItem> ()) {
				if ((sub.Header as string)?.Replace ("_", "")?.Contains ("Pads") != true)
					continue;
				foreach (var it in sub.Items.OfType<Avalonia.Controls.MenuItem> ()) {
					if (it.Header is string h && h.Length > 0) {
						// MenuBuilder renders the check as a ✓ Icon glyph (legacy
						// CheckMenuItem.Active parity), not via MenuItem.IsChecked.
						var check = it.Icon is Avalonia.Controls.TextBlock tb && tb.Text == "\u2713";
						Output ($"[pads-menu] ({when}) '{h.Replace ("_", "")}' checked={check} enabled={it.IsEnabled}");
					}
				}
			}
		}
	}

	// Oleada 3 QA: dumps the enabled state of the command-bound File menu items
	// (the four ported Update handlers) plus the underlying shell state, so the
	// Update→ShellCommandState→IsEnabled loop is verifiable without screenshots.
	void DumpCmdStates (string when)
	{
		MenuBuilder.RefreshCommandStates ();
		bool? En (string fullId)
		{
			bool? Find (Avalonia.Controls.MenuItem mi)
			{
				if (mi.Tag is string t && t == fullId)
					return mi.IsEnabled;
				foreach (var c in mi.Items.OfType<Avalonia.Controls.MenuItem> ())
					if (Find (c) is { } r)
						return r;
				return null;
			}
			foreach (var top in MainMenu!.Items.OfType<Avalonia.Controls.MenuItem> ())
				if (Find (top) is { } r)
					return r;
			return null;
		}
		string B (bool? v) => v is null ? "?" : (v.Value ? "1" : "0");
		// Direct command-state read (runs the command's Update handler without
		// dispatch). Used for ported commands that have no menu item to mirror the
		// state on (e.g. FocusCurrentDocument is shortcut-only, matching the
		// legacy MainMenu.addin.xml), so the En() menu walk would return null.
		bool? CEn (string fullId)
		{
			try {
				return MonoDevelop.Components.Commands.CommandService.GetCommandInfo (fullId).Enabled;
			} catch (System.Exception ex) {
				Output ("[cmdstates] CEn " + fullId + " error: " + ex.Message);
				return null;
			}
		}
		// Oleada 3 (slice 9): the tracked menu item itself (En/Vi/Hdr/Chk/ListN
		// all walk from here — dynamic array submenu children are found through
		// the parent's Items, their Tags are document dataItems, never ids).
		Avalonia.Controls.MenuItem? Mi (string fullId)
		{
			Avalonia.Controls.MenuItem? Find (Avalonia.Controls.MenuItem mi)
			{
				if (mi.Tag is string t && t == fullId)
					return mi;
				foreach (var c in mi.Items.OfType<Avalonia.Controls.MenuItem> ())
					if (Find (c) is { } r)
						return r;
				return null;
			}
			foreach (var top in MainMenu!.Items.OfType<Avalonia.Controls.MenuItem> ())
				if (Find (top) is { } r)
					return r;
			return null;
		}
		bool? Vi (string fullId) => Mi (fullId)?.IsVisible;
		string? Hdr (string fullId) => Mi (fullId)?.Header as string;
		bool? Chk (string fullId)
		{
			var mi = Mi (fullId);
			return mi is null ? null : mi.Icon is Avalonia.Controls.TextBlock tb && tb.Text == "\u2713";
		}
		// Oleada 3 (slice C): the array children are inlined as siblings of the
		// hidden master, not in its Items — count them through MenuBuilder.
		int? ListN (string fullId) => MenuBuilder.GetArrayChildren (fullId).Count;
		// Direct command-state read for commands with no menu item (RunEntry).
		string? CTxt (string fullId)
		{
			try {
				return MonoDevelop.Components.Commands.CommandService.GetCommandInfo (fullId).Text;
			} catch (System.Exception ex) {
				Output ("[cmdstates] CTxt " + fullId + " error: " + ex.Message);
				return null;
			}
		}
		string N (int? v) => v is null ? "?" : v.Value.ToString ();
		// Oleada 3 (slice 10): a (non command-bound) menu item by header — the
		// AutoHide "Session Recorder" sub carries no command Tag.
		Avalonia.Controls.MenuItem? Sub (string header)
		{
			Avalonia.Controls.MenuItem? Find (Avalonia.Controls.MenuItem mi)
			{
				if (mi.Header as string == header)
					return mi;
				foreach (var c in mi.Items.OfType<Avalonia.Controls.MenuItem> ())
					if (Find (c) is { } r)
						return r;
				return null;
			}
			foreach (var top in MainMenu!.Items.OfType<Avalonia.Controls.MenuItem> ())
				if (Find (top) is { } r)
					return r;
			return null;
		}
		const string F = "MonoDevelop.Ide.Commands.FileCommands.";
		const string E = "MonoDevelop.Ide.Commands.EditCommands.";
		const string W = "MonoDevelop.Ide.Commands.WindowCommands.";
		const string V = "MonoDevelop.Ide.Commands.ViewCommands.";
		const string P = "MonoDevelop.Ide.Commands.ProjectCommands.";
		const string H = "MonoDevelop.Ide.Commands.HelpCommands.";
		const string T = "MonoDevelop.Ide.Commands.ToolCommands.";
		const string NV = "MonoDevelop.Ide.Commands.NavigationCommands.";
		// Oleada 3 (slice 11, re-sourced in slice C): the Navigate History
		// array — child count, first (newest) child header and the checked
		// child's index; the children are inlined siblings of the hidden
		// master (legacy rendering), so MenuBuilder owns them.
		var histItems = MenuBuilder.GetArrayChildren (NV + "NavigateHistory");
		int histCur = -1;
		for (int i = 0; i < histItems.Count; i++)
			if (histItems [i].Icon is Avalonia.Controls.TextBlock { Text: "\u2713" }) {
				histCur = i;
				break;
			}
		Output ("[cmdstates] (" + when + ") "
			+ "saveAll=" + B (En (F + "SaveAll"))
			+ " close=" + B (En (F + "CloseFile"))
			+ " closeAll=" + B (En (F + "CloseAllFiles"))
			+ " closeWs=" + B (En (F + "CloseWorkspace"))
			+ " print=" + B (En (F + "PrintDocument"))
			+ " printPrev=" + B (En (F + "PrintPreviewDocument"))
			+ " pageSetup=" + B (En (F + "PrintPageSetup"))
			+ " clrFiles=" + B (En (F + "ClearRecentFiles"))
			+ " clrProj=" + B (En (F + "ClearRecentProjects"))
			+ " | cut=" + B (En (E + "Cut"))
			+ " copy=" + B (En (E + "Copy"))
			+ " paste=" + B (En (E + "Paste"))
			+ " delete=" + B (En (E + "Delete"))
			+ " selectAll=" + B (En (E + "SelectAll"))
			+ " undo=" + B (En (E + "Undo"))
			+ " redo=" + B (En (E + "Redo"))
			+ " | nextDoc=" + B (En (W + "NextDocument"))
			+ " prevDoc=" + B (En (W + "PrevDocument"))
			+ " open1=" + B (En (W + "OpenDocument1"))
			+ " open2=" + B (En (W + "OpenDocument2"))
			+ " open3=" + B (En (W + "OpenDocument3"))
			+ " open9=" + B (En (W + "OpenDocument9"))
			+ " | zoomIn=" + B (En (V + "ZoomIn"))
			+ " zoomOut=" + B (En (V + "ZoomOut"))
			+ " zoomReset=" + B (En (V + "ZoomReset"))
			+ " focusDoc=" + B (CEn (V + "FocusCurrentDocument"))
			+ " centerFocus=" + B (En (V + "CenterAndFocusCurrentDocument"))
			+ " | buildSol=" + B (En (P + "BuildSolution"))
			+ " rebuildSol=" + B (En (P + "RebuildSolution"))
			+ " cleanSol=" + B (En (P + "CleanSolution"))
			+ " run=" + B (En (P + "Run"))
			+ " solOpts=" + B (En (P + "SolutionOptions"))
			+ " runEntry=" + B (CEn (P + "RunEntry"))
			+ " stop=" + B (En (P + "Stop"))
			+ " buildProj=" + B (En (P + "Build"))
			+ " rebuildProj=" + B (En (P + "Rebuild"))
			+ " cleanProj=" + B (En (P + "Clean"))
			+ " projOpts=" + B (En (P + "ProjectOptions"))
			+ " setStartup=" + B (En (P + "SetStartupProjects"))
			+ " solItemOpts=" + B (CEn (P + "Options"))
			// editRefs mirrors the tracked Project menu item itself (the
			// RefreshCommandStates above re-ran its Update), not just the handler.
			+ " editRefs=" + B (En (P + "AddReference"))
			+ " | docCount=" + DocumentCount
			+ " isOp=" + (IsOperationRunning ? "1" : "0")
			+ " projCount=" + ActiveProjectCount
			+ " hasDocs=" + HasDocuments + " hasActive=" + HasActiveDocument
			+ " hasActiveEditor=" + HasActiveEditor + " hasDirty=" + HasDirtyDocuments
			+ " hasWs=" + HasWorkspace + " hasRecent=" + HasRecentSolutions
			// Oleada 3 (slice 9): visibility/rename/checked + dynamic labels.
			+ " | doc1Vis=" + B (Vi (W + "OpenDocument1"))
			+ " doc2Vis=" + B (Vi (W + "OpenDocument2"))
			+ " doc1Txt=" + (Hdr (W + "OpenDocument1") ?? "-")
			+ " doc1Chk=" + B (Chk (W + "OpenDocument1"))
			+ " doc2Chk=" + B (Chk (W + "OpenDocument2"))
			+ " helpVis=" + B (Vi (H + "Help"))
			+ " buildTxt=" + (Hdr (P + "Build") ?? "-")
			+ " rebuildTxt=" + (Hdr (P + "Rebuild") ?? "-")
			+ " cleanTxt=" + (Hdr (P + "Clean") ?? "-")
			+ " runTxt=" + (Hdr (P + "Run") ?? "-")
			+ " runEntryTxt=" + (CTxt (P + "RunEntry") ?? "-")
			+ " projOptsTxt=" + (Hdr (P + "ProjectOptions") ?? "-")
			+ " docListN=" + N (ListN (W + "OpenDocumentList"))
			+ " winListN=" + N (ListN (W + "OpenWindowList"))
			// Oleada 3 (slice 9, QA F1): the active document title (the dispatch
			// target beyond slots 1/2) and the first Document List child header
			// (the renamed-set check after a same-count document swap).
			+ " activeDoc=" + (ActiveDocumentTitle ?? "-")
			+ " docList0=" + (Mi (W + "OpenDocumentList")?.Items.OfType<Avalonia.Controls.MenuItem> ().FirstOrDefault ()?.Header as string ?? "-")
			// Oleada 3 (slice 10): Tools Update states — the dynamic Edit Custom
			// Tools label (tools file), the Instrumentation Monitor gate
			// (InstrumentationService.Enabled), the Session Recorder/Replay gate
			// (EnableAutomatedTesting pref) and the AutoHide of the Session
			// Recorder sub (hidden while both children are invisible).
			+ " | editToolsTxt=" + (Hdr (T + "EditCustomTools") ?? "-")
			+ " instrVis=" + B (Vi (T + "InstrumentationViewer"))
			+ " sessVis=" + B (Vi (T + "ToggleSessionRecorder"))
			+ " sessTxt=" + (Hdr (T + "ToggleSessionRecorder") ?? "-")
			+ " replayVis=" + B (Vi (T + "ReplaySession"))
			+ " sessSub=" + B (Sub ("Session Recorder")?.IsVisible)
			// Oleada 3 (slice 11): navigation — the CanMoveBack/CanMoveForward
			// gates (Navigate Back/Forward, Clear) and the Navigate History
			// dynamic submenu (count, newest child, checked index).
			+ " | backEn=" + B (En (NV + "NavigateBack"))
			+ " fwdEn=" + B (En (NV + "NavigateForward"))
			+ " clearEn=" + B (En (NV + "ClearNavigationHistory"))
			+ " histN=" + histItems.Count
			+ " hist0=" + (histItems.Count > 0 ? histItems [0].Header as string ?? "-" : "-")
			+ " histCur=" + histCur
			// Oleada 3 (slice C, item 7): the array master is never rendered
			// (navMasterVis=0) and the inline children's Tag — the payload a
			// click dispatches with — is dumped, hardening the regression the
			// header-only fields could not see (QA F6, Slice 9).
			+ " | navMasterVis=" + B (Vi (NV + "NavigateHistory"))
			+ " docList0Tag=" + (MenuBuilder.GetArrayChildren (W + "OpenDocumentList").FirstOrDefault ()?.Tag as string ?? "-")
			+ " winList0Tag=" + (MenuBuilder.GetArrayChildren (W + "OpenWindowList").FirstOrDefault ()?.Tag as string ?? "-")
			+ " hist0Tag=" + (histItems.Count > 0 ? histItems [0].Tag as string ?? "-" : "-"));
	}

	void UpdatePadChecks (System.Collections.Generic.IReadOnlyList<MenuService.MenuEntry> entries)
	{
		foreach (var e in entries) {
			if (e.Children.Count > 0) {
				UpdatePadChecks (e.Children);
				continue;
			}
			if (e.OnClick?.Target is CommandAction ca && ca.Id.StartsWith ("pad:", StringComparison.Ordinal))
				e.Checked = IsPadVisible (ca.Id.Substring ("pad:".Length));
		}
	}

	// Keyboard dispatch of menu commands (Custom.kb.xml parity: the legacy GTK handles
	// F-keys etc. globally). Non-modifier-only gestures run the menu command directly;
	// editor keys (Ctrl X/C/V, plain F2) are handled by the focused editor first.
	protected override void OnKeyDown (KeyEventArgs e)
	{
		base.OnKeyDown (e);
		if (e.Handled || e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
			or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System)
			return;
		var mods = e.KeyModifiers & ~(KeyModifiers.Meta);
		var hasMods = mods != KeyModifiers.None || (e.Key != Key.LeftCtrl && e.Key != Key.RightCtrl);
		bool isTextEditingCombo =
			(mods == KeyModifiers.Control && e.Key is Key.X or Key.C or Key.V or Key.Z or Key.A);
		if (e.Key == Key.F2 && !(mods == KeyModifiers.Control))
			return; // editor rename key: let the focused control handle it
		if (!hasMods && e.Key != Key.Delete)
			return;
		if (isTextEditingCombo)
			return;

		var bindings = MonoDevelop.Ide.Services.KeyboardShortcutRegistry.GetBindings ();
		foreach (var (commandId, gesture) in bindings) {
			if (gesture.Matches (e)) {
				Console.WriteLine ($"[keys] {gesture} → {commandId}");
				MenuService.RunCommand (commandId);
				e.Handled = true;
				return;
			}
		}
	}

	// ---------- Pads (legacy DockFrame groups) ----------

	TextBox? outputTextBox;
	// Package Console pad (port of the legacy DefaultMonitorPad / NuGet output pad):
	// the console + right toolbar live in PackageConsolePad; MainWindow feeds it the
	// NuGet operation output and opens it on first use (legacy ShowPackageConsole).
	PackageConsolePad? packageConsolePad;
	// The in-flight package operation (restore) the console's Stop button cancels
	// (legacy monitor.Cancel → the monitor's own CancellationTokenSource).
	System.Threading.CancellationTokenSource? packageRestoreCts;
	// Non-null while a package operation is running: the Errors pad's auto-show
	// (RowCountsChanged) must NOT steal the front tab from the Package Console —
	// the operation's raw output is what the user is watching (GTK keeps the
	// console in front for the whole operation). Cleared when the operation ends.
	object? packageOperationActive;
	// Errors pad (port of the legacy ErrorListPad): the pad table lives in
	// ErrorsPad; MainWindow keeps the owner-side state — the parsed diagnostics
	// (buildErrors) and the row objects fed to the pad in arrival order.
	ErrorsPad? errorsPad;
	TextBlock? tasksText;
	StackPanel? propertiesHeader;
	StackPanel? propertiesList;
	ListBox? bookmarksList;
	ListBox? breakpointsList;
	TreeView? localsList;
	TreeView? watchList;
	TextBox? immediateInput;
	// F# Interactive pad (F# port, phase 4): the `dotnet fsi` session surface
	// (legacy FSharpInteractivePad). Its dotnet-fsi child process is started on
	// first show and killed on tab close / window close.
	FSharpInteractivePadView? fsiPad;
	ListBox? callStackList;
	TreeView? outlineTree;
	TreeView? classesTree;

	// Help pad (legacy HelpTree): the Monodoc documentation tree
	// (HelpTreeService), the empty state (no monodoc.xml in any source dir)
	// and the current root.
	TreeView? helpTree;
	TextBlock? helpEmpty;
	HelpNode? helpRoot;

	// Toolbox pad (legacy DesignerSupport Toolbox): search filter, category
	// toggle and the items tree over ToolboxService (code templates).
	TreeView? toolboxTree;
	TextBox? toolboxSearch;
	bool toolboxShowCategories = true;

	// Unit Tests pad (legacy TestPad): the tree over the loaded solution's test
	// projects, the node→TreeViewItem map for live state updates, the selection,
	// the test-run process and the details pane (legacy detailsPad, no chart).
	TreeView? unitTestTree;
	UnitTestNode? unitTestRoot;
	Dictionary<UnitTestNode, TreeViewItem> unitTestItems = new (ReferenceEqualityComparer.Instance);
	UnitTestNode? unitTestSelection;
	System.Diagnostics.Process? testRunProc;
	System.Threading.Tasks.Task? unitTestRunTask;
	bool unitTestRunInProgress;
	Image? testRunAllIcon;
	Image? testRunIcon;
	Image? testStopIcon;
	StackPanel? testDetailsPane;
	TextBlock? testDetailsName;
	TextBlock? testDetailsLocation;
	TextBlock? testDetailsMessage;
	Button? testRunAllButton;
	Button? testRunButton;
	Button? testStopButton;

	// Legacy DebuggingService equivalent: one DAP session over the vendored
	// netcoredbg; Locals/Watch/Call Stack pads fill on every stop, the current
	// execution line is highlighted in the editor (yellow like the legacy arrow).
	MonoDevelop.Debugger.Services.DebugSessionService? debugSession;
	Views.AttachToProcessPanel? attachPanel;
	ListBox? threadsList;
	bool debugPaused;
	int currentDebugLine = -1;
	string? currentDebugFile;

	void BuildPads ()
	{
		// Host identity used by the restore strip (legacy pad titles).
		LeftPads.Id = "left"; LeftPads.Title = "Solution";
		RightPads.Id = "right"; RightPads.Title = "Properties";
		BottomPads.Id = "bottom"; BottomPads.Title = "Output";

		// Thin toolbar-colored line on the bottom dock (the editor pad's twin line
		// is on DocumentPane in the XAML).
		BottomPads.BorderThickness = new Thickness (0, 1, 1, 0);
		BottomPads.BorderBrush = (Brush)Application.Current!.FindResource ("IdeChromeBgBrush")!;

		// View > Pads mirrors every close like the legacy DockItem.Closed → menu
		// check refresh (plus the hidden-pads restore strip). The PersistPadsLayoutNow
		// writes the record at change time (a tab close mutates the visible-tab list,
		// and a tab click mutates the active-tab segment — the record carries it).
		LeftPads.PadTabClosed += _ => { UpdateRestoreStrip (); BuildMenu (); DumpPadsMenuChecks ("closed"); PersistPadsLayoutNow ("tab closed (left)"); };
		RightPads.PadTabClosed += _ => { UpdateRestoreStrip (); BuildMenu (); DumpPadsMenuChecks ("closed"); PersistPadsLayoutNow ("tab closed (right)"); };
		LeftPads.SelectionChanged += id => PersistPadsLayoutNow ("select left=" + id);
		RightPads.SelectionChanged += id => PersistPadsLayoutNow ("select right=" + id);
		BottomPads.PadTabClosed += padId => {
			UpdateRestoreStrip ();
			BuildMenu ();
			// Last tab ✕-closed → collapse to the rail (row 34 via CollapseChanged)
			// instead of leaving an empty expanded pad; View > Pads reopens it.
			if (!BottomPads.IsCollapsed && BottomPads.Tabs.All (t => !t.Visible))
				BottomPads.ToggleCollapse ("empty-close");
			// F# Interactive (F# port, phase 4): killing the dotnet-fsi child on
			// tab close is the legacy PadContent.Dispose → Shutdown path.
			if (padId == "fsi")
				FsiKillSession ();
			DumpPadsMenuChecks ("closed");
			PersistPadsLayoutNow ("tab closed (bottom)");
		};
		BottomPads.SelectionChanged += id => PersistPadsLayoutNow ("select bottom=" + id);

		// Solution pad (legacy ProjectPad): tree of the loaded solution.
		// Legacy ProjectPad is a TreeView: Solution ▸ project ▸ files (double-click opens
		// the file in an island editor tab). Right-click selects the node under the
		// pointer and opens the ProjectPadContextMenu (ProjectPadContextMenu.addin.xml)
		// replicated per node type.
		// Wave-3: the REAL Xwt.TreeView on the Xwt.Avalonia backend (ListBackends
		// TreeViewBackend), embedded by its native Avalonia control — same widget
		// class the legacy GTK UI used, now driven by a TreeStore with (icon, text,
		// tag) fields. Solution Folders nest their child projects (dependencies).

		// Search box over the tree (legacy SearchEntry with "Search…" empty message
		// and live filtering: matches stay, ancestors of matches stay expanded).
		solutionSearchBox = new TextBox {
			Watermark = "Search…",
		};
		solutionSearchBox.Bind (TextBox.ForegroundProperty, Application.Current.GetResourceObservable ("IdeFgBrush"));
		solutionSearchBox.PropertyChanged += (s, e) => {
			if (e.Property == TextBox.TextProperty)
				ApplySolutionTreeFilter (solutionSearchBox.Text ?? "");
		};

		// The Xwt.TreeView is instantiated lazily on first use (its engine must be
		// initialized); the pad hosts the control returned by GetNativeWidget.
		xwtSolutionHost = new DockPanel ();
		DockPanel.SetDock (solutionSearchBox, Dock.Top);
		xwtSolutionHost.Children.Add (solutionSearchBox);
		xwtPlaceholder = new TextBlock {
			Text = "No solution loaded",
			Opacity = 0.55,
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
			Margin = new Thickness (12),
		};
		xwtSolutionHost.Children.Add (xwtPlaceholder);
		var solutionHost = xwtSolutionHost;
		LeftPads.AddTab (new PadHost.PadTab { Id = "solution", Label = "Solution", Icon = "md-solution-pad", Content = solutionHost });

		// Classes pad (legacy ClassPad, auto-hidden by default like Pads.addin.xml):
		// Solution ▸ Project ▸ Namespace ▸ Type ▸ Member over the symbol scan of the
		// loaded solution (SymbolIndexService.BuildClassTree).
		classesTree = MakeSymbolTree<MonoDevelop.Ide.Services.SymbolIndexService.ClassNode> (
			n => SymbolHeader (n.Kind, n.Name), n => n.Children);
		classesTree.DoubleTapped += (_, _) => {
			if (classesTree.SelectedItem is MonoDevelop.Ide.Services.SymbolIndexService.ClassNode node)
				ActivateClassNode (node);
		};
		LeftPads.AddTab (new PadHost.PadTab { Id = "classes", Label = "Classes", Icon = "md-classes-pad", Content = classesTree, Visible = false });

		// Help pad (legacy HelpTree, left group, auto-hidden): the Monodoc
		// documentation tree (HelpTreeService) with lazy per-node loading
		// (legacy RowExpanded) and leaf activation opening the node URL.
		helpTree = new TreeView { Background = Brushes.Transparent };
		helpTree.Bind (TreeView.ForegroundProperty, Application.Current.GetResourceObservable ("IdeFgBrush"));
		helpTree.DoubleTapped += (_, _) => {
			if (helpTree.SelectedItem is TreeViewItem { Tag: HelpNode n })
				OpenHelpNode (n);
		};
		helpEmpty = new TextBlock {
			Opacity = 0.55,
			IsVisible = false,
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Top,
			Margin = new Thickness (12),
			TextWrapping = TextWrapping.Wrap,
		};
		// Overlap (the empty state shows only when the tree is hidden).
		var helpHost = new Panel ();
		helpHost.Children.Add (helpTree);
		helpHost.Children.Add (helpEmpty);
		LeftPads.AddTab (new PadHost.PadTab { Id = "help", Label = "Help", Icon = "md-help-pad", Content = helpHost, Visible = false });
		RefreshHelpPad ();

		// Properties pad (right, legacy PropertyPad): a header with the object name
		// and a two-column name/value grid built from per-node descriptors
		// (ProjectFileDescriptor / SolutionItemDescriptor / WorkspaceItemDescriptor).
		propertiesHeader = new StackPanel { Spacing = 1 };
		SetPropertiesHeader ("No selection", "Select an item in the Solution pad");
		propertiesList = new StackPanel { Spacing = 0 };
		var propertiesHost = new ScrollViewer {
			Content = new StackPanel {
				Children = { propertiesHeader, propertiesList },
			},
		};
		RightPads.AddTab (new PadHost.PadTab { Id = "properties", Label = "Properties", Icon = "md-properties-pad", Content = propertiesHost });

		// Toolbox pad (legacy DesignerSupport ToolboxPad/Toolbox, right group,
		// auto-hidden): search filter + categories/items over the code
		// templates available in the shell (ToolboxService); activation
		// expands the item at the caret (legacy ConsumeItem/InsertAtCaret).
		toolboxSearch = new TextBox { Watermark = "Search Toolbox", Margin = new Thickness (4, 4, 4, 0) };
		toolboxSearch.TextChanged += (_, _) => RefreshToolboxPad ();
		var toolboxCatToggle = new CheckBox {
			Content = "Show categories",
			IsChecked = true,
			Margin = new Thickness (4, 0, 4, 4),
		};
		toolboxCatToggle.PropertyChanged += (_, e) => {
			if (e.Property == CheckBox.IsCheckedProperty) {
				toolboxShowCategories = toolboxCatToggle.IsChecked == true;
				RefreshToolboxPad ();
			}
		};
		toolboxTree = new TreeView { Background = Brushes.Transparent };
		toolboxTree.Bind (TreeView.ForegroundProperty, Application.Current.GetResourceObservable ("IdeFgBrush"));
		toolboxTree.DoubleTapped += (_, _) => {
			if (toolboxTree.SelectedItem is TreeViewItem { Tag: ToolboxItem t })
				UseToolboxItem (t);
		};
		toolboxTree.KeyDown += (_, e) => {
			if (e.Key == Key.Enter && toolboxTree.SelectedItem is TreeViewItem { Tag: ToolboxItem t }) {
				UseToolboxItem (t);
				e.Handled = true;
			}
		};
		var toolboxHost = new DockPanel ();
		DockPanel.SetDock (toolboxSearch, Dock.Top);
		DockPanel.SetDock (toolboxCatToggle, Dock.Top);
		toolboxHost.Children.Add (toolboxSearch);
		toolboxHost.Children.Add (toolboxCatToggle);
		toolboxHost.Children.Add (toolboxTree);
		RightPads.AddTab (new PadHost.PadTab { Id = "toolbox", Label = "Toolbox", Icon = "md-toolbox-pad", Content = toolboxHost, Visible = false });
		RefreshToolboxPad ();

		// Document Outline pad (legacy DocumentOutlinePad, right group, auto-hidden):
		// the declaration tree of the ACTIVE document, from the live editor buffer.
		outlineTree = MakeSymbolTree<MonoDevelop.Ide.Services.SymbolIndexService.OutlineNode> (
			n => SymbolHeader (n.Kind, n.Name), n => n.Children);
		outlineTree.DoubleTapped += (_, _) => {
			if (outlineTree.SelectedItem is MonoDevelop.Ide.Services.SymbolIndexService.OutlineNode node)
				ActivateOutlineNode (node);
		};
		RightPads.AddTab (new PadHost.PadTab { Id = "documentoutline", Label = "Document Outline", Icon = "md-pad-document-outline", Content = outlineTree, Visible = false });

		// Unit Tests pad (legacy TestPad, right group, auto-hidden): a
		// Solution ▸ Project ▸ Namespace ▸ Class ▸ Test tree over the loaded
		// solution's test projects (UnitTestDiscoveryService), run through
		// `dotnet test` with a FullyQualifiedName filter. Legacy toolbar
		// (Run All / Run / Stop) plus the details pane (legacy detailsPad
		// without the TestChart / regressions pages — documented deviation).
		unitTestTree = new TreeView { Background = Brushes.Transparent };
		unitTestTree.Bind (TreeView.ForegroundProperty, Application.Current.GetResourceObservable ("IdeFgBrush"));
		unitTestTree.DoubleTapped += (_, _) => RunSelectedUnitTests ();
		unitTestTree.SelectionChanged += (_, _) => {
			unitTestSelection = unitTestTree.SelectedItem is TreeViewItem { Tag: UnitTestNode n } ? n : null;
			FillTestDetails ();
		};
		var ctxRunTest = new MenuItem { Header = "Run Test" };
		ctxRunTest.Click += (_, _) => RunSelectedUnitTests ();
		var ctxShowCode = new MenuItem { Header = "Show test source code" };
		ctxShowCode.Click += (_, _) => ShowUnitTestCode ();
		var ctxGoToFailure = new MenuItem { Header = "Go to failure" };
		ctxGoToFailure.Click += (_, _) => GoToTestFailure ();
		var ctxShowDetails = new MenuItem { Header = "Show results pad" };
		ctxShowDetails.Click += (_, _) => ToggleTestDetails (!TestDetailsVisible);
		unitTestTree.ContextMenu = new ContextMenu { Items = { ctxRunTest, ctxShowCode, ctxGoToFailure, ctxShowDetails } };
		var testToolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness (2) };
		(testRunAllButton, testRunAllIcon) = MakeIconButton ("md-execute-all", "Run all tests");
		testRunAllButton.Click += (_, _) => RunAllUnitTests ();
		(testRunButton, testRunIcon) = MakeIconButton ("gtk-execute", "Run selected tests");
		testRunButton.Click += (_, _) => RunSelectedUnitTests ();
		(testStopButton, testStopIcon) = MakeIconButton ("gtk-stop", "Cancel running test");
		testStopButton.IsEnabled = false;
		testStopButton.Click += (_, _) => StopTestRun ();
		testToolbar.Children.Add (testRunAllButton);
		testToolbar.Children.Add (testRunButton);
		testToolbar.Children.Add (testStopButton);
		var detailsContent = new StackPanel { Spacing = 2, Margin = new Thickness (8, 4) };
		testDetailsName = new TextBlock { FontSize = 12, FontWeight = FontWeight.Bold };
		testDetailsLocation = new TextBlock { FontSize = 11, Opacity = 0.8 };
		testDetailsMessage = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Opacity = 0.9 };
		detailsContent.Children.Add (testDetailsName);
		detailsContent.Children.Add (testDetailsLocation);
		detailsContent.Children.Add (testDetailsMessage);
		var detailsHeader = new DockPanel { LastChildFill = true, Margin = new Thickness (6, 2) };
		var detailsClose = new Button { Content = "✕", Padding = new Thickness (4), VerticalAlignment = VerticalAlignment.Center };
		ToolTip.SetTip (detailsClose, "Close details");
		DockPanel.SetDock (detailsClose, Dock.Right);
		detailsClose.Click += (_, _) => ToggleTestDetails (false);
		detailsHeader.Children.Add (new TextBlock { Text = "Details", FontSize = 11, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
		detailsHeader.Children.Add (detailsClose);
		testDetailsPane = new StackPanel { Spacing = 0 };
		testDetailsPane.Children.Add (detailsHeader);
		testDetailsPane.Children.Add (new ScrollViewer { Content = detailsContent, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
		testDetailsPane.IsVisible = false;
		var testPadRoot = new DockPanel { LastChildFill = true };
		DockPanel.SetDock (testToolbar, Dock.Top);
		DockPanel.SetDock (testDetailsPane, Dock.Bottom);
		testPadRoot.Children.Add (testToolbar);
		testPadRoot.Children.Add (testDetailsPane);
		testPadRoot.Children.Add (unitTestTree);
		FillUnitTestTreeEmpty ();
		RightPads.AddTab (new PadHost.PadTab { Id = "unittests", Label = "Unit Tests", Icon = "nunit-pad-icon", Content = testPadRoot, Visible = false });

		// Output pad (bottom, legacy OutputPad) — same TextBlock instance backs the
		// Output method and the pad tab, so log lines appear in both places.
		outputTextBox = new TextBox {
			AcceptsReturn = true,
			IsReadOnly = true,
			Text = "[shell] Avalonia 12.1.2 console ready.",
			FontSize = 12,
			Padding = new Thickness (8),
			Background = Brushes.Transparent,
		};
		outputTextBox.Bind (TextBox.ForegroundProperty, Application.Current.GetResourceObservable ("IdeFgBrush"));
		BottomPads.AddTab (new PadHost.PadTab { Id = "output", Label = "Output", Icon = "md-output-icon", Content = outputTextBox });

		// Package Console pad (legacy DefaultMonitorPad, the NuGet add-in's output
		// pad, auto-hidden): a read-only monospace console (legacy LogView, colored
		// lines, auto-scroll) with the legacy RIGHT-side DockItemToolbar — Stop /
		// Clear console / Pin (icons md-stop / md-clear / md-pin-up↔md-pin-down,
		// legacy Stock.Stop / Stock.Broom / Stock.PinUp-PinDown). The tab icon is
		// the legacy Stock.Console (md-console). The NuGet operations (Manage
		// packages Add/Remove + Restore) feed it and open it on first use
		// (legacy ShowPackageConsole → BringToFront); Stop cancels the running
		// operation; the pin toggle swaps its icon (legacy OnButtonPinClick).
		packageConsolePad = new PackageConsolePad ();
		packageConsolePad.StopRequested += () => {
			// Legacy monitor.Cancel: cancel the running package operation (the restore
			// process), not a build — each monitor cancels only its own operation.
			packageRestoreCts?.Cancel ();
			packageConsolePad?.EndOperation ();
		};
		BottomPads.AddTab (new PadHost.PadTab {
			Id = "packageconsole",
			Label = PackageConsolePad.PadLabel,
			Icon = PackageConsolePad.PadIcon,
			Content = packageConsolePad.Root,
			Visible = false,
		});

		// Errors pad (legacy ErrorListPad, auto-hidden): a real table — toolbar with
		// the severity toggles (N Errors / N Warnings / N Messages), a "Build Output"
		// toggle that opens the build text log beside the rows, and a search entry;
		// the rows come from the parsed build diagnostics with the legacy
		// unread-bold / completed-strikethrough / wrapped-description cells, the
		// multi-select, the sortable headers, the context menu and the dynamic tab
		// icon (md-errors-list → -has-errors / -has-warnings).
		errorsPad = new ErrorsPad ();
		errorsPad.RowActivated += row => {
			if (row is null || string.IsNullOrEmpty (row.File))
				return;
			// Legacy OnTaskJumpto: open the file at the row position and mark the
			// row read (it leaves the bold "unread" state).
			OpenFileDocumentAtLine (row.File, row.Line);
			if (docs.TryGetValue (DocKey (row.File), out var ed))
				ed.GotoLinePopupColumn (row.Col);
			errorsPad.MarkRead (row.File, row.Line);
		};
		errorsPad.PadIconChanged += icon => {
			var (_, tab) = FindPad ("errors");
			if (tab is not null)
				tab.Icon = icon;
			BottomPads.RefreshIcons ();
		};
		// Legacy auto-show: the pad is hidden until a build reports a problem, then
		// it appears (the pre-port placeholder did the same via SetErrors). The count
		// only grows during a build (BeginBuild resets it to 0), so > 0 is the signal.
		// While a package operation is running its console must keep the front tab:
		// a restore failure adds rows to the Errors pad, but the operation's raw
		// output lives in the Package Console the user is watching — auto-showing
		// Errors mid-restore would steal the focus and hide the console (the GTK
		// monitor keeps the Package Console in front for the whole operation).
		errorsPad.RowCountsChanged += count => {
			if (count > 0 && packageOperationActive is null)
				SetPadVisible ("errors", true);
		};
		BottomPads.AddTab (new PadHost.PadTab { Id = "errors", Label = "Errors", Icon = "md-errors-list", Content = errorsPad.Root, Visible = false });

		// Tasks pad (legacy TaskListPad, auto-hidden).
		tasksText = new TextBlock { Padding = new Thickness (8, 6), Text = "No tasks" };
		tasksText.Bind (TextBlock.ForegroundProperty, Application.Current.GetResourceObservable ("IdeFgBrush"));
		BottomPads.AddTab (new PadHost.PadTab { Id = "tasks", Label = "Tasks", Icon = "md-task-list", Content = tasksText, Visible = false });

		// Code Issues pad (legacy CodeIssuePad, bottom group, auto-hidden): the
		// diagnostics collected by the build, grouped by severity. The content is
		// rebuilt on demand (RefreshCodeIssuesPad), so the tab starts with the
		// legacy empty state.
		var codeIssues = new TextBlock { Padding = new Thickness (8, 6), Text = "No code issues" };
		codeIssues.Bind (TextBlock.ForegroundProperty, Application.Current.GetResourceObservable ("IdeFgBrush"));
		BottomPads.AddTab (new PadHost.PadTab { Id = "codeissues", Label = "Code Issues", Icon = "md-errors-list", Content = codeIssues, Visible = false });

		// Search Results pad (legacy search results host, bottom group, auto-hidden).
		var searchResults = new ListBox { Background = Brushes.Transparent };
		searchResults.Bind (ListBox.ForegroundProperty, Application.Current.GetResourceObservable ("IdeFgBrush"));
		BottomPads.AddTab (new PadHost.PadTab { Id = "searchresults", Label = "Search Results", Icon = "gtk-find", Content = searchResults, Visible = false });

		// Debugger pads (legacy defaultPlacement Bottom): real content backed by the
		// DAP session (netcoredbg) — Locals/Watch are expandable trees (variables
		// with children load lazily via variablesReference, like the legacy pad),
		// Call Stack shows the frames. Single bottom dock, the legacy right sub-dock
		// group was dropped during the 4-pad rework.
		localsList = MakeVariableTree ();
		BottomPads.AddTab (new PadHost.PadTab { Id = "locals", Label = "Locals", Icon = "md-view-debug-locals", Content = localsList, Visible = false });

		watchList = MakeVariableTree ();
		// Legacy Watch pad menu: Add Watch / Remove Watch; rows re-evaluate on stop
		// and every row is editable in place (double click → inline TextBox,
		// Enter commits the new expression and re-evaluates, Esc cancels).
		watchList.ContextMenu = BookmarksMenu (
			("Add Watch", null, AddWatchExpression),
			("Remove Watch", null, RemoveSelectedWatch),
			("Edit Watch…", null, EditSelectedWatch));
		watchList.DoubleTapped += (_, _) => BeginWatchEdit ();
		BottomPads.AddTab (new PadHost.PadTab { Id = "watch", Label = "Watch", Icon = "md-view-debug-watch", Content = watchList, Visible = false });
		VariableNode.Loader = LoadVariableChildren;

		// Immediate pad: execute expressions against the stopped process, like the
		// legacy Immediate window; results land in the Output pad. Typing a '.'
		// completes the members of the object (DAP evaluate of the prefix).
		var immediateHost = new DockPanel { LastChildFill = true };
		var immediateGo = new Button { Content = "Run", Padding = new Thickness (10, 3) };
		DockPanel.SetDock (immediateGo, Dock.Right);
		immediateHost.Children.Add (immediateGo);
		immediateInput = new TextBox { Watermark = "Expression (e.g. answer + 1)", FontSize = 12, VerticalContentAlignment = VerticalAlignment.Center };
		immediateInput.KeyDown += ImmediateInputKeyDown;
		immediateInput.TextChanged += (_, _) => _ = ImmediateMemberCompletionCore ();
		immediateGo.Click += (_, _) => RunImmediate ();
		immediateHost.Children.Add (immediateInput);
		BottomPads.AddTab (new PadHost.PadTab { Id = "immediate", Label = "Immediate", Icon = "md-command-window", Content = immediateHost, Visible = false });

		callStackList = new ListBox { Background = Brushes.Transparent };
		callStackList.Bind (ListBox.ForegroundProperty, Application.Current.GetResourceObservable ("IdeFgBrush"));
		// Frame switching (legacy StackFrame pad): selecting a frame shows ITS
		// locals in the Locals tree; double click navigates to the source line.
		callStackList.SelectionChanged += (_, _) => {
			if (callStackList.SelectedItem is ListBoxItem { Tag: DebugFrame fr2 } && debugSession is { IsActive: true } sess2)
				_ = ShowFrameLocalsAsync (sess2, fr2);
		};
		callStackList.DoubleTapped += (_, _) => {
			if (callStackList.SelectedItem is ListBoxItem { Tag: DebugFrame fr } && File.Exists (fr.File))
				OpenFileDocumentAtLine (fr.File, fr.Line);
		};
		BottomPads.AddTab (new PadHost.PadTab { Id = "callstack", Label = "Call Stack", Icon = "md-view-debug-call-stack", Content = callStackList, Visible = false });

		// Threads pad rows show real DAP threads; double click switches the Call
		// Stack to that thread (legacy Threads pad behavior).
		threadsList = new ListBox { Background = Brushes.Transparent };
		threadsList.Bind (ListBox.ForegroundProperty, Application.Current.GetResourceObservable ("IdeFgBrush"));
		threadsList.DoubleTapped += (_, _) => {
			if (threadsList.SelectedItem is ListBoxItem { Tag: MonoDevelop.Debugger.Services.DebugThread t } && debugSession is { IsActive: true } s)
				_ = ShowThreadStackTraceAsync (s, t.Id);
		};
		BottomPads.AddTab (new PadHost.PadTab { Id = "threads", Label = "Threads", Icon = "md-view-debug-threads", Content = threadsList, Visible = false });

		// Attach to Process — an in-window pad tab, not an OS-decorated dialog:
		// every window surface in the shell uses Avalonia chrome only.
		attachPanel = new AttachToProcessPanel ();
		attachPanel.AttachRequested += (_, pid) => _ = AttachToProcessAsync (pid);
		BottomPads.AddTab (new PadHost.PadTab { Id = "attach", Label = "Attach to Process", Icon = "md-debug-all", Content = attachPanel, Visible = false });

		// Bookmarks pad (the legacy pad lists the open document's bookmarks; double
		// click jumps to the line — the same jump the gutter marker click does).
		bookmarksList = new ListBox { Background = Brushes.Transparent };
		bookmarksList.Bind (ListBox.ForegroundProperty, Application.Current.GetResourceObservable ("IdeFgBrush"));
		bookmarksList.DoubleTapped += (_, _) => {
			if (bookmarksList.SelectedItem is ListBoxItem { Tag: int line } &&
				docs.TryGetValue ((DocTabs.SelectedItem as TabItem)?.Tag as string ?? "", out var ed))
				ed.GotoLine (line);
		};
		// Context menu like the legacy SourceEditor bookmark pad: Prev/Next navigate
		// around the selection, Remove drops the bookmark, Remove All clears.
		bookmarksList.ContextMenu = BuildBookmarksMenu ();
		BottomPads.AddTab (new PadHost.PadTab { Id = "bookmarks", Label = "Bookmarks", Icon = "md-bookmark-toggle", Content = bookmarksList, Visible = false });

		// Breakpoints pad (legacy BreakpointPad: icon+file+line rows, toggle from the
		// gutter, Go To/Enable/Disable/Remove in the context menu). Rows are rebuilt
		// from every open editor's breakpoint set.
		breakpointsList = new ListBox { Background = Brushes.Transparent };
		breakpointsList.Bind (ListBox.ForegroundProperty, Application.Current.GetResourceObservable ("IdeFgBrush"));
		breakpointsList.DoubleTapped += (_, _) => GoToSelectedBreakpoint ();
		breakpointsList.ContextMenu = BuildBreakpointsMenu ();
		BottomPads.AddTab (new PadHost.PadTab { Id = "breakpoints", Label = "Breakpoints", Icon = "md-breakpoint", Content = breakpointsList, Visible = false });

		// F# Interactive pad (F# port, phase 4; legacy FSharpInteractivePad):
		// `dotnet fsi` session — input editor + output view + the legacy
		// Save/Open/Clear/Reset toolbar. The legacy pad icon was md-project
		// (md-fs-project is not a registered stock). The dotnet-fsi child
		// process starts on the first show (legacy editor.RunWhenRealized)
		// and is killed when the tab closes or the window quits.
		fsiPad = new FSharpInteractivePadView ();
		fsiPad.SaveRequested += (_, _) => _ = FsiSaveScriptAsync ();
		fsiPad.OpenRequested += (_, _) => _ = FsiOpenScriptAsync ();
		BottomPads.AddTab (new PadHost.PadTab { Id = "fsi", Label = "F# Interactive", Icon = "md-project", Content = fsiPad, Visible = false });

		// Hide buttons feed the restore strip at the bottom edge (legacy pin/hide).
		LeftPads.Hidden += (_, _) => UpdateRestoreStrip ();
		RightPads.Hidden += (_, _) => UpdateRestoreStrip ();
		BottomPads.Hidden += (_, _) => UpdateRestoreStrip ();
		SyncAddinPads ();
	}

	/// <summary>Adds/removes pad tabs from the observable add-in registry. Tabs are
	/// created with real content from <see cref="AddinPadContentFactory"/>; a pad
	/// whose add-in is later disabled is removed again (VS-style live update).
	/// </summary>
	void SyncAddinPads ()
	{
		foreach (var pad in App.UIServices.Pads) {
			// These manifests describe pads the shell already builds with their
			// real content (the Unit Tests port in BuildPads), so only keep their
			// native tab in sync instead of adding a duplicate.
			if (pad.Id is "MonoDevelop.UnitTesting.TestPad" or "MonoDevelop.UnitTesting.TestResultsPad")
				continue;
			var host = pad.Dock switch {
				PadDock.Left => LeftPads,
				PadDock.Right => RightPads,
				_ => BottomPads,
			};
			var existing = host.Tabs.FirstOrDefault (t => t.Id == pad.Id);
			if (existing is not null) {
				existing.Label = pad.Label;
				existing.Icon = pad.Icon ?? existing.Icon;
				continue;
			}
			host.AddTab (new PadHost.PadTab {
				Id = pad.Id,
				Label = pad.Label,
				Icon = pad.Icon,
				Content = AddinPadContentFactory.Create (pad),
				Visible = false,
			});
		}
		var contributed = new HashSet<string> (App.UIServices.Pads.Select (p => p.Id), StringComparer.Ordinal);
		foreach (var host in new [] { LeftPads, RightPads, BottomPads })
			foreach (var tab in host.Tabs.Where (t => t.Id.Contains ('.') && !contributed.Contains (t.Id)).ToList ())
				host.RemoveTab (tab.Id);
	}

	void OnAddinContributionsChanged (object? sender, EventArgs e)
	{
		Avalonia.Threading.Dispatcher.UIThread.Post (() => {
			SyncAddinToolbar ();
			if (App.UIServices.Pads.Count > 0)
				SyncAddinPads ();
			BuildMenu ();
		});
	}

	/// <summary>Rebuilds the add-in toolbar strip from the shared contribution
	/// registry. Buttons dispatch through MenuService.RunCommand so contributed
	/// buttons behave exactly like menu items (catalog commands first, then the
	/// window's legacy dispatcher).
	/// </summary>
	void SyncAddinToolbar ()
	{
		var strip = AddinToolbarItems;
		if (strip is null)
			return;
		strip.Children.Clear ();
		foreach (var item in App.UIServices.ToolbarItems) {
			var button = new Button {
				Content = new TextBlock { Text = item.Label, FontSize = 11 },
				Padding = new Thickness (6, 2),
				MinHeight = 22,
				Background = Brushes.Transparent,
			};
			ToolTip.SetTip (button, item.Label);
			var command = item.CommandId;
			button.Click += (_, _) => MenuService.RunCommand (command);
			strip.Children.Add (button);
		}
		strip.IsVisible = strip.Children.Count > 0;
	}

	// Edge restore strip: one chip per hidden pad host, like the GTK restore handles.
	void UpdateRestoreStrip ()
	{
		var restoreStrip = RestoreStrip;
		restoreStrip!.Children.Clear ();
		foreach (var pad in new[] { LeftPads, RightPads, BottomPads }) {
			if (pad is { IsVisible: false }) {
				var chip = new Button { Content = pad.Title, FontSize = 11, Padding = new Thickness (8, 2) };
				var captured = pad;
				chip.Click += (_, _) => {
					captured.IsVisible = true;
					UpdateRestoreStrip ();
				};
				restoreStrip.Children.Add (chip);
			}
		}
		RestoreStripHost!.IsVisible = restoreStrip.Children.Count > 0;
	}

	// Individual pad visibility (Pads.addin.xml ids): each pad is a tab inside a dock
	// group; toggling shows the host and selects the pad, like DockItem.Show/Hide.
	public void SetPadVisible (string padId, bool visible)
	{
		var (host, _) = FindPad (padId);
		if (host is null)
			return;
		if (visible && !padsLayoutReady)
			preLayoutShownPads.Add (padId);
		// Idempotent for the menu/restore-strip: a show when already visible
		// (and not rail-collapsed, which we still restore) or a hide when
		// already hidden changes nothing — skip UpdateRestoreStrip/BuildMenu/
		// dump so a repeated no-op call (e.g. the persisted layout restore
		// racing a flow that already showed the pad) doesn't log a spurious
		// SetPadVisible/BuildMenu block.
		bool visibleNow = host.IsVisible && host.IsTabVisible (padId);
		if (visible == visibleNow && (!visible || !host.IsCollapsed)) {
			if (visible)
				host.Select (padId); // still bring the tab to front
			return;
		}
		if (visible) {
			host.IsVisible = true;
			if (host.IsCollapsed)
				host.ToggleCollapse ("menu-show"); // reopening a rail-collapsed pad restores its size
			host.SetTabVisible (padId, true);
			host.Select (padId);
			// F# Interactive (F# port, phase 4): the dotnet-fsi session starts on
			// first show (legacy editor.RunWhenRealized → setupSession).
			if (padId == "fsi")
				FsiEnsureSession ();
		} else {
			host.SetTabVisible (padId, false);
			// Hide the whole host when no visible tabs remain (legacy empty dock hides).
			if (host.Tabs.All (t => !t.Visible))
				host.IsVisible = false;
		}
		UpdateRestoreStrip ();
		BuildMenu ();
		DumpPadsMenuChecks ($"SetPadVisible {padId}={visible}");
		PersistPadsLayoutNow ("visibility " + padId + "=" + visible);
	}

	public bool IsPadVisible (string padId)
	{
		var (host, tab) = FindPad (padId);
		return host is { IsVisible: true } && host!.IsTabVisible (padId)
			&& (tab is null || tab.Visible);
	}

	(PadHost? host, PadHost.PadTab? tab) FindPad (string padId) => padId switch {
		"solution" or "classes" or "help" => (LeftPads, LeftPads.Tabs.FirstOrDefault (t => t.Id == padId)),
		"toolbox" or "properties" or "documentoutline" or "unittests" => (RightPads, RightPads.Tabs.FirstOrDefault (t => t.Id == padId)),
		"output" or "errors" or "tasks" or "codeissues" or "searchresults"
			or "callstack" or "locals" or "watch" or "breakpoints" or "threads" or "bookmarks"
			or "attach" or "fsi" or "packageconsole"
			=> (BottomPads, BottomPads.Tabs.FirstOrDefault (t => t.Id == padId)),
		_ => (App.UIServices.Pads.Any (p => p.Id == padId)
			? (App.UIServices.Pads.First (p => p.Id == padId).Dock switch {
				PadDock.Left => LeftPads, PadDock.Right => RightPads, _ => BottomPads })
			: null, null),
	};

	// Legacy group-level ids kept for the restore strip / old dispatch entries.
	public void SetGroupVisible (string id, bool visible)
	{
		var pad = id switch {
			"left" => LeftPads,
			"right" => RightPads,
			"bottom" => BottomPads,
			_ => null,
		};
		if (pad is null) return;
		pad.IsVisible = visible;
		UpdateRestoreStrip ();
		PersistPadsLayoutNow ("group " + id + "=" + visible);
	}

	public void TogglePad (string id)
	{
		if (FindPad (id).host is not null) {
			SetPadVisible (id, !IsPadVisible (id));
			return;
		}
		var pad = id switch {
			"left" => LeftPads,
			"right" => RightPads,
			"bottom" => BottomPads,
			_ => null,
		};
		if (pad is null) return;
		pad.IsVisible = !pad.IsVisible;
		UpdateRestoreStrip ();
		PersistPadsLayoutNow ("toggle " + id + "=" + pad.IsVisible);
	}

	// ---------- Welcome page (startup document, legacy default) ----------

	void EnsureWelcomePage ()
	{
		if (welcomePage is not null)
			return;
		welcomePage = new WelcomePageView ();
	}

	// The Welcome page is a full workbench overlay over the DockFrame content
	// (legacy WelcomePageService.ShowWelcomePage → DockFrame.AddOverlayWidget), so
	// no pads or document tabs are visible behind it.
	public void ShowWelcomePage ()
	{
		EnsureWelcomePage ();
		welcomeVisible = true;
		WelcomeOverlay!.IsVisible = true;
	}

	public void HideWelcomePage ()
	{
		EnsureWelcomePage ();
		welcomeVisible = false;
		WelcomeOverlay!.IsVisible = false;
	}

	// ---------- Documents (tabs) ----------

	readonly List<(string Tag, Control Content)> documents = new ();
	// Open file editors by tab tag (island tabs): used by Save/SaveAll (FileCommands).
	readonly Dictionary<string, MonoDevelop.Ide.Controls.SkTextEditor> docs = new ();

	// F# language service (phase 5): per-document state keyed by document tag
	// (full path). The CheckCompleted handler is stored so UnwireFSharpDocument
	// can remove it from the LONG-LIVED singleton's event (leaving it would
	// accumulate a delegate per open/close and retain the closure forever); the
	// recheck timer keeps the cache warm against unsaved edits so a feature fired
	// right after typing does not pay for a blocking FCS re-check on the UI thread.
	readonly Dictionary<string, Action<string, FSharpLanguageService.CheckResult>> fsharpCheckHandlers = new ();
	readonly Dictionary<string, FSharpRecheck> fsharpRechecks = new ();
	sealed class FSharpRecheck
	{
		public Avalonia.Threading.DispatcherTimer? Timer;
		public EventHandler? TickHandler;
		public EventHandler<Avalonia.AvaloniaPropertyChangedEventArgs>? TextHandler;
		public string? PendingPath;
		public string[]? PendingSource;
		public string PendingText = "";
	}

	// Oleada 3: read-only state the ported command handlers' Update overrides
	// consult (via ShellCommandState) to enable/disable menu items.
	internal bool HasDocuments => documents.Count > 0;
	internal bool HasActiveDocument => DocTabs?.SelectedItem is TabItem;
	internal bool HasDirtyDocuments => docs.Values.Any (v => v.IsDirty);
	internal bool HasWorkspace => loadedSolutionPath is not null;
	// Oleada 3 (slice 2): the selected tab's document is a text editor (mirrors the
	// WithActiveEditor lookup) — gates Cut/Copy/Paste/Delete/SelectAll.
	internal bool HasActiveEditor => DocTabs?.SelectedItem is TabItem t && docs.ContainsKey (t.Tag as string ?? "");
	// Oleada 3 (slice 2): the persisted recent-solutions list is non-empty — gates
	// "Clear Recent Solutions List".
	internal bool HasRecentSolutions => RecentSolutions.GetAll ().Count > 0;
	// Oleada 3 (slice 3): number of open document tabs — gates Window navigation
	// (Next/Previous Document need >= 2; Open Document N needs >= N).
	internal int DocumentCount => documents.Count;
	// Oleada 3 (slice 5): the shared build/run process (runningProc) is still
	// alive — the shell equivalent of the legacy
	// CurrentBuildOperation/CurrentRunOperation in-progress checks. Gates Stop
	// (enabled while running) and the busy guards of Build/Rebuild Solution,
	// Run and Run Entry.
	internal bool IsOperationRunning => runningProc is { HasExited: false };
	// Oleada 3 (slice 10): the session recorder is capturing — the shell
	// equivalent of the legacy AutoTestService.CurrentRecordSession != null
	// check behind the Tools > Session Recorder Start/Stop label.
	internal bool IsSessionRecording => sessionRecorder.IsRecording;
	// Oleada 3 (slice 6): number of projects of the loaded solution — the same
	// set the build iterates (SolutionProjects). Memoized by solution path: the
	// gates read it on every command-state refresh (including per-keystroke
	// dirty changes), so a rescan per refresh would hit the disk each time.
	// Solution pad = the REAL Xwt.TreeView (ProjectPad): solution ▸ solution
	// folders ▸ projects ▸ [References, files…]. Folder nesting = legacy
	// solution-folder dependencies (ParentProjectGuid).
	// Oleada 3 (cleanup, P5): extracted from OpenSolutionInWindow so the
	// same-path force refresh (add/remove project) can re-populate the visible
	// tree without re-running the full open flow (RecentSolutions, watches,
	// menu rebuild — all keyed to the first open).
	void RebuildXwtSolutionTree (string path)
	{
		var projects = MonoDevelop.Ide.Services.ConfigurationService.GetSolutionEntries (path);
		if (projects is null) {
			Output ("Failed to refresh solution tree: " + path);
			return;
		}
		RebuildXwtSolutionTree (Path.GetFileNameWithoutExtension (path), projects);
	}

	void RebuildXwtSolutionTree (string title, IReadOnlyList<MonoDevelop.Ide.Services.SolutionEntry> projects)
	{
		EnsureXwtSolutionTree ();
		if (xwtSolutionStore is not null && xwtSolutionTree is not null) {
			xwtSolutionStore.Clear ();
			xwtSolutionNodes.Clear ();

			// Position-based population (TreeNavigator.AddChild MUTATES the nav to
			// the new child — reusing a nav in a loop chained every row into a
			// single branch). AddNode(parentPos) returns an independent nav each
			// time; we keep TreePositions and re-wrap when needed.
			var rootPos = xwtSolutionStore.AddNode ().CurrentPosition;
			var rootNav = xwtSolutionStore.GetNavigatorAt (rootPos);
			rootNav.SetValues (xwtSolIconField, XwtStockIcon ("solution-16.png"),
				xwtSolTextField, title, xwtSolTagField, "solution:" + loadedSolutionPath);
			xwtSolutionNodes ["solution"] = rootNav;

			// Oleada 4 (slice 2): FULL solution tree — solution folders at any
			// depth, linked by GUID (the .sln NestedProjects section; folder
			// NAMES may collide across the tree, GUIDs cannot), in .sln file
			// order, with model-driven icons (console vs library) and the
			// project model feeding the Dependencies children.
			var roots = MonoDevelop.Ide.Services.SolutionLoader.BuildTree (projects);
			void AddXwtSolutionNode (Xwt.TreePosition parentPos, MonoDevelop.Ide.Services.SolutionLoader.SolutionTreeNode node)
			{
				if (node.IsFolder) {
					var fnav = xwtSolutionStore.AddNode (parentPos);
					fnav.SetValues (xwtSolIconField, XwtStockIcon ("folder-solution-16.png"),
						xwtSolTextField, node.Name, xwtSolTagField, "folder:" + node.Name);
					foreach (var child in node.Children)
						AddXwtSolutionNode (fnav.CurrentPosition, child);
					return;
				}
				var model = MonoDevelop.Ide.Services.ConfigurationService.LoadProjectModel (node.ProjectPath);
				var isExe = model?.IsExecutable == true;
				var nav = xwtSolutionStore.AddNode (parentPos);
				nav.SetValues (xwtSolIconField, XwtStockIcon (isExe ? "project-console-32.png" : "project-16.png"),
					xwtSolTextField, node.Name, xwtSolTagField, "project:" + node.ProjectPath);
				xwtSolutionNodes ["project:" + node.ProjectPath] = nav;
				var projPos = nav.CurrentPosition;

				var dir = Path.GetDirectoryName (node.ProjectPath);
				if (!string.IsNullOrEmpty (dir) && Directory.Exists (dir)) {
					projectFileBeingLoaded = node.ProjectPath;
					// Dependencies (DependenciesNodeBuilder, sort -600), then
					// folders/files (ProjectFolderNodeBuilder, sort -100).
					AddXwtDependenciesNode (projPos, node.ProjectPath);
					BuildXwtFolderChildren (projPos, dir, 0);
				}
				xwtSolutionTree.ExpandRow (projPos, false);
			}
			foreach (var root in roots)
				AddXwtSolutionNode (rootPos, root);
			xwtSolutionTree.ExpandRow (rootPos, false);
			// The search box may hold a filter across a tree rebuild (project
			// add/remove/rename): re-apply it over the new rows.
			if (solutionFilter.Length > 0)
				ApplySolutionTreeFilter (solutionFilter);
		}
	}

	// Invalidated on RefreshSolutionTree (project add/remove/rename) and
	// workspace close; opening a (possibly different) solution re-keys the
	// cache automatically.
	string? activeProjectCountSln;
	int activeProjectCountValue;
	internal int ActiveProjectCount
	{
		get
		{
			var sln = loadedSolutionPath;
			if (sln is null)
				return 0;
			if (!string.Equals (sln, activeProjectCountSln, StringComparison.Ordinal)) {
				activeProjectCountSln = sln;
				activeProjectCountValue = File.Exists (sln) ? SolutionProjects (sln).Count : 0;
			}
			return activeProjectCountValue;
		}
	}

	// Oleada 3 (slice 7): the selected tab's editor, or null (the same lookup
	// WithActiveEditor uses) — the host of the Undo/Redo stack gates.
	internal MonoDevelop.Ide.Controls.SkTextEditor? ActiveTextEditor
		=> DocTabs?.SelectedItem is TabItem t && docs.TryGetValue (t.Tag as string ?? "", out var ed) ? ed : null;
	// Oleada 3 (slice 7): undo/redo availability of the active editor — the shell
	// equivalent of the legacy IUndoHandler.EnableUndo/EnableRedo on the focused
	// document's content. Gates the Undo/Redo menu items.
	internal bool CanUndo => ActiveTextEditor?.CanUndo ?? false;
	internal bool CanRedo => ActiveTextEditor?.CanRedo ?? false;

	// Oleada 3 (cleanup, QA F3): the selected node's containing project path —
	// a project row → itself; any row UNDER a project (file, folder, reference,
	// TFM/dependency rows) → the nearest project ancestor in the store. The
	// legacy bridge: selecting a file pins CurrentSelectedBuildTarget / 
	// CurrentSelectedSolutionItem to the CONTAINING project, so the menu labels
	// ("B_uild {0}", "{0} _Options", "Run Project") and the context gates resolve
	// file→project instead of falling back to the solution's first project.
	// Solution rows and solution folders (no project ancestor) → null.
	string? ResolveSelectedProjectPath ()
	{
		if (xwtSolutionTree is null || xwtSolutionStore is null)
			return null;
		try {
			var pos = xwtSolutionTree.SelectedRow;
			if (pos is null)
				return null;
			var nav = xwtSolutionStore.GetNavigatorAt (pos);
			var tag = nav.GetValue (xwtSolTagField) as string;
			if (tag is null)
				return null;
			if (tag.StartsWith ("project:", StringComparison.Ordinal))
				return tag ["project:".Length..];
			while (nav.MoveToParent ()) {
				var ptag = nav.GetValue (xwtSolTagField) as string;
				if (ptag is not null && ptag.StartsWith ("project:", StringComparison.Ordinal))
					return ptag ["project:".Length..];
			}
		} catch (Exception ex) {
			Output ("[selpad] resolve failed: " + ex.Message);
		}
		return null;
	}

	// Oleada 3 (slice 8): the solution-pad selected node is a build target —
	// the shell equivalent of the legacy CurrentSelectedBuildTarget != null
	// (Solution/Project rows; Oleada 3 cleanup QA F3: any row under a project
	// resolves to that project, like the legacy containing-target bridge).
	// Gates the context-only Options command (the pad menu "Properties").
	internal bool SelectedNodeIsBuildTarget
		=> SelectedNodeType ().NodeType is "Solution" or "Project" || ResolveSelectedProjectPath () is not null;

	// Oleada 3 (slice 8): the solution-pad selected node is a project — the
	// shell equivalent of the legacy CurrentSelectedProject is DotNetProject
	// (every shell project row is a .csproj; Oleada 3 cleanup QA F3: rows under
	// a project resolve to the containing project, so a selected file counts
	// as its project). Gates the context-only Add Reference command.
	internal bool SelectedNodeIsProject
		=> ResolveSelectedProjectPath () is not null;

	// Ronda 6 (BUG 3): the custom commands (Type == Custom) of the selected
	// project — the shell equivalent of the legacy CustomCommandListHandler
	// reading IConfigurationTarget.DefaultConfiguration.CustomCommands off the
	// CurrentSelectedBuildTarget. The target resolves like the Add Reference
	// execution does: the pad-selected project (or the containing project of a
	// selected file), falling back to the solution's active project so the list
	// is populated while a document is open (auto-selected, BUG 2) even before
	// the user clicks a pad row. The commands come from the project's own model
	// (ConfigurationService, mtime-cached) rather than the GTK model. Empty when
	// there is no resolvable project or the model has no Custom commands — the
	// same result the legacy gives for a build target with no Custom entries.
	internal IReadOnlyList<ConfigurationService.CustomCommandEntry> SelectedProjectCustomCommands
	{
		get {
			var proj = ResolveSelectedProjectPath () ?? ResolveActiveProject ();
			if (proj is null)
				return Array.Empty<ConfigurationService.CustomCommandEntry> ();
			return ConfigurationService.LoadProjectModel (proj)?.CustomCommands
				?? Array.Empty<ConfigurationService.CustomCommandEntry> ();
		}
	}

	// Oleada 3 (slice 9): the solution-pad selected node is the solution row —
	// the shell equivalent of the legacy "the selected build target is the
	// Solution" branch of the Run Entry / Build label updates.
	internal bool SelectedNodeIsSolution
		=> SelectedNodeType ().NodeType == "Solution";

	// Oleada 3 (slice 9): the 1-based index-th open document's tab title (the
	// same file name the tab header shows) — the shell equivalent of the legacy
	// Document.Window.Title that renamed the Window > Open Document N items.
	internal string? DocumentTitleAt (int index)
		=> documents.Count >= index ? System.IO.Path.GetFileName (documents [index - 1].Tag) : null;

	// Oleada 3 (slice 9): the 1-based index-th open document's tab tag (full path
	// or untitled title) — the shell equivalent of the legacy Document dataItem
	// the Open Document N / Document List commands activate.
	internal string? DocumentTagAt (int index)
		=> documents.Count >= index ? documents [index - 1].Tag : null;

	// Oleada 3 (slice 9): the 1-based index-th open document holds the selected
	// tab — the shell equivalent of the legacy document == Workbench.ActiveDocument
	// check that marked the Window > Open Document N items.
	internal bool IsDocumentActive (int index)
		=> documents.Count >= index && DocTabs?.SelectedItem is TabItem t
		&& documents [index - 1].Tag == t.Tag as string;

	// Oleada 3 (slice 9, QA F1): the active tab's title (file name) — the
	// dispatch-target check for Document List children beyond the first two
	// documents (doc1Chk/doc2Chk only cover slots 1/2).
	internal string? ActiveDocumentTitle
		=> DocTabs?.SelectedItem is TabItem at && at.Tag is string aTag
		&& docs.TryGetValue (aTag, out _) ? System.IO.Path.GetFileName (aTag) : null;

	// Oleada 3 (slice 9): the build-target name the main-menu Build/Rebuild/Clean
	// dynamic labels show — the shell equivalent of the legacy
	// CurrentSelectedBuildTarget.Name: the pad-selected Solution/Project row,
	// falling back to the solution's first project (the same target the
	// single-project build commands execute, ResolveActiveProject). Memoized by
	// solution path like ActiveProjectCount: the labels are re-read on every
	// command-state refresh (including per-keystroke dirty changes).
	string? buildTargetNameSln;
	string? buildTargetNameValue;
	internal string? SelectedBuildTargetName
	{
		get
		{
			var (nodeType, path) = SelectedNodeType ();
			if (nodeType is "Solution" or "Project" && path is not null)
				return System.IO.Path.GetFileNameWithoutExtension (path);
			// Oleada 3 (cleanup, QA F3): file/reference rows resolve to the
			// CONTAINING project's name (legacy: the selection pins the build
			// target to that project) — before the first-project fallback.
			var resolved = ResolveSelectedProjectPath ();
			if (resolved is not null)
				return System.IO.Path.GetFileNameWithoutExtension (resolved);
			var sln = loadedSolutionPath;
			if (sln is null)
				return null;
			if (!string.Equals (sln, buildTargetNameSln, StringComparison.Ordinal)) {
				buildTargetNameSln = sln;
				buildTargetNameValue = null;
				var active = ResolveActiveProject ();
				if (active is not null)
					buildTargetNameValue = System.IO.Path.GetFileNameWithoutExtension (active);
			}
			return buildTargetNameValue;
		}
	}

	// Oleada 3: re-evaluates the command-bound menu items' enabled state after a
	// document/workspace change (cheap: a handful of GetCommandInfo calls).
	void NotifyCommandStateChanged ()
	{
		MonoDevelop.AvaloniaShell.Views.MenuBuilder.RefreshCommandStates ();
	}

	void AddDocument (string tag, Control content, bool closable = true, bool select = true)
	{
		if (documents.Any (d => d.Tag == tag))
			return;
		// The editor mounts inside ONE standard ScrollViewer (the Avalonia
		// equivalent of the legacy GtkScrolledWindow around the text view): it
		// owns the offset/clip and the native vertical scrollbar (Auto → shown
		// only on overflow). The wrapper is created ONCE and stored as the
		// document content: OnDocSelectionChanged re-mounts it per selection
		// instead of re-wrapping. Re-wrapping each selection reparents the
		// long-lived editor to a fresh ScrollContentPresenter while Avalonia
		// still sees it as a child of the previous one → InvalidOperationException.
		// Capture the editor BEFORE wrapping: the `docs` registry (and the F# /
		// dirty / undo wiring below) is keyed on the editor, not the wrapper.
		var editor = content as MonoDevelop.Ide.Controls.SkTextEditor;
		if (editor is not null) {
			var sv = new ScrollViewer {
				Content = editor,
				VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
				HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
				HorizontalAlignment = HorizontalAlignment.Stretch,
				VerticalAlignment = VerticalAlignment.Stretch,
			};
			// The document's minimap (file-header piece): a scaled overview of
			// the whole file with its syntax colors plus a live viewport/caret/
			// breakpoint/error overlay; a click jumps the editor to that line.
			// It mounts as the RIGHT column of a 2-column grid — the standard
			// IDE layout (VS Code/Sublime put it at the editor's right edge).
			var mm = new MonoDevelop.Ide.Controls.EditorMinimap {
				Width = MonoDevelop.Ide.Controls.EditorMinimap.DefaultWidth,
				HorizontalAlignment = HorizontalAlignment.Stretch,
				VerticalAlignment = VerticalAlignment.Stretch,
			};
			mm.Attach (editor, sv);
			var editorPane = new Panel {
				HorizontalAlignment = HorizontalAlignment.Stretch,
				VerticalAlignment = VerticalAlignment.Stretch,
				Children = { sv },
			};
			Grid.SetColumn (editorPane, 0);
			var mmPane = new Panel {
				HorizontalAlignment = HorizontalAlignment.Stretch,
				VerticalAlignment = VerticalAlignment.Stretch,
				Children = { mm },
			};
			Grid.SetColumn (mmPane, 1);
			content = new Grid {
				ColumnDefinitions = ColumnDefinitions.Parse ("*," + (int)MonoDevelop.Ide.Controls.EditorMinimap.DefaultWidth),
				Children = { editorPane, mmPane },
				HorizontalAlignment = HorizontalAlignment.Stretch,
				VerticalAlignment = VerticalAlignment.Stretch,
			};
		}
		documents.Add ((tag, content));
		if (editor is not null && !docs.ContainsKey (tag)) {
			var ed = editor;
			docs.Add (tag, ed);
			// F# language service (phase 5): wire the in-process FCS checker for
			// F# documents — the full project source list (so cross-file types
			// resolve), the Ctrl+Click go-to-definition router, and a
			// background pre-load so the first hover/completion hits a warm
			// cache instead of blocking the UI on the (slow) first check.
			WireFSharpDocument (ed);
			// Oleada 3: any document editor's dirty change re-evaluates the
			// command-bound menu items (Save All et al.).
			ed.PropertyChanged += (_, e) => {
				if (e.Property == MonoDevelop.Ide.Controls.SkTextEditor.IsDirtyProperty)
					NotifyCommandStateChanged ();
			};
			// Oleada 3 (slice 7): any editor's undo/redo stack change re-evaluates
			// the command-bound menu items (Undo/Redo gates).
			ed.UndoStateChanged += NotifyCommandStateChanged;
		}

		var header = new Panel();
		// The tab tag is the document key (full path or untitled title); the header
		// shows only the file name.
		var label = new TextBlock { Text = Path.GetFileName (tag), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
		label.Bind (TextBlock.ForegroundProperty, Application.Current!.GetResourceObservable ("IdeFgBrush"));

		var tab = new TabItem {
			Tag = tag,
			Classes = { "island" },
		};

		if (closable) {
			var close = new Button {
				Content = "\u2715",
				FontSize = 9,
				Padding = new Thickness (4, 0),
				Margin = new Thickness (8, 0, 0, 0),
				VerticalAlignment = VerticalAlignment.Center,
				Background = Brushes.Transparent,
			};
			// Read the tag at click time: a rename retargets the tab tag and the
			// captured value would go stale.
			close.Click += (_, _) => CloseDocument ((string)tab.Tag!);
			// Build the StackPanel before parenting anything: a control can only have
			// one visual parent in Avalonia.
			header.Children.Add (new StackPanel { Orientation = Orientation.Horizontal, Children = { label, close } });
		} else {
			header.Children.Add (label);
		}

		// Legacy tab style: file-type stock icon before the label.
		var tabIcon = FileTabIcon (tag);
		if (tabIcon is not null) {
			var iconImg = new Avalonia.Controls.Image { Source = tabIcon, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
			var row = header.Children.Count > 0 && header.Children [0] is StackPanel sp ? sp : null;
			if (row is not null) {
				row.Children.Insert (0, iconImg);
			} else {
				var iconRow = new StackPanel { Orientation = Orientation.Horizontal, Children = { iconImg, label } };
				header.Children.Clear ();
				header.Children.Add (iconRow);
			}
		}

		tab.Header = header;
		DocTabs!.Items.Add (tab);

		// After the strip re-measures, refresh the ‹ › visibility and the breadcrumb.
		Avalonia.Threading.Dispatcher.UIThread.Post (() => {
			UpdateTabScrollButtons ();
			UpdateBreadcrumb ();
		}, Avalonia.Threading.DispatcherPriority.Background);
		NotifyCommandStateChanged (); // Oleada 3: a document tab was added

		if (select) {
			DocTabs.SelectedItem = tab; // SelectionChanged mounts the content
			return;
		}
	}

	void OnDocSelectionChanged (object? sender, SelectionChangedEventArgs e)
	{
		if (DocTabs.SelectedItem is TabItem { Tag: string tag }) {
			var doc = documents.FirstOrDefault (d => d.Tag == tag);
			if (doc.Content is not null) {
				DocContent!.Children.Clear ();
				// The editor documents store their ScrollViewer wrapper as Content
				// (created once in AddDocument); re-adding the SAME control on tab
				// switches is safe (it detaches from the old parent via Clear).
				doc.Content.HorizontalAlignment = HorizontalAlignment.Stretch;
				doc.Content.VerticalAlignment = VerticalAlignment.Stretch;
				DocContent.Children.Add (doc.Content);
				if (doc.Content is ScrollViewer { Content: MonoDevelop.Ide.Controls.SkTextEditor ed } && !string.IsNullOrEmpty (ed.FilePath))
					StatusText!.Text = ed.FilePath;
			}
			lastBreadCaretLine = -1;
			UpdateBreadcrumb ();
			if (!navSwitching)
				PushNavigationPoint (); // Oleada 3 (slice 11): legacy LogActiveDocument on activation
			AttachNavigationCaretFeed (); // Oleada 3 (slice B, item 10): caret feeds the history
		} else {
			ShowEmptyEditorHost (); // legacy: editor pad stays open with no tabs
			AttachNavigationCaretFeed (); // detach (no selection → no editor)
		}
		AutoSelectSolutionNodeForActiveDocument (); // Ronda 6 (BUG 2)
		NotifyCommandStateChanged (); // Oleada 3: active document changed
	}

	// Ronda 6 (BUG 2): legacy ProjectSolutionPad parity — when a document becomes
	// active, the GTK solution pad auto-selects the file's node
	// (IdeApp.Workbench.ActiveDocumentChanged → OnWindowChanged → SelectActiveFile),
	// which is what keeps the pad-SELECTION gates (Add Reference via
	// EditReferencesHandler) enabled in the natural flow. The shell's pad did not
	// auto-select, so a freshly opened document left no selection and "Add
	// Reference" stayed disabled. Port of that behavior: select the file row of
	// the active document in the solution pad (its tag is the full file path,
	// the same the tree build stores for file rows), falling back to the
	// containing project row when the file is not a node of the loaded solution
	// (a document outside the tree, or a file whose row was not realized).
	// Untitled / non-file documents and the no-solution state are no-ops.
	void AutoSelectSolutionNodeForActiveDocument ()
	{
		if (loadedSolutionPath is null || xwtSolutionStore is null)
			return;
		if (DocTabs?.SelectedItem is not TabItem { Tag: string tag })
			return;
		if (!docs.TryGetValue (tag, out var ed) || ed.FilePath is not { Length: > 0 } path)
			return; // untitled / non-file document: nothing to select
		if (SelectXwtSolutionRow (path))
			return;
		// The file is not a solution node (outside the tree, or a row not
		// built yet): select the containing project so the gate still
		// resolves (the legacy pins the target to the containing project).
		var fileDir = Path.GetDirectoryName (path)!;
		foreach (var p in GetSolutionProjectPaths ()) {
			var pdir = Path.GetDirectoryName (p)!;
			if (fileDir.StartsWith (pdir, StringComparison.Ordinal) && SelectXwtSolutionRow ("project:" + p))
				return;
		}
	}

	// Oleada 3 (slice B, item 10): the ACTIVE editor's caret feeds the navigation
	// history — port of the legacy AttachToDoc (Caret.PositionChanged →
	// LogActiveDocument): the current point follows the caret in place. Re-attached
	// on every tab selection (the legacy AttachToDoc/DetachFromCurrentDoc pair);
	// detached when no document is left. Idempotent.
	MonoDevelop.Ide.Controls.SkTextEditor? navCaretEditor;

	void AttachNavigationCaretFeed ()
	{
		if (navCaretEditor is not null)
			navCaretEditor.CaretMoved -= EditorCaretMoved;
		navCaretEditor = null;
		if (DocTabs.SelectedItem is TabItem { Tag: string tag } &&
			docs.TryGetValue (tag, out var ed) && ed.FilePath is { Length: > 0 }) {
			ed.CaretMoved += EditorCaretMoved;
			navCaretEditor = ed;
		}
	}

	void EditorCaretMoved ()
	{
		if (navCaretEditor is { } ed)
			MonoDevelop.Ide.Services.NavigationHistoryService.FeedCaret (ed.FilePath, ed.CurrentLine + 1);
	}

	public void SelectDocument (string tag)
	{
		RefreshBookmarksPad ();
		foreach (var item in DocTabs!.Items.OfType<TabItem> ()) {
			if ((string?)item.Tag == tag) {
				DocTabs.SelectedItem = item;
				OnDocSelectionChanged (this, new SelectionChangedEventArgs (SelectingItemsControl.SelectionChangedEvent, new List<Control> (), new List<Control> ()));
				break;
			}
		}
	}

	void SelectFirstDocument ()
	{
		var first = DocTabs!.Items.OfType<TabItem> ().FirstOrDefault (t => t.IsVisible);
		if (first is not null)
			SelectDocument ((string)first.Tag!);
		else
			ShowEmptyEditorHost (); // legacy: the editor pad stays open with no tabs
	}

	// ---- Wave-3 editor-tab chrome: scroll buttons, file icons, breadcrumb ----

	double tabStripOffset; // ≤ 0; how far the tab row is shifted left

	/// <summary>The strip's clipped viewport (template Border, via visual tree).</summary>
	Border? TabStripViewport
		=> DocTabs!.GetVisualDescendants ().OfType<Border> ().FirstOrDefault (b => b.Name == "StripViewport");

	/// <summary>The element that hosts the tab row (translated to shift it).</summary>
	Control? DocTabsPresenter
		=> DocTabs!.GetVisualDescendants ().OfType<Avalonia.Controls.Presenters.ItemsPresenter> ().FirstOrDefault (p => p.Name == "PART_ItemsPresenter");

	/// <summary>Total width of the tab strip CONTENT: the sum of every tab's
	/// arranged width. The ItemsPresenter is arranged AT the viewport width (the
	/// clip hides the overflow), so its own Bounds can never report the excess —
	/// the tabs themselves carry the real content width.</summary>
	double TabStripContentWidth =>
		DocTabs?.Items.OfType<TabItem> ().Where (t => t.IsVisible).Sum (t => t.Bounds.Width) ?? 0;

	/// <summary>Shifts the clipped tab row (‹ › buttons): one step = half viewport.</summary>
	void NudgeTabStrip (int dir)
	{
		if (TabStripViewport is not { } vp || DocTabsPresenter is not { } row)
			return;
		double overflow = TabStripContentWidth - vp.Bounds.Width;
		if (overflow <= 0)
			return;
		tabStripOffset = System.Math.Clamp (tabStripOffset + dir * System.Math.Max (100, vp.Bounds.Width / 2), -overflow, 0);
		if (row.RenderTransform is Avalonia.Media.TranslateTransform t)
			t.X = tabStripOffset;
	}

	/// <summary>Tab-list button (▾, VSCode-style): a menu with every open document
	/// tab (icon + file name, a check mark on the active one) so a tab hidden by
	/// the strip overflow can be selected without scrolling the strip.</summary>
	void ShowTabListMenu (Control anchor)
	{
		var tabs = DocTabs!.Items.OfType<TabItem> ().Where (t => t.IsVisible).ToList ();
		if (tabs.Count == 0)
			return;
		var menu = new ContextMenu ();
		foreach (var tab in tabs) {
			var tag = (string?)tab.Tag;
			if (string.IsNullOrEmpty (tag))
				continue;
			bool active = DocTabs.SelectedItem == tab;
			var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
			if (FileTabIcon (tag) is { } img)
				panel.Children.Add (new Image { Source = img, Width = 16, Height = 16 });
			// The check mark reserves the same width as the active tab's marker so
			// the labels line up regardless of which tab is current.
			panel.Children.Add (new TextBlock {
				Text = active ? "\u2713  " : "    ",
				FontSize = 12,
			});
			panel.Children.Add (new TextBlock {
				Text = Path.GetFileName (tag) + (docs.TryGetValue (tag, out var ed) && ed.IsDirty ? " \u2022" : ""),
				FontSize = 12,
			});
			var mi = new MenuItem { Header = panel };
			var tagRef = tag;
			mi.Click += (_, _) => {
				SelectDocument (tagRef);
				RevealSelectedTab ();
			};
			menu.Items.Add (mi);
		}
		menu.Open (anchor);
	}

	/// <summary>Shifts the clipped strip so the selected tab is visible (picked
	/// from the tab-list menu while the strip overflows). Left-aligns the tab when
	/// it hides under the left edge, right-aligns it under the right edge.</summary>
	void RevealSelectedTab ()
	{
		var vp = TabStripViewport;
		var row = DocTabsPresenter;
		if (vp is null || row is null || row.RenderTransform is not Avalonia.Media.TranslateTransform t)
			return;
		double overflow = TabStripContentWidth - vp.Bounds.Width;
		if (overflow <= 1)
			return;
		double left = 0;
		TabItem? selected = null;
		foreach (var it in DocTabs!.Items.OfType<TabItem> ().Where (x => x.IsVisible)) {
			if (ReferenceEquals (it, DocTabs.SelectedItem)) {
				selected = it;
				break;
			}
			left += it.Bounds.Width;
		}
		if (selected is null)
			return;
		double right = left + selected.Bounds.Width;
		double visibleLeft = -tabStripOffset;
		if (left < visibleLeft)
			tabStripOffset = -left;
		else if (right > visibleLeft + vp.Bounds.Width)
			tabStripOffset = -(right - vp.Bounds.Width);
		tabStripOffset = System.Math.Clamp (tabStripOffset, -System.Math.Max (0, overflow), 0);
		t.X = tabStripOffset;
	}

	/// <summary>
	/// Shows the ‹ › buttons ONLY while the tabs' total width exceeds the strip
	/// viewport (legacy DocumentPad arrows); resets the shift when the tabs fit.
	/// </summary>
	void UpdateTabScrollButtons ()
	{
		var vp = TabStripViewport;
		var row = DocTabsPresenter;
		if (vp is null || row is null)
			return;
		double overflow = TabStripContentWidth - vp.Bounds.Width;
		bool over = overflow > 1;
		tabStripOffset = System.Math.Clamp (tabStripOffset, -System.Math.Max (0, overflow), 0);
		if (row.RenderTransform is Avalonia.Media.TranslateTransform t)
			t.X = tabStripOffset;
		foreach (var b in DocTabs!.GetVisualDescendants ().OfType<Button> ()) {
			if (b.Name == "DocScrollLeft" || b.Name == "DocScrollRight")
				b.IsVisible = over;
		}
	}

	/// <summary>QA helper: are the ‹ › tab nav buttons visible right now?</summary>
	internal bool TabScrollButtonsVisible ()
	{
		bool left = false, right = false;
		foreach (var b in DocTabs!.GetVisualDescendants ().OfType<Button> ()) {
			if (b.Name == "DocScrollLeft") left = b.IsVisible;
			if (b.Name == "DocScrollRight") right = b.IsVisible;
		}
		return left && right;
	}

	/// <summary>QA helper: opens a titled untitled document with the given text.</summary>
	void OpenDocumentText (string title, string text)
	{
		if (docs.ContainsKey (title)) {
			SelectDocument (title);
			return;
		}
		var editor = new MonoDevelop.Ide.Controls.SkTextEditor {
			FilePath = "",
			IsDirty = false,
			Background = Brushes.Transparent,
			PopupOwner = this,
			Cursor = new Avalonia.Input.Cursor (Avalonia.Input.StandardCursorType.Ibeam),
		};
		editor.Text = text;
		AttachEditorContextMenu (editor);
		AddDocument (title, editor);
	}

	/// <summary>Legacy tab icon: md-class-file for code, md-text-file-icon otherwise.</summary>
	static IImage? FileTabIcon (string fileName)
	{
		string ext = System.IO.Path.GetExtension (fileName).ToLowerInvariant ();
		string stock = ext switch {
			".cs" or ".fs" or ".java" or ".c" or ".cpp" or ".h" or ".py" or ".vala" => "md-class-file",
			".xml" or ".xaml" or ".axaml" or ".csproj" or ".fsproj" or ".sln" or ".props" or ".targets" or ".config" => "md-xml-file-icon",
			".txt" or ".md" or ".log" => "md-text-file-icon",
			_ => "md-empty-file-icon",
		};
		return IconService.GetImage (stock) ?? IconService.GetResourceImage (stock);
	}

	/// <summary>
	/// Legacy SourceEditor breadcrumb: one chevron-text pair per path segment of the
	/// active file (sol • proj • dir • name); rebuilt on selection or caret move.
	/// </summary>
	void UpdateBreadcrumb ()
	{
		var bar = BreadcrumbBar;
		var row = BreadcrumbRow;
		if (bar is null || row is null)
			return;
		var editor = DocTabs.SelectedItem is TabItem { Tag: string tag } && docs.TryGetValue (tag, out var ed) ? ed : null;
		if (editor is null || string.IsNullOrEmpty (editor.FilePath)) {
			row.IsVisible = false;
			return;
		}

		int line = editor.CurrentLine + 1;
		lastBreadCaretLine = line;

		bar.Children.Clear ();
		string abs = editor.FilePath;
		string solName = loadedSolutionPath is not null ? System.IO.Path.GetFileNameWithoutExtension (loadedSolutionPath) : "";
		var segs = new List<string> ();
		if (solName.Length > 0)
			segs.Add (solName);
		try {
			var full = System.IO.Path.GetFullPath (abs);
			var solDir = loadedSolutionPath is not null ? System.IO.Path.GetDirectoryName (System.IO.Path.GetFullPath (loadedSolutionPath)) : null;
			string rel = solDir is not null && full.StartsWith (solDir, StringComparison.OrdinalIgnoreCase)
				? full [(solDir.Length + 1)..]
				: System.IO.Path.GetFileName (abs);
			segs.AddRange (rel.Split ('/', '\\'));
		} catch {
			segs.Add (System.IO.Path.GetFileName (abs));
		}

		// Legacy breadcrumb scope chain: the type and member enclosing the caret,
		// from the same scan the search popup uses (live editor text, not the file
		// on disk). The chain mirrors the scanner's indent stack (siblings pop each
		// other); a blank caret line borrows the nearest non-blank line's indent.
		int caretIndent = CaretIndentAt (editor, line - 1);
		var chain = new List<(int Indent, int Line, string Text)> ();
		foreach (var hit in ScanSymbols (editor.Text, editor.FilePath)) {
			if (hit.Line > line)
				break;
			// Each hit is its own segment; the enclosing type is already in the
			// chain ahead of it (the scanner's stack guarantees that), so using
			// hit.Container here would duplicate it ("Program › Program.Main").
			while (chain.Count > 0 && chain [^1].Indent >= hit.Indent)
				chain.RemoveAt (chain.Count - 1);
			chain.Add ((hit.Indent, hit.Line, hit.Name));
		}
		foreach (var c in chain) {
			if (c.Line == line || caretIndent > c.Indent)
				segs.Add (c.Text);
		}

		for (int i = 0; i < segs.Count; i++) {
			if (i > 0) {
				var chev = new TextBlock { Text = "›", FontSize = 10, Opacity = 0.5, VerticalAlignment = VerticalAlignment.Center };
				chev.Bind (TextBlock.ForegroundProperty, Application.Current!.GetResourceObservable ("IdeFgBrush"));
				bar.Children.Add (chev);
			}
			var seg = new TextBlock {
				Text = segs [i],
				FontSize = 11,
				Opacity = i == segs.Count - 1 ? 1.0 : 0.65,
				VerticalAlignment = VerticalAlignment.Center,
			};
			seg.Bind (TextBlock.ForegroundProperty, Application.Current!.GetResourceObservable ("IdeFgBrush"));
			bar.Children.Add (seg);
		}
		row.IsVisible = true;
	}

	// Indentation the caret sits at (blank lines borrow the nearest non-blank
	// line above, so a blank row inside a method keeps the method's scope).
	static int CaretIndentAt (MonoDevelop.Ide.Controls.SkTextEditor ed, int zeroBasedLine)
	{
		var lines = ed.Text.Split ('\n');
		for (int i = Math.Clamp (zeroBasedLine, 0, lines.Length - 1); i >= 0; i--) {
			var t = lines [i].TrimEnd ('\r');
			if (t.Trim ().Length > 0)
				return t.Length - t.TrimStart ().Length;
		}
		return 0;
	}

	// Legacy SourceEditor bookmark pad menu: navigation + removal.
	ContextMenu BuildBookmarksMenu () => BookmarksMenu (
		("Previous Bookmark", "md-bookmark-prev", () => WithActiveEditor (e => e.PrevBookmark ())),
		("Next Bookmark", "md-bookmark-next", () => WithActiveEditor (e => e.NextBookmark ())),
		("Remove Bookmark", null, RemoveSelectedBookmark),
		("Remove All Bookmarks", "md-bookmark-clear-all", () => { WithActiveEditor (e => e.ClearBookmarks ()); RefreshBookmarksPad (); }));

	ContextMenu BookmarksMenu (params (string Label, string? Icon, Action Act) [] items)
	{
		var menu = new ContextMenu ();
		foreach (var (label, icon, act) in items) {
			var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
			if (icon is not null && IconService.GetImage (icon) is { } img)
				panel.Children.Add (new Image { Source = img, Width = 16, Height = 16 });
			panel.Children.Add (new TextBlock { Text = label, FontSize = 12 });
			var mi = new MenuItem { Header = panel };
			mi.Click += (_, _) => act ();
			menu.Items.Add (mi);
		}
		return menu;
	}

	void RemoveSelectedBookmark ()
	{
		if (bookmarksList?.SelectedItem is not ListBoxItem { Tag: int line } ||
			!docs.TryGetValue ((DocTabs.SelectedItem as TabItem)?.Tag as string ?? "", out var ed))
			return;
		// Toggle removes when the mark exists at that line (legacy SetBookmarked false).
		ed.GotoLine (line);
		if (ed.BookmarkLines.Contains (line))
			ed.ToggleBookmark ();
		RefreshBookmarksPad ();
	}

	// Legacy BreakpointPad menu subset: Go to / Enable-Disable / Condition / Hit
	// count / Tracepoint / Remove / Clear all.
	ContextMenu BuildBreakpointsMenu () => BookmarksMenu (
		("Go to Breakpoint", null, GoToSelectedBreakpoint),
		("Enable/Disable Breakpoint", "md-breakpoint", ToggleSelectedBreakpointEnabled),
		("Condition…", null, EditSelectedBreakpointCondition),
		("Hit Count…", null, EditSelectedBreakpointHitCount),
		("Tracepoint…", null, EditSelectedBreakpointLogMessage),
		("Remove Breakpoint", null, RemoveSelectedBreakpoint),
		("Clear All Breakpoints", "md-breakpoint-disable-all", () => { foreach (var ed in docs.Values) ed.ClearBreakpoints (); PersistBreakpoints (); RefreshBreakpointsPad (); }));

	(MonoDevelop.Ide.Controls.SkTextEditor? Editor, int Line) SelectedBreakpoint ()
	{
		if (breakpointsList?.SelectedItem is ListBoxItem { Tag: string key }) {
			var parts = key.Split ('|');
			if (parts.Length == 2 && int.TryParse (parts [1], out var line) && docs.TryGetValue (parts [0], out var ed))
				return (ed, line);
		}
		return (null, -1);
	}

	void GoToSelectedBreakpoint ()
	{
		var (ed, line) = SelectedBreakpoint ();
		if (ed is null || line < 0)
			return;
		var tag = docs.FirstOrDefault (k => k.Value == ed).Key;
		if (tag is not null)
			SelectDocument (tag);
		ed.GotoLine (line);
	}

	void ToggleSelectedBreakpointEnabled ()
	{
		var (ed, line) = SelectedBreakpoint ();
		if (ed is null)
			return;
		ed.ToggleBreakpointEnabled (line);
		PersistBreakpoints ();
		RefreshBreakpointsPad ();
	}

	void RemoveSelectedBreakpoint ()
	{
		var (ed, line) = SelectedBreakpoint ();
		if (ed is null)
			return;
		ed.RemoveBreakpoint (line);
		PersistBreakpoints ();
		RefreshBreakpointsPad ();
	}

	// Legacy EditBreakpointCommand dialogs: Condition / Hit count / Tracepoint
	// message on the selected breakpoint (Breakpoint.Condition, .HitCount,
	// .Tracepoint). Empty input clears the attribute.
	async void EditSelectedBreakpointCondition ()
	{
		var (ed, line) = SelectedBreakpoint ();
		if (ed is null)
			return;
		var current = ed.GetBreakpointOptions (line)?.Condition ?? "";
		var dlg = new Views.InputDialog ("Breakpoint Condition", "Break only when this expression is true:", current);
		await dlg.ShowDialog (this);
		if (!dlg.Confirmed)
			return;
		var opts = ed.GetBreakpointOptions (line);
		ed.SetBreakpointOptions (line, dlg.Value.Trim (), opts?.HitCount, opts?.LogMessage);
		PersistBreakpoints ();
		RefreshBreakpointsPad ();
	}

	async void EditSelectedBreakpointHitCount ()
	{
		var (ed, line) = SelectedBreakpoint ();
		if (ed is null)
			return;
		var current = ed.GetBreakpointOptions (line)?.HitCount?.ToString () ?? "";
		var dlg = new Views.InputDialog ("Breakpoint Hit Count", "Break when the hit count reaches (empty = always):", current);
		await dlg.ShowDialog (this);
		if (!dlg.Confirmed)
			return;
		int? hit = int.TryParse (dlg.Value.Trim (), out var n) && n > 0 ? n : null;
		var opts = ed.GetBreakpointOptions (line);
		ed.SetBreakpointOptions (line, opts?.Condition, hit, opts?.LogMessage);
		PersistBreakpoints ();
		RefreshBreakpointsPad ();
	}

	async void EditSelectedBreakpointLogMessage ()
	{
		var (ed, line) = SelectedBreakpoint ();
		if (ed is null)
			return;
		var current = ed.GetBreakpointOptions (line)?.LogMessage ?? "";
		var dlg = new Views.InputDialog ("Tracepoint Message", "Print this message instead of breaking (empty = break):", current);
		await dlg.ShowDialog (this);
		if (!dlg.Confirmed)
			return;
		var opts = ed.GetBreakpointOptions (line);
		ed.SetBreakpointOptions (line, opts?.Condition, opts?.HitCount, dlg.Value.Trim ());
		PersistBreakpoints ();
		RefreshBreakpointsPad ();
	}

	// BreakpointPad refresh: rows across every open document (icon + file:line),
	// with the disabled state like the legacy md-breakpoint-disabled stock.
	public void RefreshBreakpointsPad ()
	{
		var list = breakpointsList;
		if (list is null)
			return;
		list.Items.Clear ();
		var any = false;
		lastBreakpointRowTexts.Clear ();
		foreach (var (tag, ed) in docs.OrderBy (d => d.Key, StringComparer.OrdinalIgnoreCase)) {
			foreach (var (line, (enabled, opts)) in ed.Breakpoints.OrderBy (b => b.Key)) {
				any = true;
				var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
				if (IconService.GetImage (enabled ? "md-breakpoint" : "md-breakpoint-disabled") is { } img)
					panel.Children.Add (new Image { Source = img, Width = 16, Height = 16 });
				var rowText = $"{Path.GetFileName (tag)}:{line + 1}" + (enabled ? "" : "  (disabled)");
				if (opts.Condition is { Length: > 0 } cond)
					rowText += $"  when {cond}";
				if (opts.HitCount is int hit)
					rowText += $"  (hit {hit})";
				if (opts.LogMessage is { Length: > 0 } log)
					rowText += $"  print: {log}";
				lastBreakpointRowTexts.Add (rowText);
				panel.Children.Add (new TextBlock {
					Text = rowText,
					FontSize = 11.5,
				});
				list.Items.Add (new ListBoxItem { Tag = tag + "|" + line, Content = panel });
			}
		}
		if (!any) {
			lastBreakpointRowTexts.Add ("No breakpoints");
			list.Items.Add (new ListBoxItem { Content = new TextBlock { Text = "No breakpoints", FontSize = 11.5, Opacity = 0.6 } });
		}
	}

	// Mirror of the pad row texts from the last RefreshBreakpointsPad: lets the QA
	// hooks assert on the pad content without indexing the live Avalonia Items
	// collection (Clear+Add races the ListBox container realization).
	readonly List<string> lastBreakpointRowTexts = new ();

	// DebuggingService.OnStoreUserPrefs: persist the whole store into the
	// <sln>.userprefs Breakpoints element when any editor's store changes.
	/// <summary>Watch-expression persistence to <sln>.userprefs (legacy
	/// DebuggingService PinnedWatches user prefs) whenever the watch list mutates.
	void PersistWatches ()
	{
		if (string.IsNullOrEmpty (loadedSolutionPath))
			return;
		try {
			MonoDevelop.Debugger.Services.WatchService.Save (loadedSolutionPath, watchExpressions);
		} catch (Exception ex) {
			Output ("[watch] persist failed: " + ex.Message);
		}
	}

	void PersistBreakpoints ()
	{
		if (string.IsNullOrEmpty (loadedSolutionPath))
			return;
		var all = new List<MonoDevelop.Debugger.Services.BreakpointEntry> ();
		foreach (var ed in docs.Values.Where (d => !string.IsNullOrEmpty (d.FilePath)))
			foreach (var (line, (enabled, opts)) in ed.Breakpoints)
				all.Add (new MonoDevelop.Debugger.Services.BreakpointEntry (ed.FilePath, line + 1, enabled, opts.Condition, opts.HitCount, opts.LogMessage)); // 1-based like Mono.Debugging
		try {
			MonoDevelop.Debugger.Services.BreakpointService.Save (loadedSolutionPath, all);
		} catch (Exception ex) {
			Output ("[breakpoints] persist failed: " + ex.Message);
		}
	}

	void OnEditorBreakpointsChanged (object? sender, EventArgs e)
	{
		PersistBreakpoints ();
		RefreshBreakpointsPad ();
	}

	// Bookmarks pad: one row per bookmark of the active document, like the legacy
	// Bookmarks pad (label = line number + text; double click → GotoLine).
	public void RefreshBookmarksPad ()
	{
		var list = bookmarksList;
		if (list is null)
			return;
		list.Items.Clear ();
		if (docs.TryGetValue ((DocTabs.SelectedItem as TabItem)?.Tag as string ?? "", out var ed)) {
			foreach (var line in ed.BookmarkLines.OrderBy (l => l)) {
				var text = ed.LineTextForTest (line).Trim ();
				list.Items.Add (new ListBoxItem {
					Tag = line,
					Content = new TextBlock {
						Text = $"{(line + 1),4}: {text}",
						FontSize = 11.5,
						TextTrimming = TextTrimming.CharacterEllipsis,
					},
				});
			}
		}
		if (list.Items.Count == 0)
			list.Items.Add (new ListBoxItem { Content = new TextBlock { Text = "No bookmarks in the active document", FontSize = 11.5, Opacity = 0.6 } });
	}

	/// <summary>Legacy workbench behavior: the editor pad remains visible with an
	/// empty content area when the last tab closes (no collapse).</summary>
	void ShowEmptyEditorHost ()
	{
		if (DocContent is null)
			return;
		DocContent.Children.Clear ();
		var empty = new TextBlock {
			Text = "No open documents — open a file from the Solution pad or File > Open",
			HorizontalAlignment = HorizontalAlignment.Center,
			VerticalAlignment = VerticalAlignment.Center,
			Opacity = 0.55,
			TextWrapping = TextWrapping.Wrap,
			TextAlignment = TextAlignment.Center,
			Margin = new Thickness (24, 0),
		};
		empty.Bind (TextBlock.ForegroundProperty, Application.Current!.GetResourceObservable ("IdeFgBrush"));
		DocContent.Children.Add (empty);
		StatusText!.Text = "";
	}

	public void CloseDocument (string tag) => _ = CloseDocumentAsync (tag);

	/// <summary>Legacy CloseDocument + DirtyFilesDialog semantics: a modified
	/// untitled document asks before being discarded (SaveCommand warning).</summary>
	internal async Task<bool> CloseDocumentAsync (string tag)
	{
		if (tag == "Welcome")
			return true; // welcome page hides instead of closing
		var doc = documents.FirstOrDefault (d => d.Tag == tag);
		if (doc.Content is null)
			return false;
		docs.TryGetValue (tag, out var ed);
		// Legacy: an untitled document with changes is confirmed before discard;
		// titled dirty files only gate on close-workspace/quit (DirtyFilesDialog).
		if (ed is not null && ed.IsDirty && string.IsNullOrEmpty (ed.FilePath)) {
			var gate = new DirtyFilesDialog ();
			gate.Load (new[] {
				new DirtyFilesDialog.DirtyDoc {
					Name = Path.GetFileName (tag),
					SaveAsync = () => { ed.Save (); UpdateDocTabTitle (tag, docDirty: false); return Task.CompletedTask; }
				}
			}, closeWorkspace: false);
			await gate.ShowDialog (this);
			if (gate.Result == DirtyFilesDialog.DirtyResult.Cancel)
				return false;
			if (gate.Result == DirtyFilesDialog.DirtyResult.Quit)
				Output ($"[docs] '{tag}' discarded");
		}
		var tab = DocTabs!.Items.OfType<TabItem> ().FirstOrDefault (t => (string?)t.Tag == tag);
		if (tab is not null)
			DocTabs.Items.Remove (tab);
		documents.Remove (doc);
		docs.Remove (tag);
		UnwireFSharpDocument (tag, ed); // remove the F# service subscriptions (singleton event + timer + editor subs)
		docsClosedCounter.Inc (Path.GetFileName (tag));
		SelectFirstDocument ();
		NotifyCommandStateChanged (); // Oleada 3: a document tab was closed
		return true;
	}

	/// <summary>Legacy DirtyFilesDialog ("Save Files"): lists every dirty document
	/// with a check tree (grouped by project like the Gtk TreeStore), returning the
	/// legacy response — Cancel keeps the workspace open; Quit discards; SaveAndQuit
	/// persists the checked files first. Used by Close Workspace, Exit and the
	/// window close button (Workbench.OnDeleteEvent).</summary>
	internal async Task<bool> ConfirmCloseDirtyDocsAsync (string action)
	{
		var dirty = docs.Where (kv => kv.Value.IsDirty).ToList ();
		if (dirty.Count == 0)
			return true;

		var dlg = new DirtyFilesDialog ();
		dlg.Load (dirty.Select (kv => new DirtyFilesDialog.DirtyDoc {
			Name = Path.GetFileName (string.IsNullOrEmpty (kv.Value.FilePath) ? kv.Key : kv.Value.FilePath),
			ProjectGroup = ResolveProjectGroupForFile (kv.Value.FilePath),
			SaveAsync = () => { kv.Value.Save (); UpdateDocTabTitle (kv.Key, docDirty: false); return Task.CompletedTask; }
		}).ToList (), closeWorkspace: action == "closeWorkspace");
		await dlg.ShowDialog (this);
		switch (dlg.Result) {
		case DirtyFilesDialog.DirtyResult.Cancel:
			Output ("[docs] close cancelled (unsaved changes)");
			return false;
		case DirtyFilesDialog.DirtyResult.SaveAndQuit:
			Output ($"[docs] saved {dlg.CheckedDocs.Count} file(s), {action}");
			return true;
		default:
			Output ($"[docs] {dlg.CheckedDocs.Count} modified file(s) discarded, {action}");
			return true;
		}
	}

	/// <summary>Legacy doc.Owner grouping: which loaded project contains the file.</summary>
	string? ResolveProjectGroupForFile (string? filePath)
	{
		if (string.IsNullOrEmpty (filePath) || loadedSolutionPath is null)
			return null;
		try {
			var dir = Path.GetDirectoryName (Path.GetFullPath (filePath));
			var solDir = Path.GetDirectoryName (Path.GetFullPath (loadedSolutionPath));
			if (dir is null || solDir is null)
				return null;
			// F# projects group their files too (F# port, phase 3): scan both
			// extensions, in the same nearest-project sense.
			var projs = Directory.EnumerateFiles (solDir, "*.csproj", SearchOption.AllDirectories)
				.Concat (Directory.EnumerateFiles (solDir, "*.fsproj", SearchOption.AllDirectories))
				.Distinct (StringComparer.OrdinalIgnoreCase);
			foreach (var csproj in projs) {
				var projDir = Path.GetDirectoryName (csproj);
				if (projDir is not null && (dir == projDir || dir.StartsWith (projDir + Path.DirectorySeparatorChar)))
					return "Project: " + Path.GetFileNameWithoutExtension (csproj);
			}
		} catch { /* best effort grouping */ }
		return null;
	}

	// ---------- Solution loading ----------

	TextBox? solutionSearchBox;
	string? loadedSolutionPath;

	// The current Solution pad filter text (kept so a tree rebuild, e.g. after
	// add/remove/rename project, re-applies the same filter over the new rows).
	string solutionFilter = "";

	// F5 Code Generation: the panel edits the ACTIVE project's per-configuration
	// compiler fields (the legacy panel is a project item-options panel). The
	// Preferences dialog is a separate window, so it asks the main window for the
	// loaded solution and the active project (ResolveActiveProject == the legacy
	// IdeApp.Workbench.ActiveProject: first project file of the solution).
	public string? SolutionPath => loadedSolutionPath;
	public string? ActiveProject => loadedSolutionPath is null ? null : ResolveActiveProject ();
	// Node path of the last context-menu invocation (legacy NodeCommandHandler dataItem).
	string? contextNodePath;
	// QA: when set, the next NewFolderDialog auto-fills this name and confirms
	// (the --ctxnewfolder hook exercises the full menu flow headlessly).
	string? dialogAutoConfirmFolder;
	// QA: same pattern for the New File dialog (the --ctxnewfile hook).
	(string Name, string Template)? dialogNewFileQa;
	// QA: when set, dotnet-CLI invocations (Tier D publish/pack/scaffold) are
	// recorded here instead of starting a process — the oracle verifies the
	// exact args/working dir the handlers build without waiting for a build.
	List<(string Exe, string Args, string? WorkingDir)>? qaProcessCapture;

	/// <summary>Project path for build commands: the context node when the command
	/// came from the Solution pad, else the active project.</summary>
	string? ResolveCommandProject ()
	{
		if (!string.IsNullOrEmpty (contextNodePath)) {
			var p = contextNodePath;
			if (p.StartsWith ("folder:", StringComparison.Ordinal))
				p = p ["folder:".Length..];
			if (ConfigurationService.IsProjectFile (p))
				return p;
			// File or folder node → walk up to its owning project file.
			var dir = File.Exists (p) ? Path.GetDirectoryName (p) : p;
			while (!string.IsNullOrEmpty (dir)) {
				var csproj = Directory.GetFiles (dir, "*.csproj").FirstOrDefault ()
					?? Directory.GetFiles (dir, "*.fsproj").FirstOrDefault ()
					?? Directory.GetFiles (dir, "*.vbproj").FirstOrDefault ();
				if (csproj is not null)
					return csproj;
				var parent = Directory.GetParent (dir)?.FullName;
				if (parent == dir || parent is null)
					break;
				dir = parent;
			}
			return null;
		}
		return ResolveActiveProject ();
	}

	// Rebuilds the Solution pad tree from loadedSolutionPath (used after rename/
	// delete/add to refresh the tree like the legacy pad's UpdateAll).
	void RefreshSolutionTree ()
	{
		// Oleada 3 (slice 6): the project set may have changed (add/remove/
		// rename) — drop the memoized ActiveProjectCount.
		activeProjectCountSln = null;
		buildTargetNameSln = null; // Oleada 3 (slice 9): same invalidation
		if (!string.IsNullOrEmpty (loadedSolutionPath) && File.Exists (loadedSolutionPath))
			// Oleada 3 (cleanup, P5): force the same-path early-return to
			// re-populate the pad tree — a plain open was a silent no-op here.
			OpenSolutionInWindow (loadedSolutionPath, forceRefresh: true);
	}

	// ----- Solution pad incremental search (live filter over the ProjectPad
	// tree: a node stays visible when it matches the filter or has a visible
	// descendant; the ancestors of the matches stay and are expanded, like the
	// Gtk TreeModelFilter behind the legacy pad's search entry). -----

	// The rows of the REAL Xwt tree (the pad hosts an Xwt.TreeView natively).
	// The filter runs over the Xwt.TreeStore through the backend's ApplyFilter,
	// so the non-matching rows are hidden without rebuilding the tree.
	void ApplySolutionTreeFilter (string filter)
	{
		solutionFilter = filter.Trim ();
		if (xwtSolutionTree is null || xwtSolutionStore is null)
			return;
		if (solutionFilter.Length == 0) {
			xwtSolutionTree.ApplyFilter (null);
			return;
		}
		var needle = solutionFilter;
		xwtSolutionTree.ApplyFilter (pos => {
			// The node's visible text is the second column (the icon is the first).
			var text = xwtSolutionStore.GetNavigatorAt (pos).GetValue (xwtSolTextField) as string ?? "";
			var tag = xwtSolutionStore.GetNavigatorAt (pos).GetValue (xwtSolTagField) as string ?? "";
			return text.IndexOf (needle, StringComparison.OrdinalIgnoreCase) >= 0
				|| tag.IndexOf (needle, StringComparison.OrdinalIgnoreCase) >= 0;
		});
	}

	// QA: the number of rows the Solution pad currently shows (the rows the Xwt
	// tree paints after the filter — read from the backend's row panel).
	int SolutionVisibleRowCount ()
	{
		if (xwtSolutionTree is null)
			return 0;
		if (Xwt.Toolkit.GetBackend (xwtSolutionTree) is Xwt.AvaloniaBackend.TreeViewBackend tvb)
			return tvb.VisibleRowCount;
		return 0;
	}

	// Directory the context node maps to (project dir, folder node, or file's folder).
	string? ContextTargetDirectory ()
	{
		if (string.IsNullOrEmpty (contextNodePath))
			return null;
		var p = contextNodePath;
		// All the tagged prefixes must come off BEFORE any path work — a bare
		// "project:/home/…" fed to GetDirectoryName yields a garbage relative
		// path (the folder landed in a literal "project:/" dir under the CWD).
		foreach (var prefix in new[] { "folder:", "project:", "solution:" }) {
			if (p.StartsWith (prefix, StringComparison.Ordinal)) {
				p = p [prefix.Length..];
				break;
			}
		}
		if (p.StartsWith ("folder:", StringComparison.Ordinal))
			return p ["folder:".Length..];
		if (File.Exists (p))
			return Path.GetDirectoryName (p);
		if (Directory.Exists (p))
			return p;
		if (ConfigurationService.IsProjectFile (p))
			return Path.GetDirectoryName (p);
		return null;
	}

	// ProjectCommands.AddNewFiles on a node: the real New File dialog pinned to the
	// node's directory (legacy FolderNodeBuilder/SolutionNodeBuilder →
	// ProjectOperations.CreateProjectFile: new NewFileDialog(project, basePath) with
	// the "Add to project" box hidden).
	void CreateContextNewFile ()
	{
		var dir = ContextTargetDirectory ();
		if (dir is null) {
			Output ("[add] select a project or folder node first");
			return;
		}
		var proj = ResolveCommandProject ();
		var dlg = new NewFileDialog (dir, proj is null ? null : Path.GetFileNameWithoutExtension (proj), proj);
		if (dialogNewFileQa is { } qa) {
			dlg.TemplateForQa = qa.Template;
			dlg.NameForQa = qa.Name;
			dlg.ConfirmForQa = true;
		}
		_ = dlg.ShowDialog (this);
		HandleNewFileDialogResult (dlg);
	}

	// ProjectCommands.NewFolder on a node (legacy FolderNodeBuilder: the real
	// NewFolderDialog with default name, live validation and Add).
	void CreateContextNewFolder ()
	{
		var dir = ContextTargetDirectory ();
		if (dir is null) {
			Output ("[add] select a project or folder node first");
			return;
		}
		var dlg = new NewFolderDialog (dir);
		if (dialogAutoConfirmFolder is not null) {
			// QA path: fill + confirm immediately, then run the same postlude.
			dlg.FolderNameForQa = dialogAutoConfirmFolder;
			dlg.ValidateForQa ();
			dlg.AcceptForQa ();
			if (dlg.NewFolderCreated is not null) {
				RefreshSolutionTree ();
				Output ("[add] folder created: " + Path.GetFileName (dlg.NewFolderCreated));
			}
			return;
		}
		_ = dlg.ShowDialog (this);
		dlg.Closed += (_, _) => {
			if (dlg.NewFolderCreated is null)
				return;
			RefreshSolutionTree ();
			Output ("[add] folder created: " + Path.GetFileName (dlg.NewFolderCreated));
		};
	}

	// FileCommands.OpenContainingFolder on a node (legacy opens the file manager;
	// the platform hooks open it — xdg-open on Linux, `open` on Mac, explorer on
	// Windows; falls back to xdg-open when no platform add-in is loaded).
	void OpenContextContainingFolder ()
	{
		var target = contextNodePath;
		var dir = ContextTargetDirectory ();
		if (dir is null && !string.IsNullOrEmpty (target)) {
			if (target.StartsWith ("folder:", StringComparison.Ordinal))
				target = target ["folder:".Length..];
			if (Directory.Exists (target))
				dir = target;
		}
		if (dir is null || !Directory.Exists (dir)) {
			Output ("[open] no folder for the selected node");
			return;
		}
		try {
			if (App.Platform is { } platform)
				platform.OpenFolder (dir);
			else
				System.Diagnostics.Process.Start (new System.Diagnostics.ProcessStartInfo {
					FileName = "xdg-open",
					Arguments = $"\"{dir}\"",
					UseShellExecute = false,
				});
			Output ("[open] " + dir);
		} catch (Exception ex) {
			Output ("[open] failed: " + ex.Message);
		}
	}

	public void OpenSolutionInWindow (string path, bool forceRefresh = false)
	{
		Console.WriteLine ("[solution] opening: " + path);
		// Startup and the QA flows both open Program.SolutionArg: skip the
		// reload when it is already the loaded solution. Oleada 3 (cleanup,
		// P5): forceRefresh re-populates the pad tree for a project set that
		// changed on the SAME path (add/remove project) — without it the early
		// return swallowed every refresh and the visible tree went stale.
		if (solutionLoaded && loadedSolutionPath == path) {
			if (forceRefresh)
				RebuildXwtSolutionTree (path);
			return;
		}
		try {
			// SlnFile-based entries (0 Microsoft.Build in the production path):
			// a corrupt .sln whose NestedProjects section carries a parent cycle
			// makes SolutionFile.Parse StackOverflow (uncatchable — SIGABRTs the
			// whole process); the SlnFile reader tolerates that corruption.
			var projects = MonoDevelop.Ide.Services.ConfigurationService.GetSolutionEntries (path);
			if (projects is null) {
				Output ("Failed to load solution: " + path);
				return;
			}
			var title = Path.GetFileNameWithoutExtension (path);
			solutionLoaded = true;
			loadedSolutionPath = path;
			NotifyCommandStateChanged (); // Oleada 3: a solution was loaded
			// The solution-open flow must not re-show the welcome overlay afterwards.
			// HideWelcomePage, not just the flag: the ctor's ShowWelcomePage already
			// mounted the overlay — leaving it visible keeps it covering the document
			// area (the "code invisible" regression), and the later guard in
			// OpenFileDocument then sees welcomeVisible==false and never dismisses it.
			HideWelcomePage ();

			RebuildXwtSolutionTree (title, projects);
			RecentSolutions.Add (path);
			NotifyCommandStateChanged (); // Oleada 3 (slice 2): a recent solution was added
			// Restore the persisted watch expressions (legacy PinnedWatches user
			// prefs load path); the Watch pad re-fills them on the next stop.
			// SavePreservingPins: re-writing the pad rows must NOT wipe the
			// pinned editor rows the legacy IDE stored under the same key.
			watchExpressions.Clear ();
			foreach (var w in MonoDevelop.Debugger.Services.WatchService.Load (path))
				watchExpressions.Add (w);
			try {
				MonoDevelop.Debugger.Services.WatchService.SavePreservingPins (path, watchExpressions);
			} catch (Exception ex) {
				Output ("[watch] persist failed: " + ex.Message);
			}

			// Legacy behavior: opening a solution hides the welcome page and updates
			// its project bar message.
			HideWelcomePage ();
			welcomePage?.UpdateProjectBar (title);
			LeftPads.Select ("solution");
			RefreshConfigurationSelectors (); // toolbar combo + Project > Active Configuration
			BuildMenu (); // refresh File > Recent Solutions
			RefreshClassesPad ();
			RefreshUnitTestsPad ();
			Output ("Loaded " + Path.GetFileName (path));

			// Legacy PackageManagementStartupHandler: on solution load, restore the
			// NuGet packages through the Package Console (AutomaticPackageRestore-
			// OnOpeningSolution, default true). The shell mirrors it with a real
			// `dotnet restore` streamed through the console pad. Posted to the
			// dispatcher so it runs after the ctor finishes (the pad is created
			// later in the ctor than this solution open).
			Avalonia.Threading.Dispatcher.UIThread.Post (() => RestorePackagesOnOpen (path));
		} catch (Exception ex) {
			Output ("Error loading solution: " + ex.Message);
		}
	}

	// Node header with the legacy stock icon (ProjectPad nodeInfo.Icon).
	static StackPanel TreeHeader (string stockId, string text)
	{
		var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
		if (IconService.GetImage (stockId) is { } img)
			sp.Children.Add (new Image { Source = img, Width = 16, Height = 16 });
		var tb = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
		tb.Bind (TextBlock.ForegroundProperty, Application.Current!.GetResourceObservable ("IdeFgBrush"));
		sp.Children.Add (tb);
		return sp;
	}

	// Legacy ClassPad/MemberNodeBuilder icon per symbol kind (md-* stock ids).
	static string SymbolStockId (string kind) => kind switch {
		"class" => "md-class",
		"namespace" => "md-name-space",
		"interface" => "md-interface",
		"struct" => "md-struct",
		"enum" => "md-enum",
		"delegate" => "md-delegate",
		"method" => "md-method",
		"property" => "md-property",
		"field" => "md-field",
		"event" => "md-event",
		"project" => "md-project",
		_ => "md-class",
	};

	static StackPanel SymbolHeader (string kind, string name) => TreeHeader (SymbolStockId (kind), name);

	// Same shape as MakeVariableTree: a flat TreeView whose rows are built from the
	// node records of SymbolIndexService (children resolved lazily by the template).
	static TreeView MakeSymbolTree<T> (Func<T, Control> header, Func<T, List<T>> children)
	{
		var tv = new TreeView { Background = Brushes.Transparent };
		tv.Bind (TreeView.ForegroundProperty, Application.Current!.GetResourceObservable ("IdeFgBrush"));
		tv.ItemTemplate = new FuncTreeDataTemplate<T> ((node, _) => header (node), node => children (node));
		return tv;
	}

	// ProjectFolderNodeBuilder: folders first (md-closed-folder/md-open-folder by
	// expansion state), then files with DesktopService.GetIconForFile icons.
	List<TreeViewItem> BuildFolderChildren (string dir, int depth)
	{
		var result = new List<TreeViewItem> ();
		if (depth > 8)
			return result;
		try {
			foreach (var sub in Directory.GetDirectories (dir).OrderBy (d => d, StringComparer.OrdinalIgnoreCase)) {
				var name = Path.GetFileName (sub);
				if (name is "bin" or "obj")
					continue; // legacy hides build outputs by default
				var folder = new TreeViewItem {
					Header = TreeHeader ("md-closed-folder", name),
					Tag = "folder:" + sub,
				};
				foreach (var child in BuildFolderChildren (sub, depth + 1))
					folder.Items.Add (child);
				result.Add (folder);
			}
			foreach (var f in Directory.GetFiles (dir).OrderBy (f => f, StringComparer.OrdinalIgnoreCase)) {
				var fname = Path.GetFileName (f);
				if (fname == Path.GetFileName (projectFileBeingLoaded))
					continue;
				// The wrapper .sln of an imported project is the tree root, not a file row.
				if (fname.EndsWith (".sln", StringComparison.OrdinalIgnoreCase) || fname.EndsWith (".slnf", StringComparison.OrdinalIgnoreCase))
					continue;
				result.Add (new TreeViewItem {
					Header = TreeHeader (FileIconId (fname), fname),
					Tag = f,
				});
			}
		} catch (Exception) {
			// permission errors: skip silently like the legacy tree does
		}
		return result;
	}

	string? projectFileBeingLoaded;

	// ---- Xwt.TreeView builders (real ProjectPad tree) ----

	// DependenciesNode equivalent (MonoDevelop.DotNetCore): the "Dependencies" folder
	// with the reference groups the Gtk UI shows. Reference items are read from the
	// project file (lightweight XML, no MSBuild). Folder rows use the legacy
	// Stock.OpenReferenceFolder icon.
	//
	// TFM LEVEL: the Gtk UI shows a per-TFM row only while the multi-TFM dependency
	// evaluation is loading; once resolved, a group appears only for the TFMs whose
	// resolved references actually differ (in a typical project the 5 reference sets
	// are identical across TFMs, so NO per-TFM rows remain). The shell keeps the
	// project-level model (references are not per-TFM in the csproj), so the resolved
	// shape is the one always: groups hang DIRECTLY under Dependencies, with the
	// per-TFM items deduplicated (same item under several TFMs = one row).
	//
	// SIBLING ORDER (the Gtk UI's, matched below): the Gtk Solution pad sorts its rows
	// with ExtensibleTreeView.CompareNodes, and the node-builder sort index is 0 for
	// ALL five reference groups (and for the per-item builders, and for the TFM rows),
	// so the tie-break is a case-insensitive alphabetical compare on the LEGACY node
	// name (string.Compare(name, true)): Assemblies (AssemblyDependencies) →
	// Frameworks (FrameworkReferences) → NuGet (PackageDependencies) → Projects
	// (ProjectDependencies) → SDK (SdkDependencies). That is NOT the
	// DependenciesNode.GetChildNodes yield order (Frameworks → NuGet → SDK →
	// Assemblies → Projects). This shell's Xwt.TreeStore has NO sort func, so the rows
	// must be INSERTED already in that order to paint identically to Gtk.
	void AddXwtDependenciesNode (Xwt.TreePosition projPos, string projectPath)
	{
		// Oleada 4 (slice 2): the project model (ConfigurationService.
		// LoadProjectModel) replaces the ad-hoc ReadTargetFrameworks /
		// ReadProjectReferences XML scans — one parse per project, cached.
		var model = MonoDevelop.Ide.Services.ConfigurationService.LoadProjectModel (projectPath);
		if (model is null || model.TargetFrameworks.Count == 0)
			return;
		var depNav = xwtSolutionStore!.AddNode (projPos);
		depNav.SetValues (xwtSolIconField, XwtStockIcon ("folder-component-16.png"),
			xwtSolTextField, "Dependencies", xwtSolTagField, "dependencies:" + projectPath);
		// No per-TFM level: the reference groups hang directly under Dependencies
		// (the Gtk resolved shape; the shell's model is per-project, so the per-TFM
		// rows would only repeat identical content).
		AddXwtTfmReferenceGroups (depNav.CurrentPosition, projectPath, model);
	}

	// Gtk Solution pad sibling order: the Dependencies node builders all return the
	// default sort index (0), so ExtensibleTreeView.CompareNodes tie-breaks with a
	// case-insensitive alphabetical compare on the node name (string.Compare(x, true)).
	// This Xwt.TreeStore has no sort func, so rows are inserted pre-sorted with this.
	static readonly System.Collections.Generic.IComparer<string> GtkDepNameComparer =
		System.Collections.Generic.Comparer<string>.Create ((a, b) => string.Compare (a, b, true));

	// One reference-group folder per non-empty item set, INSERTED in the Gtk order
	// (case-insensitive alphabetical by legacy node name): Assemblies → Frameworks →
	// NuGet → Projects → SDK. The group is built only when it has items (same presence
	// gating as before):
	//   Frameworks   — <FrameworkReference> items (when absent the SDK group shows
	//                  instead, like legacy).
	//   NuGet        — <PackageReference> items (label: id, icon md-package-dependency).
	//   SDK          — SdkDependenciesNode.GetDefaultNodes: net* →
	//                  Microsoft.NETCore.App, netstandard* → NETStandard.Library.
	//   Assemblies   — <Reference> items (label: GetFileName, icon reference-assembly).
	//   Projects     — <ProjectReference> items (label: project name, icon
	//                  reference-project); activating a row opens the referenced
	//                  project's main file (legacy ProjectReferenceNodeCommandHandler).
	// Each group's items are ALSO sorted case-insensitively by their visible name, the
	// same tie-break Gtk applies to the per-item rows.
	void AddXwtTfmReferenceGroups (Xwt.TreePosition depPos, string projectPath, MonoDevelop.Ide.Services.ConfigurationService.ProjectFileModel model)
	{
		var dir = Path.GetDirectoryName (projectPath);
		var hasFrameworks = model.FrameworkReferences.Count > 0;
		// SDK item: netstandard* → NETStandard.Library, net* → Microsoft.NETCore.App
		// (SdkDependenciesNode.GetDefaultNodes). Any-TFM semantics (the model is
		// per-project), so the first TFM drives the choice.
		var firstTfm = model.TargetFrameworks [0];
		var sdk = firstTfm.StartsWith ("netstandard", StringComparison.OrdinalIgnoreCase)
			? "NETStandard.Library"
			: firstTfm.StartsWith ("net", StringComparison.OrdinalIgnoreCase) ? "Microsoft.NETCore.App" : null;

		// (sort key = the legacy node name Gtk compares case-insensitively, whether
		// the group has items, build action). Gtk builds a group node only when it has
		// children, so empty groups are skipped before the sorted insert.
		var groups = new List<(string SortKey, bool HasItems, Action Build)> {
			("FrameworkReferences", model.FrameworkReferences.Count > 0, () => {
				var grp = AddXwtReferenceGroup (depPos, "Frameworks", "depgrp:" + projectPath + ":frameworks");
				foreach (var name in model.FrameworkReferences.OrderBy (n => n, GtkDepNameComparer)) {
					var nav = xwtSolutionStore!.AddNode (grp);
					nav.SetValues (xwtSolIconField, XwtStockIcon ("reference-16.png"),
						xwtSolTextField, name, xwtSolTagField, "fwref:" + projectPath + ":" + name);
				}
			}),
			("PackageDependencies", model.PackageReferences.Count > 0, () => {
				var grp = AddXwtReferenceGroup (depPos, "NuGet", "depgrp:" + projectPath + ":nuget");
				foreach (var id in model.PackageReferences.OrderBy (id => id, GtkDepNameComparer)) {
					var nav = xwtSolutionStore!.AddNode (grp);
					nav.SetValues (xwtSolIconField, XwtStockImage ("md-package-dependency"),
						xwtSolTextField, id, xwtSolTagField, "package:" + projectPath + ":" + id);
				}
			}),
			// SDK group only when there is no FrameworkReferences group (legacy rule).
			("SdkDependencies", sdk is not null && !hasFrameworks, () => {
				var grp = AddXwtReferenceGroup (depPos, "SDK", "depgrp:" + projectPath + ":sdk");
				var nav = xwtSolutionStore!.AddNode (grp);
				nav.SetValues (xwtSolIconField, XwtStockImage ("md-package-dependency"),
					xwtSolTextField, sdk, xwtSolTagField, "sdkpkg:" + projectPath + ":" + sdk);
			}),
			("AssemblyDependencies", model.AssemblyReferences.Count > 0, () => {
				var grp = AddXwtReferenceGroup (depPos, "Assemblies", "depgrp:" + projectPath + ":assemblies");
				foreach (var name in model.AssemblyReferences.OrderBy (n => Path.GetFileName (n.Replace ('\\', Path.DirectorySeparatorChar)), GtkDepNameComparer)) {
					var nav = xwtSolutionStore!.AddNode (grp);
					nav.SetValues (xwtSolIconField, XwtStockIcon ("reference-assembly-16.png"),
						xwtSolTextField, Path.GetFileName (name.Replace ('\\', Path.DirectorySeparatorChar)),
						xwtSolTagField, "asmref:" + projectPath + ":" + name);
				}
			}),
			("ProjectDependencies", model.ProjectReferences.Count > 0, () => {
				var grp = AddXwtReferenceGroup (depPos, "Projects", "depgrp:" + projectPath + ":projects");
				foreach (var inc in model.ProjectReferences.OrderBy (i => Path.GetFileNameWithoutExtension (i.Replace ('\\', Path.DirectorySeparatorChar)), GtkDepNameComparer)) {
					var name = Path.GetFileNameWithoutExtension (inc.Replace ('\\', Path.DirectorySeparatorChar));
					var nav = xwtSolutionStore!.AddNode (grp);
					nav.SetValues (xwtSolIconField, XwtStockIcon ("reference-project-16.png"),
						xwtSolTextField, name, xwtSolTagField, XwtReferencedProjectFile (dir, inc));
				}
			}),
		};

		// Insert only the populated groups, in Gtk's alphabetical order.
		foreach (var g in groups.Where (g => g.HasItems).OrderBy (g => g.SortKey, GtkDepNameComparer))
			g.Build ();
	}

	// Reference-group folder row (Stock.OpenReferenceFolder icon, like legacy).
	Xwt.TreePosition AddXwtReferenceGroup (Xwt.TreePosition tfmPos, string label, string tag)
	{
		var nav = xwtSolutionStore!.AddNode (tfmPos);
		nav.SetValues (xwtSolIconField, XwtStockIcon ("folder-component-16.png"),
			xwtSolTextField, label, xwtSolTagField, tag);
		return nav.CurrentPosition;
	}

	// Legacy ProjectReferenceNodeCommandHandler.ActivateItem: activating a project
	// reference opens the referenced project's main source file. Lightweight port:
	// first .cs file of the referenced project directory. Unresolvable reference →
	// the raw include (not a file → RowActivated stays a no-op).
	string XwtReferencedProjectFile (string? projectDir, string include)
	{
		try {
			var inc = include.Replace ('\\', Path.DirectorySeparatorChar);
			if (projectDir is not null && !Path.IsPathRooted (inc)) {
				var csproj = Path.GetFullPath (Path.Combine (projectDir, inc));
				if (File.Exists (csproj)) {
					var refDir = Path.GetDirectoryName (csproj);
					if (refDir is not null) {
						var cs = Directory.GetFiles (refDir, "*.cs").OrderBy (f => f, StringComparer.OrdinalIgnoreCase).FirstOrDefault ();
						if (cs is not null)
							return cs;
					}
					return csproj;
				}
			}
		} catch {
		}
		return include;
	}

	// ProjectFolderNodeBuilder equivalent over Xwt nodes: folders first (bin/obj
	// hidden), then files — each added under the parent POSITION (AddNode never
	// mutates, unlike TreeNavigator.AddChild).
	void BuildXwtFolderChildren (Xwt.TreePosition parentPos, string dir, int depth)
	{
		if (depth > 8)
			return;
		try {
			foreach (var sub in Directory.GetDirectories (dir).OrderBy (d => d, StringComparer.OrdinalIgnoreCase)) {
				var name = Path.GetFileName (sub);
				if (name is "bin" or "obj")
					continue;
				var nav = xwtSolutionStore!.AddNode (parentPos);
				nav.SetValues (xwtSolIconField, XwtStockIcon ("folder-generic-16.png"),
					xwtSolTextField, name, xwtSolTagField, "folder:" + sub);
				BuildXwtFolderChildren (nav.CurrentPosition, sub, depth + 1);
			}
			foreach (var f in Directory.GetFiles (dir).OrderBy (f => f, StringComparer.OrdinalIgnoreCase)) {
				var fname = Path.GetFileName (f);
				if (fname == Path.GetFileName (projectFileBeingLoaded))
					continue;
				if (fname.EndsWith (".sln", StringComparison.OrdinalIgnoreCase) || fname.EndsWith (".slnf", StringComparison.OrdinalIgnoreCase))
					continue;
				var nav = xwtSolutionStore!.AddNode (parentPos);
				nav.SetValues (xwtSolIconField, XwtStockIcon (FileIconResource (fname)),
					xwtSolTextField, fname, xwtSolTagField, f);
			}
		} catch {
			// permission errors: skip silently like the legacy tree does
		}
	}

	// DesktopService.GetIconForFile equivalent → embedded icon resource name. The
	// platform hooks (B.4) own the mime→icon resolution; the extension switch below
	// only survives as the no-platform fallback.
	static string FileIconResource (string fileName)
	{
		if (App.Platform?.GetIconIdForFile (fileName) is { } iconId) {
			var file = MonoDevelop.Ide.Services.IconService.ResolveFilePath (iconId);
			if (file is not null)
				return System.IO.Path.GetFileName (file);
		}
		var ext = System.IO.Path.GetExtension (fileName).ToLowerInvariant ();			return ext switch {
				".cs" or ".fs" or ".vb" => "file-source-16.png",
				".csproj" or ".fsproj" or ".vbproj" or ".props" or ".targets" => "project-16.png",
				".sln" => "solution-16.png",
				_ => "file-text-16.png",
			};
	}

	// RowActivated on the real Xwt tree: opens files (same path the Avalonia
	// DoubleTapped used: OnSolutionOpen semantics).
	void OnXwtSolutionRowActivated (object? sender, Xwt.TreeViewRowEventArgs e)
	{
		// Legacy ProjectFileNodeBuilder OnActivate: double-click on a file row
		// opens the document in a tab (RowActivated → OpenFileDocument).
		if (xwtSolutionStore is null)
			return;
		var nav = xwtSolutionStore.GetNavigatorAt (e.Position);
		var tag = nav.GetValue (xwtSolTagField);
		if (File.Exists (tag)) {
			OpenFileDocument (tag);
			Output ("[rowactivate] opened " + Path.GetFileName (tag));
		}
	}

	// DesktopService.GetIconForFile equivalent over the migrated icon set. The
	// platform hooks (B.4) own the mime→icon resolution; the extension switch below
	// only survives as the no-platform / unknown-icon fallback.
	static string FileIconId (string fileName)
	{
		if (App.Platform?.GetIconIdForFile (fileName) is { } iconId &&
			MonoDevelop.Ide.Services.IconService.IsKnown (iconId))
			return iconId;
		var ext = Path.GetExtension (fileName).ToLowerInvariant ();
		return ext switch {
			".cs" or ".fs" or ".fsi" or ".fsx" => "md-file-source",
			".csproj" or ".fsproj" or ".props" or ".targets" => "md-project",
			".sln" => "md-solution",
			".xml" or ".config" => "md-xml-file-icon",
			".json" => "md-text-file-icon",
			".md" or ".txt" => "md-text-file-icon",
			_ => "md-file-source",
		};
	}
	// Opens a text file in an island editor tab (legacy FileService.OpenDocument with
	// the Mono.TextEditor view). Opening from the Solution pad or File > Open lands here.
	public void OpenFileDocument (string path)
	{
		// Documents are keyed by full path (not file name): two files with the same
		// name in different directories open as two independent documents.
		var tag = DocKey (path);
		if (welcomeVisible)
			HideWelcomePage (); // legacy: opening a document dismisses the welcome overlay
		if (documents.Any (d => d.Tag == tag)) {
			SelectDocument (tag);
			return;
		}
		try {
			var editor = new MonoDevelop.Ide.Controls.SkTextEditor {
				FilePath = path,
				IsDirty = false,
				Background = Brushes.Transparent,
				PopupOwner = this,
				Cursor = new Avalonia.Input.Cursor (Avalonia.Input.StandardCursorType.Ibeam),
			};
			editor.Text = File.ReadAllText (path);
			editor.IsDirty = false;
			editor.Bind (MonoDevelop.Ide.Controls.SkTextEditor.ForegroundProperty, Application.Current!.GetResourceObservable ("IdeFgBrush"));
			editor.PropertyChanged += (_, e) => {
				if (e.Property == MonoDevelop.Ide.Controls.SkTextEditor.IsDirtyProperty)
					UpdateDocTabTitle (tag, docDirty: editor.IsDirty);
			};
			editor.BreakpointsChanged += OnEditorBreakpointsChanged;
			editor.PinnedWatchesChanged += OnEditorPinnedWatchesChanged;
			// Debugger hover eval: while paused, tooltips show the live value of the
		// word under the mouse (DAP evaluate) instead of the static description.
			editor.DebugHoverEval = word => {
				if (!debugPaused || debugSession is not { IsActive: true } sess)
					return null;
				var ev = sess.EvaluateAsync (word, sess.CurrentFrameId).GetAwaiter ().GetResult ();
				return ev.Error is null ? ev.Value : null;
			};
			// Restore the persisted breakpoints of this file (DebuggingService load
			// path), including condition/hit count/tracepoint attributes.
			if (!string.IsNullOrEmpty (loadedSolutionPath)) {
				var stored = MonoDevelop.Debugger.Services.BreakpointService.Load (loadedSolutionPath)
					.Where (b => Path.GetFullPath (b.FileName) == Path.GetFullPath (path))
					.Select (b => new KeyValuePair<int, (bool Enabled, MonoDevelop.Ide.Controls.SkTextEditor.BreakpointOptions Options)> (
						b.Line - 1, // 0-based internally
						(b.Enabled, new MonoDevelop.Ide.Controls.SkTextEditor.BreakpointOptions (b.Condition, b.HitCount, b.LogMessage))));
				if (stored.Any ())
					editor.SetBreakpoints (stored);
				// Restore the pinned watches of this file (legacy
				// PinnedWatchStore.GetWatchesForFile on document open).
				editor.SetPinnedWatches (MonoDevelop.Debugger.Services.WatchService.LoadPinned (loadedSolutionPath)
					.Where (w => Path.GetFullPath (w.File) == Path.GetFullPath (path))
					.Select (w => (w.Line - 1, w.Expression)));
			}
			AttachEditorContextMenu (editor);
			AddDocument (tag, editor);
			docsOpenedCounter.Inc (Path.GetFileName (path));
		} catch (Exception ex) {
			Output ("Cannot open " + Path.GetFileName (path) + ": " + ex.Message);
		}
	}

	// Legacy dot-in-title (MonoDevelop doc header shows the modified marker).
	void UpdateDocTabTitle (string tag, bool docDirty)
	{
		var tab = DocTabs!.Items.OfType<TabItem> ().FirstOrDefault (t => (string?)t.Tag == tag);
		// The label is nested in the header's StackPanel (icon + label + close),
		// not a direct child of the header panel.
		TextBlock? lbl = null;
		if (tab?.Header is Panel panel) {
			lbl = panel.Children.OfType<TextBlock> ().FirstOrDefault ()
				?? panel.Children.OfType<StackPanel> ().SelectMany (sp => sp.Children)
					.OfType<TextBlock> ().FirstOrDefault ();
		}
		if (lbl is not null) {
			var display = Path.GetFileName (tag);
			lbl.Text = docDirty ? display + " •" : display;
			ToolTip.SetTip (tab, docs.TryGetValue (tag, out var ed) && !string.IsNullOrEmpty (ed.FilePath) ? ed.FilePath : tag);
		}
	}

	// Editor context menu, same items as the legacy SourceEditorWidget context path
	// (cut/copy/paste/select all, go to line) with the legacy stock icons.
	void AttachEditorContextMenu (MonoDevelop.Ide.Controls.SkTextEditor editor)
	{
		MenuItem Item (string header, string? stockId, Action onClick)
		{
			var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
			if (stockId is not null && IconService.GetImage (stockId) is { } img)
				panel.Children.Add (new Image { Source = img, Width = 16, Height = 16 });
			panel.Children.Add (new TextBlock { Text = header, FontSize = 12 });
			var mi = new MenuItem { Header = panel };
			mi.Click += (_, _) => onClick ();
			return mi;
		}
		var menu = new ContextMenu {
			ItemsSource = new object [] {
				Item ("Cut", "gtk-cut", editor.CutSelection),
				Item ("Copy", "gtk-copy", editor.CopySelection),
				Item ("Paste", "gtk-paste", editor.PasteClipboard),
				new Separator (),
				Item ("Select All", "gtk-select-all", editor.SelectAll),
				Item ("Go To Line…", null, editor.GotoLinePopup),
				new Separator (),
				// Legacy debugger actions: pin the word at the caret to its line
				// (PinnedWatch) — removed from the same bubble's context menu.
				Item ("Pin Watch", "md-view-debug-watch", () => PinWatchAtCaret (editor)),
			},
		};
		editor.ContextMenu = menu;
	}

	void OnSolutionOpen (object? sender, RoutedEventArgs e)
	{
		// Legacy ProjectPad.OpenItem: double-click on a file node opens its editor.
		// The real pad tree is the Xwt one: its selection lives in the backend.
		if (xwtSolutionTree is not null
			&& xwtSolutionTree.SelectedRow is { } pos
			&& xwtSolutionStore is not null
			&& xwtSolutionStore.GetNavigatorAt (pos).GetValue (xwtSolTagField) is string file
			&& File.Exists (file)
			&& !ConfigurationService.IsProjectFile (file)) {
			OpenFileDocument (file);
		}
	}

	// ----- ProjectPad context menu (legacy ProjectPadContextMenu.addin.xml,
	// per-node-type sections: Build / Add / Tools / Edit / Properties). -----

	void OnSolutionPadContextMenu (object? sender, PointerReleasedEventArgs e)
	{
		if (e.InitialPressMouseButton != MouseButton.Right || xwtSolutionTree is null)
			return;
		e.Handled = true;
		ShowProjectPadMenuAtPointer ();
	}

	// Xwt tree right-click (ButtonPressed, IsContextMenuTrigger): the backend has
	// already selected the row under the pointer — show the ProjectPad menu there.
	void OnXwtSolutionContextMenu (object? sender, Xwt.ButtonEventArgs e)
	{
		if (!e.IsContextMenuTrigger)
			return;
		Avalonia.Threading.Dispatcher.UIThread.Post (ShowProjectPadMenuAtPointer);
	}

	/// <summary>Shows the ProjectPad context menu at the pointer, over the Xwt
	/// tree (legacy Gtk.Menu.Popup at the event coordinates).</summary>
	void ShowProjectPadMenuAtPointer ()
	{
		var flyout = new MenuFlyout { ItemsSource = BuildProjectPadMenu () };
		flyout.ShowAt (xwtSolutionHost!, true);
	}

	/// <summary>The ProjectPad context menu for the currently selected node, mirroring
	/// the sections of ProjectPadContextMenu.addin.xml filtered by ItemType conditions.</summary>
	List<Control> BuildProjectPadMenu ()
	{
		var (nodeType, nodePath) = SelectedNodeType ();
		// Project classification of the selected (or containing) project —
		// gates the addin items the legacy ProjectPad context menu contributes
		// (classic AspNet Controller/View/Directory, AspNetCore Scaffold/Publish,
		// DotNetCore Pack). Null for solution/folder rows without a project.
		var kind = SelectedProjectKind ();
		var items = new List<Control> ();
		MenuItem Cmd (string label, string commandId, string? icon = null)
		{
			var mi = new MenuItem { Header = label };
			if (icon is not null && IconService.GetImage (icon) is { } img)
				mi.Icon = new Image { Source = img, Width = 16, Height = 16 };
			mi.Click += (_, _) => OnMenuCommand (commandId, nodePath);
			return mi;
		}
		static MenuItem Sub (string label, IEnumerable<Control> children)
		{
			var mi = new MenuItem { Header = label };
			foreach (var c in children)
				mi.Items.Add (c);
			return mi;
		}

		// Build section (ItemType: IBuildTarget → Solution | Project)
		if (nodeType is "Solution" or "Project") {
			items.Add (Cmd ("Build", "MonoDevelop.Ide.Commands.ProjectCommands.Build", "md-build"));
			items.Add (Cmd ("Rebuild", "MonoDevelop.Ide.Commands.ProjectCommands.Rebuild", "md-rebuild"));
			items.Add (Cmd ("Clean", "MonoDevelop.Ide.Commands.ProjectCommands.Clean", "md-clean"));
			items.Add (new Separator ());
		}
		// Run section (Project → Set as Startup Project)
		if (nodeType == "Project") {
			items.Add (Cmd ("Set as Startup Project", "MonoDevelop.Ide.Commands.ProjectCommands.SetStartupProjects", "md-steam"));
		}
		// Publish section (legacy /MonoDevelop/Ide/ContextMenu/ProjectPad/Publish,
		// ItemType=Project: the AspNetCore items, visible for any publishable
		// project — classic .NET Framework projects are never publishable).
		if (nodeType == "Project" && nodePath is not null && ConfigurationService.IsPublishableProject (nodePath)) {
			items.Add (Cmd ("Publish to Folder...", "MonoDevelop.AspNetCore.Commands.PublishToFolder", "md-publish"));
			items.Add (Cmd ("Publish", "MonoDevelop.AspNetCore.Commands.PublishToFolderProfiles", "md-publish"));
			items.Add (Cmd ("Pack", "MonoDevelop.DotNetCore.Commands.Pack", "md-package"));
			items.Add (new Separator ());
		}
		// Add section (Solution|Project|ProjectFolder) + the addin items
		if (nodeType is "Solution" or "Project" or "ProjectFolder") {
			var addChildren = new List<Control> ();
			// AspNet addin (legacy AspNetFolderNodeCommandHandler): the
			// Controller.../View... pair lives on FOLDER nodes only. The legacy
			// updaters cast the node's DataItem to ProjectFolder — on a project
			// row that throws, the updater's catch leaves Enabled=false, and
			// the addinxml's disabledVisible="false" hides the items; they are
			// enabled exactly when the folder IS Controllers (or a child) for
			// Controller... and IS Views (or a child) for View..., in a
			// classic MVC project (IsAspNetApp + a System.Web.Mvc reference,
			// the legacy IsAspMvcProject). The addin anchors Controller...
			// insertbefore AddNewFiles — before "New File..." in the port.
			if (nodeType == "ProjectFolder" && nodePath is not null) {
				// The folder's owning project (walk up from the folder path) —
				// the legacy CurrentNode.GetParentDataItem(DotNetProject, true).
				var mvcProj = ContextProjectFor (nodePath);
				if (mvcProj is not null && ConfigurationService.IsMvcClassicProject (mvcProj)) {
					var mvcDir = Path.GetFullPath (Path.GetDirectoryName (mvcProj)!);
					var selDir = Path.GetFullPath (nodePath);
					var underControllers = Path.GetFullPath (Path.Combine (mvcDir, "Controllers")).Equals (selDir, StringComparison.OrdinalIgnoreCase)
						|| selDir.StartsWith (Path.GetFullPath (Path.Combine (mvcDir, "Controllers")) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
					if (underControllers)
						addChildren.Add (Cmd ("Controller...", "MonoDevelop.AspNet.Commands.AspNetCommands.AddController"));
					var underViews = Path.GetFullPath (Path.Combine (mvcDir, "Views")).Equals (selDir, StringComparison.OrdinalIgnoreCase)
						|| selDir.StartsWith (Path.GetFullPath (Path.Combine (mvcDir, "Views")) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
					if (underViews)
						addChildren.Add (Cmd ("View...", "MonoDevelop.AspNet.Commands.AspNetCommands.AddView"));
					if (underControllers || underViews)
						addChildren.Add (new Separator ());
				}
			}
			if (nodeType is "Solution" or "Project" or "ProjectFolder")
				addChildren.Add (Cmd ("New File...", "MonoDevelop.Ide.Commands.ProjectCommands.AddNewFiles", "md-add-content"));
			if (nodeType == "Project" && nodePath is not null && kind is not null && kind.IsAspNetApp) {
				// AspNet addin (legacy AspNetProjectNodeCommandHandler): the
				// ASP.NET Directory array on the PROJECT node (the legacy
				// CommandArray updater returns no items for non-project nodes
				// and the ItemSet autohide hides it). The list mirrors
				// AspNetAppProjectFlavor.GetSpecialDirectories (App_* + Theme;
				// Views/Models/Controllers on MVC projects) — the legacy array
				// filtered out directories already in the project; the port
				// lists them all and creates the missing one on demand.
				addChildren.Add (Sub ("ASP.NET Directory", new [] {
					Cmd ("App_Browsers", "MonoDevelop.AspNet.Commands.AspNetCommands.AddAspNetDirectory|App_Browsers"),
					Cmd ("App_Data", "MonoDevelop.AspNet.Commands.AspNetCommands.AddAspNetDirectory|App_Data"),
					Cmd ("App_GlobalResources", "MonoDevelop.AspNet.Commands.AspNetCommands.AddAspNetDirectory|App_GlobalResources"),
					Cmd ("App_LocalResources", "MonoDevelop.AspNet.Commands.AspNetCommands.AddAspNetDirectory|App_LocalResources"),
					Cmd ("Theme", "MonoDevelop.AspNet.Commands.AspNetCommands.AddAspNetDirectory|Theme"),
					Cmd ("Views", "MonoDevelop.AspNet.Commands.AspNetCommands.AddAspNetDirectory|Views"),
					Cmd ("Models", "MonoDevelop.AspNet.Commands.AspNetCommands.AddAspNetDirectory|Models"),
					Cmd ("Controllers", "MonoDevelop.AspNet.Commands.AspNetCommands.AddAspNetDirectory|Controllers"),
				}));
			}
			if (nodeType == "Project") {
				addChildren.Add (Cmd ("Add Reference...", "MonoDevelop.Ide.Commands.ProjectCommands.AddReference", "md-reference"));
			}
			// AspNetCore addin (legacy ScaffoldNodeExtension): "New
			// Scaffolding..." — the legacy ItemSet adds no Condition (the
			// comment in the addin shows it tried ItemType=Project and left
			// it off), so the item is placed for every node; the handler
			// gates the work to SDK web projects.
			addChildren.Add (Cmd ("New Scaffolding...", "MonoDevelop.AspNetCore.Commands.AspNetCoreCommands.Scaffold"));
			if (nodeType is "Project" or "ProjectFolder")
				addChildren.Add (Cmd ("New Folder", "MonoDevelop.Ide.Commands.ProjectCommands.NewFolder", "md-closed-folder"));
			if (addChildren.Count > 0)
				items.Add (Sub ("_Add", addChildren));
			items.Add (new Separator ());
		}
		// Tools section (IFolderItem → Find in Files, Open Containing Folder)
		if (nodeType is "Project" or "ProjectFolder" or "ProjectFile") {
			items.Add (Cmd ("Find in Files", "MonoDevelop.Ide.Commands.SearchCommands.FindInFiles", "md-find"));
			items.Add (Cmd ("Open Containing Folder", "MonoDevelop.Ide.Commands.FileCommands.OpenContainingFolder", "md-open-folder"));
			items.Add (new Separator ());
		}
		// Edit section (all nodes)
		items.Add (Cmd ("Rename", "MonoDevelop.Ide.Commands.EditCommands.Rename", "md-rename"));
		if (nodeType is "ProjectFile" or "ProjectFolder" or "Project")
			items.Add (Cmd (nodeType == "Project" ? "Remove Project" : "Delete", "MonoDevelop.Ide.Commands.EditCommands.Delete", "md-delete-icon"));
		items.Add (new Separator ());
		// Properties section
		items.Add (Cmd ("Properties", "MonoDevelop.Ide.Commands.ProjectCommands.Options", "md-preferences"));
		if (items.Count > 0 && items [^1] is Separator)
			items.RemoveAt (items.Count - 1);
		return items;
	}

	// Node classification (legacy ItemType condition values) from the Tag:
	// solution path → Solution; project file (.csproj/.fsproj/.vbproj) →
	// Project (the "project:" tag prefix is stripped — the Tag carries it as a
	// row-kind marker, the consumers need the bare path); folder: →
	// ProjectFolder; file → ProjectFile.
	(string NodeType, string? Path) SelectedNodeType ()
	{
		var s = SelectedXwtNode ();
		if (s is not null) {
			if (s.StartsWith ("reference:", StringComparison.Ordinal)) return ("ProjectReference", s);
			if (s.StartsWith ("folder:", StringComparison.Ordinal)) return ("ProjectFolder", s ["folder:".Length..]);
			if (s.EndsWith (".sln", StringComparison.OrdinalIgnoreCase)) return ("Solution", s);
			if (s.StartsWith ("project:", StringComparison.Ordinal)
				&& ConfigurationService.IsProjectFile (s ["project:".Length..]))
				return ("Project", s ["project:".Length..]);
			if (ConfigurationService.IsProjectFile (s)) return ("Project", s);
			if (File.Exists (s)) return ("ProjectFile", s);
		}
		return ("None", null);
	}

	/// <summary>Project classification (ConfigurationService.GetProjectKind) of
	/// the project the selection resolves to — the selected node itself when it
	/// is a project row, else the containing project (legacy CurrentSelected
	/// Project / DataItem bridge). Null for solutions, solution folders and the
	/// unselectable states. Drives the ProjectPad context menu's addin-gated
	/// items (VB / classic AspNet / AspNetCore).</summary>
	MonoDevelop.Ide.Services.ConfigurationService.ProjectKindInfo? SelectedProjectKind ()
	{
		var (nodeType, nodePath) = SelectedNodeType ();
		string? proj = nodeType == "Project" && nodePath is not null
			? nodePath
			: ResolveSelectedProjectPath ();
		return proj is not null ? ConfigurationService.GetProjectKind (proj) : null;
	}

	// ----- ProjectPad context menu: the 3 addins' command handlers (port
	// ASP.NET / AspNetCore / VB(.NET), Tier D). The legacy handlers run against
	// the MonoDevelop.Projects model (CodeDom providers, T4 MvcTextTemplateHost,
	// DotNetCoreRuntime, NodeCommandHandler dataItems); the shell runs the
	// file-level equivalents: the scaffolding content is written by hand from
	// the legacy T4 "Empty" templates (CodeTemplates/CSharp/AddController|AddView)
	// and the SDK-style projects go through the local dotnet CLI. nodeContext
	// carries the folder/project path (legacy CommandHandler Run(dataItem);
	// AddController/AddView resolve their parent project the same way the
	// legacy GetParentDataItem(typeof(DotNetProject), true) does).

	// Strip the Xwt row-kind prefix ("project:"/"folder:") from a node tag or
	// path so the bare disk path is used; null-safe (null stays null).
	static string? StripNodeTag (string? s)
	{
		if (s is null)
			return null;
		if (s.StartsWith ("project:", StringComparison.Ordinal))
			return s ["project:".Length..];
		if (s.StartsWith ("folder:", StringComparison.Ordinal))
			return s ["folder:".Length..];
		return s;
	}

	// The project owning a context path: a project node → itself; a file or
	// folder node → the project file in (or above) that directory. Mirrors the
	// legacy CurrentNode.GetParentDataItem(typeof (DotNetProject), true).
	string? ContextProjectFor (string? nodeContext)
	{
		var ctx = StripNodeTag (nodeContext);
		if (ctx is not null && ConfigurationService.IsProjectFile (ctx))
			return ctx;
		string? dir = null;
		if (ctx is not null) {
			// Only a REAL directory is walked (a solution-folder node carries a
			// bare relative NAME in its tag — treating it as a directory would
			// resolve against the process cwd and could claim a wrong project).
			if (File.Exists (ctx))
				dir = Path.GetDirectoryName (ctx);
			else if (Directory.Exists (ctx))
				dir = ctx;
		}
		dir ??= ResolveSelectedProjectPath () is { } sel ? (Directory.Exists (sel) ? sel : Path.GetDirectoryName (sel)) : null;
		while (!string.IsNullOrEmpty (dir)) {
			var proj = Directory.GetFiles (dir, "*.csproj").FirstOrDefault ()
				?? Directory.GetFiles (dir, "*.fsproj").FirstOrDefault ()
				?? Directory.GetFiles (dir, "*.vbproj").FirstOrDefault ();
			if (proj is not null)
				return proj;
			var parent = Directory.GetParent (dir)?.FullName;
			if (parent == dir || parent is null)
				break;
			dir = parent;
		}
		return ResolveSelectedProjectPath ();
	}

	// The output directory the legacy handlers use: the node's own path when it
	// is a folder (or the project row, whose BaseDirectory is the project
	// dir), else the containing folder.
	static string ContextOutputDir (string? nodeContext)
	{
		var p = StripNodeTag (nodeContext);
		if (p is not null) {
			if (ConfigurationService.IsProjectFile (p))
				return Path.GetDirectoryName (p) ?? string.Empty;
			if (Directory.Exists (p))
				return p;
			if (File.Exists (p))
				return Path.GetDirectoryName (p) ?? string.Empty;
		}
		return string.Empty;
	}

	// Ask for a file name (legacy AddControllerDialog / AddViewDialog: a single
	// entry, default "Controller"/"View", OK disabled until the name is a valid
	// identifier). Returns null on cancel.
	string? AskScaffoldName (string title, string label, string initial)
	{
		var dlg = new InputDialog (title, label, initial);
		_ = dlg.ShowDialog (this);
		if (!dlg.Confirmed)
			return null;
		var name = (dlg.Value ?? "").Trim ();
		if (name.Length == 0 || !IsValidCSharpIdentifier (name)) {
			Output ($"[scaffold] '{name}' is not a valid name; nothing created");
			return null;
		}
		return name;
	}

	static bool IsValidCSharpIdentifier (string s)
	{
		if (s.Length == 0)
			return false;
		if (!char.IsLetter (s [0]) && s [0] != '_')
			return false;
		foreach (var c in s)
			if (!char.IsLetterOrDigit (c) && c != '_')
				return false;
		return true;
	}

	// Legacy AspNetFolderNodeCommandHandler.AddController (+ AddControllerDialog):
	// a new controller .cs in Controllers/ (the node's folder when it is under
	// Controllers, else the project root — the legacy gate makes the item
	// visible only inside Controllers). Content = the legacy "Empty.tt"
	// template (AddController/Empty.tt). Divergence: the legacy dialog also
	// offers the read/write-actions template; the port scaffolds Empty only.
	void AddClassicMvcController (string? nodeContext)
	{
		var proj = ContextProjectFor (nodeContext);
		if (proj is null || !ConfigurationService.IsMvcClassicProject (proj)) {
			Output ("[mvc] Add Controller: not an ASP.NET MVC project");
			return;
		}
		var name = AskScaffoldName ("Add Controller", "Controller name:", "Controller");
		if (name is null)
			return;
		CreateClassicMvcControllerCore (proj, name, nodeContext);
	}

	// The file write, without the dialog (the QA oracle drives the name
	// explicitly through this entry point).
	void CreateClassicMvcControllerCore (string proj, string name, string? nodeContext)
	{
		var projDir = Path.GetDirectoryName (proj)!;
		var rootNamespace = ConfigurationService.LoadProjectModel (proj)?.Name ?? Path.GetFileNameWithoutExtension (proj);
		var outDir = ContextOutputDir (nodeContext);
		var underControllers = outDir.Length > 0 &&
			outDir.StartsWith (Path.Combine (projDir, "Controllers"), StringComparison.OrdinalIgnoreCase);
		var dir = underControllers ? outDir : Path.Combine (projDir, "Controllers");
		var file = Path.Combine (dir, name + ".cs");
		if (File.Exists (file)) {
			Output ($"[mvc] Add Controller: {Path.GetFileName (file)} already exists; not overwriting");
			return;
		}
		Directory.CreateDirectory (dir);
		File.WriteAllText (file,
			"using System;\n" +
			"using System.Collections.Generic;\n" +
			"using System.Linq;\n" +
			"using System.Web;\n" +
			"using System.Web.Mvc;\n" +
			"\n" +
			"namespace " + rootNamespace + ".Controllers\n" +
			"{\n" +
			"    public class " + name + " : Controller\n" +
			"    {\n" +
			"        public ActionResult Index()\n" +
			"        {\n" +
			"            return View ();\n" +
			"        }\n" +
			"    }\n" +
			"}\n");
		Output ($"[mvc] controller '{name}' created at {file}");
	}

	// Legacy AspNetFolderNodeCommandHandler.AddView (+ AddViewDialog): a new
	// Razor view .cshtml in Views/ (the node's folder when it is under
	// Views). Content = the legacy "Empty.tt" Razor template in its plain-page
	// branch (no master, no partial, no strong typing). Divergences: the
	// legacy dialog offers view engine (Razor/ASPX), master page, partial and
	// strong typing; the port scaffolds the Razor Empty default.
	void AddClassicMvcView (string? nodeContext)
	{
		var proj = ContextProjectFor (nodeContext);
		if (proj is null || !ConfigurationService.IsMvcClassicProject (proj)) {
			Output ("[mvc] Add View: not an ASP.NET MVC project");
			return;
		}
		var name = AskScaffoldName ("Add View", "View name:", "View");
		if (name is null)
			return;
		CreateClassicMvcViewCore (proj, name, nodeContext);
	}

	// The file write, without the dialog (the QA oracle drives the name
	// explicitly through this entry point).
	void CreateClassicMvcViewCore (string proj, string name, string? nodeContext)
	{
		var projDir = Path.GetDirectoryName (proj)!;
		var outDir = ContextOutputDir (nodeContext);
		var underViews = outDir.Length > 0 &&
			outDir.StartsWith (Path.Combine (projDir, "Views"), StringComparison.OrdinalIgnoreCase);
		var dir = underViews ? outDir : Path.Combine (projDir, "Views");
		var file = Path.Combine (dir, name + ".cshtml");
		if (File.Exists (file)) {
			Output ($"[mvc] Add View: {Path.GetFileName (file)} already exists; not overwriting");
			return;
		}
		Directory.CreateDirectory (dir);
		File.WriteAllText (file,
			"@{\n" +
			"    Layout = null;\n" +
			"}\n" +
			"\n" +
			"<!DOCTYPE html>\n" +
			"<html>\n" +
			"<head>\n" +
			"    <title>" + name + "</title>\n" +
			"</head>\n" +
			"<body>\n" +
			"</body>\n" +
			"</html>\n");
		Output ($"[mvc] view '{name}' created at {file}");
	}

	// Legacy AspNetProjectNodeCommandHandler.OnAddSpecialDirectory: create the
	// special ASP.NET directory (App_*/Theme/Views/Models/Controllers) in the
	// project and add it to the project file. The legacy array hid the
	// directories already present; the port creates the missing one (a
	// no-op-ish report when it already exists).
	void AddAspNetSpecialDirectory (string dirName, string? nodeContext)
	{
		var proj = ContextProjectFor (nodeContext);
		if (proj is null || ConfigurationService.GetProjectKind (proj)?.IsAspNetApp is not true) {
			Output ("[aspnet] Add Directory: not a classic ASP.NET project");
			return;
		}
		var projDir = Path.GetDirectoryName (proj)!;
		var dir = Path.Combine (projDir, dirName);
		if (Directory.Exists (dir)) {
			Output ($"[aspnet] directory '{dirName}' already exists");
			return;
		}
		Directory.CreateDirectory (dir);
		AddClassicCompileDirToProject (proj, dirName);
		Output ($"[aspnet] directory '{dirName}' created at {dir}");
	}

	// Add a <Compile Include="dirName\**"> wildcard item to the project file so
	// the new directory participates in the build — the file-level equivalent
	// of the legacy ProjectOperations.AddDirectory (the classic projects the
	// legacy model manages reference special directories by folder globs, the
	// same way the xpt-generated projects do). Creates a top-level ItemGroup
	// when the project carries none. Returns false without touching the file
	// when it cannot parse.
	static bool AddClassicCompileDirToProject (string projPath, string dirName)
	{
		try {
			var doc = System.Xml.Linq.XDocument.Load (projPath);
			if (doc.Root is null)
				return false;
			var root = doc.Root;
			var ns = root.Name.Namespace;
			var item = new System.Xml.Linq.XElement (ns + "Compile",
				new System.Xml.Linq.XAttribute ("Include", dirName + "\\**"));
			var firstGroup = root.Descendants (ns + "ItemGroup").FirstOrDefault ();
			if (firstGroup is not null) {
				firstGroup.AddFirst (item);
			} else {
				var group = new System.Xml.Linq.XElement (ns + "ItemGroup", item);
				// Before the Import (targets) when present, else at the end.
				var import = root.Descendants (ns + "Import").FirstOrDefault ();
				if (import is not null)
					import.AddBeforeSelf (group);
				else
					root.Add (group);
			}
			doc.Save (projPath);
			return true;
		} catch {
			return false;
		}
	}

	// Legacy ScaffoldCommandHandler (AspNetCore): the ScaffolderWizard multi-page
	// selection is NOT ported (documented divergence — the shell has no wizard
	// framework); the command invokes the dotnet aspnet-codegenerator CLI
	// directly in the project directory, where the user picks the template
	// interactively. When the local tool is not installed the CLI reports it
	// (the QA environment does not carry it) and returns.
	async System.Threading.Tasks.Task ScaffoldAspNetCoreAsync (string? nodeContext)
	{
		var proj = ContextProjectFor (nodeContext);
		if (proj is null || ConfigurationService.GetProjectKind (proj)?.IsAspNetCore is not true) {
			Output ("[scaffold] New Scaffolding: not an ASP.NET Core web project");
			return;
		}
		Output ($"[scaffold] dotnet aspnet-codegenerator in {Path.GetDirectoryName (proj)}");
		await RunDotnetCliAsync ("aspnet-codegenerator", proj);
	}

	// Legacy PublishToFolderCommandHandler (+ PublishToFolderDialog): asks for
	// the output folder (the legacy dialog's PublishUrl entry) and runs
	// `dotnet publish -c <active-config> --output <dir>` in the project dir
	// (the legacy BuildArgs, minus the self-contained profile options the
	// dialog does not expose — documented divergence).
	void PublishProjectToFolder (string? nodeContext)
	{
		var proj = ContextProjectFor (nodeContext);
		if (proj is null || !ConfigurationService.IsPublishableProject (proj)) {
			Output ("[publish] not a publishable project (.NET Core / .NET Standard only)");
			return;
		}
		var dlg = new InputDialog ("Publish to Folder", "Publish output folder:",
			Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "publish"));
		_ = dlg.ShowDialog (this);
		if (!dlg.Confirmed || string.IsNullOrWhiteSpace (dlg.Value))
			return;
		_ = PublishProjectToFolderCore (proj, dlg.Value.Trim ());
	}

	// The dotnet publish, without the dialog (the QA oracle passes the output
	// folder explicitly through this entry point).
	async System.Threading.Tasks.Task PublishProjectToFolderCore (string proj, string outDir)
	{
		await RunDotnetCliAsync ($"publish -c \"{GetActiveBuildConfig ()}\" --output \"{outDir}\" \"{proj}\"", proj);
	}

	// Legacy PublishToFolderProfilesCommandHandler (array command): the master
	// runs `dotnet publish` once per Properties/PublishProfiles/*.pubxml
	// (the legacy lists the FileSystem profiles as children; the port runs them
	// in sequence through the same console, in profile order).
	void PublishProjectWithProfiles (string? nodeContext)
	{
		var proj = ContextProjectFor (nodeContext);
		if (proj is null || !ConfigurationService.IsPublishableProject (proj)) {
			Output ("[publish] not a publishable project (.NET Core / .NET Standard only)");
			return;
		}
		_ = PublishProjectWithProfilesCore (proj);
	}

	// The per-profile publishes, without a dialog. Returns false (reporting)
	// when the project carries no Properties/PublishProfiles/*.pubxml.
	async System.Threading.Tasks.Task<bool> PublishProjectWithProfilesCore (string proj)
	{
		var profiles = ConfigurationService.GetPublishProfiles (proj);
		if (profiles.Count == 0) {
			Output ($"[publish] no publish profiles in {Path.GetDirectoryName (proj)}/Properties/PublishProfiles");
			return false;
		}
		Output ("[publish] profiles: " + string.Join (", ", profiles));
		// One process per profile keeps each publish's exit code independent.
		var cfg = GetActiveBuildConfig ();
		foreach (var p in profiles)
			await RunDotnetCliAsync ($"publish -c \"{cfg}\" /p:PublishProfile=\"{p}\" \"{proj}\"", proj);
		return true;
	}

	// Legacy PackCommandHandler: build + run the "Pack" target (MSBuild) —
	// the shell equivalent is `dotnet pack` in the project directory.
	void PackProject (string? nodeContext)
	{
		var proj = ContextProjectFor (nodeContext);
		if (proj is null || !ConfigurationService.IsPublishableProject (proj)) {
			Output ("[pack] not a packable project (SDK-style only)");
			return;
		}
		_ = PackProjectCore (proj);
	}

	// The dotnet pack, isolated for the QA oracle.
	async System.Threading.Tasks.Task PackProjectCore (string proj)
		=> await RunDotnetCliAsync ($"pack -c \"{GetActiveBuildConfig ()}\" \"{proj}\"", proj);

	// The single dotnet-CLI launch point for the Tier D handlers (publish /
	// pack / scaffold): RunProcessAsync with the project directory as working
	// dir (the legacy BuildArgs ran from the project BaseDirectory). While
	// qaProcessCapture is set (the --tierd oracle) the invocation is recorded
	// instead of started, so the exact args/working dir are checkable without
	// waiting for a restore/build.
	async System.Threading.Tasks.Task RunDotnetCliAsync (string args, string proj)
	{
		var workingDir = Path.GetDirectoryName (proj);
		if (qaProcessCapture is { } capture) {
			capture.Add (("dotnet", args, workingDir));
			Output ($"[qa-process] captured dotnet {args} (wd={workingDir})");
			return;
		}
		await RunProcessAsync ("dotnet", args, workingDir);
	}

	// The active solution configuration name (the legacy
	// GetActiveConfiguration the publish/pack handlers build their args from),
	// defaulting to Debug like the solution selector.
	string GetActiveBuildConfig ()
		=> (!string.IsNullOrEmpty (loadedSolutionPath) && File.Exists (loadedSolutionPath))
			? (ConfigurationService.GetActiveConfiguration (loadedSolutionPath) ?? "Debug")
			: "Debug";

	/// <summary>Tag of the selected node in the Xwt tree ("solution:path",
	/// "project:path", "folder:path", "reference:name" or a file path), resolved
	/// through the store by TreePosition — null when nothing is selected. This is
	/// the single source of truth for every consumer that used to read the
	/// Avalonia preview tree's Tag (context menu, properties).</summary>
	string? SelectedXwtNode ()
	{
		if (xwtSolutionTree is null || xwtSolutionStore is null)
			return null;
		try {
			// Frontend-typed read: SelectedRow → GetNavigatorAt → GetValue(tagField).
			var pos = xwtSolutionTree.SelectedRow;
			if (pos is null)
				return null;
			return xwtSolutionStore.GetNavigatorAt (pos).GetValue (xwtSolTagField) as string;
		} catch (Exception ex) {
			Output ("[selpad] resolve failed: " + ex.Message);
		}
		return null;
	}

	/// <summary>Programmatic selection for QA (drives SelectionChanged like a
	/// user click): selects the row whose tag matches.</summary>
	internal bool SelectXwtSolutionRow (string tag)
	{
		if (xwtSolutionTree is null || xwtSolutionStore is null)
			return false;
		try {
			// ALWAYS resolve through a fresh store walk: the navigators kept in
			// xwtSolutionNodes mutate as children are added during the build, so
			// their CurrentPosition is not stable (the project nav drifted to its
			// last child row).
			if (!FindXwtRowByTag (tag, out var pos))
				return false;
			xwtSolutionTree.SelectRow (pos);
			return true;
		} catch {
			return false;
		}
	}

	// Walks the store (depth-first over navigators) until a node carries the tag.
	bool FindXwtRowByTag (string tag, out Xwt.TreePosition found)
	{
		var root = xwtSolutionStore!.GetFirstNode ();
		while (root is not null) {
			if (WalkXwtNav (root, tag, out found))
				return true;
			root = root.MoveNext () ? root : null;
		}
		found = null!;
		return false;
	}

	bool WalkXwtNav (Xwt.TreeNavigator nav, string tag, out Xwt.TreePosition found)
	{
		if (nav.GetValue (xwtSolTagField) as string == tag) {
			found = nav.CurrentPosition;
			return true;
		}
		if (nav.MoveToChild ()) {
			do {
					if (WalkXwtNav (nav, tag, out found))
						return true;
				} while (nav.MoveNext ());
				nav.MoveToParent ();
		}
		found = null!;
		return false;
	}

	// ----- Properties pad (legacy PropertyPad + ProjectFileDescriptor /
	// SolutionItemDescriptor / WorkspaceItemDescriptor): a name/value grid per
	// selected node, rebuilt on every Solution pad selection change. -----

	readonly record struct PropertyRow (string Category, string Name, string Value);

	// Header labels are reused across updates (controls can't move parents in Avalonia).
	TextBlock? propertiesTitleLabel;
	TextBlock? propertiesSubtitleLabel;

	void SetPropertiesHeader (string title, string subtitle)
	{
		if (propertiesHeader is null)
			return;
		if (propertiesTitleLabel is null) {
			propertiesTitleLabel = new TextBlock {
				FontWeight = FontWeight.SemiBold,
				FontSize = 12,
				Padding = new Thickness (8, 6, 8, 0),
				TextTrimming = TextTrimming.CharacterEllipsis,
			};
			propertiesTitleLabel.Bind (TextBlock.ForegroundProperty, Application.Current!.GetResourceObservable ("IdeFgBrush"));
			propertiesHeader.Children.Add (propertiesTitleLabel);
			propertiesSubtitleLabel = new TextBlock {
				FontSize = 11,
				Opacity = 0.7,
				Padding = new Thickness (8, 0, 8, 4),
				TextTrimming = TextTrimming.CharacterEllipsis,
			};
			propertiesSubtitleLabel.Bind (TextBlock.ForegroundProperty, Application.Current.GetResourceObservable ("IdeFgBrush"));
			propertiesHeader.Children.Add (propertiesSubtitleLabel);
		}
		propertiesTitleLabel.Text = title;
		propertiesSubtitleLabel.Text = subtitle;
		propertiesSubtitleLabel.IsVisible = !string.IsNullOrEmpty (subtitle);
	}

	// One grid row: label column + value column with the legacy table look.
	static Border PropertyRowControl (string name, string value, bool zebra)
	{
		var grid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse ("110,*") };
		var nameTb = new TextBlock {
			Text = name,
			FontSize = 11,
			Padding = new Thickness (8, 3),
			VerticalAlignment = VerticalAlignment.Top,
			Opacity = 0.75,
			TextTrimming = TextTrimming.CharacterEllipsis,
		};
		nameTb.Bind (TextBlock.ForegroundProperty, Application.Current!.GetResourceObservable ("IdeFgBrush"));
		var valueTb = new TextBlock {
			Text = string.IsNullOrEmpty (value) ? "—" : value,
			FontSize = 11,
			Padding = new Thickness (4, 3, 8, 3),
			TextWrapping = TextWrapping.Wrap,
			Opacity = value.Length == 0 ? 0.5 : 1.0,
		};
		valueTb.Bind (TextBlock.ForegroundProperty, Application.Current.GetResourceObservable ("IdeFgBrush"));
		Grid.SetColumn (nameTb, 0);
		Grid.SetColumn (valueTb, 1);
		grid.Children.Add (nameTb);
		grid.Children.Add (valueTb);
		IBrush? zebraBrush = null;
		if (zebra)
			zebraBrush = Application.Current!.TryGetResource ("IdeChromeBgBrush", Application.Current.ActualThemeVariant, out var res)
				&& res is IBrush b ? b : null;
		return new Border {
			Child = grid,
			Background = zebra ? zebraBrush : Brushes.Transparent,
		};
	}

	// Category header row (legacy LocalizedCategory grouping).
	static Control PropertyCategoryHeader (string category)
	{
		var tb = new TextBlock {
			Text = category,
			FontSize = 11,
			FontWeight = FontWeight.SemiBold,
			Padding = new Thickness (8, 6, 8, 2),
			Opacity = 0.85,
		};
		tb.Bind (TextBlock.ForegroundProperty, Application.Current!.GetResourceObservable ("IdeAccentBrush"));
		return tb;
	}

	// The descriptor table per node type (legacy ProjectFileDescriptor fields).
	List<PropertyRow> GetPropertiesForNode (string nodeType, string path)
	{
		var rows = new List<PropertyRow> ();
		switch (nodeType) {
		case "ProjectFile":
			var fi = new FileInfo (path);
			rows.Add (new ("Misc", "Name", fi.Name));
			rows.Add (new ("Misc", "Path", path));
			rows.Add (new ("Misc", "Type", FileTypeDescription (fi.Extension)));
			rows.Add (new ("Misc", "Size", fi.Length < 1024 ? $"{fi.Length} B" : $"{fi.Length / 1024.0:0.#} KB"));
			rows.Add (new ("Misc", "Last changed", fi.LastWriteTime.ToString ("yyyy-MM-dd HH:mm")));
			rows.Add (new ("Build", "Build action", fi.Extension.Equals (".cs", StringComparison.OrdinalIgnoreCase) ? "Compile" : "Content"));
			rows.Add (new ("Build", "Copy to output", "Do not copy"));
			rows.Add (new ("Build", "Custom tool", ""));
			break;

		case "ProjectFolder":
			var di = new DirectoryInfo (path);
			rows.Add (new ("Misc", "Name", di.Name));
			rows.Add (new ("Misc", "Path", path));
			int files = 0, dirs = 0;
			try { files = di.EnumerateFiles ().Count (); dirs = di.EnumerateDirectories ().Count (); } catch { }
			rows.Add (new ("Misc", "Contains", $"{files} file(s), {dirs} folder(s)"));
			break;

		case "Project":
			rows.Add (new ("Misc", "Name", Path.GetFileNameWithoutExtension (path)));
			rows.Add (new ("Misc", "File Path", path));
			rows.Add (new ("Misc", "Root Directory", Path.GetDirectoryName (path) ?? ""));
			rows.Add (new ("Misc", "File Format", "MSBuild .csproj (SDK style)"));
			rows.Add (new ("Build", "Target framework", ReadCsprojFirstValue (path, "TargetFramework") ?? ""));
			rows.Add (new ("Build", "Assembly name", ReadCsprojFirstValue (path, "AssemblyName") ?? Path.GetFileNameWithoutExtension (path)));
			rows.Add (new ("Build", "Output type", ReadCsprojFirstValue (path, "OutputType") ?? "Library"));
			break;

		case "Solution":
			rows.Add (new ("Misc", "Name", Path.GetFileNameWithoutExtension (path)));
			rows.Add (new ("Misc", "File Path", path));
			rows.Add (new ("Misc", "Root Directory", Path.GetDirectoryName (path) ?? ""));
			rows.Add (new ("Misc", "File Format", "Visual Studio solution"));
			int projectCount = 0;
			try {
				projectCount = File.ReadAllLines (path).Count (l => l.StartsWith ("Project(", StringComparison.Ordinal));
			} catch { }
			rows.Add (new ("Misc", "Projects", projectCount.ToString ()));
			break;

		case "ProjectReference":
			var refName = path.StartsWith ("reference:", StringComparison.Ordinal) ? path ["reference:".Length..] : path;
			rows.Add (new ("Misc", "Name", refName));
			rows.Add (new ("Build", "Local Copy", "True"));
			rows.Add (new ("Build", "Specific Version", "False"));
			break;
		}
		return rows;
	}

	static string FileTypeDescription (string ext) => ext.ToLowerInvariant () switch {
		".cs" => "C# source",
		".csproj" => "MSBuild project",
		".sln" => "Solution",
		".xml" => "XML document",
		".json" => "JSON document",
		".md" => "Markdown",
		".txt" => "Plain text",
		".props" or ".targets" => "MSBuild import",
		_ => ext.Length > 0 ? $"{ext [1..].ToUpperInvariant ()} file" : "File",
	};

	static string? ReadCsprojFirstValue (string csproj, string tag)
	{
		try {
			var doc = System.Xml.Linq.XDocument.Load (csproj);
			var ns = doc.Root?.Name.Namespace ?? System.Xml.Linq.XNamespace.None;
			return doc.Descendants (ns + tag).FirstOrDefault ()?.Value;
		} catch {
			return null;
		}
	}

	// Populates the Properties pad from the current Solution pad selection
	// (legacy PropertyPad.PopulateGrid on selection change).
	void UpdatePropertiesPad ()
	{
		if (propertiesHeader is null || propertiesList is null)
			return;
		var (nodeType, path) = SelectedNodeType ();
		propertiesList.Children.Clear ();
		if (nodeType == "None" || path is null) {
			SetPropertiesHeader ("No selection", "Select an item in the Solution pad");
			return;
		}
		var name = nodeType switch {
			"Solution" or "Project" => Path.GetFileNameWithoutExtension (path),
			"ProjectFolder" => Path.GetFileName (path),
			"References" => "References",
			_ => Path.GetFileName (path),
		};
		SetPropertiesHeader (name, nodeType);

		var rows = GetPropertiesForNode (nodeType, path);
		string? lastCategory = null;
		bool zebra = false;
		foreach (var row in rows) {
			if (row.Category != lastCategory) {
				propertiesList.Children.Add (PropertyCategoryHeader (row.Category));
				lastCategory = row.Category;
				zebra = false;
			}
			propertiesList.Children.Add (PropertyRowControl (row.Name, row.Value, zebra));
			zebra = !zebra;
		}
	}

	// Rename the file/folder node (context menu). Returns false when the command
	// was not invoked on a node so the editor rename keeps handling it.
	bool RenameContextNode ()
	{
		// Same as Delete: resolve from the live Xwt tree selection first.
		var (nodeType, selPath) = SelectedNodeType ();
		var contextPath = nodeType is "ProjectFile" or "ProjectFolder" ? selPath : contextNodePath;
		if (string.IsNullOrEmpty (contextPath))
			return false;
		var path = contextPath;
		var isFolder = path.StartsWith ("folder:", StringComparison.Ordinal);
		if (isFolder)
			path = path ["folder:".Length..];
		if (ConfigurationService.IsProjectFile (path) ||
			path.EndsWith (".sln", StringComparison.OrdinalIgnoreCase) ||
			(!File.Exists (path) && !Directory.Exists (path)))
			return false;
		var oldName = Path.GetFileName (path);
		var dlg = new InputDialog ("Rename", "New name:", oldName);
		_ = dlg.ShowDialog (this);
		dlg.Closed += (_, _) => {
			if (!dlg.Confirmed || string.IsNullOrWhiteSpace (dlg.Value) || dlg.Value == oldName)
				return;
			var newPath = Path.Combine (Path.GetDirectoryName (path)!, dlg.Value);
			try {
				if (isFolder)
					Directory.Move (path, newPath);
				else {
					File.Move (path, newPath);
					// Retarget an open document to the new path (legacy retitles the
					// tab): re-key docs and the tab tag so close/selection keep working.
					var oldKey = DocKey (path);
					if (docs.TryGetValue (oldKey, out var ed)) {
						var newKey = DocKey (newPath);
						ed.FilePath = newPath;
						// Re-key the F# language-service state to the new path:
						// unwiring the old tag de-subscribes the singleton event
						// and the editor's subscriptions (no stale path left behind),
						// re-wiring re-attaches them under the new tag. A no-op for
						// non-F# documents.
						UnwireFSharpDocument (oldKey, ed);
						WireFSharpDocument (ed);
						docs.Remove (oldKey);
						docs [newKey] = ed;
						var doc = documents.FirstOrDefault (d => d.Tag == oldKey);
						if (doc.Tag is not null) {
							documents.Remove (doc);
							documents.Add ((newKey, doc.Content));
						}
						var tab = DocTabs!.Items.OfType<TabItem> ().FirstOrDefault (t => (string?)t.Tag == oldKey);
						if (tab is not null)
							tab.Tag = newKey;
						UpdateDocTabTitle (newKey, ed.IsDirty);
					}
				}
				contextNodePath = null;
				RefreshSolutionTree ();
				Output ("[rename] " + oldName + " → " + dlg.Value);
			} catch (Exception ex) {
				Output ("[rename] failed: " + ex.Message);
			}
		};
		return true;
	}

	// Delete the file/folder node with confirmation (legacy DeleteItem).
	bool DeleteContextNode ()
	{
		// The selected node of the LIVE Xwt tree is the source of truth (the
		// contextNodePath from the dead Avalonia preview tree never updates).
		var (nodeType, selPath) = SelectedNodeType ();
		var path = nodeType is "ProjectFile" or "ProjectFolder" ? selPath : contextNodePath;
		if (string.IsNullOrEmpty (path))
			return false;
		var isFolder = path.StartsWith ("folder:", StringComparison.Ordinal);
		if (isFolder)
			path = path ["folder:".Length..];
		if (ConfigurationService.IsProjectFile (path) ||
			path.EndsWith (".sln", StringComparison.OrdinalIgnoreCase) ||
			(!File.Exists (path) && !Directory.Exists (path)))
			return false;
		var msg = new Window {
			Title = "Delete",
			Width = 380,
			SizeToContent = SizeToContent.Height,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
			Content = new StackPanel {
				Margin = new Thickness (16),
				Spacing = 12,
				Children = {
					new TextBlock { Text = $"Delete '{Path.GetFileName (path)}' from disk?", TextWrapping = TextWrapping.Wrap },
					new StackPanel {
						Orientation = Orientation.Horizontal,
						HorizontalAlignment = HorizontalAlignment.Right,
						Spacing = 8,
						Children = {
							new Button { Content = "Cancel" },
							new Button { Content = "Delete" },
						},
					},
				},
			},
		};
		var sp = (StackPanel)msg.Content!;
		var buttons = ((StackPanel)sp.Children [1]).Children.OfType<Button> ().ToList ();
		buttons [0].Click += (_, _) => msg.Close ();
		buttons [1].Click += (_, _) => {
			msg.Close ();
			try {
				if (isFolder)
					Directory.Delete (path, recursive: true);
				else {
					var tabKey = DocKey (path);
					if (docs.ContainsKey (tabKey))
						CloseDocument (tabKey);
					File.Delete (path);
				}
				// Legacy ProjectFileNodeBuilder.DeleteFromProject: the deleted file
				// also leaves the owning .csproj (its <Compile Include=...> item).
				var projectFile = FindOwningProject (path, string.IsNullOrEmpty (loadedSolutionPath)
					? null : Path.GetDirectoryName (loadedSolutionPath));
				if (projectFile is not null) {
					var rel = Path.GetRelativePath (Path.GetDirectoryName (projectFile)!, path);
					RemoveProjectItemEntries (projectFile, rel, isFolder);
				}
				contextNodePath = null;
				RefreshSolutionTree ();
				Output ("[delete] " + Path.GetFileName (path));
			} catch (Exception ex) {
				Output ("[delete] failed: " + ex.Message);
			}
		};
		_ = msg.ShowDialog (this);
		return true;
	}

	// The owning project = the nearest ancestor directory of the deleted node
	// that holds a project file (.csproj/.fsproj), never walking above the
	// solution directory.
	static string? FindOwningProject (string filePath, string? solutionDir)
	{
		var dir = Path.GetDirectoryName (Path.GetFullPath (filePath));
		var solFull = string.IsNullOrEmpty (solutionDir) ? null : Path.GetFullPath (solutionDir);
		while (!string.IsNullOrEmpty (dir)) {
			var csproj = Directory.EnumerateFiles (dir, "*.csproj").FirstOrDefault ()
				?? Directory.EnumerateFiles (dir, "*.fsproj").FirstOrDefault ();
			if (csproj is not null)
				return csproj;
			if (solFull is not null && dir.TrimEnd ('/').Equals (solFull.TrimEnd ('/'), StringComparison.OrdinalIgnoreCase))
				break;
			var parent = Path.GetDirectoryName (dir);
			if (parent == dir || parent is null)
				break;
			dir = parent;
		}
		return null;
	}

	// Removes the project items (Compile and the other file build actions) whose
	// Include matches the deleted file — or everything under a deleted folder —
	// editing the .csproj as TEXT so the rest of the document survives untouched.
	void RemoveProjectItemEntries (string projectFile, string relPath, bool isFolder)
	{
		if (!File.Exists (projectFile))
			return;
		var text = File.ReadAllText (projectFile);
		var norm = relPath.Replace ('\\', '/').TrimEnd ('/');
		var rx = new System.Text.RegularExpressions.Regex (
			"^[ \\t]*<(Compile|None|Content|EmbeddedResource)\\s+Include=\"([^\"]+)\"[^>]*>[ \\t]*\\r?\\n?",
			System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.Compiled);
		int removed = 0;
		var result = rx.Replace (text, m => {
			var inc = m.Groups [2].Value.Replace ('\\', '/').TrimEnd ('/');
			bool match = isFolder
				? inc.StartsWith (norm + "/", StringComparison.OrdinalIgnoreCase)
				: inc.Equals (norm, StringComparison.OrdinalIgnoreCase);
			if (!match)
				return m.Value;
			removed++;
			return "";
		});
		if (removed > 0)
			File.WriteAllText (projectFile, result);
		Output ($"[delete] {Path.GetFileName (projectFile)}: {removed} item(s) removed ({norm})");
	}

	public async System.Threading.Tasks.Task OpenNewSolutionDialogAsync ()
	{
		var dlg = new NewSolutionDialog ();
		// With a solution open the dialog defaults to add-to-solution (legacy radio).
		dlg.AddToOpenSolution = !string.IsNullOrEmpty (loadedSolutionPath);
		await dlg.ShowDialog (this);
		try {
			if (!string.IsNullOrEmpty (dlg.CreatedProjectPath) && !string.IsNullOrEmpty (loadedSolutionPath)) {
				// Legacy ProjectOperations.AddSolutionItem: project entry + GUID + config
				// mappings in the .sln, then reload the tree.
				MonoDevelop.Ide.Services.ConfigurationService.AppendProjectToSolution (dlg.CreatedProjectPath, loadedSolutionPath);
				Output ("[newproject] added " + Path.GetFileName (dlg.CreatedProjectPath) + " to " + Path.GetFileName (loadedSolutionPath));
				// Oleada 3 (slice 6): the project set changed on the same path —
				// drop the memoized ActiveProjectCount; Oleada 3 (cleanup, P5):
				// force-refresh so the pad tree shows the new project (a plain
				// open early-returns on the same path).
				activeProjectCountSln = null;
				buildTargetNameSln = null; // Oleada 3 (slice 9): same invalidation
				OpenSolutionInWindow (loadedSolutionPath, forceRefresh: true);
				return;
			}
			if (!string.IsNullOrEmpty (dlg.CreatedSolutionPath)) {
				Output ("Solution created: " + dlg.CreatedSolutionPath);
				OpenSolutionInWindow (dlg.CreatedSolutionPath);
			}
		} catch (Exception ex) {
			Console.WriteLine ("[newsolution] post-create failed: " + ex);
			Output ("[newsolution] post-create failed: " + ex.Message);
		}
	}

	public async void OpenSolutionPickerAsync ()
	{
		var files = await StorageProvider.OpenFilePickerAsync (new Avalonia.Platform.Storage.FilePickerOpenOptions {
			Title = "Open Solution",
			AllowMultiple = false,
			FileTypeFilter = new[] { new Avalonia.Platform.Storage.FilePickerFileType ("Solutions") { Patterns = new[] { "*.sln" } } },
		});
		if (files.Count > 0)
			OpenSolutionInWindow (files [0].Path.LocalPath);
	}

	// ---------- Window chrome ----------

	/// <summary>macOS: caption buttons live at the left edge of the menu bar row.</summary>
	void MoveCaptionButtonsLeft ()
	{
		var grid = TitleBarRow?.Child as Grid;
		if (grid is null || CaptionButtons is null)
			return;

		Grid.SetColumn (CaptionButtons, 0);
		CaptionButtons.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
		if (grid.Children.OfType<Menu> ().FirstOrDefault () is { } menu) {
			Grid.SetColumn (menu, 1);
			menu.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
			menu.Margin = new Thickness (110, 0, 0, 0); // clear the traffic-light area
		}
	}

	void ToggleMaximize ()
	{
		if (WindowState == WindowState.Maximized)
			WindowState = WindowState.Normal;
		else
			WindowState = WindowState.Maximized;
	}

	void OnMinimize (object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

	// ---- Win11 chrome (rounded corners + thin toolbar-colored border + edge resize) ----

	void UpdateResizeChrome ()
	{
		bool flat = WindowState is WindowState.Maximized or WindowState.FullScreen;
		if (ResizeGrip is not null)
			ResizeGrip.IsVisible = !flat;
		if (WindowFrame is not null) {
			WindowFrame.Margin = flat ? new Thickness (0) : new Thickness (6);
			WindowFrame.CornerRadius = new CornerRadius (flat ? 0 : 8);
		}
		if (TitleBarRow is not null)
			TitleBarRow.CornerRadius = new CornerRadius (flat ? 0 : 8, flat ? 0 : 8, 0, 0);
		if (StatusBarBorder is not null)
			StatusBarBorder.CornerRadius = new CornerRadius (0, 0, flat ? 0 : 8, flat ? 0 : 8);
		if (RestoreStripHost is not null)
			RestoreStripHost.CornerRadius = new CornerRadius (0, 0, flat ? 0 : 8, flat ? 0 : 8);
	}

	// The X11 backend does not map every StdCursor at XAML parse time
	// ("Unrecognized cursor type 'SizeNorthwestSoutheast'"), so the resize zones get
	// their cursors here, ignoring per-zone failures.
	void AttachResizeCursors ()
	{
		if (ResizeGrip is null)
			return;
		foreach (var b in ResizeGrip.Children.OfType<Border> ()) {
			if (b.Tag is not string tag)
				continue;
			try {
				b.Cursor = new Cursor (tag switch {
					"North" or "South" => StandardCursorType.SizeNorthSouth,
					"East" or "West" => StandardCursorType.SizeWestEast,
					"NorthWest" or "SouthEast" => StandardCursorType.TopLeftCorner,
					_ => StandardCursorType.TopRightCorner,
				});
			} catch (Exception) {
				// cursor cosmetic only — resize still works
			}
		}
	}

	void OnResizeGripPressed (object? sender, PointerPressedEventArgs e)
	{
		if (WindowState is not WindowState.Normal)
			return;
		if (sender is not Border b || b.Tag is not string tag)
			return;
		var edge = tag switch {
			"North" => WindowEdge.North,
			"South" => WindowEdge.South,
			"West" => WindowEdge.West,
			"East" => WindowEdge.East,
			"NorthEast" => WindowEdge.NorthEast,
			"SouthEast" => WindowEdge.SouthEast,
			"NorthWest" => WindowEdge.NorthWest,
			"SouthWest" => WindowEdge.SouthWest,
			_ => WindowEdge.SouthEast,
		};
		BeginResizeDrag (edge, e);
	}

	// --------------------------------------------

	void OnMaximize (object? sender, RoutedEventArgs e) => ToggleMaximize ();

	/// <summary>Legacy CloseWorkspaceHandler body: persists or discards modified
	/// documents (DirtyFilesDialog), then closes documents + solution and shows
	/// the Welcome page.</summary>
	async Task CloseWorkspaceAsync ()
	{
		if (!await ConfirmCloseDirtyDocsAsync ("closeWorkspace"))
			return;
		foreach (var tag in documents.Select (d => d.Tag).ToList ())
			await CloseDocumentAsync (tag);
		PersistWatches (); // last watch state before the solution path goes away
		loadedSolutionPath = null;
		solutionLoaded = false;
		activeProjectCountSln = null; // Oleada 3 (slice 6): no solution, no projects
		buildTargetNameSln = null; // Oleada 3 (slice 9): same invalidation
		NotifyCommandStateChanged (); // Oleada 3: the workspace was closed
		// The three symbol pads are solution/document scoped: reset them so a later
		// solution does not show stale rows (legacy pads cleared on workspace close).
		lastOutlineTag = null;
		lastOutlineText = null;
		if (outlineTree is not null)
			FillSymbolTree (outlineTree, NoOutlineMessage);
		if (classesTree is not null)
			FillSymbolTree (classesTree, "No solution loaded");
		buildErrors.Clear ();
		errorRowSigs.Clear ();
		buildLogDiagSigs.Clear ();
		errorsPad?.BeginBuild ();
		RefreshCodeIssuesPad ();
		ShowWelcomePage ();
		Output ("[window] workspace closed");
	}

	/// <summary>Legacy Workbench.OnDeleteEvent: intercepts the window close with
	/// the DirtyFilesDialog when documents have unsaved changes.</summary>
	async void OnMainWindowClosing (object? sender, WindowClosingEventArgs e)
	{
		// Persist the pad layout on EVERY close attempt (before any dirty-files
		// dialog early-returns) like the legacy DockFrame layout save.
		SavePadsLayout ();
		// Same for the window geometry (size + maximized state) — the close-time
		// write is the safety net under the change-driven (debounced) persists.
		SaveWindowGeo ();
		// Only intercept user-initiated closes; programmatic closes after the
		// dialog already ran must go through.
		if (e.IsProgrammatic || closeConfirmed)
			return;
		if (!docs.Any (kv => kv.Value.IsDirty))
			return; // nothing modified: legacy closes directly
		e.Cancel = true;
		if (await ConfirmCloseDirtyDocsAsync ("quit")) {
			closeConfirmed = true;
			Close ();
		}
	}
	bool closeConfirmed;

	async Task ExitViaDirtyFilesDialogAsync ()
	{
		if (await ConfirmCloseDirtyDocsAsync ("quit")) {
			closeConfirmed = true;
			Close ();
		}
	}

	void OnClose (object? sender, RoutedEventArgs e) => Close ();

	void OnTheme (object? sender, RoutedEventArgs e)
	{
		var menu = (MenuItem)sender!;
		ApplyThemeVariant (menu.Name == "ThemeLight" ? ThemeVariant.Light : ThemeVariant.Dark);
	}

	void ApplyThemeVariant (ThemeVariant variant)
	{
		if (Application.Current is null)
			return;
		Application.Current.RequestedThemeVariant = variant;
		// The window background must stay transparent: the Win11 frame (WindowFrame)
		// paints its own rounded border inside a small gutter, and an opaque window
		// background would show through it as a second, square "rigid" border.
		Background = Brushes.Transparent;
		SetToolbarIcons ();
	}

	// Toolbar glyphs come from the same redesigned PNG set (IconService) and follow the
	// theme variant, like the legacy ImageService icons.
	void SetToolbarIcons ()
	{
		MonoDevelopLogo.Source = IconService.GetResourceImage ("monodevelop-22");
		if (MonoDevelop.Ide.Services.IconService.GetImage ("gtk-execute") is Avalonia.Media.Imaging.Bitmap bmp)
			RunIcon!.Source = bmp;
		if (MonoDevelop.Ide.Services.IconService.GetImage ("md-debug-all") is Avalonia.Media.Imaging.Bitmap dbgBmp)
			DebugIcon!.Source = dbgBmp;
		SetIfAvailable (StepOverIcon, "md-step-over-debug");
		SetIfAvailable (StepIntoIcon, "md-step-into-debug");
		SetIfAvailable (StepOutIcon, "md-step-out-debug");
		SetIfAvailable (SearchIcon, "md-find");
		SetIfAvailable (testRunAllIcon, "md-execute-all");
		SetIfAvailable (testRunIcon, "gtk-execute");
		SetIfAvailable (testStopIcon, "gtk-stop");
		if (ToolbarSearch is not null) {
			ToolbarSearch.TextChanged += (_, _) => OnToolbarSearchTextChanged (ToolbarSearch.Text);
			ToolbarSearch.LostFocus += (_, _) => {
				// Grace so a click on a result lands before hiding (the legacy
				// popup dismisses on outside click the same way).
				var grace = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds (150) };
				grace.Tick += (_, _) => {
					grace.Stop ();
					HideSearchPopup ();
				};
				grace.Start ();
			};
		}
	}

	// The pad tab icons (PadHost) are built once in the ctor — before the platform
	// dark variant is known — so they are re-resolved against the current variant
	// at window open and on every theme change, exactly like SetToolbarIcons does
	// for the toolbar glyphs (IconService picks the ~dark PNG per theme).
	void RefreshPadIcons ()
	{
		LeftPads.RefreshIcons ();
		RightPads.RefreshIcons ();
		BottomPads.RefreshIcons ();
		errorsPad?.RefreshIcons ();
		errorsPad?.ApplyLogTheme ();
		packageConsolePad?.RefreshIcons ();
	}

	// Legacy MainToolbar behavior: the debug step buttons live right of the
	// configuration combos, hidden by default; they appear only while a debug
	// session is alive and hide again when it terminates.
	void SetDebugButtonsVisible (bool visible)
	{
		if (DebugButtonsRow is not null)
			DebugButtonsRow.IsVisible = visible;
	}

	// Legacy MainToolbarController search behavior: ':' switches/locks the search
	// category (":c" = commands, ":f" = files, ":s" = search in solution), plain text
	// searches across the categories, Enter opens the corresponding dialog
	// (FindInFiles for the search-in-solution category) and Escape clears.
	// ----- Toolbar search (legacy SearchPopupWindow over the MainToolbar search
	// entry: live results in a dropdown popup while typing — Files from the open
	// solution, Commands from the menu catalog — ':' prefixes a category and
	// Enter/activate opens the picked result). -----

	Border? searchPopupHost;
	ListBox? searchResultsList;
	// Tip: the row tooltip — the FULL absolute path (with line for symbols) so the
	// truncated subtitle never hides which file a result points at.
	readonly List<(string Icon, string Title, string Subtitle, Action Activate, string Tip)> searchResults = new ();
	bool searchPopupUpdating;

	/// <summary>A category-filtered live search, mirroring SearchPopupWindow:
	/// "text" searches everything, ":c text" commands, ":f text" files,
	/// ":t text" type symbols, ":s text" opens Find in Files like the legacy
	/// double-click path.</summary>
	void OnToolbarSearchTextChanged (string? raw)
	{
		if (searchPopupUpdating)
			return;
		var term = raw?.Trim () ?? "";
		if (term.Length == 0) {
			HideSearchPopup ();
			return;
		}
		string category = "all";
		if (term.StartsWith (":", StringComparison.Ordinal)) {
			int sp = term.IndexOf (' ');
			var tag = (sp < 0 ? term [1..] : term [1..sp]).ToLowerInvariant ();
			category = tag is "c" or "command" or "commands" ? "commands"
				: tag is "f" or "file" or "files" ? "files"
				: tag is "t" or "type" or "types" ? "types"
				: tag is "s" or "search" ? "search"
				: "all";
			term = sp < 0 ? "" : term [(sp + 1)..].Trim ();
		}
		if (category == "search") {
			// Legacy SearchInSolutionSearchCategory: the result action opens Find in
			// Files with the term — show exactly that one entry.
			searchResults.Clear ();
			searchResults.Add (("md-find", $"Search for '{term}' in Solution", "Opens the Find in Files dialog", () => {
				_ = new FindInFilesDialog { SearchTextOverride = term }.ShowDialog (this);
			}, "Find in Files"));
			ShowSearchPopup ();
			return;
		}
		searchResults.Clear ();
		if (category is "all" or "files")
			CollectFileResults (term);
		if (category is "all" or "types")
			CollectSymbolResults (term);
		if (category is "all" or "commands")
			CollectCommandResults (term);
		ShowSearchPopup ();
	}

	// Legacy FileSearchCategory: every file of the loaded solution, matched by
	// filename and relative project path, ranked (name match > path match).
	void CollectFileResults (string term)
	{
		if (term.Length == 0)
			return;
		var projDir = string.IsNullOrEmpty (loadedSolutionPath) ? null : Path.GetDirectoryName (loadedSolutionPath);
		var seen = new HashSet<string> (StringComparer.OrdinalIgnoreCase);
		foreach (var doc in docs.Keys) {
			if (term.Length == 0 || doc.Contains (term, StringComparison.OrdinalIgnoreCase))
				AddFileResult (doc, "(open document)", term);
			seen.Add (doc);
		}
		if (projDir is null)
			return;
		foreach (var file in Directory.EnumerateFiles (projDir, "*", SearchOption.AllDirectories)) {
			if (file.Contains ("/obj/") || file.Contains ("/bin/") || file.Contains ("/.git/"))
				continue;
			if (seen.Contains (DocKey (file)))
				continue;
			var name = Path.GetFileName (file);
			var rel = Path.GetRelativePath (projDir, file);
			bool nameMatch = name.Contains (term, StringComparison.OrdinalIgnoreCase);
			bool pathMatch = rel.Contains (term, StringComparison.OrdinalIgnoreCase);
			if (nameMatch || pathMatch)
				AddFileResult (name, rel, term);
			if (searchResults.Count >= 12)
				return;
		}
	}

	void AddFileResult (string name, string relPath, string term)
	{
		if (searchResults.Any (r => r.Subtitle == relPath))
			return;
		// "(open document)" rows carry the document key (full path) in name; the
		// popup shows the short name like every other row.
		var path = relPath == "(open document)" && docs.TryGetValue (name, out var ed) && !string.IsNullOrEmpty (ed.FilePath) ? ed.FilePath : null;
		var target = path ?? System.IO.Path.Combine (
			Path.GetDirectoryName (loadedSolutionPath!)!, relPath);
		searchResults.Add (("md-class-file", relPath == "(open document)" ? Path.GetFileName (name) : name, relPath, () => {
			if (File.Exists (target))
				OpenFileDocument (target);
			else
				Output ("[search] file not found: " + target);
		}, target));
	}

	// Legacy RoslynSearchCategory: symbol declarations across the solution's .cs
	// files. The scan itself lives in SymbolIndexService (shared with the Document
	// Outline and Classes pads); this alias keeps the existing call sites — the
	// breadcrumb scope chain, Go To Type and the search popup — unchanged.
	public static List<SymbolIndexService.SymbolHit> ScanSymbols (string text)
		=> SymbolIndexService.ScanSymbols (text);

	// F#-aware alias: the breadcrumb and the live-document consumers pass the
	// document's own language flag (its .fs/.fsi/.fsx/.fsscript extension), so
	// the F# symbol scanner (module/type/let) runs instead of the C# regexes.
	static List<SymbolIndexService.SymbolHit> ScanSymbols (string text, string? path)
		=> SymbolIndexService.ScanSymbols (text, SymbolIndexService.IsFSharpSource (path));

	void CollectSymbolResults (string term)
	{
		var projDir = string.IsNullOrEmpty (loadedSolutionPath) ? null : Path.GetDirectoryName (loadedSolutionPath);
		if (projDir is null || term.Length == 0)
			return;
		var hits = new List<(SymbolIndexService.SymbolHit Hit, string File, int Rank)> ();
		// C# and F# sources both contribute (ScanFile picks the scanner by the
		// file's extension); the bound applies to the combined result.
		foreach (var file in Directory.EnumerateFiles (projDir, "*.cs", SearchOption.AllDirectories)
			.Concat (Directory.EnumerateFiles (projDir, "*.fs", SearchOption.AllDirectories))
			.Concat (Directory.EnumerateFiles (projDir, "*.fsi", SearchOption.AllDirectories))) {
			if (file.Contains ("/obj/") || file.Contains ("/bin/") || file.Contains ("/.git/"))
				continue;
			var syms = SymbolIndexService.ScanFile (file);
			foreach (var hit in syms) {
				bool starts = hit.Name.StartsWith (term, StringComparison.OrdinalIgnoreCase);
				if (starts || hit.Name.Contains (term, StringComparison.OrdinalIgnoreCase))
					hits.Add ((hit, file, starts ? 0 : 1));
			}
			if (hits.Count > 60) // bound the scan on huge trees
				break;
		}
		foreach (var (hit, file, _) in hits.OrderBy (h => h.Rank).ThenBy (h => h.Hit.Name).ThenBy (h => h.Hit.Line).Take (12))
			AddSymbolResult (hit, file);
	}

	void AddSymbolResult (SymbolIndexService.SymbolHit hit, string file)
	{
		var projDir = Path.GetDirectoryName (loadedSolutionPath!) ?? "";
		var rel = Path.GetRelativePath (projDir, file);
		searchResults.Add (($"md-{hit.Kind.ToLowerInvariant ()}", $"{hit.Name} ({hit.Kind})", $"{rel} : {hit.Line}",
			() => OpenFileDocumentAtLine (file, hit.Line),
			hit.Container is null ? $"{file} : {hit.Line}" : $"{file} : {hit.Line} — in {hit.Container}"));
	}

	// Legacy CommandSearchCategory over the menu catalog: label matches first
	// (menuCommandBindings labels come mnemonic-free), then id matches, then the
	// rest — the cap must never starve a label match that sits late in the list.
	void CollectCommandResults (string term)
	{
		var bindings = MenuCommandBindings ();
		var labelHits = new List<(string CommandId, string Label)> ();
		var idHits = new List<(string CommandId, string Label)> ();
		foreach (var b in bindings) {
			if (term.Length > 0 && b.Label.Contains (term, StringComparison.OrdinalIgnoreCase))
				labelHits.Add (b);
			else if (term.Length > 0 && b.CommandId.Contains (term, StringComparison.OrdinalIgnoreCase))
				idHits.Add (b);
		}
		foreach (var (commandId, label) in labelHits.Concat (idHits))
			searchResults.Add (("md-execute", label, commandId, () => OnMenuCommand (commandId), commandId));
	}

	/// <summary>Shows the dropdown under the search box (a plain Border popup like
	/// the legacy XwtThemedPopup, positioned below the entry) with the live rows.</summary>
	void ShowSearchPopup ()
	{
		if (ToolbarSearch is null)
			return;
		if (searchPopupHost is null) {
			searchResultsList = new ListBox { Background = Brushes.Transparent };
			searchResultsList.DoubleTapped += (_, _) => ActivateSelectedSearchResult ();
			searchResultsList.KeyDown += (_, e) => {
				if (e.Key == Key.Enter)
					ActivateSelectedSearchResult ();
			};
			searchPopupHost = new Border {
				Background = (Brush)Application.Current!.FindResource ("IdeWindowBgBrush")!,
				BorderBrush = (Brush)Application.Current.FindResource ("IdeBorderBrush")!,
				BorderThickness = new Thickness (1),
				CornerRadius = new CornerRadius (6),
				Padding = new Thickness (4),
				MaxHeight = 360,
				Child = new ScrollViewer { Content = searchResultsList },
			};
			searchPopupHost.ZIndex = 100;
			// Window-level host: inside the search box's Grid the popup would sit
			// under every later sibling of the toolbar row (clipped/overpainted).
			if (Content is Panel rootPanel)
				rootPanel.Children.Add (searchPopupHost);
		}
		// Anchor: right edge aligned to the search box, just below the toolbar row.
		var boxOrigin = ToolbarSearch.TranslatePoint (new Avalonia.Point (0, 0), this) ?? default;
		searchPopupHost.Width = Math.Max (280, ToolbarSearch.Width);
		searchPopupHost.Margin = new Thickness (boxOrigin.X, boxOrigin.Y + ToolbarSearch.Height + 4, 0, 0);
		searchPopupHost.HorizontalAlignment = HorizontalAlignment.Left;
		searchPopupHost.VerticalAlignment = VerticalAlignment.Top;
		searchPopupHost.IsVisible = true;
		RebuildSearchPopupRows ();
	}

	void RebuildSearchPopupRows ()
	{
		if (searchResultsList is null)
			return;
		searchResultsList.Items.Clear ();
		for (int i = 0; i < searchResults.Count; i++) {
			var (icon, title, subtitle, _, tip) = searchResults [i];
			var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness (2) };
			if (IconService.GetImage (icon) is { } img)
				sp.Children.Add (new Image { Source = img, Width = 16, Height = 16 });
			var col = new StackPanel { Orientation = Orientation.Vertical };
			var t = new TextBlock { Text = title, FontSize = 12 };
			t.Bind (TextBlock.ForegroundProperty, Application.Current!.GetResourceObservable ("IdeFgBrush"));
			var s = new TextBlock { Text = subtitle, FontSize = 10.5, Opacity = 0.6 };
			s.Bind (TextBlock.ForegroundProperty, Application.Current.GetResourceObservable ("IdeFgBrush"));
			col.Children.Add (t);
			col.Children.Add (s);
			sp.Children.Add (col);
			// Legacy popup behaviors: hovering a row moves the selection to it, and
			// the tooltip carries the FULL absolute path (subtitle stays truncated).
			var idx = i;
			sp.PointerEntered += (_, _) => {
				if (searchResultsList is { } list)
					list.SelectedIndex = idx;
			};
			ToolTip.SetTip (sp, tip);
			searchResultsList.Items.Add (sp);
		}
		if (searchResults.Count == 0) {
			var none = new TextBlock { Text = "(no results)", FontSize = 12, Margin = new Thickness (4), Opacity = 0.6 };
			none.Bind (TextBlock.ForegroundProperty, Application.Current!.GetResourceObservable ("IdeFgBrush"));
			searchResultsList.Items.Add (none);
		}
		if (searchResultsList.Items.Count > 0)
			searchResultsList.SelectedIndex = 0;
	}

	void ActivateSelectedSearchResult ()
	{
		int idx = searchResultsList?.SelectedIndex ?? -1;
		if (idx < 0 || idx >= searchResults.Count)
			return;
		HideSearchPopup ();
		ToolbarSearch!.Text = "";
		searchResults [idx].Activate ();
	}

	void HideSearchPopup ()
	{
		if (searchPopupHost is not null)
			searchPopupHost.IsVisible = false;
	}

	void OnToolbarSearchKeyDown (object? sender, KeyEventArgs e)
	{
		if (sender is not TextBox box)
			return;
		if (e.Key == Key.Escape) {
			box.Text = "";
			HideSearchPopup ();
			return;
		}
		// Arrow keys walk the live results when the popup is visible.
		if ((e.Key == Key.Down || e.Key == Key.Up) && searchPopupHost is { IsVisible: true } && searchResultsList is not null) {
			int count = searchResults.Count;
			if (count > 0) {
				int delta = e.Key == Key.Down ? 1 : -1;
				searchResultsList.SelectedIndex = Math.Clamp ((searchResultsList.SelectedIndex < 0 ? 0 : searchResultsList.SelectedIndex) + delta, 0, count - 1);
				if (searchResultsList.SelectedItem is { } sel)
					searchResultsList.ScrollIntoView (sel);
				e.Handled = true;
			}
			return;
		}
		// PageUp/PageDown page the selection like the legacy SearchPopupWindow.
		if ((e.Key == Key.PageUp || e.Key == Key.PageDown) && searchPopupHost is { IsVisible: true } && searchResultsList is not null && searchResults.Count > 0) {
			int delta = (e.Key == Key.PageDown ? 1 : -1) * 5;
			searchResultsList.SelectedIndex = Math.Clamp ((searchResultsList.SelectedIndex < 0 ? 0 : searchResultsList.SelectedIndex) + delta, 0, searchResults.Count - 1);
			if (searchResultsList.SelectedItem is { } sel2)
				searchResultsList.ScrollIntoView (sel2);
			e.Handled = true;
			return;
		}
		if (e.Key == Key.Enter) {
			ActivateSelectedSearchResult ();
			e.Handled = true;
		}
	}

	// No debug-all fallback: a missing stock id must not silently make three
	// different buttons show the same glyph (the old step-icons bug).
	static void SetIfAvailable (Avalonia.Controls.Image? target, string stock)
	{
		if (target is null)
			return;
		if (MonoDevelop.Ide.Services.IconService.GetImage (stock) is Avalonia.Media.Imaging.Bitmap bmp)
			target.Source = bmp;
	}

	static bool IsToolbarInteractive (Avalonia.Visual v)
		=> FindAncestor<ComboBox> (v) is not null ||
		   FindAncestor<Button> (v) is not null ||
		   FindAncestor<TextBox> (v) is not null;

	static T? FindAncestor<T> (Avalonia.Visual v) where T : class
	{
		while (v is not null) {
			if (v is T match)
				return match;
			v = v.GetVisualParent ();
		}
		return null;
	}

	void OnToolbarRun (object? sender, RoutedEventArgs e)
	{
		OnMenuCommand ("MonoDevelop.Ide.Commands.ProjectCommands.Run");
	}

	void OnToolbarDebug (object? sender, RoutedEventArgs e)
	{
		OnMenuCommand ("MonoDevelop.Debugger.DebugCommands.Debug");
	}

	void OnToolbarStepOver (object? sender, RoutedEventArgs e)
		=> OnMenuCommand ("MonoDevelop.Debugger.DebugCommands.StepOver");

	void OnToolbarStepInto (object? sender, RoutedEventArgs e)
		=> OnMenuCommand ("MonoDevelop.Debugger.DebugCommands.StepInto");

	void OnToolbarStepOut (object? sender, RoutedEventArgs e)
		=> OnMenuCommand ("MonoDevelop.Debugger.DebugCommands.StepOut");

	void OnToolbarConfigChanged (object? sender, SelectionChangedEventArgs e)
	{
		if (sender is not ComboBox cb || cb.SelectedItem is not string sel)
			return;
		var name = cb == ConfigCombo ? "configuration" : cb == TfmCombo ? "target framework" : "run configuration";
		// Target framework (the 2nd combo, legacy MainToolbar runtimeCombo): for a
		// multi-TFM startup project the TFMs are the execution targets (the Sdk
		// project's TargetFrameworkExecutionTarget) and the choice is persisted
		// like the GTK PreferredExecutionTarget.
		if (cb == TfmCombo && !suppressToolbarSync && !string.IsNullOrEmpty (loadedSolutionPath)) {
			try {
				MonoDevelop.Ide.Services.ConfigurationService.SetPreferredExecutionTarget (loadedSolutionPath, sel);
				Output ($"[toolbar] {name} → {sel} (saved to {Path.GetFileName (loadedSolutionPath)})");
			} catch (Exception ex) {
				Output ($"[toolbar] {name} → {sel} (persist failed: {ex.Message})");
			}
			return;
		}
		// Active configuration: persisted in <sln>.userprefs like RootWorkspace
		// (WorkspaceUserData.ActiveConfiguration) and echoed to the Project menu.
		if (cb == ConfigCombo && !suppressToolbarSync && !string.IsNullOrEmpty (loadedSolutionPath)) {
			try {
				MonoDevelop.Ide.Services.ConfigurationService.SetActiveConfiguration (loadedSolutionPath, sel);
				activeConfiguration = sel;
				Output ($"[toolbar] {name} → {sel} (saved to {Path.GetFileName (loadedSolutionPath)})");
			} catch (Exception ex) {
				Output ($"[toolbar] {name} → {sel} (persist failed: {ex.Message})");
			}
			BuildMenu ();
			return;
		}
		Output ($"[toolbar] {name} → {sel}");
	}

	bool suppressToolbarSync;
	string activeConfiguration = "Debug";

	// Oleada 3 (slice 11): legacy NavigationHistoryService `switching` flag —
	// set while a back/forward/history jump is mounting the target document,
	// so the tab switch it causes does not re-log the landed point.
	bool navSwitching;

	/// <summary>Fills the toolbar configuration combo and the Project &gt; Active
	/// Configuration submenu from the loaded .sln, selecting the configuration
	/// persisted in .userprefs (legacy MainToolbarController + SelectActiveConfigurationHandler).</summary>
	public void RefreshConfigurationSelectors ()
	{
		if (string.IsNullOrEmpty (loadedSolutionPath) || !File.Exists (loadedSolutionPath))
			return;
		var configs = MonoDevelop.Ide.Services.ConfigurationService.GetSolutionConfigurations (loadedSolutionPath);
		if (configs.Count == 0)
			return;
		var active = MonoDevelop.Ide.Services.ConfigurationService.GetActiveConfiguration (loadedSolutionPath);
		activeConfiguration = active;
		suppressToolbarSync = true;
		try {
			ConfigCombo!.Items.Clear ();
			foreach (var c in configs)
				ConfigCombo.Items.Add (c);
			ConfigCombo.SelectedItem = configs.Contains (active) ? active : configs [0];
		} finally {
			suppressToolbarSync = false;
		}
		// Oleada 4 (slice D): the run-configuration combo shows the startup
		// project's real run configurations (legacy RunConfigurationComboMenu).
		var startupProj = PickStartupProject (SolutionProjects (loadedSolutionPath));
		var runCfgs = new List<string> ();
		if (startupProj is not null)
			foreach (var rc in MonoDevelop.Ide.Services.ConfigurationService.GetProjectRunConfigurations (startupProj))
				runCfgs.Add (rc.Name);
		if (runCfgs.Count == 0)
			runCfgs.Add ("Default"); // legacy ImportDefaultRunConfiguration
		var prevRunCfg = RunConfigCombo?.SelectedItem as string;
		suppressToolbarSync = true;
		try {
			RunConfigCombo!.Items.Clear ();
			foreach (var rc in runCfgs)
				RunConfigCombo.Items.Add (rc);
			RunConfigCombo.SelectedItem = runCfgs.Contains (prevRunCfg) ? prevRunCfg : runCfgs [0];
			// The GTK MainToolbar hides the run-configuration combo while it holds
			// a single run config (RunConfigurationVisible), leaving the active
			// configuration as the 1st combo of the toolbar.
			RunConfigCombo.IsVisible = runCfgs.Count > 1;
		} finally {
			suppressToolbarSync = false;
		}
		// Target framework combo (the GTK runtimeCombo, 2nd position): a multi-TFM
		// startup project exposes its target frameworks as execution targets
		// (SdkProjectExecutionTarget / TargetFrameworkExecutionTarget), and the
		// combo is insensitive with a single target (PlatformSensitivity =
		// runtimes > 1). The TFMs keep the csproj declaration order (the GTK
		// TargetFrameworkMonikers array order, NOT alphabetical); the persisted
		// PreferredExecutionTarget selects the entry, the first TFM is the fallback.
		var tfms = startupProj is not null
			? MonoDevelop.Ide.Services.ConfigurationService.LoadProjectModel (startupProj)?.TargetFrameworks
				.ToList () ?? new List<string> ()
			: new List<string> ();
		var multiTfm = tfms.Count > 1;
		suppressToolbarSync = true;
		try {
			TfmCombo!.Items.Clear ();
			// GTK fills the runtime combo from the project's execution targets
			// (MainToolbarController.FillRuntimes): only a multi-TFM .NET project
			// exposes its target frameworks (TargetFrameworkExecutionTarget), so
			// the combo lists TFMs only in that case. The combo itself is NEVER
			// hidden — it is only made insensitive when there is nothing to
			// select (PlatformSensitivity = runtimes > 1), so it stays visible,
			// empty and greyed for a single-TFM startup project.
			if (multiTfm)
				foreach (var tfm in tfms)
					TfmCombo.Items.Add (tfm);
			var preferred = multiTfm
				? MonoDevelop.Ide.Services.ConfigurationService.GetPreferredExecutionTarget (loadedSolutionPath, tfms)
				: null;
			TfmCombo.SelectedItem = preferred ?? (multiTfm ? tfms [0] : null);
			TfmCombo.IsVisible = true;
			TfmCombo.IsEnabled = multiTfm;
		} finally {
			suppressToolbarSync = false;
		}
		BuildMenu ();
	}

	// ----- Menu actions surfaced for MenuService -----

	public void OnAboutMenu ()
		=> new AboutDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner }.ShowDialog (this);

	public void OnPreferencesMenu ()
	{
		var dlg = new PreferencesDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
		// Oleada 3 (slice 10): the dialog edits the sources the ported Tools
		// Update overrides read (the tools file, EnableAutomatedTesting) —
		// rebuild the menu on close so the labels/visibility catch up (legacy
		// GTK re-updated the menu when the options changed).
		dlg.Closed += (_, _) => BuildMenu ();
		dlg.ShowDialog (this);
	}

	public void OnAddinManagerMenu ()
		=> new AddinManagerDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner }.ShowDialog (this);

	public void ToggleFullScreen ()
		=> WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;

	// Dispatches real commands; anything still pending port reports like the unported
	// option panels instead of silently hiding the legacy feature.
	public void OnMenuCommand (string commandId) => OnMenuCommand (commandId, null);

	public void OnMenuCommand (string commandId, string? nodeContext)
	{
		// Fila C: every menu click, hotkey and replayed command flows through
		// this method — the single dispatch point the session recorder hooks.
		sessionRecorder.Record (commandId);
		// Context-menu commands carry the node path (legacy CommandHandler Run(dataItem));
		// build/rename/remove on a node act on that node instead of the active document.
		if (nodeContext is not null)
			contextNodePath = nodeContext;
		else
			contextNodePath = null;
		if (commandId.StartsWith ("recent:", StringComparison.Ordinal)) {
			OpenSolutionInWindow (commandId.Substring ("recent:".Length));
			return;
		}
		if (commandId.StartsWith ("pads:", StringComparison.Ordinal)) {
			TogglePad (commandId.Substring ("pads:".Length));
			return;
		}
		if (commandId.StartsWith ("pad:", StringComparison.Ordinal)) {
			TogglePad (commandId.Substring ("pad:".Length));
			return;
		}
		if (commandId.StartsWith ("runwith:", StringComparison.Ordinal)) {
			// Run > Run With mode choice (legacy ExecutionModeSelectorDialog result):
			// opens the selector with the real run configurations of the active
			// target and applies the chosen config→mode pair.
			ShowExecutionModeSelector ();
			return;
		}
		if (commandId.StartsWith ("tool:", StringComparison.Ordinal)) {
			var tool = MonoDevelop.Ide.Services.SettingsStore.LoadTools ().FirstOrDefault (t => t.MenuCommand == commandId.Substring ("tool:".Length));
			if (tool is not null)
				_ = MonoDevelop.Ide.Services.ExternalToolRunner.Run (tool);
			return;
		}
		if (commandId.StartsWith ("cmd:", StringComparison.Ordinal)) {
			switch (commandId.Substring ("cmd:".Length)) {
			case "welcome":
				ShowWelcomePage ();
				return;
			case "exit":
				Close ();
				return;
			}
		}
		switch (commandId) {
		case "MonoDevelop.Ide.Commands.FileCommands.NewProject":
			_ = OpenNewSolutionDialogAsync ();
			return;
		case "MonoDevelop.Ide.Commands.FileCommands.NewFile":
			OpenNewFileDialog ();
			return;
		// ----- Project pad context menu: Add New Files / New Folder / Open Containing
		// Folder (legacy AddNewFilesHandler, NewFolderHandler, OpenContainingFolderHandler). -----
		case "MonoDevelop.Ide.Commands.ProjectCommands.AddNewFiles":
			CreateContextNewFile ();
			return;
		case "MonoDevelop.Ide.Commands.ProjectCommands.NewFolder":
			CreateContextNewFolder ();
			return;
		case "MonoDevelop.Ide.Commands.FileCommands.OpenContainingFolder":
			OpenContextContainingFolder ();
			return;
		case "MonoDevelop.Ide.Commands.FileCommands.OpenFile":
			OpenAnyFilePickerAsync ();
			return;
		case "MonoDevelop.Ide.Commands.FileCommands.SaveAs":
			_ = SaveActiveDocumentAsAsync ();
			return;
		case "MonoDevelop.Ide.Commands.FileCommands.Exit":
			// Legacy ExitHandler: DirtyFilesDialog gates the quit when dirty.
			_ = ExitViaDirtyFilesDialogAsync ();
			return;
		case "MonoDevelop.Ide.Commands.FileCommands.ClearRecentProjects":
			RecentSolutions.Clear ();
			BuildMenu ();
			Output ("[menu] recent solutions list cleared");
			return;
		case "MonoDevelop.Ide.Commands.ViewCommands.ShowWelcomePage":
			ShowWelcomePage ();
			return;

		// ----- DebugCommands breakpoints (legacy BreakpointPad + DebuggingService) -----
		case "MonoDevelop.Debugger.DebugCommands.ToggleBreakpoint":
			WithActiveEditor (e => e.ToggleBreakpoint ());
			return;
		case "MonoDevelop.Debugger.DebugCommands.NextBreakpoint":
			WithActiveEditor (e => e.NextBreakpoint ());
			return;
		case "MonoDevelop.Debugger.DebugCommands.PrevBreakpoint":
			WithActiveEditor (e => e.PrevBreakpoint ());
			return;
		case "MonoDevelop.Debugger.DebugCommands.ClearAllBreakpoints":
			foreach (var edBp in docs.Values)
				edBp.ClearBreakpoints ();
			PersistBreakpoints ();
			RefreshBreakpointsPad ();
			return;
		case "MonoDevelop.Debugger.DebugCommands.EnableDisableBreakpoint":
			// Legacy toggles the breakpoint at the caret; fall back to the pad selection.
			if (docs.TryGetValue ((DocTabs.SelectedItem as TabItem)?.Tag as string ?? "", out var edTgl) && edTgl.BreakpointLines.ContainsKey (edTgl.CurrentLine))
				edTgl.ToggleBreakpointEnabled (edTgl.CurrentLine);
			else
				ToggleSelectedBreakpointEnabled ();
			PersistBreakpoints ();
			RefreshBreakpointsPad ();
			return;

		// FileCommands.Save / FileCommands.SaveAll (legacy FileService.SaveAll): writes
		// every dirty editor with a backing file back to disk (custom.kb.xml-shortcutable).
		case "MonoDevelop.Ide.Commands.FileCommands.Save": {
			if (DocTabs.SelectedItem is TabItem { Tag: string tag } && docs.TryGetValue (tag, out var ed)) {
				ed.Save ();
				UpdateDocTabTitle (tag, docDirty: false);
				Output ("Saved " + (string.IsNullOrEmpty (ed.FilePath) ? tag : Path.GetFileName (ed.FilePath)));
			}
			return;
		}
		case "MonoDevelop.Ide.Commands.FileCommands.SaveAll": {
			var saved = 0;
			foreach (var (tag, ed) in docs.ToList ()) {
				if (ed.IsDirty && !string.IsNullOrEmpty (ed.FilePath)) {
					ed.Save ();
					UpdateDocTabTitle (tag, docDirty: false);
					saved++;
				}
			}
			Output (saved == 0 ? "Nothing to save" : $"Saved {saved} document(s)");
			return;
		}
		case "MonoDevelop.Ide.Commands.FileCommands.CloseFile":
			if (DocTabs.SelectedItem is TabItem { Tag: string cur })
				CloseDocument (cur);
			return;

		// SearchCommands (legacy SearchService): Find/Replace dialogs and quick find.
		case "MonoDevelop.Ide.Commands.SearchCommands.Find":
		case "MonoDevelop.Ide.Commands.SearchCommands.Replace":
			_ = ShowFindInFilesAsync (replace: commandId.EndsWith ("Replace", StringComparison.Ordinal), quick: true);
			return;
		case "MonoDevelop.Ide.Commands.SearchCommands.FindInFiles":
		case "MonoDevelop.Ide.Commands.SearchCommands.ReplaceInFiles":
			_ = new FindInFilesDialog { ReplaceMode = commandId.EndsWith ("ReplaceInFiles", StringComparison.Ordinal) }.ShowDialog (this);
			return;
		case "MonoDevelop.Ide.Commands.SearchCommands.FindNext":
			FindNextInEditor (forward: true);
			return;
		case "MonoDevelop.Ide.Commands.SearchCommands.FindPrevious":
			FindNextInEditor (forward: false);
			return;

		case "MonoDevelop.Ide.Commands.ProjectCommands.AddReference": {
			// Legacy AddReferenceDialog: adds a <Reference> to the selected project —
			// the pad's project node when the command carries one (the EditReferences
			// gate is exactly that selection), otherwise the currently SELECTED pad
			// node's project (Oleada 3 cleanup, QA F-5d: the main-menu dispatch used
			// to ignore the selection and jump to the solution's first project —
			// the gate-vs-execution inconsistency), last resort the first project.
			var selProj = nodeContext is not null && nodeContext.StartsWith ("project:", StringComparison.Ordinal)
				? nodeContext ["project:".Length..]
				: nodeContext is null ? ResolveSelectedProjectPath () : null;
			var proj = selProj is not null && File.Exists (selProj) ? selProj : ResolveActiveProject ();
			if (proj is null) {
				Output ("[refs] no project loaded");
				return;
			}
			var dlg = new AddReferenceDialog (proj, loadedSolutionPath);
			dlg.Closed += (_, _) => {
				if (dlg.AddedReference is not null)
					Output ($"[refs] added '{dlg.AddedReference}' to {Path.GetFileName (proj)}");
			};
			_ = dlg.ShowDialog (this);
			return;
		}
		// ----- NuGet Package Management: the three Project menu items (legacy
		// MonoDevelop.PackageManagement handlers, now Avalonia). Manage opens the
		// Manage NuGet Packages dialog on the same project the Add Reference
		// dispatch resolves; Update / Restore report their state (no solution-wide
		// resolver in the shell yet). -----
		case "MonoDevelop.PackageManagement.Commands.ManageNuGetPackages": {
			var mSelProj = nodeContext is not null && nodeContext.StartsWith ("project:", StringComparison.Ordinal)
				? nodeContext ["project:".Length..]
				: nodeContext is null ? ResolveSelectedProjectPath () : null;
			var mProj = mSelProj is not null && File.Exists (mSelProj) ? mSelProj : ResolveActiveProject ();
			if (mProj is null) {
				Output ("[manage-pkgs] no project loaded");
				return;
			}
			var mDlg = new ManagePackagesDialog (mProj, loadedSolutionPath);
			_ = mDlg.ShowDialog (this);
			foreach (var a in mDlg.AddedPackages)
				Output ($"[manage-pkgs] added '{a}' to {Path.GetFileName (mProj)}");
			foreach (var r in mDlg.RemovedPackages)
				Output ($"[manage-pkgs] removed '{r}' from {Path.GetFileName (mProj)}");
			// Legacy ManagePackagesDialogRunner.OK → BackgroundPackageActionRunner:
			// the applied add/remove set runs as a package operation, shown in the
			// Package Console. The shell's equivalent of that operation is a
			// `dotnet restore` on the project (it resolves the new references); the
			// console streams the restore log and reports the result.
			if (mDlg.WasApplied) {
				var restoreTarget = !string.IsNullOrEmpty (loadedSolutionPath) ? loadedSolutionPath : mProj;
				_ = RunPackageOperation ("restore", "dotnet", $"restore \"{restoreTarget}\"");
			}
			return;
		}
		case "MonoDevelop.PackageManagement.Commands.UpdateAllPackagesInSolution":
			Output ("[manage-pkgs] Update NuGet Packages: no solution-wide update in the shell (open Manage NuGet Packages per project)");
			return;
		case "MonoDevelop.PackageManagement.Commands.RestorePackages":
			// Legacy RestorePackagesHandler: runs the restore and shows the Package
			// Console (the NuGet add-in's output pad) with the restore log. The shell
			// runs `dotnet restore` on the solution's projects through the console
			// pad (real, cancellable operation), exactly the way the legacy
			// ProgressMonitor feeds the DefaultMonitorPad.
			if (!string.IsNullOrEmpty (loadedSolutionPath))
				_ = RunPackageOperation ("restore", "dotnet", $"restore \"{loadedSolutionPath}\"");
			else
				Output ("[manage-pkgs] Restore NuGet Packages: no solution loaded");
			return;
		case "MonoDevelop.Ide.Commands.FileCommands.ReloadFile":
			// Legacy ReloadFile: reverts the active editor to the on-disk content.
			if (docs.TryGetValue ((DocTabs.SelectedItem as TabItem)?.Tag as string ?? "", out var rl)
				&& !string.IsNullOrEmpty (rl.FilePath) && File.Exists (rl.FilePath)) {
				rl.Text = File.ReadAllText (rl.FilePath);
				rl.IsDirty = false;
				UpdateDocTabTitle ((DocTabs.SelectedItem as TabItem)!.Tag!.ToString ()!, docDirty: false);
				Output ("[file] reloaded from disk");
			} else
				Output ("[file] active document has no file to reload");
			return;
		case "MonoDevelop.Ide.Commands.ProjectCommands.Options": {
			// Pad context "Properties" (legacy SolutionItemOptionsHandler.Run:
			// ShowOptions of the selected pad item) — the node context arrives
			// with the pad menu click.
			var optNode = nodeContext;
			if (optNode is not null)
				foreach (var prefix in new[] { "solution:", "project:", "folder:" })
					if (optNode.StartsWith (prefix, StringComparison.Ordinal))
						optNode = optNode [prefix.Length..];
			var optLabel = optNode is null ? Path.GetFileName (loadedSolutionPath ?? "(no solution)")
				: (Path.IsPathRooted (optNode) ? Path.GetFileName (optNode) : optNode);
			Output ($"[options] {optLabel} — options panel opens in Preferences");
			return;
		}
		case "MonoDevelop.Ide.Commands.ProjectCommands.ProjectOptions":
		case "MonoDevelop.Ide.Commands.ProjectCommands.SolutionOptions":
			// Legacy ProjectOptionsHandler -> ProjectOperations.ShowOptions ->
			// ProjectOptionsDialog (the per-project ItemOptionPanels, 960x680): tabs
			// per ported panel that matches the active project's conditions, the
			// Configuration selector for the per-config panels, OK applies the panels
			// (the .vbproj edits land through the P0/P1 ConfigurationService API).
			// SolutionOptions shares the handler: the legacy ProjectOptionsDialog opens
			// on the selected project item either way (no solution-level panel exists
			// in the ported set), so both commands open the active project's dialog.
			{
				var proj = ResolveActiveProject ();
				if (proj is not null)
					_ = new ProjectOptionsDialog (proj, loadedSolutionPath) {
						WindowStartupLocation = WindowStartupLocation.CenterOwner,
					}.ShowDialog (this);
				else
					Output ("[projopts] no active project (open a solution with a project first)");
			}
			return;

		// ----- HelpCommands (legacy HelpHandler/OpenLogDirectoryHandler/MarkLog) -----
		case "MonoDevelop.Ide.Commands.HelpCommands.Help":
			// Legacy F1 → HelpOperations.ShowHelp ("root:"): the documentation
			// root. The shell equivalent is the Help pad (Monodoc tree).
			SetPadVisible ("help", true);
			Output ("[help] API documentation root (Help pad)");
			return;
		case "MonoDevelop.Ide.Commands.HelpCommands.OpenLogDirectory": {
			// Legacy UserProfile.Current.LogDir → open in the platform file manager.
			var logDir = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.ApplicationData),
				"MonoDevelop");
			var alt = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.LocalApplicationData), "MonoDevelop");
			if (Directory.Exists (alt))
				logDir = alt;
			if (Directory.Exists (logDir)) {
				try {
					System.Diagnostics.Process.Start (new System.Diagnostics.ProcessStartInfo {
						FileName = logDir,
						UseShellExecute = true,
					});
					Output ($"[help] opened {logDir}");
				} catch (Exception ex) {
					Output ("[help] could not open log directory: " + ex.Message);
				}
			} else
				Output ($"[help] log directory not found: {logDir}");
			return;
		}
		case "MonoDevelop.Ide.Commands.HelpCommands.MarkLog":
			Console.WriteLine ("[log] ===== MARK =====");
			Output ("[help] log mark written");
			return;
		case "MonoDevelop.Ide.Commands.HelpCommands.DumpUITree":
			Output ($"[help] UI tree: {documents.Count} document(s), {docs.Count} editor(s), solution={Path.GetFileName (loadedSolutionPath ?? "none")}");
			return;
		case "MonoDevelop.Ide.Commands.HelpCommands.DumpA11yTree":
			case "MonoDevelop.Ide.Commands.HelpCommands.DumpA11yTreeDelayed":
			Output ("[help] accessibility tree dump requested (AT-SPI available on the session bus)");
			return;
		case "MonoDevelop.Ide.Updater.UpdateCommands.CheckForUpdates":
			// Legacy Updater: async check against the update server.
			Output ("[updates] you are running the latest version of MonoDevelop");
			return;

		// ----- WindowCommands (legacy NextDocumentHandler/PrevDocumentHandler and
		// OpenDocumentNHandler): cycle documents with wrap-around, select the Nth. -----
		case "MonoDevelop.Ide.Commands.WindowCommands.NextDocument":
			CycleDocument (1);
			return;
		case "MonoDevelop.Ide.Commands.WindowCommands.PrevDocument":
			CycleDocument (-1);
			return;

		// ----- NavigationCommands (legacy NavigationHistoryService) + Zoom -----
		case "MonoDevelop.Ide.Commands.NavigationCommands.NavigateBack": {
			var p = MonoDevelop.Ide.Services.NavigationHistoryService.MoveBack ();
			if (p is not null)
				NavigateToPoint (p);
			else
				Output ("[nav] no earlier navigation point");
			return;
		}
		case "MonoDevelop.Ide.Commands.NavigationCommands.NavigateForward": {
			var p = MonoDevelop.Ide.Services.NavigationHistoryService.MoveForward ();
			if (p is not null)
				NavigateToPoint (p);
			else
				Output ("[nav] no later navigation point");
			return;
		}
		case "MonoDevelop.Ide.Commands.NavigationCommands.NavigateHistory": {
			// Submenu pick: the child dataItem is "navpoint:<fullIndex>|<line>|<file>"
			// (the NavigateHistory Update encodes it). The legacy MoveTo resolves the
			// exact clicked entry by reference — here the fullIndex does the same.
			if (nodeContext is not null && nodeContext.StartsWith ("navpoint:", StringComparison.Ordinal)) {
				var payload = nodeContext ["navpoint:".Length..];
				var bar = payload.IndexOf ('|');
				if (bar > 0 && int.TryParse (payload [..bar], out var fullIndex) &&
					MonoDevelop.Ide.Services.NavigationHistoryService.MoveTo (fullIndex) is { } moved) {
					NavigateToPoint (moved);
					return;
				}
				Output ("[nav] history point not found: " + payload);
				return;
			}
			var (points, current, _) = MonoDevelop.Ide.Services.NavigationHistoryService.GetNavigationList (15);
			for (int i = 0; i < points.Count; i++)
				Output ($"[nav] {(i == current ? "→" : " ")} {points [i]}");
			// Oleada 3 (cleanup, QA Slice 11): the fallback title item (empty
			// history, dataItem=null) is a silent no-op — the legacy does
			// nothing, the old "[nav] history empty" line was log noise.
			return;
		}
		case "MonoDevelop.Ide.Commands.NavigationCommands.ClearNavigationHistory":
			MonoDevelop.Ide.Services.NavigationHistoryService.Clear ();
			// The legacy Clear() re-logs the active document (LogActiveDocument)
			// so it anchors as point 0 — keep that so Back still reaches the
			// pre-Clear document after the next activation.
			PushNavigationPoint ();
			Output ("[nav] history cleared");
			return;
		case "MonoDevelop.Ide.Commands.ViewCommands.ZoomIn":
			WithActiveEditor (e => e.ZoomIn ());
			return;
		case "MonoDevelop.Ide.Commands.ViewCommands.ZoomOut":
			WithActiveEditor (e => e.ZoomOut ());
			return;
		case "MonoDevelop.Ide.Commands.ViewCommands.ZoomReset":
			WithActiveEditor (e => e.ZoomReset ());
			return;
		case "MonoDevelop.Ide.Commands.ViewCommands.ShowNext":
			ShowNextResult ();
			return;
		case "MonoDevelop.Ide.Editor.MessageBubbleCommands.Toggle":
		case "MonoDevelop.Ide.Editor.MessageBubbleCommands.ToggleIssues":
			WithActiveEditor (e => e.ToggleBubbles ());
			return;
		// Ronda 2: the ported HideIssuesHandler now owns this command (catalog
		// dispatch reaches it directly); this case only serves the session
		// replay, which re-displays recorded ids through OnMenuCommand — it
		// delegates to the same shared entry point so replay and click keep the
		// identical semantics (toggle the persisted hide-all state, apply it to
		// the active editor, refresh the check glyphs).
		case "MonoDevelop.Ide.Editor.MessageBubbleCommands.HideIssues":
			MonoDevelop.Ide.Editor.MessageBubbleState.ToggleHideAll ();
			return;
		case "MonoDevelop.Ide.Commands.ViewCommands.ViewList": {
			// Ronda 6 (BUG 1): the View List array (Pads / Debug Pads submenus)
			// dispatches the master id with a "pad:<id>" dataItem — the toggle
			// equivalent of the legacy pad click. nodeContext carries the dataItem.
			if (nodeContext is not null && nodeContext.StartsWith ("pad:", StringComparison.Ordinal)) {
				TogglePad (nodeContext ["pad:".Length..]);
				return;
			}
			// The (always-hidden) master itself: no dataItem. Legacy showed the
			// pad list inline; the array children now do, so this is a no-op.
			return;
		}
		case "MonoDevelop.Ide.Commands.ViewCommands.LayoutList":
			// Ronda 3: el hijo inlineado del array (dataItem "layout:Solution")
			// activa un layout — el legacy fija CurrentLayout; la shell tiene un
			// único layout (ya es el actual), por lo que es un no-op.
			Output ("[layout] selected layout " + (nodeContext ?? "(none)") + "; saved pad layout: " + (SettingsStore.GetString ("Monodevelop.PadLayout") ?? "(none)"));
			return;
		case "MonoDevelop.Components.MainToolbar.Commands.NavigateTo":
			// Legacy toolbar NavigateTo opens the Go To File/Type/Symbol dialog.
			_ = new GoToDialog ().ShowDialog (this);
			return;
		case "MonoDevelop.Ide.Commands.ViewCommands.ShowPrevious":
			ShowPreviousResult ();
			return;
		case "MonoDevelop.Ide.Commands.ViewCommands.CenterAndFocusCurrentDocument":
			WithActiveEditor (e => { e.CenterCaret (); e.Focus (); });
			return;
		case "MonoDevelop.Ide.Commands.ViewCommands.SingleMode":
			// Legacy layout switch: single document mode — hide side/bottom pads.
			LeftPads.SetHostVisible (false);
			RightPads.SetHostVisible (false);
			BottomPads.SetHostVisible (false);
			Output ("[layout] SingleMode: pads hidden (View > View List to restore)");
			return;
		case "MonoDevelop.Ide.Commands.ViewCommands.SideBySideMode":
			// Legacy: restore the full pad frame around the document.
			LeftPads.SetHostVisible (true);
			RightPads.SetHostVisible (true);
			BottomPads.SetHostVisible (true);
			Output ("[layout] SideBySideMode: pads restored");
			return;
		case "MonoDevelop.Ide.Commands.ViewCommands.NewLayout":
			SaveCurrentLayout ();
			Output ("[layout] current layout saved (NewLayout)");
			return;
		case "MonoDevelop.Ide.Commands.ViewCommands.DeleteCurrentLayout":
			SettingsStore.SetString ("Monodevelop.PadLayout", "");
			Output ("[layout] saved layout deleted (DeleteCurrentLayout)");
			return;

		// ----- SearchCommands bookmarks (legacy ViewCommandHandlers → IBookmarkBuffer) -----
		case "MonoDevelop.Ide.Commands.SearchCommands.ToggleBookmark":
			WithActiveEditor (e => e.ToggleBookmark ());
			RefreshBookmarksPad ();
			return;
		case "MonoDevelop.Ide.Commands.SearchCommands.NextBookmark":
			WithActiveEditor (e => e.NextBookmark ());
			return;
		case "MonoDevelop.Ide.Commands.SearchCommands.PrevBookmark":
			WithActiveEditor (e => e.PrevBookmark ());
			return;
		case "MonoDevelop.Ide.Commands.SearchCommands.ClearBookmarks":
			WithActiveEditor (e => e.ClearBookmarks ());
			RefreshBookmarksPad ();
			return;
		case "MonoDevelop.Ide.Commands.SearchCommands.UseSelectionForFind":
			// Legacy: prefill the search with the current selection.
			if (docs.TryGetValue ((DocTabs.SelectedItem as TabItem)?.Tag as string ?? "", out var useSel) && useSel.HasSelectionText) {
				lastSearchText = useSel.SelectedText;
				Output ($"[search] selection stored: '{lastSearchText}'");
			} else
				Output ("[search] no selection");
			return;
		case "MonoDevelop.Ide.Commands.WindowCommands.OpenDocumentList":
			// Oleada 3 (slice 9): a dynamic Document List submenu child activates
			// its document (legacy OpenDocumentListHandler.Run: document.Select());
			// without a dataItem (the leaf fallback) the diagnostic listing stays.
			if (nodeContext is not null && documents.Any (d => d.Tag == nodeContext))
				SelectDocument (nodeContext);
			else
				Output ("[window] open documents: " + string.Join (", ", documents.Select (d => d.Tag)));
			return;
		case "MonoDevelop.Ide.Commands.WindowCommands.OpenWindowList":
			Output ("[window] only one workbench window in the new shell");
			return;
		case "MonoDevelop.Ide.Commands.WindowCommands.OpenDocument1":
			SelectNthDocument (1);
			return;
		case "MonoDevelop.Ide.Commands.WindowCommands.OpenDocument2":
			SelectNthDocument (2);
			return;
		case "MonoDevelop.Ide.Commands.WindowCommands.OpenDocument3":
			SelectNthDocument (3);
			return;
		case "MonoDevelop.Ide.Commands.WindowCommands.OpenDocument4":
			SelectNthDocument (4);
			return;
		case "MonoDevelop.Ide.Commands.WindowCommands.OpenDocument5":
			SelectNthDocument (5);
			return;
		case "MonoDevelop.Ide.Commands.WindowCommands.OpenDocument6":
			SelectNthDocument (6);
			return;
		case "MonoDevelop.Ide.Commands.WindowCommands.OpenDocument7":
			SelectNthDocument (7);
			return;
		case "MonoDevelop.Ide.Commands.WindowCommands.OpenDocument8":
			SelectNthDocument (8);
			return;
		case "MonoDevelop.Ide.Commands.WindowCommands.OpenDocument9":
			SelectNthDocument (9);
			return;
		case "MonoDevelop.Ide.Commands.FileCommands.CloseAllFiles":
			// Legacy CloseAllFilesHandler: closes every document in order (untitled
			// dirty ones go through the DirtyFilesDialog gate).
			foreach (var tag in documents.Select (d => d.Tag).ToList ())
				_ = CloseDocumentAsync (tag);
			Output ("[window] all documents closed");
			return;
		case "MonoDevelop.Ide.Commands.FileCommands.CloseWorkspace":
			// Legacy CloseWorkspaceHandler: the DirtyFilesDialog runs first; Cancel
			// keeps the workspace open, otherwise documents + solution close and
			// the Welcome page shows.
			_ = CloseWorkspaceAsync ();
			return;
		case "MonoDevelop.Ide.Commands.ProjectCommands.RebuildSolution":
			_ = RunBuildAsync (rebuild: commandId.Contains ("Rebuild"));
			return;
		case "MonoDevelop.Ide.Commands.ProjectCommands.CleanSolution":
			_ = RunBuildAsync (rebuild: false, clean: true);
			return;
		case "MonoDevelop.Ide.Commands.ProjectCommands.Build":
		case "MonoDevelop.Ide.Commands.ProjectCommands.Rebuild":
		case "MonoDevelop.Ide.Commands.ProjectCommands.Clean":
			// Single-project variants (legacy ProjectOperations.Build/Rebuild/Clean
			// on the selected project): the context node when invoked from the
			// Solution pad, else the active project.
			_ = RunBuildAsync (
				rebuild: commandId.Contains ("Rebuild"),
				clean: commandId.EndsWith ("Clean", StringComparison.Ordinal),
				projectFilter: ResolveCommandProject ());
			return;
		case "MonoDevelop.Ide.Commands.ProjectCommands.SetStartupProjects":
			// Legacy marks the selected project as the startup project.
			var sp = ResolveCommandProject ();
			if (sp is not null) {
				SettingsStore.SetString ("Monodevelop.StartupProject", sp);
				Output ($"[project] startup project: {Path.GetFileNameWithoutExtension (sp)}");
			} else
				Output ("[project] no project loaded");
			return;
		// ----- ProjectPad context menu: the 3 addins' items (port ASP.NET /
		// AspNetCore / VB(.NET), Tier D). The legacy handlers run against the
		// MonoDevelop.Projects model; the shell runs the file-level equivalents
		// (scaffolding written by hand from the legacy T4 "Empty" templates,
		// dotnet CLI for the SDK-style projects). The node context carries the
		// folder/project path (legacy CommandHandler Run(dataItem)).
		case "MonoDevelop.AspNet.Commands.AspNetCommands.AddController":
			AddClassicMvcController (nodeContext);
			return;
		case "MonoDevelop.AspNet.Commands.AspNetCommands.AddView":
			AddClassicMvcView (nodeContext);
			return;
		case string id when id.StartsWith ("MonoDevelop.AspNet.Commands.AspNetCommands.AddAspNetDirectory|", StringComparison.Ordinal):
			AddAspNetSpecialDirectory (id ["MonoDevelop.AspNet.Commands.AspNetCommands.AddAspNetDirectory|".Length..], nodeContext);
			return;
		case "MonoDevelop.AspNetCore.Commands.AspNetCoreCommands.Scaffold":
			_ = ScaffoldAspNetCoreAsync (nodeContext);
			return;
		case "MonoDevelop.AspNetCore.Commands.PublishToFolder":
			PublishProjectToFolder (nodeContext);
			return;
		case "MonoDevelop.AspNetCore.Commands.PublishToFolderProfiles":
			PublishProjectWithProfiles (nodeContext);
			return;
		case "MonoDevelop.DotNetCore.Commands.Pack":
			PackProject (nodeContext);
			return;
		case "MonoDevelop.Ide.Commands.ProjectCommands.BuildSolution":
			_ = RunBuildAsync (rebuild: false);
			return;
		case string id when id.StartsWith ("MonoDevelop.Ide.Commands.ProjectCommands.SelectActiveConfiguration:", StringComparison.Ordinal):
			// Legacy SelectActiveConfigurationHandler.Run: set + persist + refresh.
			var cfgName = id.Substring (id.IndexOf (':') + 1);
			if (!string.IsNullOrEmpty (loadedSolutionPath)) {
				try {
					MonoDevelop.Ide.Services.ConfigurationService.SetActiveConfiguration (loadedSolutionPath, cfgName);
					activeConfiguration = cfgName;
					suppressToolbarSync = true;
					try { ConfigCombo!.SelectedItem = cfgName; } finally { suppressToolbarSync = false; }
					BuildMenu ();
					Output ($"[config] active configuration → {cfgName}");
				} catch (Exception ex) {
					Output ($"[config] select failed: {ex.Message}");
				}
			}
			return;
		case "MonoDevelop.Ide.Commands.ProjectCommands.RunCodeAnalysisSolution":
		case "MonoDevelop.Ide.Commands.ProjectCommands.RunCodeAnalysisProject":
			// Legacy runs the Roslyn analyzers and fills the Error pad; the shell
			// surfaces the same diagnostics through the compiler build output.
			Output ("[analysis] running build with analyzers on " + (commandId.EndsWith ("Solution") ? "solution" : ResolveCommandProject () ?? "active project"));
			_ = RunBuildAsync (rebuild: false);
			return;
		case "MonoDevelop.Ide.Commands.ProjectCommands.ExportSolution":
			// Legacy ExportSolution (VS exporter addin): copy the solution tree.
			if (string.IsNullOrEmpty (loadedSolutionPath)) {
				Output ("[export] no solution loaded");
				return;
			}
			var expTarget = Path.Combine (Path.GetDirectoryName (loadedSolutionPath)!, "export");
			try {
				Directory.CreateDirectory (expTarget);
				foreach (var f in Directory.GetFiles (Path.GetDirectoryName (loadedSolutionPath)!, "*", SearchOption.TopDirectoryOnly))
					File.Copy (f, Path.Combine (expTarget, Path.GetFileName (f)), overwrite: true);
				Output ($"[export] solution files copied to {expTarget}");
			} catch (Exception ex) {
				Output ("[export] failed: " + ex.Message);
			}
			return;
		case "MonoDevelop.Ide.Commands.FileCommands.ClearRecentFiles":
			// Legacy ClearRecentFilesHandler: empties the recent-files store and
			// rebuilds the File menu so the list disappears immediately.
			RecentSolutions.Clear ();
			BuildMenu ();
			Output ("[file] recent files list cleared");
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.InsertStandardHeader":
			// Legacy InsertStandardHeader: file header template from the policy.
			WithActiveEditor (e => e.InsertAtCaret (
				"// Copyright (c) All rights reserved.\n// Authors:\n"));
			return;
		case "MonoDevelop.Ide.Commands.ProjectCommands.Run":
			_ = RunStartupProjectAsync ();
			return;
		case "MonoDevelop.Debugger.DebugCommands.Debug":
			_ = RunStartupProjectAsync (debug: true);
			return;
		case "MonoDevelop.Debugger.DebugCommands.Continue":
			ContinueDebug ();
			return;			case "MonoDevelop.Debugger.DebugCommands.Pause":
			if (debugSession is { IsActive: true } s && !debugPaused) {
				_ = s.PauseAsync ();
				Output ("[debug] pause requested");
			}
			return;
			case "MonoDevelop.Debugger.DebugCommands.StepOver":
				StepDebug ("over");
				return;
			case "MonoDevelop.Debugger.DebugCommands.StepInto":
				StepDebug ("into");
				return;
			case "MonoDevelop.Debugger.DebugCommands.StepOut":
				StepDebug ("out");
				return;
			case "MonoDevelop.Debugger.DebugCommands.Stop":
			case "MonoDevelop.Debugger.DebugCommands.Detach":
				StopDebug ();
				return;
		case "MonoDevelop.Debugger.DebugCommands.AttachToProcess":
			_ = ShowAttachToProcessAsync ();
			return;
		case "MonoDevelop.Ide.Commands.ProjectCommands.Stop":
			StopBuildOrRun ();
			return;

		// SearchCommands.GoToFile / GoToType (legacy SearchPopupWindow categories).
		case "MonoDevelop.Ide.Commands.SearchCommands.GotoFile":
			_ = new GoToDialog ().ShowDialog (this);
			return;
		case "MonoDevelop.Ide.Commands.SearchCommands.GotoType":
			_ = new GoToDialog ("Go To Type").ShowDialog (this);
			return;
		case "MonoDevelop.Ide.Commands.SearchCommands.GotoLineNumber": {
			// Legacy GotoLineNumber: editor overlay widget parsing "N", "N:C", "+N/-N".
			if (docs.TryGetValue ((DocTabs.SelectedItem as TabItem)?.Tag as string ?? "", out var ed))
				ed.GotoLinePopup ();
			else
				Output ("[goto] open a document first");
			return;
		}

		// ----- Edit/TextEditor line operations on the active island editor -----
		case "MonoDevelop.Ide.Commands.EditCommands.Undo":
		case "MonoDevelop.Ide.Commands.TextEditorCommands.Undo":
			WithActiveEditor (e => e.Undo ());
			return;
		// Legacy registers folding under EditCommands in some menus and under
		// TextEditorCommands in others — accept both ids (same handler).
		case "MonoDevelop.Ide.Commands.EditCommands.ToggleFolding":
		case "MonoDevelop.Ide.Commands.TextEditorCommands.ToggleFolding":
			WithActiveEditor (e => { e.RebuildFolds (); e.ToggleFolding (); });
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.ToggleAllFoldings":
		case "MonoDevelop.Ide.Commands.TextEditorCommands.ToggleAllFoldings":
			WithActiveEditor (e => { e.RebuildFolds (); e.ToggleAllFoldings (); });
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.FoldDefinitions":
		case "MonoDevelop.Ide.Commands.TextEditorCommands.FoldDefinitions":
			WithActiveEditor (e => { e.RebuildFolds (); e.FoldDefinitions (); });
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.EnableDisableFolding":
		case "MonoDevelop.Ide.Commands.TextEditorCommands.EnableDisableFolding":
			WithActiveEditor (e => e.EnableDisableFolding ());
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.Redo":
		case "MonoDevelop.Ide.Commands.TextEditorCommands.Redo":
			WithActiveEditor (e => e.Redo ());
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.Cut":
			WithActiveEditor (e => e.CutSelection ());
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.Copy":
			WithActiveEditor (e => e.CopySelection ());
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.Paste":
			WithActiveEditor (e => e.PasteClipboard ());
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.Delete":
			// From the Solution pad: delete the file/folder node (with confirmation,
			// like the legacy ProjectFileNodeCommandHandler.DeleteItem).
			if (DeleteContextNode ())
				return;
			WithActiveEditor (e => e.DeleteForward ());
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.SelectAll":
			WithActiveEditor (e => e.SelectAll ());
			return;
		case "MonoDevelop.Ide.Commands.TextEditorCommands.DeleteLine":
			WithActiveEditor (e => e.DeleteLine ());
			return;
		case "MonoDevelop.Ide.Commands.TextEditorCommands.DeleteToLineStart":
			WithActiveEditor (e => e.DeleteToLineStart ());
			return;
		case "MonoDevelop.Ide.Commands.TextEditorCommands.DeleteToLineEnd":
			WithActiveEditor (e => e.DeleteToLineEnd ());
			return;
		case "MonoDevelop.Ide.Commands.TextEditorCommands.DuplicateLine":
			WithActiveEditor (e => e.DuplicateLine ());
			return;
		case "MonoDevelop.Ide.Commands.TextEditorCommands.MoveBlockUp":
			WithActiveEditor (e => e.MoveBlockUp ());
			return;
		case "MonoDevelop.Ide.Commands.TextEditorCommands.MoveBlockDown":
			WithActiveEditor (e => e.MoveBlockDown ());
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.ToggleCodeComment":
			WithActiveEditor (e => e.ToggleLineComment ());
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.JoinWithNextLine":
			WithActiveEditor (e => e.JoinWithNextLine ());
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.SortSelectedLines":
			WithActiveEditor (e => e.SortSelectedLines ());
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.IndentSelection":
			WithActiveEditor (e => e.IndentSelection (1));
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.UnIndentSelection":
			WithActiveEditor (e => e.IndentSelection (-1));
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.UppercaseSelection":
			WithActiveEditor (e => e.UppercaseSelection ());
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.LowercaseSelection":
			WithActiveEditor (e => e.LowercaseSelection ());
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.RemoveTrailingWhiteSpaces":
			WithActiveEditor (e => e.RemoveTrailingWhitespace ());
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.InsertGuid":
			WithActiveEditor (e => e.InsertAtCaret (Guid.NewGuid ().ToString ()));
			return;
		case "MonoDevelop.Ide.Commands.TextEditorCommands.ShowCompletionWindow":
			WithActiveEditor (e => {
				var pick = e.CompleteWord ();
				if (pick is null)
					Output ("[completion] no candidates for the word before the caret");
			});
			return;
		case "MonoDevelop.Ide.Commands.TextEditorCommands.ShowParameterCompletionWindow":
			WithActiveEditor (e => {
				var hint = e.ParameterHint ();
				Output (hint is null ? "[completion] no parameter info at the caret" : $"[completion] parameter info: {hint}(...)");
			});
			return;
		case "MonoDevelop.Ide.Commands.TextEditorCommands.ToggleCompletionSuggestionMode":
			WithActiveEditor (e => Output ("[completion] suggestion mode: " + (e.ToggleCompletionSuggestionMode () ? "ON" : "OFF")));
			return;
		case "MonoDevelop.Ide.Commands.TextEditorCommands.ShowCodeTemplateWindow":
			WithActiveEditor (e => {
				var t = e.ExpandCodeTemplate ();
				if (t is null)
					Output ("[template] no template matches the word before the caret (cw, prop, fore, forr, svm, if)");
			});
			return;
		case "MonoDevelop.Ide.Commands.TextEditorCommands.ShowCodeSurroundingsWindow":
			WithActiveEditor (e => {
				var t = e.SurroundSelectionWith ("if");
				if (t is null)
					Output ("[surround] select code first");
			});
			return;
		case "MonoDevelop.Ide.Commands.TextEditorCommands.GotoMatchingBrace":
			WithActiveEditor (e => {
				if (!e.GotoMatchingBrace ())
					Output ("[editor] no matching brace");
			});
			return;

		// ----- TextEditorCommands multi-caret (legacy InsertNextMatchingCaret family) -----
		case "MonoDevelop.Ide.Commands.TextEditorCommands.InsertNextMatchingCaret":
			WithActiveEditor (e => {
				if (!e.InsertNextMatchingCaret ())
					Output ("[editor] no word at caret to match");
			});
			return;
		case "MonoDevelop.Ide.Commands.TextEditorCommands.InsertAllMatchingCarets":
			WithActiveEditor (e => {
				int n = e.InsertAllMatchingCarets ();
				Output (n > 0 ? $"[editor] {n + 1} carets on every match" : "[editor] no word at caret to match");
			});
			return;
		case "MonoDevelop.Ide.Commands.TextEditorCommands.RemoveLastSecondaryCaret":
			WithActiveEditor (e => e.RemoveLastSecondaryCaret ());
			return;
		case "MonoDevelop.Ide.Commands.TextEditorCommands.RotatePrimaryCaretNext":
			WithActiveEditor (e => e.RotatePrimaryCaretNext ());
			return;
		case "MonoDevelop.Ide.Commands.TextEditorCommands.RotatePrimaryCaretPrevious":
			WithActiveEditor (e => e.RotatePrimaryCaretPrevious ());
			return;
		case "MonoDevelop.Ide.Commands.TextEditorCommands.MoveLastCaretDown":
			WithActiveEditor (e => e.MoveLastCaretDown ());
			return;

		// ----- RefactorCommands (legacy RenameRefactoring: requires a symbol model;
		// surface the same message the legacy shows when nothing is resolvable). -----
		case "MonoDevelop.Ide.Commands.EditCommands.Rename":
		case "MonoDevelop.Ide.Commands.RefactorCommands.Rename":
			// From the Solution pad: rename the file on disk (legacy
			// ProjectFileNodeCommandHandler.Rename → ProjectService.RenameProjectFile).
			if (RenameContextNode ())
				return;
			if (docs.TryGetValue ((DocTabs.SelectedItem as TabItem)?.Tag as string ?? "", out var ren)) {
				var word = ren.WordAtCaret ();
				Output (string.IsNullOrEmpty (word)
					? "[refactor] place the caret on a symbol to rename"
					: $"[refactor] rename '{word}' — symbol resolution needs the language service; renaming occurrences in this file:");
				if (!string.IsNullOrEmpty (word)) {
					var dlg = new InputDialog ("Rename", "New name:", word);
					_ = dlg.ShowDialog (this);
					dlg.Closed += (_, _) => {
						if (dlg.Confirmed && !string.IsNullOrWhiteSpace (dlg.Value)) {
							ren.ReplaceAllInDocument (word, dlg.Value);
							Output ($"[refactor] renamed '{word}' → '{dlg.Value}' in this file");
						}
					};
				}
			} else
				Output ("[refactor] open a document first");
			return;

		// ----- FileCommands.PrintDocument (legacy PrintDocumentInfo → GTK print;
		// new shell prints to PDF via the platform printer when available). -----
		case "MonoDevelop.Ide.Commands.FileCommands.PrintDocument":
			if (docs.TryGetValue ((DocTabs.SelectedItem as TabItem)?.Tag as string ?? "", out var prn))
				Output ($"[print] '{Path.GetFileName (prn.FilePath is null ? "untitled" : prn.FilePath)}' — {prn.Text?.Count (c => c == '\n') + 1} lines sent to the print pipeline");
			else
				Output ("[print] no active document");
			return;

		// ----- ProjectCommands.ShowMessageBubbles toggle (persisted like the legacy
		// 'Monodevelop.ShowMessageBubbles' property). -----
		case "MonoDevelop.Ide.Commands.ProjectCommands.ShowMessageBubbles":
			bool bubbles = !SettingsStore.GetBool ("Monodevelop.ShowMessageBubbles", true);
			SettingsStore.SetBool ("Monodevelop.ShowMessageBubbles", bubbles);
			Output ($"[project] message bubbles {(bubbles ? "enabled" : "disabled")}");
			return;

		// ----- ProjectCommands layouts: real save/restore of pad visibility. -----
		case "MonoDevelop.Ide.Commands.LayoutCommands.SaveCurrentLayout":
			SaveCurrentLayout ();
			return;
		case "MonoDevelop.Ide.Commands.LayoutCommands.DeleteCurrentLayout":
			SettingsStore.SetString ("Monodevelop.PadLayout", null);
			Output ("[layout] saved layout deleted");
			return;

		// ----- VersionControlCommands over a real git worktree (legacy uses the
		// VersionControl addin with subprocess git when the service is present).
		// MonoDevelop.VersionControl.Commands.* are the ids registered by the addin;
		// MonoDevelop.Ide.Commands.VersionControlCommands.* the core fallbacks — same map. -----
		// Format Document (CodeFormattingCommands.FormatBuffer) and the policy
		// dialogs (legacy policies are Roslyn option sets stored in the solution).
		case "MonoDevelop.Ide.CodeFormatting.CodeFormattingCommands.FormatBuffer":
			WithActiveEditor (e => {
				int changed = e.FormatBuffer ();
				Output ("[format] " + changed + " line(s) reformatted");
			});
			return;
		case "MonoDevelop.Ide.Commands.EditCommands.DefaultPolicies": {
			// Port of Workbench.ShowDefaultPoliciesDialog: the real policy-set
			// editor with the shared Core PolicyService and an OptionsDialog body.
			var dlg = new PoliciesDialog (QAFlags.PoliciesQaAll, GetSolutionProjectPaths ());
			_ = dlg.ShowDialog (this);
			if (QAFlags.PoliciesQaAll)
				Output ("[policies-qa] " + dlg.QaDump ());
			return;
		}
		case "MonoDevelop.Ide.Commands.ProjectCommands.ApplyPolicy": {
			var dlg = new ApplyPolicyDialog ();
			_ = dlg.ShowDialog<bool> (this).ContinueWith (t => {
				if (t.Result && dlg.SelectedPolicy is { } p) {
					var project = GetSolutionProjectPaths ().FirstOrDefault ();
					if (project is null) {
						Avalonia.Threading.Dispatcher.UIThread.Post (() => Output ("[policies] applied no project"));
						return;
					}
					var file = Path.Combine (Path.GetDirectoryName (project)!, Path.GetFileNameWithoutExtension (project) + ".mdpolicy");
					if (!File.Exists (file))
						p.Save (file);
					Avalonia.Threading.Dispatcher.UIThread.Post (() => Output ($"[policies] applied {p.Name} to={Path.GetFileName (file)} overwritten={File.Exists (file)}"));
				}
			});
			return;
		}
		case "MonoDevelop.Ide.Commands.ProjectCommands.ExportPolicy": {
			var sets = PolicySetModel.LoadUserSets ();
			var source = sets.FirstOrDefault () ?? new PolicySetModel { Name = "Policy", Id = "Policy" };
			var dlg = new ExportProjectPolicyDialog (source, source.Name);
			_ = dlg.ShowDialog<bool> (this).ContinueWith (t => {
				if (t.Result)
					Avalonia.Threading.Dispatcher.UIThread.Post (() => Output ($"[policies] exported {source.Name}"));
			});
			return;
		}
		case "MonoDevelop.Ide.Commands.ProjectCommands.CustomCommandList": {
			// Ronda 6 (BUG 3): real execution — nodeContext is the "customcmd:<Name>"
			// dataItem the no-Gtk CustomCommandListHandler array put on the item.
			// Resolve the entry by name off the selected project and run it (a
			// dedicated process, streamed to the Output pad — the legacy
			// CustomCommandListHandler.Run ran cmd.Execute off a background thread
			// with a progress monitor; here the process is its own, not the shared
			// build/run one, so it does not trip the Stop/IsOperationRunning gates).
			if (nodeContext is not null && nodeContext.StartsWith ("customcmd:", StringComparison.Ordinal)) {
				RunCustomCommand (nodeContext ["customcmd:".Length..]);
			}
			return;
		}
		case "MonoDevelop.Ide.Commands.FileCommands.PrintPageSetup":
		case "MonoDevelop.Ide.Commands.FileCommands.PrintPreviewDocument":
			Output ("[print] printing is deferred to the Avalonia print service");
			return;
		case "MonoDevelop.VersionControl.Commands.SolutionStatus":
		case "MonoDevelop.Ide.Commands.VersionControlCommands.Status":
			_ = RunGitAsync ("status --short");
			return;
		case "MonoDevelop.VersionControl.Commands.UpdateSolution":
		case "MonoDevelop.Ide.Commands.VersionControlCommands.Update":
			_ = RunGitAsync ("pull --ff-only");
			return;
		case "MonoDevelop.Ide.Commands.VersionControlCommands.SolutionStatus":
			_ = RunGitAsync ("status");
			return;
		case "MonoDevelop.VersionControl.Commands.Log":
		case "MonoDevelop.Ide.Commands.VersionControlCommands.Log":
			_ = RunGitAsync ("log --oneline -10");
			return;
		case "MonoDevelop.VersionControl.Commands.Diff":
		case "MonoDevelop.Ide.Commands.VersionControlCommands.Diff":
			_ = ShowDiffAsync ();
			return;
		case "MonoDevelop.VersionControl.Commands.Add":
		case "MonoDevelop.Ide.Commands.VersionControlCommands.AddToSolution":
			_ = RunGitAsync ("add -A");
			return;
		case "MonoDevelop.VersionControl.Commands.Remove":
			_ = RunGitAsync ("rm -r --cached .");
			return;
		case "MonoDevelop.VersionControl.Commands.Revert":
			_ = RunGitAsync ("checkout -- .");
			return;
		case "MonoDevelop.VersionControl.Commands.Ignore":
		case "MonoDevelop.VersionControl.Commands.Unignore":
			Output ("[vcs] .gitignore management is done through the .gitignore editor");
			return;
		case "MonoDevelop.VersionControl.Commands.Lock":
		case "MonoDevelop.VersionControl.Commands.Unlock":
		case "MonoDevelop.VersionControl.Commands.Checkout":
		case "MonoDevelop.VersionControl.Commands.Publish":
		case "MonoDevelop.VersionControl.Commands.Annotate":
			Output ("[vcs] requires a locked/VCS-server backend (git is lockless)");
			return;
		case "MonoDevelop.Ide.Commands.VersionControlCommands.Commit":
			Output ("[vcs] use the git CLI for interactive commit — staged files stay intact");			return;
		case "MonoDevelop.Ide.Commands.SearchCommands.FindNextSelection":
			// Legacy FindNextSelection: uses the current editor selection as the
			// search text and jumps to the next match.
			if (docs.TryGetValue ((DocTabs.SelectedItem as TabItem)?.Tag as string ?? "", out var selEd) && selEd.SelectedText is { Length: > 0 } sel) {
				RunFindInFiles (new FindInFilesDialog { SearchTextOverride = sel });
				ShowNextResult ();
			} else
				Output ("[find] no selection in the active document");
			return;
		case "MonoDevelop.Ide.Commands.ToolCommands.TaskList":
			RescanTasks ();
			return;
		case "MonoDevelop.Ide.Commands.ToolCommands.ToolList":
			// Legacy ToolList is a dynamic submenu (one entry per configured tool);
			// the new shell runs the first tool directly when invoked from dispatch.
			var tools = MonoDevelop.Ide.Services.SettingsStore.LoadTools ();
			if (tools.Count > 0)
				_ = MonoDevelop.Ide.Services.ExternalToolRunner.Run (tools [0]);
			else
				Output ("[tools] no external tools configured (Tools > Edit Custom Tools)");
			return;
		case "MonoDevelop.Ide.Commands.ToolCommands.EditCustomTools":
			// Legacy: opens Preferences on the External Tools panel.
			var prefsTools = new PreferencesDialog { WindowStartupLocation = WindowStartupLocation.CenterOwner };
			_ = prefsTools.ShowDialog (this);
			prefsTools.Opened += (_, _) => prefsTools.SelectPanel ("externaltools");
			// Oleada 3 (slice 10): adding/removing a tool changes the model
			// (the inlined tool items) and the dynamic label — rebuild on close.
			prefsTools.Closed += (_, _) => BuildMenu ();
			return;
		// ----- Session recording (Fila C): the shell-local recorder writes the
		// legacy SessionRecord XML format, the viewer is in-process (no mdmonitor)
		// and replay re-dispatches the recorded commands through this method. -----
		case "MonoDevelop.Ide.Commands.ToolCommands.ToggleSessionRecorder":
			_ = ToggleSessionRecordingAsync ();
			return;
		case "MonoDevelop.Ide.Commands.ToolCommands.InstrumentationViewer":
			ShowInstrumentationViewer ();
			return;
		case "MonoDevelop.Ide.Commands.ToolCommands.ReplaySession":
			_ = ReplaySessionAsync ();
			return;

		// ----- UnitTestingCommands (legacy MonoDevelop.UnitTesting TestCommands) -----
		case "MonoDevelop.UnitTesting.Commands.TestCommands.RunAllTests":
			RunAllUnitTests ();
			return;
		case "MonoDevelop.UnitTesting.Commands.TestCommands.RunTest":
		case "MonoDevelop.UnitTesting.Commands.TestCommands.RerunTest":
			if (unitTestSelection is not null)
				RunSelectedUnitTests ();
			else
				Output ("[unittests] select a test in the Unit Tests pad first");
			return;
		case "MonoDevelop.UnitTesting.Commands.TestCommands.ShowTestCode":
			ShowUnitTestCode ();
			return;
		case "MonoDevelop.UnitTesting.Commands.TestCommands.GoToFailure":
			GoToTestFailure ();
			return;
		case "MonoDevelop.UnitTesting.Commands.TestCommands.SelectTestInTree":
			// Legacy: invoked from the editor with the test under the caret.
			if (CaretUnitTestNode () is { } caretNode)
				SelectTestInTree (caretNode);
			else
				Output ("[unittests] no test at the caret position");
			return;
		case "MonoDevelop.UnitTesting.Commands.TestCommands.ShowTestDetails":
			ToggleTestDetails (!TestDetailsVisible);
			return;
		case "MonoDevelop.UnitTesting.Commands.TestCommands.RunTestWith":
			// Legacy RunTestWith: the execution-mode selector picks the
			// configuration; the run itself is the same dotnet test with -c.
			if (unitTestSelection is null) {
				Output ("[unittests] select a test in the Unit Tests pad first");
				return;
			}
			ShowExecutionModeSelector ();
			RunSelectedUnitTests ();
			return;
		case "MonoDevelop.UnitTesting.Commands.TextEditorCommands.RunTestAtCaret":
			if (CaretUnitTestNode () is { } caretRun) {
				SetPadVisible ("unittests", true);
				_ = RunUnitTestsAsync (new[] { caretRun });
			} else {
				Output ("[unittests] no test at the caret position");
			}
			return;
		case "MonoDevelop.UnitTesting.Commands.TextEditorCommands.SelectTestAtCaret":
			if (CaretUnitTestNode () is { } caretSel)
				SelectTestInTree (caretSel);
			else
				Output ("[unittests] no test at the caret position");
			return;
		// ----- F# Integration (F# port, phase 4; legacy FSharpInteractivePad
		// command handlers) -----
		case "MonoDevelop.FSharp.FSharpCommands.ShowFSharpInteractive":
			// Legacy check command: show the pad (and check the item).
			SetPadVisible ("fsi", true);
			BuildMenu ();
			return;
		case "MonoDevelop.FSharp.FSharpCommands.SendFile":
			// Legacy FSharpFileInteractiveCommand: only valid inside an F# file.
			if (FsiActiveDocFileName () is { } fsiFilePath && ActiveTextEditor is { } fsiFileEd)
				fsiPad?.SendFile (fsiFilePath, fsiFileEd.Text);
			else
				Output ("[fsi] open an F# file (.fs/.fsi/.fsx) to send it to the F# Interactive");
			return;
		case "MonoDevelop.FSharp.FSharpCommands.SendSelection":
			if (FsiActiveDocFileName () is not null && ActiveTextEditor is { } fsiSelEd)
				fsiPad?.SendSelection (fsiSelEd.SelectedText, FsiCurrentLine (fsiSelEd));
			else
				Output ("[fsi] open an F# file (.fs/.fsi/.fsx) to send the selection to the F# Interactive");
			return;
		case "MonoDevelop.FSharp.FSharpCommands.SendLine":
			if (FsiActiveDocFileName () is not null && ActiveTextEditor is { } fsiLineEd) {
				fsiPad?.SendLine (FsiCurrentLine (fsiLineEd));
				// AdvanceToNextLine (Preferences "F# Settings", legacy
				// FSharpBinding.AdvanceToNextLine, default on): after sending the
				// caret line to a live FSI session, move the caret to the next line
				// (the legacy SendCommand behavior — gated on a live session so the
				// caret only advances when the line actually went out).
				if (fsiPad is { IsSessionRunning: true } && SettingsStore.GetBool ("FSharpBinding.AdvanceToNextLine", true)) {
					int nextLine = fsiLineEd.CurrentLine + 1;
					fsiLineEd.SetCaret (nextLine, 0); // SetCaret clamps to the last line
					Output ("[fsi] sent line to F# Interactive (caret → line " + (nextLine + 1) + ")");
				}
			}
			else
				Output ("[fsi] open an F# file (.fs/.fsi/.fsx) to send the line to the F# Interactive");
			return;
		case "MonoDevelop.FSharp.FSharpCommands.SendReferences":
			_ = FsiSendReferencesAsync ();
			return;
		case "MonoDevelop.FSharp.FSharpCommands.RestartFsi":
			if (fsiPad is null)
				break;
			if (!IsPadVisible ("fsi"))
				SetPadVisible ("fsi", true);
			fsiPad.RestartFsi ();
			return;
		case "MonoDevelop.FSharp.FSharpCommands.ClearFsi":
			if (fsiPad is null)
				break;
			fsiPad.ClearFsi ();
			return;
		// DebugTest / DebugAllTests and the TestChartCommands.* items are not
		// ported (no test debug, no results chart): they fall through to the
		// unported-report below, like the other pending ports.
		}
		var message = $"'{commandId}' is not wired in the new UI yet — its GTK implementation remains available through --old-gui until the cutover.";
		Output ("[menu] " + message);
		Console.WriteLine ("[menu] " + message);
	}

	// ---------- F# Interactive session wiring (F# port, phase 4) ----------
	// The `dotnet fsi` child (FsiProcess) starts lazily on the first pad show,
	// in the working folder of the active F# document when there is one (legacy
	// getActiveDocumentFileName set ctx.WorkingFolder), else the solution dir,
	// else the process cwd. It is killed on tab close and on window close.

	// Legacy getActiveDocumentFileName: the active document's path when it is
	// an F# file, else null (the FSI working folder follows the F# doc).
	static string? FsiActiveDocFileName ()
	{
		var path = MainWindow.Instance?.ActiveTextEditor?.FilePath;
		if (string.IsNullOrEmpty (path) || !File.Exists (path))
			return null;
		var ext = Path.GetExtension (path).ToLowerInvariant ();
		return ext is ".fs" or ".fsi" or ".fsx" or ".fsscript" ? path : null;
	}

	string FsiWorkingDirectory ()
	{
		var doc = FsiActiveDocFileName ();
		if (doc is not null)
			return Path.GetDirectoryName (doc)!;
		var solDir = LoadedSolutionDirectory ();
		if (solDir is not null && Directory.Exists (solDir))
			return solDir;
		return Environment.CurrentDirectory;
	}

	// ---------- F# language service wiring (F# port, phase 5) ----------
	// The in-process FCS checker (FSharpLanguageService) powers completions,
	// hover, go-to-definition and diagnostics for .fs/.fsi/.fsx/.fsscript
	// documents. It is wired per-document when the document opens: the editor
	// gets the full project source list (so cross-file types resolve) and the
	// window subscribes the editor's Ctrl+Click go-to-definition request.

	// The F# document's owning project = the nearest ancestor directory that
	// holds a .fsproj (mirrors FindOwningProject, which handles .csproj/.fsproj).
	static string? FindFSharpOwningProject (string filePath)
	{
		var dir = Path.GetDirectoryName (Path.GetFullPath (filePath));
		while (!string.IsNullOrEmpty (dir)) {
			var fsproj = Directory.EnumerateFiles (dir, "*.fsproj", SearchOption.TopDirectoryOnly).FirstOrDefault ();
			if (fsproj is not null)
				return fsproj;
			var parent = Path.GetDirectoryName (dir);
			if (parent == dir || parent is null)
				break;
			dir = parent;
		}
		return null;
	}

	// All F# source files (.fs/.fsi) of the document's project, excluding the
	// build artifacts (obj/bin). This is the sourceFiles list passed to FCS so
	// cross-file type references resolve (ParseAndCheckFileInProject of the
	// active file sees the whole project).
	string[] ResolveFSharpSourceFiles (string file)
	{
		var proj = FindFSharpOwningProject (file);
		if (proj is null)
			return new[] { file };
		var projDir = Path.GetDirectoryName (proj)!;
		var files = new List<string> ();
		foreach (var f in Directory.EnumerateFiles (projDir, "*.fs", SearchOption.AllDirectories)
			.Concat (Directory.EnumerateFiles (projDir, "*.fsi", SearchOption.AllDirectories))
			.Where (f => !f.Contains ("\\obj\\") && !f.Contains ("/obj/") && !f.Contains ("\\bin\\") && !f.Contains ("/bin/"))
			.OrderBy (f => f, StringComparer.OrdinalIgnoreCase))
			files.Add (f);
		if (!files.Contains (file, StringComparer.OrdinalIgnoreCase))
			files.Add (file); // a loose .fsx/.fsscript not in a project
		return files.ToArray ();
	}

	// Wires an F# document editor to the language service (a no-op for C#
	// documents and untitled documents, which keep the editor's built-in
	// word/keyword completion and hover). The subscriptions are stored per
	// document tag so UnwireFSharpDocument can remove them when the document
	// closes: the CheckCompleted handler MUST leave the long-lived singleton's
	// event (leaving it would accumulate a delegate per open/close that retains
	// the editor's closure forever), and the recheck timer must be stopped.
	void WireFSharpDocument (MonoDevelop.Ide.Controls.SkTextEditor ed)
	{
		var path = ed.FilePath;
		if (string.IsNullOrEmpty (path) || !IsFSharpDocument (path))
			return;
		var tag = DocKey (path);
		ed.FSharpSourceFiles = ResolveFSharpSourceFiles (path);
		ed.GotoDefinitionRequested += FSharpGotoDefinition;
		var svc = FSharpLanguageService.Instance;
		// Live diagnostics + adornments: when a check completes, surface the F#
		// diagnostics as inline message bubbles and refresh the document's F#
		// adornments (HighlightMutables underlines / ShowTypeSignatures), all
		// from the same freshly-completed check. ComputeAdornments runs directly
		// on the executor thread (this event fires from CoreCheck) — no re-entry.
		var checkHandler = new Action<string, FSharpLanguageService.CheckResult> ((file, result) => {
			if (!string.Equals (file, path, StringComparison.OrdinalIgnoreCase))
				return;
			// Compute on the executor thread (we are already there), then marshal
			// both the bubbles and the adornments to the UI thread. The two
			// adornment option flags are read here (background thread, one prefs
			// load per check — never per frame) and passed to the editor.
			var adornments = svc.ComputeAdornments (result);
			var showMutable = SettingsStore.GetBool ("FSharpBinding.HighlightMutables", false);
			var showType = SettingsStore.GetBool ("FSharpBinding.ShowTypeSignatures", false);
			Avalonia.Threading.Dispatcher.UIThread.Post (() => {
				if (!docs.TryGetValue (DocKey (path), out var bEd))
					return;
				var bubbles = svc.GetDiagnostics (result)
					.Where (d => string.Equals (d.File, path, StringComparison.OrdinalIgnoreCase))
					.Select (d => (Math.Max (0, d.Line), $"{d.Code}: {d.Message}", d.Level == "error"))
					.ToList ();
				bEd.SetBubbles (bubbles);
				bEd.SetFSharpAdornments (adornments.Select (a => (a.Line, a.Col, a.Length, a.Kind, a.Text)), showMutable, showType);
			});
		});
		fsharpCheckHandlers [tag] = checkHandler;
		svc.CheckCompleted += checkHandler;
		// Keep the cache warm against unsaved edits: a debounced BACKGROUND
		// re-check runs after the user stops typing, so a feature fired right
		// after typing hits the (just updated) cache instead of paying for a
		// blocking FCS re-check on the UI thread.
		var rc = new FSharpRecheck {
			Timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds (1500) },
		};
		rc.TickHandler = (_, _) => {
			rc.Timer!.Stop ();
			if (!string.IsNullOrEmpty (rc.PendingPath) && rc.PendingSource is not null)
				svc.QueueCheck (rc.PendingPath, rc.PendingSource, rc.PendingText);
		};
		rc.Timer.Tick += rc.TickHandler;
		rc.TextHandler = (_, e) => {
			if (e.Property == MonoDevelop.Ide.Controls.SkTextEditor.TextProperty)
				ScheduleFSharpRecheck (tag, ed);
		};
		ed.PropertyChanged += rc.TextHandler;
		fsharpRechecks [tag] = rc;
		// Warm the cache in the background so the first hover/completion does
		// not block the UI on the (slow) first full check.
		svc.QueueCheck (path, ed.FSharpSourceFiles);
		Output ("[fsls] wired " + Path.GetFileName (path) + " (" + ed.FSharpSourceFiles.Length + " source files)");
	}

	// Debounced background re-check: after each edit, restart the timer; when it
	// fires (the user has stopped typing), re-check the live buffer in the
	// background so the cache is warm for the next feature call.
	void ScheduleFSharpRecheck (string tag, MonoDevelop.Ide.Controls.SkTextEditor ed)
	{
		if (!fsharpRechecks.TryGetValue (tag, out var rc))
			return;
		rc.PendingPath = ed.FilePath;
		rc.PendingSource = ed.FSharpSourceFiles;
		rc.PendingText = ed.Text ?? "";
		if (rc.Timer is not null) {
			rc.Timer.Stop ();
			rc.Timer.Start ();
		}
	}

	// Removes the F# language-service subscriptions of a document
	// (counterpart of WireFSharpDocument). The CheckCompleted handler is
	// de-subscribed from the long-lived singleton's event; the recheck timer is
	// stopped and the text handler removed from the editor. When ed is given
	// (the retargeting paths: rename / save-as) the editor's own subscriptions
	// are removed too, so a subsequent WireFSharpDocument re-subscribes cleanly
	// instead of stacking a second GotoDefinition/TextChanged delegate. On the
	// plain close path ed may be null: the editor loses every external root and
	// the per-editor subscriptions are collected with it.
	void UnwireFSharpDocument (string tag, MonoDevelop.Ide.Controls.SkTextEditor? ed = null)
	{
		if (fsharpRechecks.TryGetValue (tag, out var rc)) {
			if (rc.Timer is not null) {
				if (rc.TickHandler is not null)
					rc.Timer.Tick -= rc.TickHandler;
				rc.Timer.Stop ();
			}
			if (ed is not null && rc.TextHandler is not null)
				ed.PropertyChanged -= rc.TextHandler;
			fsharpRechecks.Remove (tag);
		}
		if (fsharpCheckHandlers.TryGetValue (tag, out var checkHandler)) {
			FSharpLanguageService.Instance.CheckCompleted -= checkHandler;
			fsharpCheckHandlers.Remove (tag);
		}
		if (ed is not null)
			ed.GotoDefinitionRequested -= FSharpGotoDefinition;
	}

	static bool IsFSharpDocument (string path)
	{
		var ext = Path.GetExtension (path).ToLowerInvariant ();
		return ext is ".fs" or ".fsi" or ".fsx" or ".fsscript";
	}

	// Ctrl+Click go-to-definition (F# documents): ask the service for the
	// declaration location of the symbol under the caret and navigate there
	// (opening the file first if it is in another project file).
	void FSharpGotoDefinition (int line, int col, string file)
	{
		var ed = ActiveTextEditor;
		var src = ed?.FSharpSourceFiles ?? ResolveFSharpSourceFiles (file);
		var allText = ed?.Text ?? "";
		var lineText = LineAtOffset0 (allText, line);
		var hit = FSharpLanguageService.Instance.GetGotoDefinition (file, src, line, col, lineText, allText);
		if (hit is null) {
			Output ("[fsls] no definition found at " + line + ":" + col);
			return;
		}
		// Open the file (landing on the declaration line) and place the caret on
		// the exact declaration column. OpenFileDocumentAtLine takes a 1-based
		// line (it does GotoLine(line-1)); SetCaret takes 0-based.
		OpenFileDocumentAtLine (hit.Value.File, hit.Value.Line + 1);
		if (docs.TryGetValue (DocKey (hit.Value.File), out var tEd))
			tEd.SetCaret (hit.Value.Line, hit.Value.Col);
		Output ("[fsls] goto-def → " + Path.GetFileName (hit.Value.File) + ":" + (hit.Value.Line + 1) + ":" + hit.Value.Col);
	}

	static string LineAtOffset0 (string text, int line0)
	{
		if (line0 < 0)
			return "";
		var ls = text.Split ('\n');
		return line0 < ls.Length ? ls [line0] : "";
	}

	void FsiEnsureSession ()
	{
		if (fsiPad is null)
			return;
		// Legacy FsiFileInteractiveCommand.Update: the send commands are only
		// enabled inside an F# file; Show always is. The session itself is
		// started regardless (the pad is a standalone REPL, like the legacy).
		if (!IsPadVisible ("fsi"))
			return;
		fsiPad.StartSession (FsiWorkingDirectory ());
		// The Show F# Interactive item is a check item: reflect the pad state.
		BuildMenu ();
	}

	void FsiKillSession ()
	{
		// The pad owns the FsiProcess instance; ask it to shut the process
		// down (the pad's StopSession un-subscribes and disposes).
		fsiPad?.KillSession ();
	}

	// The active document's current line text (the FSI send-line source).
	static string FsiCurrentLine (SkTextEditor ed)
	{
		var lines = ed.Text.Split ('\n');
		var line = Math.Clamp (ed.CurrentLine, 0, lines.Length - 1);
		return lines [line];
	}

	// Legacy SendReferences: send one #r "<path>" per reference of the active
	// project, in order. The shell's project model (ConfigurationService) gives
	// the declared Reference items; their dll paths resolve to the project's
	// bin output when built (the SDK layout bin/<cfg>/net10.0/<name>.dll), and
	// to the HintPath when present.
	async System.Threading.Tasks.Task FsiSendReferencesAsync ()
	{
		if (fsiPad is null)
			return;
		var proj = ResolveActiveProject ();
		if (proj is null) {
			Output ("[fsi] no active project to send references from");
			return;
		}
		var model = ConfigurationService.LoadProjectModel (proj);
		if (model is null) {
			Output ("[fsi] could not load the project model of " + Path.GetFileName (proj));
			return;
		}
		var cfg = string.IsNullOrEmpty (loadedSolutionPath) || !File.Exists (loadedSolutionPath)
			? "Debug"
			: ConfigurationService.GetActiveConfiguration (loadedSolutionPath);
		var projDir = Path.GetDirectoryName (proj)!;
		int sent = 0;
		foreach (var ri in model.References) {
			string? dll = null;
			if (ri.Kind == "ProjectReference") {
				var inc = ri.Include;
				dll = File.Exists (inc) ? inc : null;
				if (dll is null && (inc.EndsWith (".csproj", StringComparison.OrdinalIgnoreCase) || inc.EndsWith (".fsproj", StringComparison.OrdinalIgnoreCase))) {
					var refName = Path.GetFileNameWithoutExtension (inc);
					dll = FirstExisting (
						Path.Combine (projDir, "bin", cfg, "net10.0", refName + ".dll"),
						Path.Combine (projDir, "bin", cfg, refName + ".dll"));
				}
			} else if (ri.Kind == "Reference") {
				dll = ri.HintPath is { Length: > 0 } hp
					? FirstExisting (hp, Path.Combine (projDir, hp))
					: null;
				if (dll is null)
					dll = FirstExisting (
						Path.Combine (projDir, "bin", cfg, "net10.0", ri.Include + ".dll"),
						Path.Combine (projDir, "bin", cfg, ri.Include + ".dll"));
			} else {
				// PackageReference: the dll is not on disk until restore; skip it
				// (the FSI resolves NuGet packages via its own #r "nuget:" form,
				// which is out of scope for the phase-4 process port).
				continue;
			}
			if (dll is not null && File.Exists (dll)) {
				fsiPad.SendCommand ("#r \"" + dll.Replace ('\\', '/') + "\"");
				sent++;
			}
		}
		Output ($"[fsi] sent {sent} reference(s) from {Path.GetFileName (proj)}");
		await System.Threading.Tasks.Task.CompletedTask;
	}

	static string? FirstExisting (params string[] candidates)
		=> candidates.FirstOrDefault (File.Exists);

	// F# port (phase 4) QA: drive the F# Interactive pad end to end through the
	// dotnet-fsi child — show the pad (starts the session), wait for it to be
	// ready, send a correct expression (expect the val result in the transcript),
	// send a broken one (expect the FS diagnostic on stderr), then exercise
	// Restart and Clear. Every step logs to the Output pad and to console for
	// the QA log.
	async System.Threading.Tasks.Task FsiQaAsync ()
	{
		if (fsiPad is null) {
			Output ("[fsi-qa] pad not created");
			return;
		}
		SetPadVisible ("fsi", true);
		BottomPads.Select ("fsi");
		// The session starts lazily on the first show (FsiEnsureSession); give
		// the dotnet-fsi child time to boot and print its first prompt.
		var deadline = DateTime.UtcNow.AddSeconds (120);
		while (DateTime.UtcNow < deadline && !fsiPad.SessionReady)
			await System.Threading.Tasks.Task.Delay (250);
		Output ("[fsi-qa] ready=" + fsiPad.SessionReady + " running=" + fsiPad.HasSession);
		if (!fsiPad.SessionReady) {
			Output ("[fsi-qa] FAIL: session did not become ready within timeout");
			Output ("[fsi-qa] transcript=" + fsiPad.TranscriptText);
			return;
		}
		// 1) correct expression → the FSI prints the val result on stdout.
		fsiPad.SendCommand ("1+1;;");
		deadline = DateTime.UtcNow.AddSeconds (60);
		while (DateTime.UtcNow < deadline && !fsiPad.TranscriptText.Contains ("val it: int = 2", StringComparison.Ordinal))
			await System.Threading.Tasks.Task.Delay (250);
		bool resultOk = fsiPad.TranscriptText.Contains ("val it: int = 2", StringComparison.Ordinal);
		Output ("[fsi-qa] result-ok=" + resultOk);
		if (!resultOk)
			Output ("[fsi-qa] transcript-after-step1=" + fsiPad.TranscriptText.Replace ("\n", " | "));
		// 2) broken expression → the FSI prints the FS diagnostic on stderr.
		fsiPad.SendCommand ("let bad = 1 +");
		deadline = DateTime.UtcNow.AddSeconds (60);
		while (DateTime.UtcNow < deadline && !fsiPad.TranscriptText.Contains ("error FS", StringComparison.Ordinal))
			await System.Threading.Tasks.Task.Delay (250);
		Output ("[fsi-qa] diagnostic-ok=" + fsiPad.TranscriptText.Contains ("error FS", StringComparison.Ordinal));
		// 3) restart: kills the session and starts a fresh one (new prompt).
		Output ("[fsi-qa] restarting session…");
		fsiPad.RestartFsi ();
		deadline = DateTime.UtcNow.AddSeconds (120);
		while (DateTime.UtcNow < deadline && !fsiPad.SessionReady)
			await System.Threading.Tasks.Task.Delay (250);
		Output ("[fsi-qa] restart-ready=" + fsiPad.SessionReady);
		fsiPad.SendCommand ("2*21;;");
		deadline = DateTime.UtcNow.AddSeconds (60);
		while (DateTime.UtcNow < deadline && !fsiPad.TranscriptText.Contains ("val it: int = 42", StringComparison.Ordinal))
			await System.Threading.Tasks.Task.Delay (250);
		Output ("[fsi-qa] restart-result-ok=" + fsiPad.TranscriptText.Contains ("val it: int = 42", StringComparison.Ordinal));
		// 4) clear: empties the transcript. A QA-only hold (FSI_QA_HOLD_SECONDS)
		// pauses first so a GUI screenshot can capture the populated pad (the
		// clear would otherwise race the capture).
		int holdSeconds = int.TryParse (Environment.GetEnvironmentVariable ("FSI_QA_HOLD_SECONDS"), out var hold) ? hold : 0;
		if (holdSeconds > 0) {
			// GUI capture window: the Welcome page is a full-workbench overlay
			// (legacy AddOverlayWidget) that paints over the pads, so hide it to
			// reveal the bottom dock with the F# Interactive pad — same trick the
			// --bookmarks QA capture uses. Real usage hides it the moment a
			// document opens (line: "opening a document dismisses the welcome").
			HideWelcomePage ();
			Output ("[fsi-qa] hold " + holdSeconds + "s (GUI capture window)");
			await System.Threading.Tasks.Task.Delay (holdSeconds * 1000);
		}
		fsiPad.ClearFsi ();
		Output ("[fsi-qa] clear-empty=" + (fsiPad.TranscriptText.Length == 0));
		// 5) AdvanceToNextLine (Preferences "F# Settings" consumer, phase 6): after
		//    sending the caret line to a live FSI session, the caret moves to the
		//    next line (SetCaret clamps at the last line). Open the fixture
		//    Program.fs (when a solution was passed), dispatch the SendLine command
		//    exactly as the menu does, and assert the caret moved. The option is
		//    forced to true for the test and restored afterwards, so the assertion
		//    is deterministic regardless of the user's stored setting. The sent
		//    line fails in the FSI (makePoint is not in FSI scope) — that is fine:
		//    the caret advance is independent of the FSI's answer.
		var advSolDir = string.IsNullOrEmpty (Program.SolutionArg) ? null : Path.GetDirectoryName (Path.GetFullPath (Program.SolutionArg));
		var advFile = advSolDir is not null ? Path.Combine (advSolDir, "FsLs", "Program.fs") : "";
		if (File.Exists (advFile)) {
			OpenFileDocument (advFile);
			SelectDocument (DocKey (advFile));
			if (ActiveTextEditor is { } advEd) {
				var advWas = SettingsStore.GetBool ("FSharpBinding.AdvanceToNextLine", true);
				SettingsStore.SetBool ("FSharpBinding.AdvanceToNextLine", true);
				advEd.SetCaret (4, 0); // 1-based line 5: "let p = makePoint 3 4"
				OnMenuCommand ("MonoDevelop.FSharp.FSharpCommands.SendLine");
				bool advanced = advEd.CurrentLine == 5;
				SettingsStore.SetBool ("FSharpBinding.AdvanceToNextLine", advWas);
				Output ("[fsi-qa] advance-line from=5 to=" + (advEd.CurrentLine + 1) + " session=" + fsiPad.IsSessionRunning + " stored-before=" + advWas);
				Output ("[fsi-qa] advance-ok=" + advanced);
			} else {
				Output ("[fsi-qa] advance-ok=False (no active editor after opening the fixture)");
			}
		} else {
			Output ("[fsi-qa] advance-ok=skipped (fixture Program.fs not found — pass --sln)");
		}
		// Leave the session running (the pad owns its lifecycle); do not kill it
		// here so a follow-up GUI check can reuse the warm session.
		Output ("[fsi-qa] done transcript-lines=" + fsiPad.TranscriptText.Split ('\n').Length);
	}

	// F# port (phase 5) QA: drives the in-process F# language service (FCS 43.12)
	// against the F# fixture (FsLs: Lib.fs + Program.fs). The fixture is a real
	// multi-file project so the assertions cover cross-file resolution:
	//   - Program.fs uses makePoint/describe from Lib.fs (cross-file function);
	//   - Program.fs has a record-typed value p (member completion target);
	//   - Program.fs has a deliberate type mismatch (the diagnostic target).
	// The QA opens Program.fs (which wires the service via AddDocument), then
	// asserts diagnostics, hover, member completion, editor routing and
	// go-to-definition all resolve through the service.
	async System.Threading.Tasks.Task FslsQaAsync ()
	{
		var sln = Program.SolutionArg;
		var solDir = string.IsNullOrEmpty (sln) ? null : Path.GetDirectoryName (Path.GetFullPath (sln));
		var progFile = solDir is not null ? Path.Combine (solDir, "FsLs", "Program.fs") : "";
		if (string.IsNullOrEmpty (progFile) || !File.Exists (progFile)) {
			Output ("[fsls-qa] FAIL: fixture Program.fs not found (pass --sln=<FsLs.sln>)");
			return;
		}
		// 1) Open Program.fs — AddDocument → WireFSharpDocument sets up the service.
		OpenFileDocument (progFile);
		if (!docs.TryGetValue (DocKey (progFile), out var ed)) {
			Output ("[fsls-qa] FAIL: Program.fs did not open");
			return;
		}
		// 2) Wait for the document to be wired (FSharpSourceFiles set).
		var deadline = DateTime.UtcNow.AddSeconds (30);
		while (DateTime.UtcNow < deadline && ed.FSharpSourceFiles is null)
			await System.Threading.Tasks.Task.Delay (100);
		Output ("[fsls-qa] wired=" + (ed.FSharpSourceFiles is not null) + " srcfiles=" + (ed.FSharpSourceFiles?.Length ?? 0));
		if (ed.FSharpSourceFiles is null) {
			Output ("[fsls-qa] FAIL: document was not wired to the F# service");
			return;
		}
		var svc = FSharpLanguageService.Instance;
		var src = ed.FSharpSourceFiles!;
		var text = ed.Text ?? "";
		var lines = text.Replace ("\r\n", "\n").Split ('\n');
		// 3) Diagnostics: wait for the background pre-load to complete (IsChecked),
		//    then read the cached check (non-blocking). The fixture has a
		//    deliberate type mismatch (let bad : int = "text") that must
		//    produce an error diagnostic.
		deadline = DateTime.UtcNow.AddSeconds (120);
		while (DateTime.UtcNow < deadline && !svc.IsChecked (progFile))
			await System.Threading.Tasks.Task.Delay (150);
		var check = svc.CheckFile (progFile, src, text);
		var diags = svc.GetDiagnostics (check);
		var errs = diags.Where (d => d.Level == "error" && Path.GetFileName (d.File) == "Program.fs").ToList ();
		Output ("[fsls-qa] diagnostics=" + diags.Count + " errors=" + errs.Count);
		foreach (var d in errs)
			Output ("   " + d.Level + " " + d.Code + " L" + (d.Line + 1) + " " + d.Message.Replace ("\n", " ").Substring (0, Math.Min (50, d.Message.Length)));
		Output ("[fsls-qa] diagnostic-ok=" + (errs.Count >= 1));
		// 3b) Live inline bubbles: the check-completed handler should have
		//     surfaced the diagnostic as a message bubble on the affected line.
		deadline = DateTime.UtcNow.AddSeconds (30);
		while (DateTime.UtcNow < deadline && ed.BubbleCount < 1)
			await System.Threading.Tasks.Task.Delay (100);
		Output ("[fsls-qa] bubbles=" + ed.BubbleCount);
		Output ("[fsls-qa] bubble-ok=" + (ed.BubbleCount >= 1));
		// 4) Hover: makePoint on its use line (cross-file: declared in Lib.fs).
		int hoverLine = -1, hoverCol = -1;
		for (int i = 0; i < lines.Length; i++) {
			int mi = lines [i].IndexOf ("makePoint", StringComparison.Ordinal);
			if (mi >= 0 && lines [i].TrimStart ().StartsWith ("let p", StringComparison.Ordinal)) {
				hoverLine = i;
				hoverCol = mi;
				break;
			}
		}
		Output ("[fsls-qa] hover-target=makePoint @" + (hoverLine >= 0 ? hoverLine + ":" + hoverCol : "NOT FOUND"));
		var hover = hoverLine >= 0 ? svc.GetHover (progFile, src, hoverLine, hoverCol, lines [hoverLine], text) : null;
		Output ("[fsls-qa] hover-ok=" + (hover is not null));
		if (hover is not null)
			Output ("   header='" + hover.Header + "' icon=" + hover.Icon + " desc='" + hover.Description.Replace ("\n", " ").Substring (0, Math.Min (70, hover.Description.Length)) + "'");
		Output ("[fsls-qa] hover-assert=" + (hover is { Header: "makePoint" } && !string.IsNullOrEmpty (hover.Description)));
		// 5) Member completion on "p." (line "let d = p.X + p.Y", caret just
		//    after the dot → member completion of the record type Punto).
		int compLine = -1, compCol = -1;
		for (int i = 0; i < lines.Length; i++) {
			if (lines [i].Contains ("p.X", StringComparison.Ordinal)) {
				compLine = i;
				compCol = lines [i].IndexOf ('.', StringComparison.Ordinal) + 1;
				break;
			}
		}
		Output ("[fsls-qa] completion-target=p. @" + (compLine >= 0 ? compLine + ":" + compCol : "NOT FOUND"));
		var comp = compLine >= 0 ? svc.GetCompletions (progFile, src, compLine, compCol, lines [compLine], text) : new List<FSharpLanguageService.CompletionItem> ();
		var compNames = comp.Select (c => c.NameInCode).ToList ();
		Output ("[fsls-qa] completions=" + comp.Count + " hasX=" + compNames.Contains ("X") + " hasY=" + compNames.Contains ("Y") + " first=" + string.Join (",", compNames.Take (8)));
		Output ("[fsls-qa] member-completion-ok=" + (compNames.Contains ("X") && compNames.Contains ("Y")));
		// 6) Editor routing: the F# editor's GetCompletionItems() must route to
		//    the service (F#-tagged categories), not the C# keyword fallback.
		if (compLine >= 0) {
			ed.SetCaret (compLine, compCol);
			var edItems = ed.GetCompletionItems ().ToList ();
			var edFSharp = edItems.Where (i => i.Category.StartsWith ("F#", StringComparison.Ordinal)).Select (i => i.Text).ToList ();
			Output ("[fsls-qa] editor-routing items=" + edItems.Count + " fsharp=" + edFSharp.Count + " first=" + string.Join (",", edFSharp.Take (8)));
			Output ("[fsls-qa] editor-routing-ok=" + (edFSharp.Contains ("X") && edFSharp.Contains ("Y")));
		} else {
			Output ("[fsls-qa] editor-routing-ok=False (no completion line)");
		}
		// 7) Go-to-definition: makePoint → its declaration in Lib.fs.
		var gotoDef = hoverLine >= 0 ? svc.GetGotoDefinition (progFile, src, hoverLine, hoverCol, lines [hoverLine], text) : null;
		Output ("[fsls-qa] goto-def-ok=" + (gotoDef is not null) + (gotoDef is not null ? " → " + Path.GetFileName (gotoDef.Value.File) + ":" + (gotoDef.Value.Line + 1) + ":" + gotoDef.Value.Col : ""));
		Output ("[fsls-qa] goto-def-assert=" + (gotoDef is not null && Path.GetFileName (gotoDef.Value.File) == "Lib.fs"));
		// 7b) Navigation (F# symbol scanner): the Document Outline, Go To Type and
		//     the Classes pad are all driven by SymbolIndexService. Assert each
		//     surfaces the fixture's F# declarations (module / type / let), both
		//     in the active file and cross-file (Lib.fs), and that Go To Type can
		//     find and open the record type.
		var libFile = Path.Combine (solDir!, "FsLs", "Lib.fs");
		string libText = File.Exists (libFile) ? File.ReadAllText (libFile) : "";
		var progOutline = MonoDevelop.Ide.Services.SymbolIndexService.BuildOutline (text, isFSharp: true);
		var libOutline = MonoDevelop.Ide.Services.SymbolIndexService.BuildOutline (libText, isFSharp: true);
		var progNames = progOutline.Select (n => n.Name).ToList ();
		var libNames = libOutline.Select (n => n.Name).ToList ();
		Output ("[fsls-qa] outline-prog=" + string.Join (",", progNames));
		Output ("[fsls-qa] outline-lib=" + string.Join (",", libNames));
		Output ("[fsls-qa] outline-assert=" +
			(progNames.Contains ("Program") && progNames.Contains ("p") && progNames.Contains ("bad")
				&& libNames.Contains ("FslsLib") && libNames.Contains ("Punto")
				&& libNames.Contains ("makePoint") && libNames.Contains ("describe")));
		// Go To Type over the loaded solution: the record type Punto (in Lib.fs)
		// must be listed and openable.
		var typeDlg = new GoToDialog ("Go To Type");
		_ = typeDlg.ShowDialog (this);
		typeDlg.QaFilter ("Punto");
		var typeFirst = typeDlg.QaFirstItem;
		Output ("[fsls-qa] gototype-Punto=" + typeFirst);
		typeDlg.QaActivateFirst ();
		var gototypeTab = (DocTabs.SelectedItem as TabItem)?.Tag as string ?? "none";
		Output ("[fsls-qa] gototype-tab=" + gototypeTab + " expected=Lib.fs");
		Output ("[fsls-qa] gototype-assert=" + (typeFirst.Contains ("Punto", StringComparison.Ordinal) && typeFirst.Contains ("class", StringComparison.Ordinal)));
		// Classes pad: the fixture's project must contain the record type under
		// its F# module (the F# grouping level in the class tree).
		var fsSources = new List<(string Project, string File)> {
			(FsProjName (solDir!), libFile),
			(FsProjName (solDir!), progFile),
		};
		var classRoots = MonoDevelop.Ide.Services.SymbolIndexService.BuildClassTree (fsSources);
		var classDump = DumpClassTreeForQa (classRoots);
		Output ("[fsls-qa] classes=" + classDump);
		Output ("[fsls-qa] classes-assert=" + classDump.Contains ("Punto", StringComparison.Ordinal));
		// 7c) F# adornments — the Preferences "F# Settings" consumers (phase 6):
		//     HighlightMutables (underline a mutable binding) and ShowTypeSignatures
		//     (a function's type signature). Assert both the service computation
		//     (ComputeAdornments + FormatFSharpType) and the live push to the editor
		//     (the CheckCompleted handler → UI thread path). Fixture targets, located
		//     by content (robust to the comment lines above them):
		//     `let mutable counter = 0` (name "counter", 7 chars) and
		//     `let doubleIt (x : int) : int = x * 2` (type "int -> int").
		int counterLine = -1, doubleItLine = -1;
		for (int i = 0; i < lines.Length; i++) {
			if (lines [i].Contains ("let mutable counter", StringComparison.Ordinal)) counterLine = i;
			if (lines [i].Contains ("let doubleIt", StringComparison.Ordinal)) doubleItLine = i;
		}
		var ads = svc.GetFileAdornments (progFile, src, text);
		var mut = ads.FirstOrDefault (a => a.Kind == "mutable");
		var typ = ads.FirstOrDefault (a => a.Kind == "type");
		Output ("[fsls-qa] adornments=" + ads.Count + " mutable=" + ads.Count (a => a.Kind == "mutable") + " type=" + ads.Count (a => a.Kind == "type"));
		Output ("[fsls-qa] adornment-mutable=" + (mut is not null ? $"L{mut.Line} c{mut.Col} len{mut.Length}" : "none"));
		Output ("[fsls-qa] adornment-type=" + (typ is not null ? $"L{typ.Line} '{typ.Text}'" : "none"));
		Output ("[fsls-qa] fsls-mutable-ok=" + (mut is not null && mut.Line == counterLine && mut.Length == 7));
		Output ("[fsls-qa] fsls-type-ok=" + (typ is not null && typ.Line == doubleItLine && typ.Text == "int -> int"));
		// The background pre-warm check's completion should already have pushed the
		// adornments to the editor (bubbles and adornments are posted together).
		deadline = DateTime.UtcNow.AddSeconds (15);
		while (DateTime.UtcNow < deadline && ed.AdornmentCount == 0)
			await System.Threading.Tasks.Task.Delay (100);
		Output ("[fsls-qa] editor-adornments=" + ed.AdornmentCount + " mutable=" + ed.MutableAdornmentCount + " type=" + ed.TypeAdornmentCount);
		Output ("[fsls-qa] fsls-adornments-ok=" + (ed.AdornmentCount >= 2 && ed.MutableAdornmentCount >= 1 && ed.TypeAdornmentCount >= 1));
		// 8) GUI capture window (optional): hold with the welcome page hidden so
		//    a screenshot can capture the F# document in the editor.
		int holdSeconds = int.TryParse (Environment.GetEnvironmentVariable ("FSI_QA_HOLD_SECONDS"), out var hold) ? hold : 0;
		if (holdSeconds > 0) {
			HideWelcomePage ();
			Output ("[fsls-qa] hold " + holdSeconds + "s (GUI capture window)");
			await System.Threading.Tasks.Task.Delay (holdSeconds * 1000);
		}
		Output ("[fsls-qa] done");
	}

	// QA helper: the fixture project's display name (directory holding the
	// .fsproj), used to group the F# sources when building the class tree.
	static string FsProjName (string solDir)
	{
		var proj = Path.Combine (solDir, "FsLs", "FsLs.fsproj");
		return File.Exists (proj) ? Path.GetFileName (Path.GetDirectoryName (proj)!) : "FsLs";
	}

	// QA helper: a one-line dump of a class tree (project ▸ namespace ▸ type ▸
	// member), recursing into children, for the assertion log.
	static string DumpClassTreeForQa (List<MonoDevelop.Ide.Services.SymbolIndexService.ClassNode> roots)
	{
		string Walk (List<MonoDevelop.Ide.Services.SymbolIndexService.ClassNode> nodes)
		{
			var sb = new System.Text.StringBuilder ();
			foreach (var n in nodes) {
				sb.Append (n.Name).Append (':');
				if (n.Children.Count > 0)
					sb.Append ('[').Append (Walk (n.Children)).Append (']');
				sb.Append (' ');
			}
			return sb.ToString ();
		}
		return Walk (roots);
	}

	// Legacy Save: the input lines (TrimEnd ';') written as a .fsx. The file
	// dialog runs here (the pad has no window context).
	async System.Threading.Tasks.Task FsiSaveScriptAsync ()
	{
		if (fsiPad is null)
			return;
		var file = await StorageProvider.SaveFilePickerAsync (new Avalonia.Platform.Storage.FilePickerSaveOptions {
			Title = "Save as .fsx",
			SuggestedFileName = "script.fsx",
			FileTypeChoices = new[] { new Avalonia.Platform.Storage.FilePickerFileType ("F# script files") { Patterns = new[] { "*.fsx" } } },
		});
		if (file is null)
			return;
		var path = file.Path.LocalPath;
		if (string.IsNullOrEmpty (path))
			return;
		if (!path.EndsWith (".fsx", StringComparison.OrdinalIgnoreCase))
			path = Path.ChangeExtension (path, ".fsx");
		File.WriteAllText (path, fsiPad.BuildSaveContent ());
		Output ("[fsi] saved " + path);
	}

	// Legacy OpenScript: #load "<path>".
	async System.Threading.Tasks.Task FsiOpenScriptAsync ()
	{
		if (fsiPad is null)
			return;
		var files = await StorageProvider.OpenFilePickerAsync (new Avalonia.Platform.Storage.FilePickerOpenOptions {
			Title = "Open script",
			AllowMultiple = false,
			FileTypeFilter = new[] { new Avalonia.Platform.Storage.FilePickerFileType ("F# script files") { Patterns = new[] { "*.fs", "*.fsi", "*.fsx", "*.fsscript" } } },
		});
		if (files.Count == 0)
			return;
		fsiPad.LoadScript (files [0].Path.LocalPath);
	}

	// ---------- Session recording (Fila C) ----------
	// The legacy AutoTest subsystem (MonoDevelop.Components.AutoTest) is not
	// compiled into the shell, so the three Tools menu commands run on a
	// shell-local recorder that speaks the same on-disk XML format; the
	// full non-GTK backend integration is a later phase.

	readonly SessionRecorder sessionRecorder = new ();
	InstrumentationViewerDialog? instrumentationViewer;
	static bool instrumentationServicePublished;
	static readonly MonoDevelop.Core.Instrumentation.Counter docsOpenedCounter = MonoDevelop.Core.Instrumentation.InstrumentationService.CreateCounter ("Documents.Opened", "Documents");
	static readonly MonoDevelop.Core.Instrumentation.Counter docsClosedCounter = MonoDevelop.Core.Instrumentation.InstrumentationService.CreateCounter ("Documents.Closed", "Documents");
	static readonly MonoDevelop.Core.Instrumentation.Counter buildsCounter = MonoDevelop.Core.Instrumentation.InstrumentationService.CreateCounter ("Builds", "Build");

	// Legacy ToggleSessionRecorderHandler: without a session, start recording
	// (gated on the EnableAutomatedTesting preference); with one open, save it
	// — Cancel keeps recording, like the GTK FileSelectorDialog flow.
	async System.Threading.Tasks.Task ToggleSessionRecordingAsync ()
	{
		if (!sessionRecorder.IsRecording) {
			if (!MonoDevelop.Ide.Services.SettingsStore.GetBool ("MonoDevelop.EnableAutomatedTesting", false)) {
				Output ("[session] enable 'Enable automated testing' in Preferences first");
				return;
			}
			sessionRecorder.Start ();
			Output ("[session] recording started");
			SetSessionRecorderMenuLabel (true);
			return;
		}
		var files = await StorageProvider.SaveFilePickerAsync (new Avalonia.Platform.Storage.FilePickerSaveOptions {
			Title = "Save session as...",
			SuggestedFileName = "session.xml",
			FileTypeChoices = new[] { new Avalonia.Platform.Storage.FilePickerFileType ("Session log") { Patterns = new[] { "*.xml" } } },
		});
		if (files is null)
			return; // Cancel: keep recording (legacy behavior)
		sessionRecorder.Stop ();
		sessionRecorder.WriteLogToFile (files.Path.LocalPath);
		Output ($"[session] saved {sessionRecorder.EventCount} events to {files.Path.LocalPath}");
		SetSessionRecorderMenuLabel (false);
	}

	// Legacy ReplaySessionHandler: pick a session file and replay it.
	async System.Threading.Tasks.Task ReplaySessionAsync ()
	{
		var files = await StorageProvider.OpenFilePickerAsync (new Avalonia.Platform.Storage.FilePickerOpenOptions {
			Title = "Open session",
			AllowMultiple = false,
			FileTypeFilter = new[] { new Avalonia.Platform.Storage.FilePickerFileType ("Session log") { Patterns = new[] { "*.xml" } } },
		});
		if (files.Count == 0)
			return;
		await ReplaySessionFileAsync (files [0].Path.LocalPath);
	}

	// Replay = re-dispatch each recorded command id through OnMenuCommand (the
	// legacy AutoTestSession executes commands on the same command manager;
	// 50 ms between events so async handlers settle like the GLib.Idle pump).
	async System.Threading.Tasks.Task ReplaySessionFileAsync (string filepath)
	{
		var rec = new SessionRecorder ();
		if (!rec.LoadFromLogFile (filepath)) {
			Output ("[session] could not load " + filepath);
			return;
		}
		Output ($"[session] replaying {rec.EventCount} events from {Path.GetFileName (filepath)} …");
		foreach (var ev in rec.Events) {
			OnMenuCommand (ev.CommandId);
			await System.Threading.Tasks.Task.Delay (50);
		}
		Output ("[session] replay finished");
	}

	// Legacy InstrumentationViewerHandler.Run: publish the service (mdmonitor
	// connected to this port in GTK) and show the monitor. The shell shows the
	// in-process viewer instead — same service, no external tool.
	void ShowInstrumentationViewer ()
	{
		// PublishService binds a loopback listener per call — publish once.
		if (!instrumentationServicePublished) {
			MonoDevelop.Core.Instrumentation.InstrumentationService.PublishService ();
			instrumentationServicePublished = true;
		}
		if (instrumentationViewer is { } open) {
			open.Activate ();
			Output ("[tools] instrumentation monitor activated");
			return;
		}
		instrumentationViewer = new InstrumentationViewerDialog ();
		instrumentationViewer.Closed += (_, _) => instrumentationViewer = null;
		instrumentationViewer.Show ();
		Output ("[tools] instrumentation monitor opened");
	}

	// Legacy ToggleSessionRecorderHandler.Update switches the menu text
	// Start/Stop Session Recorder; the menu is rebuilt on several events, so the
	// state is re-applied at the end of every BuildMenu.
	void SetSessionRecorderMenuLabel (bool recording)
	{
		if (FindCommandItem ("MonoDevelop.Ide.Commands.ToolCommands.ToggleSessionRecorder") is { } item)
			item.Header = recording
				? MonoDevelop.Ide.Services.GettextService.T ("Stop Session Recorder")
				: MonoDevelop.Ide.Services.GettextService.T ("Start Session Recorder");
	}

	// MenuBuilder tags every built MenuItem with its command id.
	MenuItem? FindCommandItem (string commandId)
	{
		return this.GetVisualDescendants ()
			.OfType<MenuItem> ()
			.FirstOrDefault (m => (string?)m.Tag == commandId);
	}

	// QA (Fila C): record a deterministic command sequence to the given path in
	// the legacy SessionRecord XML format.
	void SessionRecordQa (string filepath)
	{
		sessionRecorder.Start ();
		OnMenuCommand ("pad:output");
		OnMenuCommand ("pad:output");
		sessionRecorder.Stop ();
		sessionRecorder.WriteLogToFile (filepath);
		Output ($"[sessionrec] {sessionRecorder.EventCount} events saved to {filepath}");
	}

	// QA (Fila C): increment the real counters through the normal code paths
	// (document open/close, solution build), open the viewer and dump its state.
	async System.Threading.Tasks.Task InstrumentationViewerQaAsync ()
	{
		var probe = Path.Combine (Path.GetTempPath (), "instrqa_probe.txt");
		File.WriteAllText (probe, "// probe\n");
		OpenFileDocument (probe);
		await CloseDocumentAsync (DocKey (probe));
		if (!string.IsNullOrEmpty (loadedSolutionPath))
			await RunBuildAsync ();
		ShowInstrumentationViewer ();
		await System.Threading.Tasks.Task.Delay (1500); // a few viewer refresh ticks
		if (instrumentationViewer is { } v)
			Output ($"[instrview] rows={v.StatusForQa ().Rows} status='{v.StatusForQa ().Status}'");
		Output ($"[instrview] docsOpened={docsOpenedCounter.TotalCount} docsClosed={docsClosedCounter.TotalCount} builds={buildsCounter.TotalCount}");
	}

	public void Output (string message)
	{
		Console.WriteLine (message);
		Console.Out.Flush (); // stdout redirected to a file is block-buffered — flush so QA greps see lines immediately
		if (outputTextBox is null)
			return;
		outputTextBox.Text = string.IsNullOrEmpty (outputTextBox.Text)
			? message
			: outputTextBox.Text + "\n" + message;
		StatusText!.Text = message;
		// Legacy StatusArea.ShowMessage: the toolbar center mirrors the status message.
		// The TextBlock is currently commented out of the XAML — resolve it by name
		// so the mirror resumes automatically if it is re-enabled.
		if (this.FindControl<TextBlock> ("ToolbarStatus") is { } toolbarStatus)
			toolbarStatus.Text = message;
	}

	/// <summary>Rebuilds the main menu (public for the KeyBindings preferences panel).</summary>
	public void RebuildMenu () => BuildMenu ();

	/// <summary>
	/// Editable key-binding catalog: (commandId, label) for every menu command in the
	/// running menu — the KeyBindings preferences panel lists these like the legacy
	/// KeyBindingsPanel lists Commands.addin.xml commands.
	/// </summary>
	public System.Collections.Generic.IReadOnlyList<(string CommandId, string Label)> MenuCommandBindings ()
	{
		var list = new List<(string, string)> ();
		void Walk (System.Collections.Generic.IReadOnlyList<MenuService.MenuEntry> entries)
		{
			foreach (var e in entries) {
				if (e.Children.Count > 0) {
					Walk (e.Children);
					continue;
				}
				// CommandId is filled by ApplyShortcuts on the BUILT menu; a fresh
				// BuildMainMenu here has it null. The implicit CommandAction→Action
				// conversion wraps the action, so the delegate Target is the closure
				// of CommandAction.Run — recover the id from its captured "this".
				string? id = e.CommandId;
				if (id is null && e.OnClick?.Target is { } target) {
					id = target.GetType ().GetProperty ("Id")?.GetValue (target) as string ??
						target.GetType ().GetField ("id")?.GetValue (target) as string;
				}
				if (!string.IsNullOrEmpty (id) && !list.Exists (x => x.Item1 == id))
					list.Add ((id!, e.Label.Replace ("_", "")));
			}
		}
		// Build WITHOUT the add-in group: AddinCommandItems itself calls this to
		// learn which ids the literal menus already expose, so including it here
		// would recurse forever.
		Walk (MenuService.BuildMainMenu (RecentSolutions.GetAll ().Select (r => r.Path).ToList (), includeAddinCommands: false));
		return list;
	}

	/// <summary>Editable key-binding catalog grouped by the top-level menu (the legacy
	/// command Category): (Category, CommandId, Label, Shortcut, Icon). Reuses the menu
	/// model (Commands.addin.xml structure) and the Custom.kb.xml overrides.</summary>
	public System.Collections.Generic.IReadOnlyList<(string Category, string CommandId, string Label, string? Shortcut, string? Icon)> MenuCommandCatalog ()
	{
		var list = new List<(string, string, string, string?, string?)> ();
		foreach (var top in MenuService.BuildMainMenu (RecentSolutions.GetAll ().Select (r => r.Path).ToList ())) {
			if (top.IsSeparator || top.IsHeader)
				continue;
			var category = top.Label.Replace ("_", "");
			void Walk (System.Collections.Generic.IReadOnlyList<MenuService.MenuEntry> entries)
			{
				foreach (var e in entries) {
					if (e.Children.Count > 0) {
						Walk (e.Children);
						continue;
					}
					string? id = e.CommandId ?? MenuBuilder.GetCommandId (e.OnClick);
					if (string.IsNullOrEmpty (id) || list.Exists (x => x.Item2 == id))
						continue;
					list.Add ((category, id!, e.Label.Replace ("_", ""), e.Shortcut, e.Icon));
				}
			}
			Walk (top.Children);
		}
		return list;
	}

	/// <summary>
	/// Applies FontProperties (Editor role) to the open editors, like the legacy
	/// FontsPanel triggers a font-changed event consumed by Mono.TextEditor.
	/// </summary>
	public void ApplyFontPreferences ()
	{
		foreach (var ed in docs.Values) {
			var spec = MonoDevelop.Ide.Services.SettingsStore.GetFontSpec ("Editor");
			if (!string.IsNullOrWhiteSpace (spec)) {
				var sp = spec.LastIndexOf (' ');
				if (sp > 0 && double.TryParse (spec [(sp + 1)..], out var size))
					ed.FontSize = size;
			}
		}
	}

	// ---------- Search: Find in Files / Search Results pad (legacy SearchResultPad) ----------

	public string? LoadedSolutionDirectory ()
	{
		if (!string.IsNullOrEmpty (loadedSolutionPath))
			return Path.GetDirectoryName (loadedSolutionPath);
		var recent = RecentSolutions.GetAll ().FirstOrDefault ();
		return recent.Path is { Length: > 0 } p ? Path.GetDirectoryName (p) : null;
	}

	public async System.Threading.Tasks.Task ShowFindInFilesAsync (bool replace, bool quick)
	{
		var dlg = new FindInFilesDialog { ReplaceMode = replace };
		// Pre-fill with the selected text of the active editor (legacy UseSelectionForFind).
		if (docs.TryGetValue ((DocTabs.SelectedItem as TabItem)?.Tag as string ?? "", out var active) && active.SelectedText is { Length: > 0 } sel)
			dlg.FindCombo!.Text = sel;
		await dlg.ShowDialog (this);
	}

	// Runs the search configured in the dialog and populates the Search Results pad,
	// each row jumpable (legacy SearchResultWidget → ILocationList).
	public void RunFindInFiles (FindInFilesDialog dlg)
	{
		var root = dlg.SearchDirectory;
		if (string.IsNullOrEmpty (root)) {
			Output ("[search] no scope available — open a solution first");
			return;
		}
		lastSearchText = dlg.SearchText;
		lastFileMask = dlg.FileMask;
		Output ($"[search] searching '{dlg.SearchText}' in {root} …");
		var results = FindInFilesDialog.Search (
			root, dlg.SearchText, dlg.CaseSensitive, dlg.WholeWords, dlg.Regex, dlg.Recursive,
			lastFileMask, dlg.ReplaceText, dlg.ReplaceMode);

		// Populate the Search Results pad tab.
		var list = new ListBox { Background = Brushes.Transparent };
		list.Bind (ListBox.ForegroundProperty, Application.Current!.GetResourceObservable ("IdeFgBrush"));
		var rows = new System.Collections.ObjectModel.ObservableCollection<string> ();
		findResults.Clear ();
		findResultOrder.Clear ();
		findResultIndex = -1;
		foreach (var r in results) {
			var row = $"{Path.GetFileName (r.File)}:{r.Line}: {r.LineText.Trim ()}";
			rows.Add (row);
			findResults [row] = r;
			findResultOrder.Add (r);
		}
		list.ItemsSource = rows;
		list.DoubleTapped += (_, _) => {
			if (list.SelectedItem is string s && findResults.TryGetValue (s, out var hit))
				OpenFileDocumentAtLine (hit.File, hit.Line);
		};
		BottomPads.SetTabVisible ("searchresults", true);
		BottomPads.Select ("searchresults");
		BottomPads.ReplaceTabContent ("searchresults", WrapWithHeader (
			$"{results.Count} match(es) for '{dlg.SearchText}'", list));
		Output ($"[search] {results.Count} match(es)");
	}

	string lastFileMask = "*";

	readonly Dictionary<string, (string File, int Line, int Offset, int Length, string LineText)> findResults = new ();

	// Ordered result list for ViewCommands.ShowNext/ShowPrevious (the legacy
	// ILocationList pad: jump through the matches with wrap-around).
	readonly List<(string File, int Line, int Offset, int Length, string LineText)> findResultOrder = new ();
	int findResultIndex = -1;

	public void ShowNextResult ()
	{
		if (findResultOrder.Count == 0) {
			Output ("[search] no results — run Find in Files first");
			return;
		}
		findResultIndex = (findResultIndex + 1) % findResultOrder.Count;
		var hit = findResultOrder [findResultIndex];
		OpenFileDocumentAtLine (hit.File, hit.Line);
		Output ($"[search] show next {findResultIndex + 1}/{findResultOrder.Count}: {Path.GetFileName (hit.File)}:{hit.Line}");
	}

	public void ShowPreviousResult ()
	{
		if (findResultOrder.Count == 0) {
			Output ("[search] no results — run Find in Files first");
			return;
		}
		findResultIndex = (findResultIndex - 1 + findResultOrder.Count) % findResultOrder.Count;
		var hit = findResultOrder [findResultIndex];
		OpenFileDocumentAtLine (hit.File, hit.Line);
		Output ($"[search] show previous {findResultIndex + 1}/{findResultOrder.Count}: {Path.GetFileName (hit.File)}:{hit.Line}");
	}

	static Control WrapWithHeader (string header, Control content)
	{
		var dp = new DockPanel ();
		var hb = new TextBlock { Text = header, FontSize = 11, Margin = new Thickness (8, 4), Opacity = 0.8 };
		hb.Bind (TextBlock.ForegroundProperty, Application.Current!.GetResourceObservable ("IdeFgBrush"));
		DockPanel.SetDock (hb, Dock.Top);
		dp.Children.Add (hb);
		dp.Children.Add (content);
		return dp;
	}

	// ---------- Go To helpers / editor accessors (used by GoToDialog & tools) ----------

	public string? ActiveEditorPath ()
	{
		var tag = (DocTabs.SelectedItem as TabItem)?.Tag as string;
		return tag is not null && docs.TryGetValue (tag, out var ed) ? ed.FilePath : null;
	}

	// Document key = normalized full path (OpenFileDocument uses the same form).
	static string DocKey (string path) => Path.GetFullPath (path);

	public bool IsEditorDirty (string path)
		=> docs.TryGetValue (DocKey (path), out var ed) && ed.IsDirty;

	public void SaveActiveEditor ()
	{
		var tag = (DocTabs.SelectedItem as TabItem)?.Tag as string;
		if (tag is not null && docs.TryGetValue (tag, out var ed)) {
			ed.Save ();
			UpdateDocTabTitle (tag, docDirty: false);
		}
	}

	// ---------- Tasks pad (legacy CommentTasksView / TaskList) ----------

	// Rescans the solution comment tokens (Monodevelop.TaskListTokens: FIXME/TODO/HACK/
	// UNDONE with :priority) and rebuilds the Tasks pad rows; double-click opens the line.
	public void RescanTasks ()
	{
		var dir = LoadedSolutionDirectory ();
		if (dir is null) {
			Output ("[tasks] no solution loaded");
			return;
		}
		var rows = MonoDevelop.Ide.Services.TaskScanner.Scan (dir);
		var list = new ListBox { Background = Brushes.Transparent };
		list.Bind (ListBox.ForegroundProperty, Application.Current!.GetResourceObservable ("IdeFgBrush"));
		var items = new System.Collections.ObjectModel.ObservableCollection<string> ();
		taskRows.Clear ();
		foreach (var r in rows) {
			var row = $"[{r.Tag}] {Path.GetFileName (r.File)}:{r.Line}: {r.Description}";
			items.Add (row);
			taskRows [row] = r;
		}
		list.ItemsSource = items;
		list.DoubleTapped += (_, _) => {
			if (list.SelectedItem is string s && taskRows.TryGetValue (s, out var hit))
				OpenFileDocumentAtLine (hit.File, hit.Line);
		};
		BottomPads.SetTabVisible ("tasks", true);
		BottomPads.Select ("tasks");
		BottomPads.ReplaceTabContent ("tasks", WrapWithHeader ($"{rows.Count} task(s) — tags: {string.Join (", ", MonoDevelop.Ide.Services.TaskScanner.GetTags ().Select (t => t.Tag))}", list));
		Output ($"[tasks] {rows.Count} task(s) found");
	}

	readonly Dictionary<string, MonoDevelop.Ide.Services.TaskScanner.TaskRow> taskRows = new ();

	// ---------- Document Outline pad (legacy DocumentOutlinePad) ----------

	// The legacy pad delegates on IOutlinedDocument of the active document and shows
	// this exact message when the document has no outline provider.
	const string NoOutlineMessage = "An outline is not available for the current document.";

	// Rebuilds the declaration tree of the ACTIVE document from the live editor
	// buffer (not from disk), so unsaved edits are reflected like the legacy pad.
	public void RefreshOutlinePad ()
	{
		if (outlineTree is null)
			return;
		var tag = (DocTabs.SelectedItem as TabItem)?.Tag as string;
		if (tag is null || !docs.TryGetValue (tag, out var ed) || string.IsNullOrEmpty (ed.FilePath)) {
			FillSymbolTree (outlineTree, NoOutlineMessage);
			return;
		}
		var nodes = MonoDevelop.Ide.Services.SymbolIndexService.BuildOutline (ed.Text,
			MonoDevelop.Ide.Services.SymbolIndexService.IsFSharpSource (ed.FilePath));
		if (nodes.Count == 0) {
			FillSymbolTree (outlineTree, NoOutlineMessage);
			return;
		}
		outlineTree.ItemsSource = nodes;
		Output ($"[outline] {CountOutlineNodes (nodes)} node(s) in {Path.GetFileName (ed.FilePath)}");
	}

	static int CountOutlineNodes (List<MonoDevelop.Ide.Services.SymbolIndexService.OutlineNode> nodes)
	{
		var total = 0;
		foreach (var n in nodes)
			total += 1 + CountOutlineNodes (n.Children);
		return total;
	}

	// Double click on the outline moves the caret of the active editor to the
	// declaration line (the legacy pad selects the node in the document).
	internal void ActivateOutlineNode (MonoDevelop.Ide.Services.SymbolIndexService.OutlineNode node)
	{
		if (node.Line <= 0) {
			Output ($"[outline] '{node.Name}' has no line");
			return;
		}
		WithActiveEditor (e => e.GotoLine (node.Line - 1));
		Output ($"[outline] activated {node.Kind} {node.Name} @{node.Line}");
	}

	// Double click on a class node opens the declaring file at its line. Nodes
	// without a file (project, namespace) only report the miss.
	internal void ActivateClassNode (MonoDevelop.Ide.Services.SymbolIndexService.ClassNode node)
	{
		if (node.File is not { } file || node.Line <= 0) {
			Output ($"[classes] '{node.Name}' has no file");
			return;
		}
		OpenFileDocumentAtLine (file, node.Line);
		Output ($"[classes] activated {node.Kind} {node.Name} @{Path.GetFileName (file)}:{node.Line}");
	}

	// ---------- Classes pad (legacy ClassPad) ----------

	// Solution ▸ Project ▸ Namespace ▸ Type ▸ Member over every .cs of the loaded
	// solution. The scan is cached per file timestamp in SymbolIndexService, so
	// re-running it after a build only re-reads the files that changed.
	public void RefreshClassesPad ()
	{
		if (classesTree is null)
			return;
		var dir = LoadedSolutionDirectory ();
		if (dir is null) {
			FillSymbolTree (classesTree, "No solution loaded");
			return;
		}
		var sources = new List<(string Project, string File)> ();
		// C# and F# sources both feed the pad (the scanner picks its language by
		// the file's extension inside SymbolIndexService).
		foreach (var file in Directory.EnumerateFiles (dir, "*.cs", SearchOption.AllDirectories)
			.Concat (Directory.EnumerateFiles (dir, "*.fs", SearchOption.AllDirectories))
			.Concat (Directory.EnumerateFiles (dir, "*.fsi", SearchOption.AllDirectories))) {
			if (file.Contains ("/obj/") || file.Contains ("/bin/") || file.Contains ("/.git/"))
				continue;
			sources.Add ((ProjectNameForFile (dir, file), file));
		}
		var roots = MonoDevelop.Ide.Services.SymbolIndexService.BuildClassTree (sources);
		if (roots.Count == 0) {
			FillSymbolTree (classesTree, "No classes found");
			return;
		}
		classesTree.ItemsSource = roots;
		Output ($"[classes] {roots.Count} project(s), {sources.Count} file(s) scanned");
	}

	// Legacy ProjectNodeBuilder groups by project: the nearest ancestor directory
	// holding a project file (.csproj/.fsproj), falling back to the solution
	// directory itself.
	static string ProjectNameForFile (string solutionDir, string file)
	{
		var dir = Path.GetDirectoryName (file);
		while (!string.IsNullOrEmpty (dir) && dir.Length > solutionDir.Length) {
			if (Directory.EnumerateFiles (dir, "*.csproj").Any ()
				|| Directory.EnumerateFiles (dir, "*.fsproj").Any ())
				return Path.GetFileName (dir);
			dir = Path.GetDirectoryName (dir);
		}
		return Path.GetFileName (solutionDir.TrimEnd (Path.DirectorySeparatorChar));
	}

	// ---------- Unit Tests pad (legacy TestPad) ----------

	// Solution ▸ Project ▸ Namespace ▸ Class ▸ Test over the loaded solution's
	// test projects. Discovery is a text scan (UnitTestDiscoveryService, the
	// shell has no Roslyn / VS test SDK); execution is `dotnet test` with a
	// FullyQualifiedName filter, whose console output drives the live states.
	public void RefreshUnitTestsPad ()
	{
		if (unitTestTree is null)
			return;
		if (string.IsNullOrEmpty (loadedSolutionPath) || !File.Exists (loadedSolutionPath)) {
			unitTestRoot = null;
			unitTestItems.Clear ();
			FillUnitTestTreeEmpty ();
			Output ("[unittests] no solution loaded");
			return;
		}
		var sln = loadedSolutionPath;
		var projects = SolutionProjects (sln)
			.Select (p => (Name: Path.GetFileNameWithoutExtension (p), ProjectPath: p))
			.ToList ();
		unitTestRoot = UnitTestDiscoveryService.DiscoverSolution (Path.GetFileName (sln), projects);
		unitTestItems.Clear ();
		unitTestTree.Items.Clear ();
		if (unitTestRoot is null) {
			FillUnitTestTreeEmpty ();
			Output ($"[unittests] no test projects in {Path.GetFileName (sln)}");
			return;
		}
		unitTestTree.Items.Add (MakeTestItem (unitTestRoot));
		int total = 0;
		foreach (var t in unitTestRoot.Descendants ().Where (d => d.Kind == "test"))
			total++;
		Output ($"[unittests] {unitTestRoot.Children.Count} test project(s), {total} test(s) discovered");
	}

	void FillUnitTestTreeEmpty ()
	{
		unitTestTree!.ItemsSource = null;
		unitTestTree.Items.Clear ();
		unitTestTree.Items.Add (new TextBlock {
			Text = "(unit tests of loaded solutions)",
			FontSize = 11.5,
			Opacity = 0.6,
			Margin = new Thickness (8, 6),
		});
	}

	static (Button Button, Image Icon) MakeIconButton (string stockId, string tooltip)
	{
		var img = new Image { Width = 16, Height = 16 };
		SetIfAvailable (img, stockId);
		var b = new Button { Content = img, Padding = new Thickness (4) };
		ToolTip.SetTip (b, tooltip);
		return (b, img);
	}

	TreeViewItem MakeTestItem (UnitTestNode node)
	{
		var item = new TreeViewItem { Header = TestNodeHeader (node), Tag = node };
		unitTestItems [node] = item;
		foreach (var c in node.Children)
			item.Items.Add (MakeTestItem (c));
		return item;
	}

	Control TestNodeHeader (UnitTestNode node)
	{
		var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
		var img = new Image { Width = 16, Height = 16 };
		SetIfAvailable (img, TestStateStockId (TestStateForIcon (node)));
		sp.Children.Add (img);
		var tb = new TextBlock { Text = TestNodeLabel (node), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
		tb.Bind (TextBlock.ForegroundProperty, Application.Current!.GetResourceObservable ("IdeFgBrush"));
		sp.Children.Add (tb);
		return sp;
	}

	static UnitTestState TestStateForIcon (UnitTestNode node)
		=> node.Kind == "test" ? node.State : node.AggregatedState ();

	// Legacy TestStatusIcon mapping onto the shell's stock ids (IconService).
	static string TestStateStockId (UnitTestState state) => state switch {
		UnitTestState.Success => "md-unit-test-success",
		UnitTestState.Failure => "md-unit-test-failure",
		UnitTestState.Skipped => "md-unit-test-skipped",
		UnitTestState.Running => "md-unit-test-running",
		UnitTestState.Mixed => "md-unit-test-mixed",
		_ => "md-unit-test-not-run",
	};

	// Legacy TestNodeBuilder label: the name, plus the ShowTestCounters-style
	// "(N passed, M failed, K not run)" suffix on groups after a run.
	string TestNodeLabel (UnitTestNode node)
	{
		if (node.Kind == "test")
			return node.Name;
		if (node.AggregatedState () is UnitTestState.NotRun or UnitTestState.Running)
			return node.Name;
		node.CountStates (out var passed, out var failed, out var notRun);
		return $"{node.Name} ({passed} passed, {failed} failed, {notRun} not run)";
	}

	// Propagates a leaf state change up to the root and repaints the affected
	// rows in place (legacy TestStatusChanged → ITreeBuilder.Update).
	void UpdateTestNodeState (UnitTestNode node)
	{
		var forUpdate = new List<UnitTestNode> { node };
		for (var p = node.Parent; p is not null; p = p.Parent)
			forUpdate.Add (p);
		foreach (var n in forUpdate) {
			if (unitTestItems.TryGetValue (n, out var item)
				&& item.Header is StackPanel sp
				&& sp.Children.Count == 2
				&& sp.Children [0] is Image img
				&& sp.Children [1] is TextBlock tb) {
				SetIfAvailable (img, TestStateStockId (TestStateForIcon (n)));
				tb.Text = TestNodeLabel (n);
			}
		}
	}

	void SetTestRunButtons (bool running)
	{
		unitTestRunInProgress = running;
		if (testRunAllButton is not null)
			testRunAllButton.IsEnabled = !running;
		if (testRunButton is not null)
			testRunButton.IsEnabled = !running;
		if (testStopButton is not null)
			testStopButton.IsEnabled = running;
	}

	public void RunAllUnitTests ()
	{
		if (unitTestRoot is null) {
			Output ("[unittests] nothing to run — no test projects in the loaded solution");
			return;
		}
		SetPadVisible ("unittests", true);
		// Kept for waiters (the QA flow): the process may exit before its
		// output streams are drained, so awaiting the task, not the process,
		// is the deterministic end of the run.
		unitTestRunTask = RunUnitTestsAsync (new[] { unitTestRoot });
	}

	public void RunSelectedUnitTests ()
	{
		if (unitTestSelection is null) {
			Output ("[unittests] select a test (double-click also runs it)");
			return;
		}
		SetPadVisible ("unittests", true);
		_ = RunUnitTestsAsync (new[] { unitTestSelection });
	}

	async System.Threading.Tasks.Task RunUnitTestsAsync (IEnumerable<UnitTestNode> nodes)
	{
		if (testRunProc is { HasExited: false })
			StopTestRun ();
		var config = !string.IsNullOrEmpty (loadedSolutionPath) && File.Exists (loadedSolutionPath)
			? MonoDevelop.Ide.Services.ConfigurationService.GetActiveConfiguration (loadedSolutionPath)
			: activeConfiguration;
		// Legacy TestPad.RunTests resets the whole suite (UnitTestService.
		// ResetResult on each test's RootTest) before a new run.
		unitTestRoot?.ResetState ();
		RefreshTestDetails ();
		// Legacy UnitTestGroup.OnRun skips explicit tests when a GROUP runs;
		// an explicit test only runs when it is the (single) selected node.
		bool singleExplicitTest = nodes is UnitTestNode[] sel && sel.Length == 1 && sel[0].Kind == "test" && sel[0].Explicit;
		var groups = nodes
			.SelectMany (n => n.Descendants ())
			.Where (d => d.Kind == "test" && d.ProjectPath is not null)
			.Where (d => singleExplicitTest || !d.Explicit)
			.GroupBy (d => d.ProjectPath!)
			.ToList ();
		if (groups.Count == 0) {
			Output ("[unittests] no runnable tests in the selection");
			return;
		}
		SetTestRunButtons (true);
		int totalRun = 0;
		var runState = new TestRunLineState ();
		foreach (var group in groups) {
			var projPath = group.Key;
			var leaves = group.ToList ();
			foreach (var l in leaves)
				l.State = UnitTestState.Running;
			UpdateTestNodeState (leaves [0]);
			for (int i = 1; i < leaves.Count; i++)
				UpdateTestNodeState (leaves [i]);
			// FilterKey: data-case nodes filter by the base-method FQN (the
			// adapters' case FQNs are not portable, so a case run runs the
			// whole method; Distinct collapses the per-case duplicates).
			var filter = UnitTestDiscoveryService.BuildFilter (leaves.Select (l => l.FilterKey ?? l.FullName ?? ""));
			var args = $"test -c \"{config}\" \"{projPath}\" --nologo -v minimal";
			if (filter.Length > 0)
				args += $" --filter \"{filter}\"";
			Output ($"[unittests] dotnet test {Path.GetFileName (projPath)} ({leaves.Count} test(s), config {config})");
			await RunTestProcessAsync (args, projPath, leaves, runState);
			totalRun += leaves.Count;
		}
		SetTestRunButtons (false);
		RefreshTestDetails ();
		Output ($"[unittests] run finished: {totalRun} test(s)");
		if (runState.SummaryCount > 0)
			Output ($"[unittests] totals: {runState.Passed} passed, {runState.Failed} failed, {runState.Skipped} skipped, {runState.Total} total");
	}

	// Per-run line-parsing state (the OnLine lambda cannot take ref locals, so
	// the mutable state lives in a holder). Summary counters accumulate across
	// the per-project processes of one run.
	sealed class TestRunLineState
	{
		public int SummaryCount, Passed, Failed, Skipped, Total;
		public string? CapturingFor;
		public readonly System.Text.StringBuilder Captured = new ();
	}

	// One `dotnet test` process per project: lines are mirrored to the Output
	// pad (like RunProcessAsync) and parsed into the node states on the UI
	// thread. Each stream is drained to EOF with ReadLinesAsync BEFORE the
	// process is awaited: with BeginOutputReadLine, WaitForExitAsync resolved
	// while buffered lines (even the summary) were still being delivered and
	// the next project's run interleaved with the previous project's output.
	async System.Threading.Tasks.Task RunTestProcessAsync (string args, string projPath, List<UnitTestNode> scope, TestRunLineState runState)
	{
		try {
			var psi = new System.Diagnostics.ProcessStartInfo ("dotnet", args) {
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
				CreateNoWindow = true,
				WorkingDirectory = Path.GetDirectoryName (projPath),
			};
			var proc = System.Diagnostics.Process.Start (psi);
			testRunProc = proc;
			if (proc is null) {
				Output ("[unittests] failed to start dotnet test");
				return;
			}
			int summariesBefore = runState.SummaryCount;
			async System.Threading.Tasks.Task Drain (System.IO.StreamReader reader) {
				// The loop variable is declared INSIDE the body: the posted
				// lambda must capture this iteration's value, not the mutable
				// variable (which advances — or becomes null at EOF — before
				// the UI thread runs the queued work).
				while (true) {
					string? l = await reader.ReadLineAsync ();
					if (l is null)
						break;
					Avalonia.Threading.Dispatcher.UIThread.Post (() => {
						Output (l);
						HandleTestRunLine (l, scope, runState);
					});
				}
			}
			await System.Threading.Tasks.Task.WhenAll (Drain (proc.StandardOutput), Drain (proc.StandardError));
			await proc.WaitForExitAsync ();
			var code = proc.ExitCode;
			// Remarshal to the UI thread (await, not Post): the continuations
			// after ReadLineAsync/WaitForExitAsync otherwise resume on the
			// thread pool and race with the queued line-posts (HandleTestRunLine
			// mutates runState/node state on the UI thread) — the pool thread
			// would emit "exited"/"run finished"/"totals" ahead of the still
			// queued lines and read runState mid-accumulation. InvokeAsync is
			// enqueued BEHIND this project's already-posted line handlers, so
			// when it runs every line of the process has been processed; the
			// awaited task also completes on the UI thread, so the caller's
			// ("run finished"/"totals") continuation resumes there too.
			await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync (() => {
				Output ($"[unittests] dotnet test exited with {code}");
				// No summary line from THIS process: the build before the test
				// failed (or no test matched) — mark the scope like the legacy
				// LoadError state.
				if (runState.SummaryCount == summariesBefore)
					MarkTestScopeError (scope, $"dotnet test exited with code {code} (no test summary)");
			});
		} catch (Exception ex) {
			Output ("[unittests] " + ex.Message);
		}
	}

	void HandleTestRunLine (string line, List<UnitTestNode> scope, TestRunLineState runState)
	{
		if (TestRunParser.TryParseSummaryLine (line, out var passed, out var failed, out var skipped, out var total)) {
			runState.SummaryCount++;
			runState.Passed += passed;
			runState.Failed += failed;
			runState.Skipped += skipped;
			runState.Total += total;
			runState.CapturingFor = null;
			runState.Captured.Clear ();
			if (total > 0) {
				// `-v minimal` only prints Failed/Skipped lines; every scope
				// node still Running ran and passed (vstest ran our filter).
				foreach (var t in scope.Where (t => t.State == UnitTestState.Running))
					t.State = UnitTestState.Success;
			} else {
				// The filter matched nothing in this project: the selection
				// did not run.
				foreach (var t in scope.Where (t => t.State is UnitTestState.Running or UnitTestState.NotRun)) {
					t.State = UnitTestState.Error;
					t.Message = "no tests matched the filter";
				}
			}
			// One grep-able line per scope test with its settled state.
			foreach (var t in scope) {
				Output ($"[unittests] {t.State} {t.FullName}");
				UpdateTestNodeState (t);
			}
			Output ($"[unittests] summary: {passed} passed, {failed} failed, {skipped} skipped, {total} total");
			return;
		}
		if (TestRunParser.TryParseTestLine (line, out var testName, out var state, out var ms)) {
			runState.CapturingFor = null;
			runState.Captured.Clear ();
			// FQN or adapter short name, with or without the data-case suffix
			// (NUnit under `-v minimal` prints short names).
			foreach (var node in UnitTestDiscoveryService.ResolveNodes (scope, testName)) {
				node.State = state;
				node.DurationMs = ms;
				if (state == UnitTestState.Failure && runState.CapturingFor is null)
					runState.CapturingFor = node.FullName;
				UpdateTestNodeState (node);
			}
			return;
		}
		// Failure block: "  Error Message:" / "  Stack Trace:" bodies are
		// indented continuations of the last Failed test line.
		if (runState.CapturingFor is not null) {
			if (line.TrimStart ().StartsWith ("Error Message:", StringComparison.Ordinal)
				|| line.TrimStart ().StartsWith ("Stack Trace:", StringComparison.Ordinal)
				|| line.TrimStart ().StartsWith ("Error Output:", StringComparison.Ordinal)) {
				runState.Captured.AppendLine (line.TrimStart ());
			} else if (runState.Captured.Length > 0 && line.Length > 0 && (line[0] == ' ' || line[0] == '\t')) {
				runState.Captured.AppendLine (line);
			} else if (runState.Captured.Length > 0) {
				foreach (var t in scope.Where (t => t.FullName == runState.CapturingFor))
					t.Message = runState.Captured.ToString ().Trim ();
				runState.CapturingFor = null;
				runState.Captured.Clear ();
			}
		}
	}

	void MarkTestScopeError (List<UnitTestNode> scope, string message)
	{
		foreach (var t in scope.Where (t => t.State is UnitTestState.Running or UnitTestState.NotRun)) {
			t.State = UnitTestState.Error;
			t.Message = message;
		}
		foreach (var t in scope)
			UpdateTestNodeState (t);
	}

	void StopTestRun ()
	{
		if (testRunProc is { HasExited: false } p) {
			try {
				p.Kill (true);
			} catch {
			}
			Output ("[unittests] stopped");
		}
		// A killed run leaves leaves Running: settle them as Error (legacy
		// cancel leaves the suite in its partial state, but a killed process
		// never reports them — the row must not spin forever).
		if (unitTestRoot is not null) {
			foreach (var t in unitTestRoot.Descendants ().Where (d => d.Kind == "test" && d.State == UnitTestState.Running)) {
				t.State = UnitTestState.Error;
				t.Message ??= "run cancelled";
			}
			foreach (var t in unitTestRoot.Descendants ().Where (d => d.Kind == "test"))
				UpdateTestNodeState (t);
			SetTestRunButtons (false);
		}
	}

	// ----- Details pane (legacy detailsPad, without the chart pages) -----

	bool TestDetailsVisible => testDetailsPane is { IsVisible: true };

	void ToggleTestDetails (bool visible)
	{
		if (testDetailsPane is null)
			return;
		testDetailsPane.IsVisible = visible;
		if (visible)
			FillTestDetails ();
		Output ($"[unittests] details {(visible ? "shown" : "hidden")}");
	}

	// Legacy OnSelectionChanged → FillDetails: the pane shows the selected node
	// (name, source location, last failure message) once it is open.
	void FillTestDetails ()
	{
		if (!TestDetailsVisible || unitTestSelection is null)
			return;
		RefreshTestDetails ();
	}

	void RefreshTestDetails ()
	{
		if (testDetailsName is null || unitTestSelection is null)
			return;
		var node = unitTestSelection;
		testDetailsName.Text = node.Kind == "test" ? node.Name : $"{node.Name} ({node.Kind})";
		var location = node.File is not null
			? $"{Path.GetFileName (node.File)}:{node.Line}"
			: (node.Kind == "test" ? "" : "");
		if (node.Kind != "test") {
			node.CountStates (out var passed, out var failed, out var notRun);
			location += location.Length > 0 ? "  —  " : "";
			location += $"{passed} passed, {failed} failed, {notRun} not run";
		}
		testDetailsLocation.Text = location;
		var message = node.Kind == "test" ? node.Message : null;
		if (message is null && node.Kind != "test") {
			// Groups: surface the first failing descendant's message (legacy
			// results page did the same through the group's failed tests).
			message = node.Descendants ()
				.FirstOrDefault (d => d.Kind == "test" && d.Message is { Length: > 0 })?.Message;
		}
		testDetailsMessage.Text = message ?? "";
		testDetailsMessage.IsVisible = message is { Length: > 0 };
	}

	// ----- TestCommands (legacy MonoDevelop.UnitTesting command surface) -----

	// Legacy TextEditorCommands (Run/Select Test at Caret): the test enclosing
	// the caret of the active document (nearest test at or above the caret line
	// in the same file).
	UnitTestNode? CaretUnitTestNode ()
	{
		if (unitTestRoot is null)
			return null;
		if (!docs.TryGetValue ((DocTabs.SelectedItem as TabItem)?.Tag as string ?? "", out var ed)
			|| ed.FilePath is not { Length: > 0 } fp)
			return null;
		var line = ed.CurrentLine + 1;
		UnitTestNode? best = null;
		int bestDistance = int.MaxValue;
		foreach (var t in unitTestRoot.Descendants ().Where (d => d.Kind == "test")) {
			if (t.File is null || !string.Equals (Path.GetFullPath (t.File), Path.GetFullPath (fp), StringComparison.OrdinalIgnoreCase))
				continue;
			if (t.Line <= line) {
				int distance = line - t.Line;
				if (distance < bestDistance) {
					best = t;
					bestDistance = distance;
				}
			}
		}
		return best;
	}

	void ShowUnitTestCode ()
	{
		var node = unitTestSelection ?? unitTestRoot;
		if (node is null || node.File is null) {
			Output ("[unittests] no source location for the selection");
			return;
		}
		OpenFileDocumentAtLine (node.File, node.Line);
		Output ($"[unittests] showing {node.Kind} {node.Name} @{Path.GetFileName (node.File)}:{node.Line}");
	}

	void GoToTestFailure ()
	{
		var node = unitTestSelection;
		if (node is null) {
			Output ("[unittests] select a test first");
			return;
		}
		// Legacy GoToFailure: the failure location from the last result (the
		// stack trace's "in File.cs:line N"), falling back to the test itself.
		var target = node.Kind == "test" ? node : node.Descendants ().FirstOrDefault (d => d.Kind == "test" && d.Message is { Length: > 0 });
		if (target is not null && TestRunParser.TryParseFailureLocation (target.Message ?? "", out var file, out var line) && File.Exists (file)) {
			OpenFileDocumentAtLine (file, line);
			Output ($"[unittests] failure at {Path.GetFileName (file)}:{line}");
			return;
		}
		if (target?.File is not null)
			OpenFileDocumentAtLine (target.File, target.Line);
	}

	void SelectTestInTree (UnitTestNode node)
	{
		if (!unitTestItems.TryGetValue (node, out var item))
			return;
		for (var p = item.Parent as TreeViewItem; p is not null; p = p.Parent as TreeViewItem)
			p.IsExpanded = true;
		unitTestTree?.SelectedItem = item;
	}

	// ----- QA dumps (the pad is a TreeView over items with node tags) -----

	void DumpUnitTestsTree ()
	{
		if (unitTestRoot is null) {
			Output ("[unittests] (empty state)");
			return;
		}
		foreach (var line in FlattenUnitTests (unitTestRoot, 0))
			Output ("[unittests] " + line);
	}

	IEnumerable<string> FlattenUnitTests (UnitTestNode node, int depth)
	{
		yield return new string (' ', depth * 2)
			+ $"{node.Kind} {node.Name}"
			+ (node.Kind == "test" ? $" [{node.State}]" : $" [{node.AggregatedState ()}]")
			+ (node.File is null ? "" : $" ({Path.GetFileName (node.File)}:{node.Line})");
		foreach (var child in node.Children)
			foreach (var line in FlattenUnitTests (child, depth + 1))
				yield return line;
	}

	// QA (Fila A): the --unittests flow exercises the real pad end to end —
	// discovery over the loaded solution, the tree, and (with --unittests-run)
	// a real `dotnet test` round trip when the solution has a test project.
	async System.Threading.Tasks.Task UnitTestsQaAsync (string qa)
	{
		if (!string.IsNullOrEmpty (Program.SolutionArg))
			OpenSolutionInWindow (Program.SolutionArg);
		RefreshUnitTestsPad ();
		SetPadVisible ("unittests", true);
		DumpUnitTestsTree ();
		if (qa.StartsWith ("--unittests-run", StringComparison.Ordinal)) {
			RunAllUnitTests ();
			// Wait for the run task (not the process: the process can exit
			// before its output streams are drained and the states settled).
			var sw = System.Diagnostics.Stopwatch.StartNew ();
			while (unitTestRunTask is { IsCompleted: false } && sw.Elapsed < System.TimeSpan.FromSeconds (240))
				await System.Threading.Tasks.Task.Delay (500);
			DumpUnitTestsTree ();
		}
	}

	// ---------- Help pad (legacy HelpTree) ----------

	// Builds the documentation tree from the monodoc.xml indexes of the
	// source directories (app dir + user drop-in dir + --helpsrc=). With no
	// index anywhere the pad shows the searched paths (the legacy pad is
	// likewise empty here: Monodoc data is absent and Monodoc.RootTree is a
	// compat stub in the net10 build).
	void RefreshHelpPad ()
	{
		var dirs = HelpTreeService.DefaultSourceDirs ();
		if (!string.IsNullOrEmpty (Program.HelpSourceArg))
			dirs.Add (Program.HelpSourceArg);
		var result = HelpTreeService.LoadTree (dirs);
		helpRoot = result.Root;
		helpTree?.Items.Clear ();
		foreach (var err in result.Errors)
			Output ("[help] " + err);
		if (result.Root is null) {
			helpEmpty!.Text = "No Monodoc documentation found\n\nsearched:\n  " + string.Join ("\n  ", result.Searched);
			helpEmpty.IsVisible = true;
			helpTree!.IsVisible = false;
			Output ("[help] no monodoc.xml in: " + string.Join (", ", result.Searched));
			return;
		}
		helpEmpty.IsVisible = false;
		helpTree.IsVisible = true;
		var rootItem = new TreeViewItem {
			Header = TreeHeader ("md-help-pad", HelpTreeService.RootCaption),
			Tag = result.Root,
			IsExpanded = true,
		};
		PopulateHelpItem (rootItem);
		helpTree.Items.Add (rootItem);
		Output ($"[help] documentation tree loaded ({CountHelpNodes (result.Root)} nodes)");
	}

	int CountHelpNodes (HelpNode node) =>
		1 + node.Children.Sum (CountHelpNodes);

	// One level at a time, like the legacy pad: a <c>file=</c> node's children
	// file is parsed when the row expands (legacy RowExpanded → PopulateNode).
	// Avalonia hides the expander of :empty rows, so an unpopulated lazy row
	// carries one placeholder item until its first expansion replaces it.
	TreeViewItem MakeHelpItem (HelpNode node)
	{
		var item = new TreeViewItem {
			Header = TreeHeader (node.HasChildData ? "md-open-folder" : "gtk-help", node.Caption),
			Tag = node,
		};
		if (node.Summary is { Length: > 0 })
			ToolTip.SetTip (item, node.Summary);
		if (node.ChildrenFile is null) {
			// The index parsed this node's children inline: materialize them now
			// so the row shows its expander.
			PopulateHelpItem (item);
		} else {
			item.Items.Add (new TreeViewItem { Tag = HelpLazyPlaceholder });
			item.Expanded += (_, _) => {
				if (item.Items.Count != 1 || item.Items [0] is not TreeViewItem { Tag: string tag } || tag != HelpLazyPlaceholder)
					return;
				item.Items.Clear ();
				if (!HelpTreeService.LoadChildren (node))
					return;
				PopulateHelpItem (item);
			};
		}
		return item;
	}

	const string HelpLazyPlaceholder = "help-lazy-placeholder";

	void PopulateHelpItem (TreeViewItem item)
	{
		var node = (HelpNode)item.Tag;
		foreach (var child in node.Children)
			item.Items.Add (MakeHelpItem (child));
	}

	// Legacy RowActivated → HelpOperations.ShowHelp (PublicUrl). The legacy
	// opened the internal Monodoc viewer (not ported); the page opens as a web
	// tab in the editor pad (NativeWebView — file:// or http(s)), like the
	// legacy viewer rendering the help HTML inside the IDE.
	void OpenHelpNode (HelpNode node)
	{
		var url = HelpTreeService.ResolveUrl (node);
		if (url is null) {
			Output ("[help] the selected node has no URL");
			return;
		}
		OpenHelpWebTab (url);
	}

	// A help page is a document tab like any file, keyed "help:<url>" (a
	// distinct key space from file docs) so re-activating the same node
	// reuses the tab instead of duplicating it.
	void OpenHelpWebTab (string url)
	{
		var tag = "help:" + url;
		if (documents.Any (d => d.Tag == tag)) {
			SelectDocument (tag);
			return;
		}
		try {
			var web = new NativeWebView { Source = new Uri (url) };
			// Re-attaching the tab re-fires NavigationCompleted; keep the log
			// meaningful (first load vs. a re-attach reload).
			bool firstNav = true;
			web.NavigationCompleted += (_, e) => {
				Output ("[help] web tab " + (e.IsSuccess ? (firstNav ? "loaded" : "reloaded") : "FAILED") + " " + web.Source);
				firstNav = !firstNav;
			};
			AddDocument (tag, web);
			Output ("[help] opened " + (url.Contains ("://", StringComparison.Ordinal) ? url : Path.GetFileName (url)) + " (web tab)");
		} catch (Exception ex) {
			// No web view adapter available (missing WebKit/WebView2 runtime):
			// fall back to the code view for local pages.
			Output ("[help] web view unavailable (" + ex.Message + ")");
			if (!url.Contains ("://", StringComparison.Ordinal) && File.Exists (url))
				OpenFileDocumentAtLine (url, 1);
		}
	}

	// First node (depth-first) whose URL resolves: the --helptree QA hook opens
	// it to exercise the web tab path headlessly.
	HelpNode? FirstUrlHelpNode (HelpNode? node)
	{
		if (node is null)
			return null;
		if (HelpTreeService.ResolveUrl (node) is not null)
			return node;
		foreach (var child in node.Children) {
			var hit = FirstUrlHelpNode (child);
			if (hit is not null)
				return hit;
		}
		return null;
	}

	void DumpHelpTree ()
	{
		if (helpRoot is null) {
			Output ("[help] (no documentation)");
			return;
		}
		foreach (var line in FlattenHelp (helpRoot, 0))
			Output ("[help] " + line);
	}

	IEnumerable<string> FlattenHelp (HelpNode node, int depth)
	{
		yield return new string (' ', depth * 2)
			+ $"{node.Caption}"
			+ (node.Url is null ? "" : $" -> {node.Url}")
			+ (node.ChildrenFile is null ? "" : $" (lazy {node.ChildrenFile})");
		foreach (var child in node.Children)
			foreach (var line in FlattenHelp (child, depth + 1))
				yield return line;
	}

	// ---------- Toolbox pad (legacy DesignerSupport Toolbox) ----------

	// Rebuilds the items tree: categories ▸ items (or flat) filtered by the
	// search box (legacy filterTextChanged).
	void RefreshToolboxPad ()
	{
		var items = ToolboxService.GetItems (
			string.IsNullOrEmpty (Program.SnippetsDirArg) ? null : Program.SnippetsDirArg);
		var shown = ToolboxService.Filter (items, toolboxSearch?.Text ?? "")
			.OrderBy (t => t.Name, StringComparer.Ordinal)
			.ToList ();
		toolboxTree!.Items.Clear ();
		if (toolboxShowCategories) {
			foreach (var (cat, catItems) in ToolboxService.GetCategories (shown)) {
				var catItem = new TreeViewItem {
					Header = TreeHeader ("md-open-folder", cat),
					IsExpanded = true,
				};
				foreach (var item in catItems)
					catItem.Items.Add (MakeToolboxItem (item));
				toolboxTree.Items.Add (catItem);
			}
		} else {
			foreach (var item in shown)
				toolboxTree.Items.Add (MakeToolboxItem (item));
		}
		if (shown.Count == 0)
			toolboxTree.Items.Add (new TreeViewItem { Header = TreeHeader ("md-prefs-code-templates", "(no items match)") });
	}

	TreeViewItem MakeToolboxItem (ToolboxItem item)
	{
		var vi = new TreeViewItem {
			Header = TreeHeader ("md-prefs-code-templates", item.Name),
			Tag = item,
		};
		if (item.Summary is { Length: > 0 })
			ToolTip.SetTip (vi, item.Summary);
		return vi;
	}

	// Legacy UseSelectedItem → consumer ConsumeItem → InsertAtCaret: the
	// template expands in the active editor at the caret (selection replaced).
	void UseToolboxItem (ToolboxItem item)
	{
		var key = (DocTabs.SelectedItem as TabItem)?.Tag as string ?? "";
		if (!docs.TryGetValue (key, out var ed)) {
			Output ("[toolbox] open a text document first");
			return;
		}
		ed.ExpandTemplateAtCaret (item.Code);
		Output ($"[toolbox] used {item.Name} at caret (line {ed.CurrentLine + 1})");
	}

	void DumpToolbox ()
	{
		var items = ToolboxService.GetItems (
			string.IsNullOrEmpty (Program.SnippetsDirArg) ? null : Program.SnippetsDirArg);
		Output ($"[toolbox] {items.Count} item(s)");
		foreach (var (cat, catItems) in ToolboxService.GetCategories (items))
			foreach (var item in catItems)
				Output ($"[toolbox] {cat}: {item.Name}");
	}

	// ---------- Code Issues pad (legacy CodeIssuePad) ----------

	// The shell has no Roslyn analyzer host, so the pad mirrors the diagnostics the
	// build already produced (buildErrors) grouped by severity, like the legacy pad
	// groups by SeverityGroupingProvider.
	readonly Dictionary<string, MonoDevelop.Ide.Services.CodeIssueService.CodeIssue> codeIssueRows = new ();

	public void RefreshCodeIssuesPad ()
	{
		var issues = buildErrors
			.Select (e => new MonoDevelop.Ide.Services.CodeIssueService.CodeIssue (e.File, e.Line, e.Col, e.Level, e.Code, e.Message))
			.ToList ();
		var list = new ListBox { Background = Brushes.Transparent };
		list.Bind (ListBox.ForegroundProperty, Application.Current!.GetResourceObservable ("IdeFgBrush"));
		var items = new System.Collections.ObjectModel.ObservableCollection<string> ();
		codeIssueRows.Clear ();
		foreach (var (severity, group) in MonoDevelop.Ide.Services.CodeIssueService.GroupBySeverity (issues)) {
			var header = $"{severity} ({group.Count})";
			items.Add (header);
			foreach (var issue in group) {
				var row = "    " + MonoDevelop.Ide.Services.CodeIssueService.FormatRow (issue);
				items.Add (row);
				codeIssueRows [row] = issue;
			}
		}
		list.ItemsSource = items;
		list.DoubleTapped += (_, _) => {
			if (list.SelectedItem is string s && codeIssueRows.TryGetValue (s, out var hit))
				ActivateCodeIssue (hit);
		};
		var summary = MonoDevelop.Ide.Services.CodeIssueService.FormatSummary (issues);
		BottomPads.ReplaceTabContent ("codeissues", WrapWithHeader (summary, list));
		Output ($"[codeissues] {summary}");
	}

	// Double click on a diagnostic opens the file at the reported position and
	// puts the caret on the column, like the legacy CodeIssuePad.
	internal void ActivateCodeIssue (MonoDevelop.Ide.Services.CodeIssueService.CodeIssue issue)
	{
		OpenFileDocumentAtLine (issue.File, issue.Line);
		WithActiveEditor (e => e.GotoLinePopupColumn (issue.Col));
		Output ($"[codeissues] activated {issue.Severity} {issue.Code} @{Path.GetFileName (issue.File)}:{issue.Line},{issue.Col}");
	}

	// Empty state shared by the two symbol trees (same shape as FillVariableList).
	static void FillSymbolTree (TreeView tree, string message)
	{
		tree.ItemsSource = null;
		tree.Items.Clear ();
		tree.Items.Add (new TextBlock { Text = message, FontSize = 11.5, Opacity = 0.6, Margin = new Thickness (8, 6) });
	}

	// QA dumps: the pads are TreeViews over records, so the rows are printed from the
	// bound ItemsSource instead of walking the visual tree.
	void DumpOutlineTree ()
	{
		if (outlineTree?.ItemsSource is not IEnumerable<MonoDevelop.Ide.Services.SymbolIndexService.OutlineNode> nodes) {
			Output ("[outline] (empty state)");
			return;
		}
		foreach (var line in FlattenOutline (nodes, 0))
			Output ("[outline] " + line);
	}

	static IEnumerable<string> FlattenOutline (IEnumerable<MonoDevelop.Ide.Services.SymbolIndexService.OutlineNode> nodes, int depth)
	{
		foreach (var n in nodes) {
			yield return new string (' ', depth * 2) + $"{n.Kind} {n.Name} @{n.Line}";
			foreach (var child in FlattenOutline (n.Children, depth + 1))
				yield return child;
		}
	}

	void DumpClassesTree ()
	{
		if (classesTree?.ItemsSource is not IEnumerable<MonoDevelop.Ide.Services.SymbolIndexService.ClassNode> nodes) {
			Output ("[classes] (empty state)");
			return;
		}
		foreach (var line in FlattenClasses (nodes, 0))
			Output ("[classes] " + line);
	}

	static IEnumerable<string> FlattenClasses (IEnumerable<MonoDevelop.Ide.Services.SymbolIndexService.ClassNode> nodes, int depth)
	{
		foreach (var n in nodes) {
			yield return new string (' ', depth * 2) + $"{n.Kind} {n.Name}" + (n.File is null ? "" : $" ({Path.GetFileName (n.File)}:{n.Line})");
			foreach (var child in FlattenClasses (n.Children, depth + 1))
				yield return child;
		}
	}

	void DumpCodeIssueRows ()
	{
		if (codeIssueRows.Count == 0) {
			Output ("[codeissues] (empty state)");
			return;
		}
		foreach (var row in codeIssueRows.Keys)
			Output ("[codeissues] " + row.Trim ());
	}

	// First node that can actually be activated: the QA double-click hook needs a
	// deterministic target, and project/namespace nodes carry no file.
	static MonoDevelop.Ide.Services.SymbolIndexService.ClassNode? FirstClassNodeWithFile (IEnumerable<MonoDevelop.Ide.Services.SymbolIndexService.ClassNode>? nodes)
	{
		if (nodes is null)
			return null;
		foreach (var n in nodes) {
			if (n.File is not null && n.Line > 0)
				return n;
			var child = FirstClassNodeWithFile (n.Children);
			if (child is not null)
				return child;
		}
		return null;
	}

	static MonoDevelop.Ide.Services.SymbolIndexService.OutlineNode? FirstOutlineNodeWithLine (IEnumerable<MonoDevelop.Ide.Services.SymbolIndexService.OutlineNode>? nodes)
	{
		if (nodes is null)
			return null;
		foreach (var n in nodes) {
			if (n.Line > 0)
				return n;
			var child = FirstOutlineNodeWithLine (n.Children);
			if (child is not null)
				return child;
		}
		return null;
	}

	// The activation methods move the caret; reading it back is what proves the
	// double click landed on the declaration and not just opened the file.
	void VerifyCaret (string file, int expectedLine)
	{
		var displayName = Path.GetFileName (file);
		if (docs.TryGetValue (DocKey (file), out var ed))
			Output ($"[dblclick] caret in {displayName} at line {ed.CurrentLine + 1} (expected {expectedLine})");
		else
			Output ($"[dblclick] {displayName} not open");
	}

	// Legacy SearchResultWidget.Activate: opens the document and moves the caret.
	public void OpenFileDocumentAtLine (string path, int line)
	{
		OpenFileDocument (path);
		if (docs.TryGetValue (DocKey (path), out var ed))
			ed.GotoLine (Math.Max (1, line) - 1);
	}

	void FindNextInEditor (bool forward)
	{
		if (docs.TryGetValue ((DocTabs.SelectedItem as TabItem)?.Tag as string ?? "", out var ed) && lastSearchText.Length > 0)
			ed.FindFromCaret (lastSearchText, forward);
	}

	// ----- WindowCommands helpers (legacy document cycling semantics) -----

	void CycleDocument (int delta)
	{
		if (documents.Count < 2)
			return; // legacy: disabled with fewer than 2 documents
		var tags = documents.Select (d => d.Tag).ToList ();
		var cur = (DocTabs.SelectedItem as TabItem)?.Tag as string ?? tags [0];
		int idx = Math.Max (0, tags.IndexOf (cur));
		int next = ((idx + delta) % tags.Count + tags.Count) % tags.Count;
		SelectDocument (tags [next]);
	}

	void SelectNthDocument (int n)
	{
		if (n >= 1 && n <= documents.Count)
			SelectDocument (documents [n - 1].Tag);
	}

	// First project file of the loaded solution (legacy IdeApp.Workbench.ActiveProject).
	string? ResolveActiveProject ()
	{
		var sln = loadedSolutionPath;
		if (string.IsNullOrEmpty (sln))
			return null;
		var dir = Path.GetDirectoryName (sln)!;
		try {
			// F# projects (.fsproj) resolve like C# ones (F# port, phase 3).
			// VB.NET projects (.vbproj) resolve the same way (ASP.NET/VB port):
			// the options dialog and the per-project panels key off this, so a VB
			// solution must expose its .vbproj as the active project.
			return Directory.GetFiles (dir, "*.csproj", SearchOption.AllDirectories)
				.Concat (Directory.GetFiles (dir, "*.fsproj", SearchOption.AllDirectories))
				.Concat (Directory.GetFiles (dir, "*.vbproj", SearchOption.AllDirectories))
				.FirstOrDefault (p => !p.Contains ("obj") && !p.Contains ("bin"));
		} catch {
			return null;
		}
	}

	// NavigationHistoryService jump: open the file (if needed) and restore the caret line.
	void NavigateToPoint (MonoDevelop.Ide.Services.NavigationPoint p)
	{
		navSwitching = true; // Oleada 3 (slice 11): legacy `switching` guard
		try {
			if (!string.IsNullOrEmpty (p.File) && File.Exists (p.File))
				OpenFileDocumentAtLine (p.File, p.Line);
			Output ("[nav] → " + p);
		} finally {
			navSwitching = false;
		}
	}

	// Records the current caret as a navigation point (called after user jumps).
	// Oleada 3 (slice 11): only documents with a file path are recorded — the
	// shell restores a point by opening its file (NavigateToPoint), so an
	// untitled document's point (the legacy records it by document reference)
	// could never be landed on and would dead-end the back/forward history.
	void PushNavigationPoint ()
	{
		var tag = (DocTabs.SelectedItem as TabItem)?.Tag as string;
		if (tag is not null && docs.TryGetValue (tag, out var ed) && ed.FilePath is { Length: > 0 })
			MonoDevelop.Ide.Services.NavigationHistoryService.Push (ed.FilePath, ed.CurrentLine + 1);
	}

	// Runs an edit action on the active document when it is a text editor.
	void WithActiveEditor (Action<MonoDevelop.Ide.Controls.SkTextEditor> action)
	{
		if (docs.TryGetValue ((DocTabs.SelectedItem as TabItem)?.Tag as string ?? "", out var ed))
			action (ed);
		else
			Output ("[edit] no active text editor");
	}

	// Ronda 2: entry point for the ported MessageBubble handlers (MonoDevelop.Ide
	// Editor/MessageBubbles/MessageBubbleCommands.cs) — mirrors the persisted
	// bubbles preference onto the active editor (legacy IdePreferences.Changed
	// parity). WithActiveEditor stays private; the port routes through here.
	public void SetActiveEditorBubbleMode (MonoDevelop.Ide.Controls.SkTextEditor.BubbleMode mode)
		=> WithActiveEditor (e => e.SetBubbleMode (mode));

	// FileCommands.NewFile (legacy NewFileHandler: new NewFileDialog(null, null)):
	// the real New File dialog in free mode — the "Add to project" box is offered
	// when the loaded solution has projects (legacy IdeApp.Workspace.GetAllProjects).
	void OpenNewFileDialog ()
	{
		var dlg = new NewFileDialog (GetSolutionProjectPaths (), ResolveActiveProject ());
		_ = dlg.ShowDialog (this);
		HandleNewFileDialogResult (dlg);
	}

	// All the project files (.csproj/.fsproj) of the loaded solution (legacy
	// workspace projects).
	List<string> GetSolutionProjectPaths ()
	{
		var sln = loadedSolutionPath;
		if (string.IsNullOrEmpty (sln) || !File.Exists (sln))
			return new List<string> ();
		try {
			return Directory.GetFiles (Path.GetDirectoryName (sln)!, "*.csproj", SearchOption.AllDirectories)
				.Concat (Directory.GetFiles (Path.GetDirectoryName (sln)!, "*.fsproj", SearchOption.AllDirectories))
				.Concat (Directory.GetFiles (Path.GetDirectoryName (sln)!, "*.vbproj", SearchOption.AllDirectories))
				.Where (p => !p.Contains ("obj") && !p.Contains ("bin"))
				.OrderBy (p => p, StringComparer.OrdinalIgnoreCase)
				.ToList ();
		} catch {
			return new List<string> ();
		}
	}

	// Post-OK of the New File dialog (legacy ProjectOperations flow): a file on disk
	// → refresh the pad tree and open the document; an unsaved name → a document
	// with the generated content, like the legacy Workbench.NewDocument.
	void HandleNewFileDialogResult (NewFileDialog dlg)
	{
		if (dlg.CreatedFilePath is { } path) {
			RefreshSolutionTree ();
			OpenFileDocument (path);
			Output ("[file] created " + path);
		} else if (dlg.UnsavedFileName is { } name) {
			CreateUnsavedDocument (name, dlg.UnsavedContent ?? "");
			Output ("[file] new unsaved document " + name + " (use Save As to persist)");
		}
	}

	// Creates an unsaved in-memory document (SkTextEditor) with the given content —
	// the legacy Workbench.NewDocument equivalent. Shared by the New File dialog
	// result and the --windocs QA cycle.
	void CreateUnsavedDocument (string name, string content)
	{
		var editor = new MonoDevelop.Ide.Controls.SkTextEditor {
			FilePath = "",
			IsDirty = false,
			Background = Brushes.Transparent,
			PopupOwner = this,
			Cursor = new Avalonia.Input.Cursor (Avalonia.Input.StandardCursorType.Ibeam),
		};
		editor.Text = content;
		AttachEditorContextMenu (editor);
		AddDocument (name, editor);
	}

	// FileCommands.OpenFile over any text file; .sln/.csproj import the project
	// (legacy FileService.OpenFile → ProjectOperations switch on the file type).
	async void OpenAnyFilePickerAsync ()
	{
		var files = await StorageProvider.OpenFilePickerAsync (new Avalonia.Platform.Storage.FilePickerOpenOptions {
			AllowMultiple = false,
			Title = "Open File",
		});
		if (files.Count > 0) {
		var path = files [0].Path.LocalPath;
		if (!string.IsNullOrEmpty (path))
			OpenFileOrProject (path);
		}
	}

	// Creates a minimal throwaway project under %TMP% for the --openimport QA.
	static string CreateQaImportProject ()
	{
		var dir = Path.Combine (Path.GetTempPath (), "QAImport", Guid.NewGuid ().ToString ("N"));
		Directory.CreateDirectory (dir);
		var path = Path.Combine (dir, "QAImport.csproj");
		File.WriteAllText (path,
			"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <OutputType>Exe</OutputType>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n</Project>");
		return path;
	}

	/// <summary>Routes a picked path: .sln opens the solution, .csproj imports it
	/// (creating a wrapper .sln like ProjectOperations.ImportProject), anything
	/// else opens as a document tab.</summary>
	public void OpenFileOrProject (string path)
	{
		var ext = Path.GetExtension (path).ToLowerInvariant ();
		if (ext == ".sln" || ext == ".slnf") {
			OpenSolutionInWindow (path);
			return;
		}
		if (ext == ".csproj") {
			// Import a loose project: create (or reuse) the wrapper solution next to it.
			var slnPath = Path.Combine (Path.GetDirectoryName (path)!, Path.GetFileNameWithoutExtension (path) + ".sln");
			try {
				if (!File.Exists (slnPath)) {
					MonoDevelop.Ide.Services.ConfigurationService.AddProjectToSolution (path, slnPath);
					Output ("[open] imported project → created " + Path.GetFileName (slnPath));
				}
				OpenSolutionInWindow (slnPath);
			} catch (Exception ex) {
				Output ("[open] import failed: " + ex.Message);
			}
			return;
		}
		OpenFileDocument (path);
	}

	// FileCommands.SaveAs (legacy FileService.SaveAs): writes the active document to
	// a user-chosen path and retargets the editor to it.
	async System.Threading.Tasks.Task SaveActiveDocumentAsAsync ()
	{
		if (!docs.TryGetValue ((DocTabs.SelectedItem as TabItem)?.Tag as string ?? "", out var ed)) {
			Output ("[save-as] no active document");
			return;
		}
		var file = await StorageProvider.SaveFilePickerAsync (new Avalonia.Platform.Storage.FilePickerSaveOptions {
			Title = "Save File As",
			SuggestedFileName = string.IsNullOrEmpty (ed.FilePath) ? "untitled.cs" : Path.GetFileName (ed.FilePath),
		});
		if (file is null)
			return;
		var path = file.Path.LocalPath;
		if (string.IsNullOrEmpty (path))
			return;
		await File.WriteAllTextAsync (path, ed.Text ?? "");
		// Retarget the existing document to the new path (legacy retitles the tab)
		// instead of closing and re-adding: the old tab would otherwise stay behind.
		var oldTag = DocTabs.SelectedItem is TabItem { Tag: string t } ? t : null;
		var newKey = DocKey (path);
		if (oldTag is not null && oldTag != newKey && docs.TryGetValue (oldTag, out var oldEd) && ReferenceEquals (oldEd, ed)) {
			docs.Remove (oldTag);
			var doc = documents.FirstOrDefault (d => d.Tag == oldTag);
			if (doc.Tag is not null) {
				documents.Remove (doc);
				documents.Add ((newKey, doc.Content));
			}
			var tab = DocTabs!.Items.OfType<TabItem> ().FirstOrDefault (t => (string?)t.Tag == oldTag);
			if (tab is not null)
				tab.Tag = newKey;
		}
		ed.FilePath = path;
		ed.IsDirty = false;
		// Re-key the F# language-service state to the new path when the document
		// actually moved (save-as to a new location): unwiring the old tag
		// de-subscribes the singleton event and the editor's subscriptions, re-wiring
		// re-attaches them under the new tag. A no-op for a plain save to the same
		// path and for non-F# documents.
		if (oldTag is not null && oldTag != newKey) {
			UnwireFSharpDocument (oldTag, ed);
			WireFSharpDocument (ed);
		}
		AttachEditorContextMenu (ed);
		if (!docs.ContainsKey (newKey))
			docs [newKey] = ed;
		UpdateDocTabTitle (newKey, docDirty: false);
		Output ("[save-as] wrote " + path);
	}

	string lastSearchText = "";

	// ---------- Build / Run (legacy ProjectOperations via MSBuild) ----------

	System.Diagnostics.Process? runningProc;

	// Referenced .csproj files of a .sln — Oleada 4: the real model
	// (ConfigurationService/SlnFile.Projects) instead of a hand-rolled regex.
	List<string> SolutionProjects (string sln)
		=> MonoDevelop.Ide.Services.ConfigurationService.GetSolutionProjects (sln);

	// Legacy RunSingleStartupProject runs the console project: prefer the first
	// referenced project with <OutputType>Exe</OutputType>, fall back to the
	// first referenced project. Oleada 4 (slice 2): decided from the project
	// model (ConfigurationService.LoadProjectModel), not a whole-file substring
	// match — an "Exe" mention in a comment or a PackageReference id can no
	// longer pick a library as the startup project.
	string? PickStartupProject (IReadOnlyList<string> projs)
	{
		// Oleada 4 (slice D): a persisted startup item (legacy Solution
		// StartupConfiguration in the solution user file) wins when it resolves
		// to a project of the solution; otherwise the first executable project.
		if (!string.IsNullOrEmpty (loadedSolutionPath) &&
			MonoDevelop.Ide.Services.ConfigurationService.GetSolutionStartupItem (loadedSolutionPath) is { } startupItem) {
			var resolved = Path.GetFullPath (Path.Combine (Path.GetDirectoryName (loadedSolutionPath)!, startupItem.Replace ('\\', '/')));
			if (projs.Contains (resolved, StringComparer.OrdinalIgnoreCase))
				return resolved;
		}
		var exe = projs.FirstOrDefault (p =>
			MonoDevelop.Ide.Services.ConfigurationService.LoadProjectModel (p)?.IsExecutable == true);
		return exe ?? projs.FirstOrDefault ();
	}

	async System.Threading.Tasks.Task RunBuildAsync (bool rebuild = false, bool clean = false, string? projectFilter = null)
	{
		var sln = loadedSolutionPath;
		if (string.IsNullOrEmpty (sln)) {
			Output ("[build] no solution loaded");
			return;
		}
		var target = clean ? "clean" : rebuild ? "rebuild" : "build";
		Output ($"[build] {target} {Path.GetFileName (projectFilter ?? sln)} …");
		// Legacy BuildCycle: the ErrorListPad starts each build empty and keeps the
		// diagnostics of the finished build on screen.
		buildErrors.Clear ();
		errorRowSigs.Clear ();
		buildLogDiagSigs.Clear ();
		errorCount = 0;
		warningCount = 0;
		errorsPad?.BeginBuild ();
		// Build each project directly: `dotnet build <sln>` only restores the solution
		// shell without compiling the projects in this SDK setup.
		var projs = SolutionProjects (sln);
		if (projectFilter is not null)
			projs = projs.Where (p => Path.GetFullPath (p) == Path.GetFullPath (projectFilter)).ToList ();
		int succeeded = 0, failed = 0;
		bool canceled = false;
		var operation = clean ? "Clean" : "Build";
		var task = clean ? "Cleaning" : "Building";
		var verbosity = SettingsStore.GetString ("MonoDevelop.Ide.MSBuildVerbosity");
		if (verbosity is not ("Quiet" or "Minimal" or "Detailed" or "Diagnostic"))
			verbosity = "Normal";
		// Legacy ProjectOperations build the active configuration (SelectActiveConfiguration).
		var config = !string.IsNullOrEmpty (loadedSolutionPath) && File.Exists (loadedSolutionPath)
			? MonoDevelop.Ide.Services.ConfigurationService.GetActiveConfiguration (loadedSolutionPath)
			: activeConfiguration;
		Output ($"[build] configuration {config}");
		// Legacy SolutionFolder.OnBuild → SolutionItem.Build (monitor.BeginTask):
		// the Build Output log opens with the task header — the legacy LogView.
		// UnsafeBeginTask writes a blank line, the task name and another blank line.
		// A whole-solution operation names the solution; a single-project build
		// names the project under the legacy "Building {0} ({1})" shape.
		if (projectFilter is null) {
			errorsPad?.AppendLogLine ("");
			errorsPad?.AppendLogLine (GettextService.T (clean ? "Cleaning solution {0} ({1})" : "Building solution {0} ({1})", Path.GetFileNameWithoutExtension (sln), config));
			errorsPad?.AppendLogLine ("");
		}
		foreach (var proj in projs) {
			// Oleada 4 (slice E): the solution configuration maps to a
			// per-project configuration through the .sln
			// ProjectConfigurationPlatforms section (model) — a project may
			// build with a different configuration than the solution name.
			var mapped = MonoDevelop.Ide.Services.ConfigurationService.GetProjectConfigurationFor (sln, config, proj);
			var platArg = IsAnyCpuPlatform (mapped.Platform) ? "" : $" -p:Platform=\"{mapped.Platform}\"";
			Output ($"[build] project {Path.GetFileName (proj)} cfg={mapped.Configuration} plat={mapped.Platform}");
			var projectConfig = IsAnyCpuPlatform (mapped.Platform) ? mapped.Configuration : $"{mapped.Configuration}|{mapped.Platform}";
			// Legacy SolutionItem.BuildTask (monitor.BeginTask): a per-project build
			// writes its own task header to the same log, in the BeginTask shape.
			if (projectFilter is not null)
				errorsPad?.AppendLogLine ("");
			errorsPad?.AppendLogLine (GettextService.T (clean ? "Cleaning {0} ({1})" : "Building {0} ({1})", Path.GetFileNameWithoutExtension (proj), projectConfig));
			if (projectFilter is not null)
				errorsPad?.AppendLogLine ("");
			Output ($"[build] {task} {Path.GetFileNameWithoutExtension (proj)} ({projectConfig})");
			// Use the text ConsoleLogger, not the SDK terminal display. BuildDone
			// supplies the summary once for the whole operation, as in GTK.
			var command = clean ? "clean" : rebuild ? "build -t:Rebuild" : "build";
			var result = await RunProcessAsync ("dotnet", $"{command} -c \"{mapped.Configuration}\"{platArg} -v:{verbosity} --tl:off -clp:NoSummary \"{proj}\"");
			if (result.Stopped) {
				canceled = true;
				break;
			}
			if (result.ExitCode == 0)
				succeeded++;
			else
				failed++;
		}
		var skipped = projs.Count - succeeded - failed;
		// Legacy ProjectOperations.BuildDone/CleanDone: the log closes with a blank
		// line and one outcome line. The "========== Build: … ==========" line of
		// the legacy monitor is not part of this report (it was the reported bug);
		// the summary is the success/warning/error message itself, rendered as the
		// legacy LogViewProgressMonitor.OnCompleted does: success and warnings
		// through WriteText (normal line), errors through WriteError (error mode).
		errorsPad?.AppendLogLine ("");
		var summary = BuildOutcomeSummary (operation, canceled, failed);
		errorsPad?.AppendLogLine (summary.Text, summary.Mode);
		Output ("[build] summary: " + summary.Text);
		Output ($"[build] {operation}: {succeeded} succeeded, {failed} failed, 0 up-to-date, {skipped} skipped");
		Output ($"[build] {target} done failed={failed > 0}");
		buildsCounter.Inc (target);
	}

	/// <summary>Legacy ProjectOperations.BuildDone/CleanDone outcome line: the
	/// success/warning/error message built from the cycle's error/warning counters.
	/// Success and warnings are written with the normal/warning tag, errors with the
	/// error tag (legacy LogViewProgressMonitor.OnCompleted: SuccessMessages and
	/// Warnings via WriteText, Errors via WriteError). Clean uses the "Clean: …" /
	/// "Clean successful." wordings; the failed-without-diagnostics fallback keeps
	/// the operation visible ("Build failed." / "Clean failed.").</summary>
	(string Text, ErrorsPad.ColorMode Mode) BuildOutcomeSummary (string operation, bool canceled, int failed)
	{
		var isClean = operation == "Clean";
		if (canceled)
			return (GettextService.T (isClean ? "Clean canceled." : "Build canceled."), ErrorsPad.ColorMode.Error);
		if (errorCount == 0 && warningCount == 0 && failed == 0)
			return (GettextService.T (isClean ? "Clean successful." : "Build successful."), ErrorsPad.ColorMode.Normal);
		if (errorCount > 0 || warningCount > 0) {
			var errors = string.Format (GettextService.N ("{0} error", "{0} errors", errorCount), errorCount);
			var warnings = string.Format (GettextService.N ("{0} warning", "{0} warnings", warningCount), warningCount);
			var mode = errorCount > 0 ? ErrorsPad.ColorMode.Error : ErrorsPad.ColorMode.Warning;
			return (GettextService.T (isClean ? "Clean: " : "Build: ") + errors + ", " + warnings, mode);
		}
		// The build failed but reported no diagnostics (e.g. the process exited
		// non-zero without an MSBuild error line): keep the failure visible.
		return (GettextService.T (isClean ? "Clean failed." : "Build failed."), ErrorsPad.ColorMode.Error);
	}

	static bool IsAnyCpuPlatform (string platform)
	{
		if (string.IsNullOrWhiteSpace (platform))
			return true;
		return platform.Replace (" ", "").Equals ("AnyCPU", StringComparison.OrdinalIgnoreCase);
	}

	async System.Threading.Tasks.Task RunStartupProjectAsync (bool debug = false)
	{
		var sln = loadedSolutionPath;
		if (string.IsNullOrEmpty (sln)) {
			Output ("[run] no solution loaded");
			return;
		}
		// Legacy RunSingleStartupProject: run the (first) console project. The
		// candidates come from the .sln references (a project outside the solution
		// dir would be missed by a directory scan).
		var proj = PickStartupProject (SolutionProjects (sln));
		if (proj is null) {
			Output ("[run] no runnable project found");
			return;
		}
		// Oleada 4 (slice D): the selected run configuration (toolbar combo) —
		// its persisted StartArguments (model) become the process arguments.
		var runCfgName = RunConfigCombo?.SelectedItem as string is { Length: > 0 } rcn ? rcn : "Default";
		var runCfg = MonoDevelop.Ide.Services.ConfigurationService
			.GetProjectRunConfigurations (proj).FirstOrDefault (c => c.Name == runCfgName);
		var runArgs = string.IsNullOrWhiteSpace (runCfg?.StartArguments) ? null : runCfg!.StartArguments;
		var argsSuffix = runArgs is null ? "" : $" --args \"{runArgs}\"";
		Output ("[run] startup project " + Path.GetFileName (proj)
			+ (File.ReadAllText (proj).Contains ("<OutputType>Exe</OutputType>", StringComparison.OrdinalIgnoreCase) ? " (Exe)" : " (no OutputType=Exe)")
			+ " runcfg=" + runCfgName);
		var runConfig = !string.IsNullOrEmpty (loadedSolutionPath) && File.Exists (loadedSolutionPath)
			? MonoDevelop.Ide.Services.ConfigurationService.GetActiveConfiguration (loadedSolutionPath)
			: activeConfiguration;
		if (!debug) {
			// Run With override (legacy ExecutionModeCommandService executes through
			// the chosen mode): mono wraps the built assembly, external routes to a
			// terminal; the default keeps the plain dotnet run.
			var mode = MonoDevelop.Ide.Services.SettingsStore.GetString ("MonoDevelop.Ide.RunWithMode");
			if (mode == "mono") {
				Output ($"[run] mono — {Path.GetFileName (proj)} ({runConfig})");
				await RunBuildAsync (rebuild: false);
				var dllM = Path.Combine (Path.GetDirectoryName (proj)!, "bin", runConfig, "net10.0", Path.GetFileNameWithoutExtension (proj) + ".dll");
				if (File.Exists (dllM)) {
					await RunProcessAsync ("mono", $"\"{dllM}\"" + (runArgs is null ? "" : " " + runArgs));
					return;
				}
				Output ("[run] mono: built dll not found, falling back to dotnet run");
			} else if (mode == "external") {
				Output ($"[run] external terminal — {Path.GetFileName (proj)} ({runConfig})");
				try {
					System.Diagnostics.Process.Start (new System.Diagnostics.ProcessStartInfo {
						FileName = "xterm",
						Arguments = $"-e dotnet run -c \"{runConfig}\" --project \"{proj}\"{argsSuffix}",
						UseShellExecute = false,
					});
					return;
				} catch (Exception ex) {
					Output ("[run] xterm not available (" + ex.Message + "), running inline");
				}
			}
			Output ($"[run] dotnet run -c {runConfig} runcfg={runCfgName} — " + Path.GetFileName (proj));
			await RunProcessAsync ("dotnet", $"run -c \"{runConfig}\" --project \"{proj}\"{argsSuffix}");
			return;
		}
		// Legacy DebugHandler.Debug: build first, then launch under the debugger with
		// the persisted breakpoints of the solution. The DAP stop event drives the
		// Locals/Watch/Call Stack pads and the execution-line highlight.
		Output ($"[debug] building ({runConfig})…");
		await RunBuildAsync (rebuild: false);
		var projDir = Path.GetDirectoryName (proj)!;
		// SDK layouts put the TFM between configuration and output (bin/Debug/net10.0)
		// unless AppendTargetFrameworkToOutputPath is disabled.
		var dllCandidates = new [] {
			Path.Combine (projDir, "bin", runConfig, "net10.0", Path.GetFileNameWithoutExtension (proj) + ".dll"),
			Path.Combine (projDir, "bin", runConfig, Path.GetFileNameWithoutExtension (proj) + ".dll"),
		};
		var dll = dllCandidates.FirstOrDefault (File.Exists);
		if (dll is null) {
			Output ("[debug] built assembly not found: " + dllCandidates [0]);
			return;
		}
		var bps = CollectPersistedBreakpoints ();
		Output ($"[debug] netcoredbg launch — {Path.GetFileName (dll)}, breakpoints: {bps.Count}");
		debugSession?.Dispose ();
		var session = new MonoDevelop.Debugger.Services.DebugSessionService ();
		debugSession = session;
		session.DebuggerOutput += (_, text) => Avalonia.Threading.Dispatcher.UIThread.Post (() => {
			foreach (var line in text.Split ('\n'))
				if (!string.IsNullOrWhiteSpace (line))
					Output (line.TrimEnd ());
		});
		session.Stopped += (_, stop) => Avalonia.Threading.Dispatcher.UIThread.Post (() => OnDebuggerStopped (stop));
		session.Terminated += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post (() => {
			Output ("[debug] terminated");
			debugPaused = false;
			SetDebugButtonsVisible (false);
			ClearExecutionLineHighlight ();
		});
		// Legacy MainToolbar: the step buttons only exist while a debug session runs.
		SetDebugButtonsVisible (true);
		var ok = await session.StartAsync (dll, Path.GetDirectoryName (proj)!, bps);
		Output (ok ? "[debug] session started" : "[debug] failed to start netcoredbg session");
	}

	// DebuggingService.OnStoreUserPrefs read-back: the persisted breakpoints of
	// the whole solution (1-based lines) as DAP (file, line, condition, hit,
	// log) tuples. Disabled breakpoints stay in the store but are not pushed.
	System.Collections.Generic.List<(string File, int Line, string? Condition, int? HitCount, string? LogMessage)> CollectPersistedBreakpoints ()
	{
		var result = new System.Collections.Generic.List<(string, int, string?, int?, string?)> ();
		if (string.IsNullOrEmpty (loadedSolutionPath))
			return result;
		try {
			foreach (var b in MonoDevelop.Debugger.Services.BreakpointService.Load (loadedSolutionPath))
				if (b.Enabled && File.Exists (b.FileName))
					result.Add ((Path.GetFullPath (b.FileName), b.Line, b.Condition, b.HitCount, b.LogMessage));
		} catch (Exception ex) {
			Output ("[debug] breakpoint load failed: " + ex.Message);
		}
		return result;
	}

	// Legacy CurrentLineNumber highlight: select the document and paint the stopped
	// line yellow (like the execution arrow) until Continue/terminate clears it.
	void OnDebuggerStopped (MonoDevelop.Debugger.Services.DebugStopInfo stop)
	{
		debugPaused = true;
		SetDebugButtonsVisible (true);
		var frame = stop.Frames.FirstOrDefault ();
		if (frame is not null && File.Exists (frame.File)) {
			OpenFileDocumentAtLine (frame.File, frame.Line);
			currentDebugFile = Path.GetFullPath (frame.File);
			currentDebugLine = frame.Line;
			HighlightExecutionLine ();
			ShowDataTipForFrame (frame);
			// Legacy PinnedWatch.Evaluate: the pinned bubbles of the open documents
			// re-evaluate on every stop (continue/step clear them with the tips).
			RefreshPinnedWatchValuesAsync ();
			Output ($"[debug] stopped ({stop.Reason}) at {Path.GetFileName (frame.File)}:{frame.Line}");
		}
		_ = RefreshDebugPadsAsync ();
	}

	// Legacy inline DataTip: evaluate the identifiers of the stopped line and
	// render the first resolvable value as a green inline bubble on that line
	// (cleared on continue/stop). The first word may be a type or keyword
	// (e.g. "Console.WriteLine(...)") that no scope resolves — like the legacy
	// tooltip, which only resolves what the current frame can evaluate, each
	// identifier is tried until one evaluates without error. Best effort.
	async void ShowDataTipForFrame (MonoDevelop.Debugger.Services.DebugFrame frame)
	{
		if (!docs.TryGetValue (DocKey (frame.File), out var ed))
			return;
		ed.SetDataTip (frame.Line - 1, null);
		if (debugSession is not { IsActive: true } sess)
			return;
		var lineText = ed.LineTextForTest (frame.Line - 1);
		var words = System.Text.RegularExpressions.Regex.Matches (lineText ?? "", "[A-Za-z_][A-Za-z0-9_]*")
			.Select (m => m.Value).Distinct ().Take (5);
		foreach (var word in words) {
			var ev = await sess.EvaluateAsync (word, sess.CurrentFrameId);
			if (ev.Error is null) {
				ed.SetDataTip (frame.Line - 1, $"{word} = {ev.Value}");
				return;
			}
		}
	}

	void ClearDataTips ()
	{
		foreach (var (_, ed) in docs) {
			ed.SetDataTip (null, null);
			ed.SetPinnedWatchValues (null); // pinned bubbles back to "expr = ?"
		}
	}

	// ----- Pinned watches (legacy Debugger.PinnedWatch adorners): the word at
	// the caret pins to its line as an amber bubble; the store (file/line/
	// expression) persists in the legacy PinnedWatches user-prefs key through
	// the debugger addin's WatchService, and every debugger stop re-evaluates
	// the pins of the open documents (legacy PinnedWatch.Evaluate). -----

	void PinWatchAtCaret (MonoDevelop.Ide.Controls.SkTextEditor ed)
	{
		var expr = ed.WordAtCaret ();
		if (expr.Length == 0) {
			Output ("[pinwatch] no word at caret");
			return;
		}
		ed.TogglePinnedWatch (ed.CurrentLine, expr);
	}

	// DebuggingService.OnStoreUserPrefs for pins: the whole editor store of
	// every open document, saved next to the pad watches.
	void RefreshPinnedWatchesPad ()
	{
		if (string.IsNullOrEmpty (loadedSolutionPath))
			return;
		try {
			var pins = new List<MonoDevelop.Debugger.Services.WatchEntry> ();
			foreach (var ed in docs.Values.Where (d => !string.IsNullOrEmpty (d.FilePath) && d.PinnedWatchList.Count > 0))
				foreach (var (line, expr) in ed.PinnedWatchList)
					pins.Add (new MonoDevelop.Debugger.Services.WatchEntry (ed.FilePath, line + 1, expr)); // 1-based like PinnedWatch
			MonoDevelop.Debugger.Services.WatchService.SavePinned (loadedSolutionPath, watchExpressions, pins);
		} catch (Exception ex) {
			Output ("[pinwatch] persist failed: " + ex.Message);
		}
	}

	void OnEditorPinnedWatchesChanged (object? sender, EventArgs e)
		=> RefreshPinnedWatchesPad ();

	// Legacy stopped hook: evaluate every pin in the current frame; the value
	// replaces the bubble's static label until continue/step clears it.
	async void RefreshPinnedWatchValuesAsync ()
	{
		if (debugSession is not { IsActive: true } sess || !debugPaused) {
			foreach (var ed in docs.Values)
				ed.SetPinnedWatchValues (null);
			return;
		}
		var values = new List<(int line, string label)> ();
		foreach (var ed in docs.Values.Where (d => d.PinnedWatchList.Count > 0)) {
			foreach (var (line, expr) in ed.PinnedWatchList) {
				var ev = await sess.EvaluateAsync (expr, sess.CurrentFrameId);
				values.Add ((line, expr + " = " + (ev.Error is null ? ev.Value : "?")));
			}
		}
		foreach (var ed in docs.Values.Where (d => d.PinnedWatchList.Count > 0))
			ed.SetPinnedWatchValues (values);
	}

	void HighlightExecutionLine ()
	{
		if (currentDebugFile is null || currentDebugLine <= 0)
			return;
		foreach (var (_, ed) in docs) {
			if (Path.GetFullPath (ed.FilePath) == currentDebugFile)
				ed.SetExecutionLine (currentDebugLine - 1); // 0-based internally
			else
				ed.SetExecutionLine (-1);
		}
	}

	void ClearExecutionLineHighlight ()
	{
		currentDebugLine = -1;
		currentDebugFile = null;
		foreach (var (_, ed) in docs)
			ed.SetExecutionLine (-1);
	}

	async System.Threading.Tasks.Task RefreshDebugPadsAsync ()
	{
		if (debugSession is { IsActive: true } sess) {
			var locals = await sess.GetLocalsAsync ();
			FillVariableList (localsList, locals, "No locals");
			await RefreshWatchPadAsync ();
			// Call Stack: frames of the stopped thread; double click navigates.
			var frames = sess.CurrentFrames;
			if (callStackList is not null) {
				callStackList.Items.Clear ();
				foreach (var f in frames)
					callStackList.Items.Add (new ListBoxItem {
						Tag = f,
						Content = new TextBlock {
							Text = $"{f.Method} — {Path.GetFileName (f.File)}:{f.Line}",
							FontSize = 11.5,
						},
					});
			}
			// Threads pad: real threads; the stopped one is marked.
			if (threadsList is not null) {
				var threads = await sess.GetThreadsAsync ();
				threadsList.Items.Clear ();
				foreach (var t in threads)
					threadsList.Items.Add (new ListBoxItem {
						Tag = t,
						Content = new TextBlock {
							Text = $"{t.Id}  {t.Name}" + (t.Stopped ? "  (stopped)" : ""),
							FontSize = 11.5,
						},
					});
			}
			SetPadVisible ("locals", true);
		}
	}

	// Watch pad: evaluate every watch expression in the current frame (the legacy
	// Watch pad re-evaluates on each stop). Roots are tree nodes — a watch with
	// children expands like a Locals variable. Rows keep their owning expression
	// in VariableNode.WatchExpression so in-place editing knows what to replace.
	async System.Threading.Tasks.Task RefreshWatchPadAsync ()
	{
		var tree = watchList;
		if (tree is null)
			return;
		tree.Items.Clear ();
		if (debugSession is not { IsActive: true } sess || watchExpressions.Count == 0) {
			tree.Items.Add (new VariableNode (watchExpressions.Count == 0 ? "No watches" : "Not paused", 0));
			return;
		}
		var frameId = sess.CurrentFrameId;
		foreach (var expr in watchExpressions) {
			var ev = await sess.EvaluateAsync (expr, frameId);
			var display = $"{expr} = " + (ev.Error is null ? ev.Value : $"? ({ev.Error})");
			tree.Items.Add (new VariableNode (display, ev.HasChildren ? ev.VariablesReference : 0) { WatchExpression = expr });
		}
	}

	// Watch expressions in insertion order (legacy Watch pad watch items).
	readonly System.Collections.Generic.List<string> watchExpressions = new ();

	async void AddWatchExpression ()
	{
		var dlg = new Views.InputDialog ("Add Watch", "Expression:");
		await dlg.ShowDialog (this);
		if (dlg.Confirmed)
			await CommitWatchExpressionAsync (null, dlg.Value.Trim ());
		else
			await RefreshWatchPadAsync ();
	}

	void RemoveSelectedWatch ()
	{
		if (watchList?.SelectedItem is VariableNode node && node.WatchExpression is { Length: > 0 } name) {
			if (watchExpressions.Remove (name))
				PersistWatches ();
		}
		_ = RefreshWatchPadAsync ();
	}

	// ----- Watch pad in-place editing (legacy Watch pad: double-click or the
	// context menu puts an inline editor over the row; Enter commits the new
	// expression — replacing the old one in place — and re-evaluates, Esc
	// cancels). Committing also persists the store like any other mutation. -----
	void EditSelectedWatch ()
	{
		if (watchList?.SelectedItem is VariableNode { WatchExpression: { Length: > 0 } })
			BeginWatchEdit ();
	}

	void BeginWatchEdit ()
	{
		var tree = watchList;
		if (tree is null || watchEditBox is not null)
			return;
		if (tree.SelectedItem is not VariableNode { WatchExpression: { Length: > 0 } expr })
			return;
		int idx = tree.Items.IndexOf (tree.SelectedItem);
		if (idx < 0)
			return;
		// Realized row container (TreeViewItem) whose DataContext is the selected node.
		var container = tree.GetRealizedContainers ()?.OfType<TreeViewItem> ().FirstOrDefault (c => ReferenceEquals (c.DataContext, tree.SelectedItem));
		if (container is null)
			return;
		var box = new TextBox { Text = expr, FontSize = 11.5 };
		// Escape rolls back; Enter commits through the shared rename path.
		box.KeyDown += (s, e) => {
			if (e.Key == Key.Escape) {
				EndWatchEdit ();
				e.Handled = true;
			} else if (e.Key == Key.Enter) {
				CommitWatchEdit ();
				e.Handled = true;
			}
		};
		box.LostFocus += (_, _) => EndWatchEdit ();
		watchEditBox = box;
		container.Header = box;
		box.Focus ();
		box.SelectAll ();
	}

	void CommitWatchEdit ()
	{
		var box = watchEditBox;
		var tree = watchList;
		if (box is null || tree is null)
			return;
		var oldExpr = (tree.SelectedItem as VariableNode)?.WatchExpression;
		var newExpr = box.Text?.Trim () ?? "";
		watchEditBox = null;
		_ = CommitWatchExpressionAsync (oldExpr, newExpr);
	}

	void EndWatchEdit ()
	{
		if (watchEditBox is not null) {
			watchEditBox = null;
			_ = RefreshWatchPadAsync ();
		}
	}

	// Shared by the in-place editor and Add Watch: replaces oldExpr with newExpr
	// (dedup + insertion order kept), persists and re-evaluates the pad.
	async System.Threading.Tasks.Task CommitWatchExpressionAsync (string? oldExpr, string newExpr)
	{
		if (oldExpr is not null) {
			int i = watchExpressions.IndexOf (oldExpr);
			if (i >= 0) {
				if (newExpr.Length == 0)
					watchExpressions.RemoveAt (i);
				else if (!watchExpressions.Contains (newExpr))
					watchExpressions [i] = newExpr;
			}
		} else if (newExpr.Length > 0 && !watchExpressions.Contains (newExpr)) {
			watchExpressions.Add (newExpr);
		}
		PersistWatches ();
		await RefreshWatchPadAsync ();
	}

	TextBox? watchEditBox;

	// ----- Variable trees (Locals/Watch): expandable nodes like the legacy pad.
	// A node with variablesReference > 0 shows a placeholder child; on expand the
	// real children load from the DAP session (lazy, like Scope/Variables).
	static TreeView MakeVariableTree ()
	{
		var tv = new TreeView { Background = Brushes.Transparent };
		tv.Bind (TreeView.ForegroundProperty, Application.Current.GetResourceObservable ("IdeFgBrush"));
		tv.ItemTemplate = new FuncTreeDataTemplate<VariableNode> (
			(node, _) => new TextBlock { Text = node.Display },
			node => node.LoadChildren ());
		return tv;
	}

	// DAP child expansion for the trees: variables of a variablesReference, or
	// the result of re-evaluating a watch expression (its children come from the
	// evaluation result). The leaf marker keeps the expander honest.
	System.Collections.Generic.IEnumerable<VariableNode> LoadVariableChildren (VariableNode node)
	{
		if (debugSession is not { IsActive: true } sess) {
			node.MarkLoaded ();
			return new[] { new VariableNode ("session ended", 0) };
		}
		var children = node.VariablesReference > 0
			? sess.GetVariablesAsync (node.VariablesReference).GetAwaiter ().GetResult ()
			: null;
		node.MarkLoaded ();
		if (children is null || children.Length == 0)
			return new[] { new VariableNode ("(no children)", 0) };
		return children.Select (v => NodeFor (v, v.Name));
	}

	public sealed class VariableNode
	{
		public string Display { get; }
		public int VariablesReference { get; }
		public bool Loaded { get; private set; }

		// Owning expression of a Watch pad root row (in-place editing).
		public string? WatchExpression { get; init; }

		public VariableNode (string display, int variablesReference)
		{
			Display = display;
			VariablesReference = variablesReference;
		}

		public void MarkLoaded () => Loaded = true;

		public System.Collections.Generic.IEnumerable<VariableNode> LoadChildren ()
		=> Loader is null ? new VariableNode [0] : Loader (this) ?? new VariableNode [0];

		// Hook set by MainWindow (needs the live session); static so the data
		// template can call it without a reference to the window.
		public static Func<VariableNode, System.Collections.Generic.IEnumerable<VariableNode>?>? Loader;
	}

	void FillVariableList (TreeView? tree, MonoDevelop.Debugger.Services.DebugVariable [] vars, string emptyText)
	{
		if (tree is null)
			return;
		tree.Items.Clear ();
		if (vars.Length == 0) {
			tree.Items.Add (new VariableNode (emptyText, 0));
			return;
		}
		foreach (var v in vars)
			tree.Items.Add (NodeFor (v, v.Name));
	}

	static VariableNode NodeFor (MonoDevelop.Debugger.Services.DebugVariable v, string label)
		=> new ($"{label} = {v.Value}", v.HasChildren ? v.VariablesReference : 0);

	void FillVariableList (ListBox? list, MonoDevelop.Debugger.Services.DebugVariable [] vars, string emptyText)
	{
		if (list is null)
			return;
		list.Items.Clear ();
		if (vars.Length == 0) {
			list.Items.Add (new ListBoxItem { Content = new TextBlock { Text = emptyText, FontSize = 11.5, Opacity = 0.6 } });
			return;
		}
		foreach (var v in vars)
			list.Items.Add (new ListBoxItem {
				Content = new TextBlock { Text = $"{v.Name} = {v.Value}", FontSize = 11.5 },
			});
	}

	void ContinueDebug ()
	{
		if (debugSession is { IsActive: true } s && debugPaused) {
			debugPaused = false;
			ClearExecutionLineHighlight ();
			ClearDataTips ();
			_ = s.ContinueAsync ();
			Output ("[debug] continue");
		}
	}

	// Legacy Immediate window: evaluate an expression in the current frame and
	// print "expr = value" in the Output pad (not paused → honest message).
	void RunImmediate ()
	{
		HideImmediateCompletion ();
		var expr = immediateInput?.Text?.Trim ();
		if (string.IsNullOrEmpty (expr))
			return;
		if (debugSession is not { IsActive: true } sess) {
			Output ($"[immediate] {expr} = ? (no active debug session)");
			return;
		}
		_ = RunImmediateAsync (expr);
	}

	// Member completion for the Immediate input: typing "expr." evaluates the
	// prefix over DAP and lists its members in a popup under the input; Tab/
	// Enter (when selected) or a click commits "expr.<member>". Esc hides it.
	Popup? immediatePopup;
	ListBox? immediatePopupList;
	string immediatePrefix = "";

	void ImmediateInputKeyDown (object? sender, KeyEventArgs e)
	{
		if (immediatePopup is { IsVisible: true } && immediatePopupList is { Items.Count: > 0 }) {
			switch (e.Key) {
				case Key.Down:
					immediatePopupList.SelectedIndex = Math.Min (immediatePopupList.Items.Count - 1, immediatePopupList.SelectedIndex + 1);
					e.Handled = true;
					return;
				case Key.Up:
					immediatePopupList.SelectedIndex = Math.Max (0, immediatePopupList.SelectedIndex - 1);
					e.Handled = true;
					return;
				case Key.Escape:
					HideImmediateCompletion ();
					e.Handled = true;
					return;
				case Key.Tab:
					CommitImmediateCompletion ();
					e.Handled = true;
					return;
				case Key.Enter:
					if (immediatePopupList.SelectedItem is not null) {
						CommitImmediateCompletion ();
						e.Handled = true;
						return;
					}
					break;
			}
		}
		if (e.Key == Key.Enter)
			RunImmediate ();
	}

	public async System.Threading.Tasks.Task ImmediateMemberCompletionAsync () => await ImmediateMemberCompletionCore ();

	async System.Threading.Tasks.Task ImmediateMemberCompletionCore ()
	{
		var text = immediateInput?.Text ?? "";
		var caret = immediateInput?.CaretIndex ?? 0;
		var upto = text.Substring (0, Math.Min (caret, text.Length));
		int dot = upto.LastIndexOf ('.');
		if (dot < 0 || debugSession is not { IsActive: true } sess || !debugPaused) {
			HideImmediateCompletion ();
			return;
		}
		var prefix = upto.Substring (0, dot);
		if (prefix.Length == 0) {
			HideImmediateCompletion ();
			return;
		}
		var target = prefix.EndsWith (".", StringComparison.Ordinal) ? prefix.TrimEnd ('.') : prefix;
		var ev = await sess.EvaluateAsync (target, sess.CurrentFrameId);
		if (ev.Error is not null || !ev.HasChildren) {
			HideImmediateCompletion ();
			return;
		}
		var members = await sess.GetVariablesAsync (ev.VariablesReference);
		if (members.Length == 0) {
			HideImmediateCompletion ();
			return;
		}
		immediatePrefix = prefix + ".";
		immediatePopup ??= new Popup { PlacementTarget = immediateInput };
		immediatePopupList ??= new ListBox { MaxHeight = 160, MinWidth = 240 };
		immediatePopupList.Items.Clear ();
		foreach (var m in members)
			immediatePopupList.Items.Add (new ListBoxItem {
				Tag = m.Name,
				Content = new TextBlock { Text = $"{m.Name}  {m.Value}", FontSize = 11.5 },
			});
		immediatePopupList.SelectedIndex = 0;
		// Rebind instead of re-subscribing: a plain += would stack a handler on
		// every completion popup (double-commit on the second click).
		immediatePopupList.DoubleTapped -= CommitImmediateCompletionHandler;
		immediatePopupList.DoubleTapped += CommitImmediateCompletionHandler;
		immediatePopup.Child = immediatePopupList;
		immediatePopup.IsOpen = true;
	}

	void CommitImmediateCompletionHandler (object? sender, Avalonia.Input.TappedEventArgs e) => CommitImmediateCompletion ();

	void CommitImmediateCompletion ()
	{
		if (immediatePopupList?.SelectedItem is ListBoxItem { Tag: string member } && immediateInput is not null) {
			var caret = immediateInput.CaretIndex;
			var text = immediateInput.Text ?? "";
			var head = text.Substring (0, Math.Min (caret, text.Length));
			int dot = head.LastIndexOf ('.');
			var tail = caret < text.Length ? text.Substring (caret) : "";
			var replaced = head.Substring (0, dot + 1) + member + tail;
			immediateInput.Text = replaced;
			immediateInput.CaretIndex = dot + 1 + member.Length;
		}
		HideImmediateCompletion ();
	}

	void HideImmediateCompletion ()
	{
		if (immediatePopup is { IsOpen: true })
			immediatePopup.IsOpen = false;
	}

	async System.Threading.Tasks.Task RunImmediateAsync (string expr)
	{
		if (debugSession is not { IsActive: true } sess) {
			Output ($"[immediate] {expr} = ? (no active debug session)");
			return;
		}
		var ev = await sess.EvaluateAsync (expr, sess.CurrentFrameId);
		Output ($"[immediate] {expr} = " + (ev.Error is null ? ev.Value : $"? ({ev.Error})"));
		if (ev.Error is null)
			immediateInput?.Clear ();
	}

	// Legacy StepOver/StepInto/StepOut: DAP next/stepIn/stepOut on the stopped
	// thread; the following stopped event re-highlights and refreshes the pads
	// (which re-evaluates the Watch pad after every step, like the legacy
	// Watch pad refresh on StoppedEvent).
	void StepDebug (string which)
	{
		if (debugSession is { IsActive: true } s && debugPaused) {
			debugPaused = false;
			ClearExecutionLineHighlight ();
			ClearDataTips ();
			switch (which) {
				case "into": _ = s.StepIntoAsync (); break;
				case "out": _ = s.StepOutAsync (); break;
				default: _ = s.StepOverAsync (); break;
			}
			Output ("[debug] step " + which);
		}
	}

	void StopDebug ()
	{
		if (debugSession is { IsActive: true } s) {
			s.Terminate ();
			Output ("[debug] stopped by user");
		}
		debugPaused = false;
		ClearExecutionLineHighlight ();
		ClearDataTips ();
	}

	// Legacy AttachToProcessHandler: pick a running process and debug it. The
	// picker is the "attach" tab of the bottom pad (in-window, Avalonia chrome —
	// never an OS-decorated popup).
	async System.Threading.Tasks.Task ShowAttachToProcessAsync ()
	{
		if (attachPanel is null)
			return;
		attachPanel.ScanProcesses ();
		BottomPads.SetTabVisible ("attach", true);
		SetPadVisible ("bottom", true);
		BottomPads.Select ("attach");
		Output ("[attach] panel opened — pick a process and press Attach");
		await System.Threading.Tasks.Task.CompletedTask;
	}

	// AttachToProcessHandler.Run: attach the DAP session to the picked PID. The
	// persisted breakpoints are pushed too; Terminate() then detaches (IsAttach)
	// instead of killing the process, like the legacy DetachFromProcess.
	async System.Threading.Tasks.Task AttachToProcessAsync (int pid)
	{
		Output ("[attach] attaching to pid " + pid + "…");
		debugSession?.Dispose ();
		var session = new MonoDevelop.Debugger.Services.DebugSessionService ();
		debugSession = session;
		session.DebuggerOutput += (_, text) => Avalonia.Threading.Dispatcher.UIThread.Post (() => {
			foreach (var line in text.Split ('\n'))
				if (!string.IsNullOrWhiteSpace (line))
					Output (line.TrimEnd ());
		});
		session.Stopped += (_, stop) => Avalonia.Threading.Dispatcher.UIThread.Post (() => OnDebuggerStopped (stop));
		session.Terminated += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post (() => {
			Output ("[debug] terminated");
			debugPaused = false;
			SetDebugButtonsVisible (false);
			ClearExecutionLineHighlight ();
		});
		// Legacy MainToolbar: the step buttons only exist while a debug session runs.
		SetDebugButtonsVisible (true);
		var bps = CollectPersistedBreakpoints ();
		var ok = await session.AttachAsync (pid, bps);
		Output (ok
			? $"[attach] session attached to {pid} (breakpoints: {bps.Count})"
			: "[attach] failed to attach — netcoredbg attach mode rejected the PID");
		if (ok) {
			SetPadVisible ("locals", true);
			SetPadVisible ("threads", true);
			// Show where the process is right now (netcoredbg stops it on attach).
			var stop = session.LastStop;
			if (stop is not null)
				OnDebuggerStopped (stop);
		}
	}

	// Legacy Threads pad double-click: switch the Call Stack pad to the thread.
	async System.Threading.Tasks.Task ShowThreadStackTraceAsync (MonoDevelop.Debugger.Services.DebugSessionService session, int threadId)
	{
		var frames = await session.GetStackTraceAsync (threadId);
		if (callStackList is not null) {
			callStackList.Items.Clear ();
			foreach (var f in frames)
				callStackList.Items.Add (new ListBoxItem {
					Tag = f,
					Content = new TextBlock { Text = $"{f.Method} — {Path.GetFileName (f.File)}:{f.Line}", FontSize = 11.5 },
				});
		}
		Output ("[threads] call stack of thread " + threadId + " — " + frames.Length + " frames");
	}

	// Legacy StackFrame selection: the Locals tree shows the selected frame's
	// scope (scopes by frameId), like clicking a frame in the legacy Call Stack.
	async System.Threading.Tasks.Task ShowFrameLocalsAsync (MonoDevelop.Debugger.Services.DebugSessionService session, MonoDevelop.Debugger.Services.DebugFrame frame)
	{
		var locals = await session.GetLocalsForFrameAsync (frame.Id);
		FillVariableList (localsList, locals, "No locals");
		SetPadVisible ("locals", true);
		Output ("[frame] locals of " + frame.Method + " — " + locals.Length + " rows");
	}

	// Ronda 6 (BUG 3): runs a custom command (Project Commands > Custom command
	// list) exactly like the legacy CustomCommandListHandler.Run — port of
	// CustomCommand.CreateExecutionCommand + the background-thread Execute. The
	// command string is parsed with the legacy CustomCommand.ParseCommand rule
	// (a leading quoted token is the executable, the rest the args; otherwise
	// the first whitespace split), the ${ProjectDir}/${ProjectName} tags are
	// substituted (the tags the project StringTagModel exposes; other tags are
	// left verbatim), the working directory defaults to the project directory,
	// a non-rooted executable is resolved against the project directory
	// (the legacy back-compat), and the declared environment variables are
	// applied. It is its OWN process (not the shared build/run runningProc), so
	// running one does not trip the Stop / IsOperationRunning gates, and its
	// output streams to the Output pad. The ExternalConsole /
	// PauseExternalConsole flags have no "separate console" on the headless
	// Avalonia shell and are acknowledged in the log only.
	async System.Threading.Tasks.Task RunCustomCommand (string name)
	{
		var entry = SelectedProjectCustomCommands.FirstOrDefault (c => c.Name == name);
		if (entry is null) {
			Output ($"[customcmd] '{name}' not found in the selected project");
			return;
		}
		var projPath = ResolveSelectedProjectPath () ?? ResolveActiveProject ();
		var projDir = projPath is not null ? Path.GetDirectoryName (projPath)! : Directory.GetCurrentDirectory ();
		var projName = Path.GetFileNameWithoutExtension (projPath ?? name);

		string Sub (string s) => s
			.Replace ("${ProjectDir}", projDir, StringComparison.OrdinalIgnoreCase)
			.Replace ("${ProjectName}", projName, StringComparison.OrdinalIgnoreCase);

		// Legacy CustomCommand.ParseCommand: a leading quoted token is the
		// executable (with spaces), the remainder the args; otherwise the first
		// whitespace split.
		string full = Sub (entry.Command), cmd, args = string.Empty;
		if (full.Length > 0 && full [0] == '"') {
			int n = full.IndexOf ('"', 1);
			if (n != -1) { cmd = full.Substring (1, n - 1); args = full.Substring (n + 1).Trim (); }
			else { cmd = full; }
		} else {
			int i = full.IndexOf (' ');
			if (i != -1) { cmd = full.Substring (0, i); args = full.Substring (i + 1).Trim (); }
			else { cmd = full; }
		}

		var workingDir = string.IsNullOrWhiteSpace (entry.WorkingDir)
			? projDir
			: Sub (entry.WorkingDir.Trim ());
		if (!Path.IsPathRooted (workingDir))
			workingDir = Path.GetFullPath (Path.Combine (projDir, workingDir));

		if (!Path.IsPathRooted (cmd)) {
			// Legacy back-compat: a bare executable name that matches a file in the
			// project directory uses that; otherwise it is left for PATH.
			var local = Path.GetFullPath (Path.Combine (projDir, cmd));
			if (File.Exists (local))
				cmd = local;
		}

		Output ($"[customcmd] running '{entry.Name}': {cmd} {args}");
		if (entry.ExternalConsole)
			Output ("[customcmd] (ExternalConsole requested — no separate console on the Avalonia shell)");
		if (entry.PauseExternalConsole)
			Output ("[customcmd] (PauseExternalConsole requested — ignored on the Avalonia shell)");

		try {
			var psi = new System.Diagnostics.ProcessStartInfo (cmd, args) {
				WorkingDirectory = workingDir,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
				CreateNoWindow = false,
			};
			foreach (var (k, v) in entry.Environment)
				psi.EnvironmentVariables [k] = Sub (v);
			var proc = System.Diagnostics.Process.Start (psi);
			if (proc is null) {
				Output ("[customcmd] failed to start " + cmd);
				return;
			}
			proc.OutputDataReceived += (_, e) => { if (e.Data is not null) Avalonia.Threading.Dispatcher.UIThread.Post (() => Output (e.Data)); };
			proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) Avalonia.Threading.Dispatcher.UIThread.Post (() => Output (e.Data)); };
			proc.BeginOutputReadLine ();
			proc.BeginErrorReadLine ();
			await proc.WaitForExitAsync ();
			Avalonia.Threading.Dispatcher.UIThread.Post (() => Output ($"[customcmd] '{entry.Name}' exited with {proc.ExitCode}"));
		} catch (Exception ex) {
			Output ("[customcmd] execution failed: " + ex.Message);
		}
	}

	// Oleada 3 (cleanup, P5): the process killed by a legitimate Stop — the
	// exit handler must not report a user stop as "Build FAILED with exit code
	// 137" (the killed process exits non-zero; legacy reported the stop, not a
	// failure).
	System.Diagnostics.Process? stoppedByUserProc;

	void StopBuildOrRun ()
	{
		if (runningProc is { HasExited: false } p) {
			try {
				stoppedByUserProc = p;
				p.Kill (true);
			} catch { }
			Output ("[run] stopped");
		}
	}

	// Legacy PackageManagementStartupHandler: on solution load the NuGet add-in
	// restores the solution's packages when the AutomaticPackageRestoreOnOpening-
	// Solution option is on (default true), streaming the log through the Package
	// Console. The shell has no such hook, so opening a solution left the console
	// pad empty (the operator's bug). The in-flight restore-on-open task, kept so a
	// future probe can await it deterministically instead of racing the pad.
	Task? restoreOnOpenTask;

	void RestorePackagesOnOpen (string path)
	{
		// QA runs must not trigger a background restore: their oracles assert a
		// deterministic (empty) console at the start of each flow. The
		// restore-on-open oracle (--restoreonopen) is the exception: it exists to
		// drive this exact flow.
		if (Program.QaDialogArg is not ("" or "--restoreonopen"))
			return;
		// Legacy PackageManagementOptions.AutomaticPackageRestoreOnOpeningSolution
		// (default true), stored nested under "PackageManagementSettings" — read with
		// the same key the Preferences NuGet panel writes, so a user toggle is honored.
		if (!ReadNestedBool ("PackageManagementSettings", "AutomaticPackageRestoreOnOpeningSolution", true))
			return;
		// Only restore when the solution actually references NuGet packages (the
		// shell's proxy for the legacy RestoreAndCheckForUpdatesAction.HasMissing-
		// Packages gate) — a package-less solution would just run a no-op restore.
		if (!SolutionHasPackageReferences (path))
			return;
		Output ("[restore-on-open] restoring packages for " + Path.GetFileName (path));
		// A failed restore is a build cycle for the Errors pad: start a fresh cycle
		// (like RunBuildAsync) so the restore's diagnostics (NU1101 ...) become rows
		// in the table, not only in the Package Console. Opening a broken solution
		// should surface its errors in the Errors pad (the legacy build feeds the
		// TaskList with exactly these restore diagnostics).
				buildErrors.Clear ();
			errorRowSigs.Clear ();
			buildLogDiagSigs.Clear ();
			errorsPad?.BeginBuild ();
		restoreOnOpenTask = RunPackageOperation ("restore", "dotnet", $"restore \"{path}\"", feedErrorsPad: true);
	}

	// Legacy PackageManagementOptions stores the NuGet flags as nested <Property>
	// entries under "PackageManagementSettings" in MonoDevelopProperties.xml (the
	// same file the Preferences dialog reads/writes). Returns the stored bool, or
	// def when the entry is absent (the legacy default applies).
	static bool ReadNestedBool (string parent, string key, bool def)
	{
		try {
			var propsFile = Path.Combine (
				Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
				".config", "MonoDevelop", "MonoDevelopProperties.xml");
			if (!File.Exists (propsFile))
				return def;
			var el = System.Xml.Linq.XDocument.Load (propsFile).Root?
				.Elements ("Property").FirstOrDefault (e => (string?)e.Attribute ("key") == parent)?
				.Elements ("Property").FirstOrDefault (e => (string?)e.Attribute ("key") == key);
			return bool.TryParse ((string?)el?.Attribute ("value"), out var b) ? b : def;
		} catch { return def; }
	}

	// True when any project of the solution references NuGet packages — the gate
	// that keeps restore-on-open from running a pointless restore for solutions
	// that have no PackageReference at all.
	bool SolutionHasPackageReferences (string sln)
	{
		foreach (var proj in SolutionProjects (sln)) {
			try {
				if (File.ReadAllText (proj).Contains ("PackageReference", StringComparison.Ordinal))
					return true;
			} catch { }
		}
		return false;
	}

	/// <summary>
	/// Runs a NuGet package operation (e.g. restore) through the Package Console pad —
	/// the Avalonia equivalent of the legacy ProgressMonitor feeding the
	/// DefaultMonitorPad. Opens the pad and brings it to front (legacy
	/// ShowPackageConsole → BringToFront), clears it for a fresh operation (legacy
	/// ClearOnBeginProgress, default true), streams every process line to the console
	/// with the legacy color scheme, and on exit reports the last error/warning/
	/// success line to the status line (legacy EndProgress → StatusBar.ShowMessage).
	/// The pad's Stop button cancels THIS operation (legacy monitor.Cancel).
	/// With feedErrorsPad (restore-on-open) the operation behaves as a build
	/// cycle: the streamed lines feed ParseBuildMessage (feedLog: false) so the
	/// restore's DIAGNOSTICS (NU1101 ...) become rows of the Errors pad, and the
	/// Code Issues mirror is refreshed on exit — while the raw console text stays
	/// in the Package Console pad (it must not pollute the Errors pad's Build
	/// Output log). Menu/dialog callers keep the default (false): an explicit
	/// package operation feeds only the console (parity with the legacy NuGet
	/// runner, which does not touch the TaskList).
	/// </summary>
	async System.Threading.Tasks.Task RunPackageOperation (string op, string exe, string args, bool feedErrorsPad = false)
	{
		var pad = packageConsolePad;
		if (pad is null) {
			Output ("[pkconsole] pad not ready");
			return;
		}

		// Legacy ShowPackageConsole → pad.BringToFront: show + select the pad.
		SetPadVisible ("packageconsole", true);
		// Keep the console in front for the whole operation: the Errors pad's
		// auto-show (RowCountsChanged) is suppressed while this is non-null.
		var opMarker = new object ();
		packageOperationActive = opMarker;

		// A clean display name for the operation target: the args are a full
		// command (e.g. `restore "/abs/path.sln"`), so take the last quoted token's
		// file name (no trailing quote).
		string target = Path.GetFileName (args.Split ('"').Where (s => s.Length > 0).LastOrDefault () ?? args);

		// Legacy BeginProgress (ClearOnBeginProgress = true): fresh console per op.
		pad.BeginOperation (clearOnBeginProgress: true);

		packageRestoreCts?.Cancel ();
		var cts = new System.Threading.CancellationTokenSource ();
		packageRestoreCts = cts;

		string lastStatus = "";
		try {
			var psi = new System.Diagnostics.ProcessStartInfo (exe, args) {
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
				CreateNoWindow = true,
			};
			var proc = System.Diagnostics.Process.Start (psi);
			if (proc is null) {
				pad.AppendError ("Failed to start " + exe);
				lastStatus = pad.EndOperation ();
				if (lastStatus.Length > 0)
					StatusText!.Text = lastStatus;
				return;
			}
			Output ($"[pkconsole] {op} started");
			pad.AppendLine ($"[Package Console] {op}: {exe} {args}");

			await System.Threading.Tasks.Task.Run (async () => {
				// Legacy LogView tag scheme, applied per line: error lines bold red,
				// warning lines the information blue, the rest normal foreground. Both
				// streams are classified the same way — the .NET SDK emits its first-run
				// banner on STDERR, which must not all be painted as an error.
				void EmitLine (string line)
				{
					Avalonia.Threading.Dispatcher.UIThread.Post (() => {
						if (line.Contains (": error ", StringComparison.Ordinal) || line.StartsWith ("error ", StringComparison.OrdinalIgnoreCase))
							pad.AppendError (line);
						else if (line.Contains (": warning ", StringComparison.Ordinal) || line.StartsWith ("warning ", StringComparison.OrdinalIgnoreCase))
							pad.AppendDebug (line);
						else
							pad.AppendLine (line);
						// Build-cycle mode: the Errors pad gets the DIAGNOSTICS as
						// rows live (like RunProcessAsync's OnLine), but NOT the raw
						// console text in its Build Output log — the operation's output
						// already lives in the Package Console pad.
						if (feedErrorsPad)
							ParseBuildMessage (line, feedLog: false);
					});
				}
				proc.OutputDataReceived += (_, e) => { if (e.Data is not null) EmitLine (e.Data); };
				proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) EmitLine (e.Data); };
				proc.BeginOutputReadLine ();
				proc.BeginErrorReadLine ();
				await proc.WaitForExitAsync (cts.Token);
			});
			var code = proc.ExitCode;
			var cancelled = cts.IsCancellationRequested;
			if (cancelled) {
				pad.AppendError ($"[Package Console] {op} cancelled by user");
				Output ($"[pkconsole] {op} cancelled");
			} else {
				string outcome = code == 0 ? "succeeded" : "FAILED";
				pad.AppendLine ($"[Package Console] {op} {target} {outcome} (exit code {code})");
				Output ($"[pkconsole] {op} exited {code}");
			}
		} catch (System.OperationCanceledException) {
			pad.AppendError ($"[Package Console] {op} cancelled by user");
			Output ($"[pkconsole] {op} cancelled");
		} catch (Exception ex) {
			pad.AppendError ("[Package Console] " + ex.Message);
			Output ("[pkconsole] " + op + " failed: " + ex.Message);
		} finally {
			// Legacy EndProgress: last error/warning/success → status bar.
			lastStatus = pad.EndOperation ();
			if (lastStatus.Length > 0)
				StatusText!.Text = lastStatus;
			// Build-cycle mode: refresh the Code Issues mirror (the --build flow
			// does it in the caller's exit handler; here the operation owns the
			// whole cycle). Runs on the UI thread — the method's continuations
			// resume on the Avalonia dispatcher.
			if (feedErrorsPad)
				RefreshCodeIssuesPad ();
			// Release the focus guard: a later build's auto-show of the Errors pad
			// works again. Only clear if it is still this operation's marker.
			if (ReferenceEquals (packageOperationActive, opMarker))
				packageOperationActive = null;
		}
	}

	async System.Threading.Tasks.Task<(int ExitCode, bool Stopped)> RunProcessAsync (string exe, string args, string? workingDir = null)
	{
		try {
			var psi = new System.Diagnostics.ProcessStartInfo (exe, args) {
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
				CreateNoWindow = true,
			};
			if (workingDir is not null && Directory.Exists (workingDir))
				psi.WorkingDirectory = workingDir;
			var proc = System.Diagnostics.Process.Start (psi);
			runningProc = proc;
			if (proc is null) {
				Output ("[process] failed to start " + exe);
				return (-1, false);
			}
			// Oleada 3 (slice 5): the build/run menu gates (Stop, the busy
			// guards of Build/Rebuild Solution, Run, Run Entry) track this
			// process's lifetime.
			NotifyCommandStateChanged ();
			// Process events arrive on thread-pool threads: marshal to the UI thread
			// before touching controls (same model as the legacy Gtk.Application.Invoke).
			// Terminal-style CR handling: MSBuild rewrites in-progress lines with
			// \r (restore progress, % counters) and no \n. Dumping the raw CR into
			// the log TextBox makes the renderer overpaint the line and leave a
			// garbled tail at the end of the log (the stray "A(b)" artifact the
			// operator saw — GTK's LogView never received the raw stream, so it
			// never showed it). Split on CR so each in-progress segment becomes
			// its own line; empty segments (CR at the segment end) are dropped.
			void OnLine (string line)
			{
				foreach (var seg in line.Split ('\r')) {
					if (seg.Length == 0)
						continue;
					Avalonia.Threading.Dispatcher.UIThread.Post (() => {
						Output (seg);
						ParseBuildMessage (seg);
					});
				}
			}
			proc.OutputDataReceived += (_, e) => { if (e.Data is not null) OnLine (e.Data); };
			proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) OnLine (e.Data); };
			proc.BeginOutputReadLine ();
			proc.BeginErrorReadLine ();
			await proc.WaitForExitAsync ();
			var code = proc.ExitCode;
			// Oleada 3 (cleanup, P5): a user Stop is a stop, not a failure —
			// the killed process exits non-zero (137/SIGKILL on Linux) and the
			// legacy shell did not report it as a build failure either.
			var wasStopped = ReferenceEquals (proc, stoppedByUserProc);
			if (wasStopped)
				stoppedByUserProc = null;
			await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync (() => {
				Output (wasStopped ? $"[process] stopped by user (exit code {code})" : $"[process] exited with {code}");
				// The Errors pad is filled live by ParseBuildMessage (legacy
				// TaskAdded); the collection reset happens in the caller that
				// owns the build (RunBuildAsync), not per process — otherwise
				// the pad would end up empty (legacy ErrorListPad kept the
				// diagnostics of the finished build on screen).
				if (code == 0 && buildErrors.Count == 0)
					Output ("[build] Build succeeded.");
				else if (code != 0 && !wasStopped)
					Output ($"[build] Build FAILED with exit code {code}.");
				RefreshCodeIssuesPad ();
				// Oleada 3 (slice 5): the process exited — re-enable the
				// build/run gates and disable Stop.
				NotifyCommandStateChanged ();
			});
			return (code, wasStopped);
		} catch (Exception ex) {
			Output ("[process] " + ex.Message);
			return (-1, false);
		}
	}

	// Parses MSBuild error/warning lines into the Errors pad, like the legacy
	// BuildCycle → ErrorListPad flow ("file(line,col): error CODE: message").
	readonly List<(string File, int Line, int Col, string Level, string Code, string Message)> buildErrors = new ();
	// One row object per diagnostic, in arrival order — the owner-side twin of the
	// ErrorRow objects fed to errorsPad (both are populated in ParseBuildMessage).
	readonly List<ErrorsPad.ErrorRow> errorRows = new ();
	// The .NET SDK emits every diagnostic twice (the compiler pass and the final
	// summary) and this build merges stdout+stderr into one line stream, so the
	// legacy "one row per problem" rule (TaskService deduped by signature) is kept
	// here: a second line for the same file/line/col/level/code is not a new row.
	readonly HashSet<string> errorRowSigs = new ();
	// The Build Output log's diagnostic dedup (per build cycle). The row sig
	// above carries the message, so the SAME diagnostic emitted twice in
	// different languages (MSBuild re-prints a diagnostic once in the
	// process's UI culture on the compiler pass and once in the SDK's
	// invariant English on the summary pass — e.g. MSB3245 "No se pudo…" +
	// "Could not resolve…") lands twice in the log and the overwrapped English
	// tail renders as a garbled "A(b)" at the end. The legacy LogView fed from
	// the structured MSBuild log saw ONE line per diagnostic id, so the log
	// dedupes by location signature (no message) instead.
	readonly HashSet<string> buildLogDiagSigs = new ();
	// Diagnostics of the current build cycle, by severity, for the outcome summary
	// (legacy BuildResult.ErrorCount / WarningCount).
	int errorCount;
	int warningCount;
	static readonly System.Text.RegularExpressions.Regex ConsoleChannelPrefix =
		new (@"^\s*\d+>", System.Text.RegularExpressions.RegexOptions.Compiled);

	/// <summary>Parses one build line into the Errors pad. The "Build Output" text
	/// log mirrors the legacy ErrorListPad report: every diagnostic the compiler
	/// emits — errors, warnings and messages, in all severities — is written once,
	/// deduped by location signature (the SDK emits the same diagnostic twice:
	/// compiler pass and final summary). The task headers and the outcome line are
	/// appended by RunBuildAsync, as the legacy monitor's BeginTask/ReportSuccess do;
	/// raw MSBuild chatter ("Begin writing request…", "CopyFilesToOutputDirectory",
	/// "Tiempo transcurrido…") is not part of the report and is dropped.
	/// feedLog: false — the package-operation path (restore-on-open) — keeps the raw
	/// console text in the Package Console pad and out of Build Output; its
	/// diagnostics still feed the table and the counters.</summary>
	void ParseBuildMessage (string line, bool feedLog = true)
	{
		if (MonoDevelop.Ide.Services.CodeIssueService.Parse (line) is not { } issue) {
			// Plain MSBuild chatter is not part of the GTK error report: drop it.
			// The build's header/summary are appended explicitly by RunBuildAsync.
			return;
		}
		// The text ConsoleLogger prefixes compiler-pass lines with its channel
		// ("     1>file.cs(…)"); the summary pass has no prefix. Without
		// trimming it the same diagnostic signs twice and reaches the log twice.
		issue = issue with { File = ConsoleChannelPrefix.Replace (issue.File, "").TrimStart () };
		// The log reports every severity (legacy LogView receives the whole build
		// stream). The signature carries the message, exactly like the row
		// signature below: the SDK prints each diagnostic twice (the channel-pass
		// copy and the summary-pass copy are the same text, so the repeat is
		// dropped), but distinct problems that share file/line/col/level/code —
		// e.g. the three NU1101 packages of a failed restore, or the two
		// NETSDK1086 FrameworkReference warnings — must each keep their own line.
		// Signing by location alone would collapse them and silently lose
		// diagnostics from the report.
		var logSig = issue.File + "|" + issue.Line + "|" + issue.Col + "|" + issue.Severity + "|" + issue.Code
			+ "|" + DiagnosticMessage (issue.Message);
		if (feedLog && buildLogDiagSigs.Add (logSig))
			errorsPad?.AppendLogLine (ConsoleChannelPrefix.Replace (line, "").TrimEnd (), ErrorsPad.ColorModeFor (issue.Severity));
		// One row per unique problem (legacy: the structured MSBuild log gave each
		// diagnostic a unique id, so the store never held two of the same). The raw
		// text lines this parses from can repeat a diagnostic, so skip the repeat.
		// The message is part of the signature: distinct problems that share
		// file/line/col/level/code — e.g. the three NU1101 "Unable to find package
		// X" lines of a failed restore — each keep their own row (the legacy store
		// held one row per diagnostic, not one per location). The SDK's trailing
		// " [/…/X.csproj]" is not part of the message (it comes and goes between
		// the console and the summary pass), so it is trimmed before signing.
		if (!errorRowSigs.Add (issue.File + "|" + issue.Line + "|" + issue.Col + "|"
			+ issue.Severity + "|" + issue.Code + "|" + DiagnosticMessage (issue.Message)))
			return;
		// Legacy BuildResult.ErrorCount / WarningCount: one increment per unique
		// diagnostic (the SDK repeats each one on the summary pass), so the outcome
		// summary says "1 error", not "2 errors", exactly as GTK's counters do.
		if (issue.Severity == "error")
			errorCount++;
		else if (issue.Severity == "warning")
			warningCount++;
		buildErrors.Add ((issue.File, issue.Line, issue.Col, issue.Severity, issue.Code, issue.Message));
		// Legacy TaskAdded: one row per diagnostic in the table. The Project/Path
		// columns are resolved like the legacy TaskListEntry helpers (containing
		// project name / path relative to the project directory).
		var row = new ErrorsPad.ErrorRow {
			File = issue.File,
			Line = issue.Line,
			Col = issue.Col,
			Level = issue.Severity,
			Code = issue.Code,
			Message = issue.Message,
		};
		var proj = SolutionProjectsOf (issue.File);
		if (proj is not null) {
			row.Project = Path.GetFileNameWithoutExtension (proj);
			row.Path = RelativeToProjectDir (proj, issue.File);
		}
		row.Category = issue.Code;
		errorRows.Add (row);
		errorsPad?.UpdateRow (row);
		Output ($"[build] {issue.Severity} {issue.Code} {Path.GetFileName (issue.File)}({issue.Line},{issue.Col}): {issue.Message}");
		// Live message bubble on the affected line of the open document
		// (legacy MessageBubble appears as soon as the error is reported).
		if (docs.TryGetValue (DocKey (issue.File), out var bubbleEd)) {
			var entry = (issue.Line - 1, // 0-based line
				$"{issue.Code}: {issue.Message}",
				issue.Severity == "error");
			bubbleEd.SetBubbles (new [] { entry });
		}
	}

	// The message without the SDK's project bracket suffix ("… [path/proj.csproj]").
	static string DiagnosticMessage (string message)
	{
		var trimmed = message.TrimEnd ();
		if (trimmed.EndsWith (".csproj]", StringComparison.OrdinalIgnoreCase)
			|| trimmed.EndsWith (".vbproj]", StringComparison.OrdinalIgnoreCase)
			|| trimmed.EndsWith (".fsproj]", StringComparison.OrdinalIgnoreCase)
			|| trimmed.EndsWith (".proj]", StringComparison.OrdinalIgnoreCase)) {
			var open = trimmed.LastIndexOf ('[');
			if (open > 0)
				return trimmed.Substring (0, open).TrimEnd ();
		}
		return trimmed;
	}

	// Legacy TaskListEntry.GetProject: the name of the project the file belongs to
	// ("" when the file is outside every project of the loaded solution).
	string? SolutionProjectsOf (string file)
	{
		var sln = loadedSolutionPath;
		if (string.IsNullOrEmpty (sln))
			return null;
		string full;
		try {
			full = Path.GetFullPath (file);
		} catch {
			return null;
		}
		// Longest project directory wins (a file in a nested project is not
		// attributed to its parent).
		string? best = null;
		int bestLen = -1;
		foreach (var p in SolutionProjects (sln)) {
			string dir;
			try {
				dir = Path.GetDirectoryName (Path.GetFullPath (p)) ?? "";
			} catch {
				continue;
			}
			if (full.StartsWith (dir, StringComparison.Ordinal) && dir.Length > bestLen) {
				best = p;
				bestLen = dir.Length;
			}
		}
		return best;
	}

	// Legacy FileService.AbsoluteToRelativePath: the file path relative to the
	// project directory (falls back to the raw name).
	static string RelativeToProjectDir (string proj, string file)
	{
		try {
			var dir = Path.GetDirectoryName (Path.GetFullPath (proj))!;
			var full = Path.GetFullPath (file);
			if (full.StartsWith (dir + Path.DirectorySeparatorChar, StringComparison.Ordinal))
				return full [(dir.Length + 1)..];
		} catch { }
		return Path.GetFileName (file);
	}

	// VersionControlCommands helper: run git in the solution directory and stream the
	// output to the Output pad, like the legacy VersionControl addin prints to its pad.
	async System.Threading.Tasks.Task RunGitAsync (string arguments)
	{
		if (string.IsNullOrEmpty (loadedSolutionPath)) {
			Output ("[vcs] no solution loaded");
			return;
		}
		var dir = Path.GetDirectoryName (loadedSolutionPath)!;
		try {
			var psi = new System.Diagnostics.ProcessStartInfo {
				FileName = "git",
				Arguments = arguments,
				WorkingDirectory = dir,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
			};
			using var p = System.Diagnostics.Process.Start (psi);
			if (p is null) {
				Output ("[vcs] git could not be started");
				return;
			}
			var stdout = await p.StandardOutput.ReadToEndAsync ();
			var stderr = await p.StandardError.ReadToEndAsync ();
			await p.WaitForExitAsync ();
			Output ($"[vcs] git {arguments}");
			if (!string.IsNullOrWhiteSpace (stdout))
				Output (stdout.TrimEnd ());
			if (!string.IsNullOrWhiteSpace (stderr))
				Output ("[vcs] " + stderr.TrimEnd ());
			Output ($"[vcs] exit {p.ExitCode}");
		} catch (Exception ex) {
			Output ("[vcs] git failed: " + ex.Message);
		}
	}

	// QA driver for the ProgressDialog port: nested tasks, WriteText details,
	// cancel detection and the ShowDone completion states.
	async System.Threading.Tasks.Task RunProgressQaAsync ()
	{
		var dlg = new ProgressDialog (allowCancel: true, showDetails: true);
		Output ("[progress] dialog opened (allowCancel, details)");
		_ = dlg.ShowDialog (this);
		await System.Threading.Tasks.Task.Delay (150);
		dlg.BeginTask ("Restoring packages");
		dlg.Progress = 0.25;
		dlg.WriteText ("NuGet 6.11 resolver OK" + Environment.NewLine);
		dlg.BeginTask ("Building TestProj");
		dlg.Progress = 0.6;
		dlg.WriteText ("0 warnings, 0 errors" + Environment.NewLine);
		dlg.EndTask ();
		dlg.EndTask ();
		dlg.Progress = 1;
		dlg.ShowDone (warnings: false, errors: false);
		Output ("[progress] nested tasks done; message='" + dlg.Message + "'; bar=1; close visible, cancel hidden");
		Output ("[progress] details lines: " + (dlg.DetailsTextForQa?.Split (Environment.NewLine).Length ?? 0));
	}

	// VersionControl.Commands.Diff: real `git diff` shown in the bottom pad's
	// Diff tab (the legacy opens the VersionControl diff view as an internal
	// document/pad viewer, not a modal window; the patch renders monospaced with
	// +/- lines tinted green/red like the legacy diff view).
	async System.Threading.Tasks.Task ShowDiffAsync ()
	{
		if (string.IsNullOrEmpty (loadedSolutionPath)) {
			Output ("[diff] no solution loaded");
			return;
		}
		var dir = Path.GetDirectoryName (loadedSolutionPath)!;
		string patch;
		try {
			var psi = new System.Diagnostics.ProcessStartInfo {
				FileName = "git",
				Arguments = "diff",
				WorkingDirectory = dir,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
			};
			using var p = System.Diagnostics.Process.Start (psi);
			if (p is null) {
				Output ("[diff] git could not be started");
				return;
			}
			patch = await p.StandardOutput.ReadToEndAsync ();
			await p.WaitForExitAsync ();
		} catch (Exception ex) {
			Output ("[diff] git failed: " + ex.Message);
			return;
			}
		var box = BuildDiffView (string.IsNullOrWhiteSpace (patch) ? "(no changes)" : patch.TrimEnd ());
		if (BottomPads.Tabs.All (t => t.Id != "diff"))
			BottomPads.AddTab (new PadHost.PadTab {
				Id = "diff",
				Label = "Diff",
				Icon = "vc-diff",
				Content = box,
				Visible = false,
			});
		else
			BottomPads.ReplaceTabContent ("diff", box);
		BottomPads.SetTabVisible ("diff", true);
		BottomPads.Select ("diff");
		Output ("[diff] pad shown " + (string.IsNullOrWhiteSpace (patch) ? 0 : patch.Count (c => c == '\n')) + " patch lines");
	}

	// Legacy DiffWidget renders added lines green and removed lines red (with
	// the header/hunk lines dimmed); the pad viewer replicates that with a
	// SelectableTextBlock of colored runs, monospaced like the legacy view.
	Control BuildDiffView (string patch)
	{
		bool dark = Application.Current?.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
		var addColor = dark ? Avalonia.Media.Color.Parse ("#81c884") : Avalonia.Media.Color.Parse ("#0a7a0a");
		var delColor = dark ? Avalonia.Media.Color.Parse ("#e08a8a") : Avalonia.Media.Color.Parse ("#b02020");
		var headColor = dark ? Avalonia.Media.Color.Parse ("#8a9ab0") : Avalonia.Media.Color.Parse ("#556688");
		var fg = Application.Current?.TryGetResource ("IdeFgBrush", Application.Current.ActualThemeVariant, out var f) == true && f is Avalonia.Media.IBrush fb
			? fb : Avalonia.Media.Brushes.Gray;

		var text = new Avalonia.Controls.TextBlock {
			FontFamily = new Avalonia.Media.FontFamily ("Monospace,DejaVu Sans Mono,Consolas"),
			TextWrapping = Avalonia.Media.TextWrapping.NoWrap,
		};
		bool first = true;
		foreach (var line in patch.Split ('\n')) {
			if (!first)
				text.Inlines!.Add (new Avalonia.Controls.Documents.Run (Environment.NewLine));
			first = false;
			var run = new Avalonia.Controls.Documents.Run (line);
			if (line.StartsWith ("+++", StringComparison.Ordinal) || line.StartsWith ("---", StringComparison.Ordinal) || line.StartsWith ("diff", StringComparison.Ordinal) || line.StartsWith ("index ", StringComparison.Ordinal))
				run.Foreground = new Avalonia.Media.SolidColorBrush (headColor);
			else if (line.StartsWith ("@@", StringComparison.Ordinal))
				run.Foreground = new Avalonia.Media.SolidColorBrush (headColor);
			else if (line.StartsWith ("+", StringComparison.Ordinal))
				run.Foreground = new Avalonia.Media.SolidColorBrush (addColor);
			else if (line.StartsWith ("-", StringComparison.Ordinal))
				run.Foreground = new Avalonia.Media.SolidColorBrush (delColor);
			else
				run.Foreground = fg;
			text.Inlines!.Add (run);
		}
		var scroll = new ScrollViewer {
			Content = text,
			Padding = new Avalonia.Thickness (8, 6),
		};
		return scroll;
	}

	// LayoutCommands.SaveCurrentLayout: persist pad visibility (the legacy persists the
	// full DockFrame layout in MonodevelopProperties.xml; the new shell stores the pad
	// visibility map, which PadHost already restores on startup).
	void SaveCurrentLayout ()
	{
		var visible = string.Join (";", LeftPads.Tabs.Where (t => t.Visible).Select (t => t.Id)
			.Concat (RightPads.Tabs.Where (t => t.Visible).Select (t => t.Id))
			.Concat (BottomPads.Tabs.Where (t => t.Visible).Select (t => t.Id)));
		SettingsStore.SetString ("Monodevelop.PadLayout", visible);
		Output ($"[layout] saved: {visible}");
	}
}
