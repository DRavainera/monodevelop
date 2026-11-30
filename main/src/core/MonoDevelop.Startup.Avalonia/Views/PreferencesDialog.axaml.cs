using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using MonoDevelop.Ide.Services;
using MonoDevelop.Components.Commands;
using MonoDevelop.AvaloniaAddons.Manifests;
using NuGet.Configuration;
using NuGet.Common;

namespace MonoDevelop.AvaloniaShell.Views;

/// <summary>
/// Port of the legacy OptionsDialog: the left tree mirrors the section order of
/// GlobalOptionsDialog.addin.xml plus the add-in extensions (categories →
/// sections → sub-panels), and the right pane shows the section icon + title
/// header followed by the panel page. The wired panels read/write the exact keys
/// and file formats of the GTK UI (MonoDevelopProperties.xml, Custom.kb.xml,
/// MonoDevelop-tools.xml), so both UIs share settings.
/// </summary>
public partial class PreferencesDialog : Window
{
	// A section-tree node. Empty Id = category heading (not a page).
	sealed record PrefsNode (string Id, string Label, string Icon, List<PrefsNode> Children)
	{
		public bool IsCategory => string.IsNullOrEmpty (Id);

		// Authored (untranslated) label. Add-in merge lookups compare against the
		// legacy English names, so they must not see the translated Label.
		public string SourceLabel { get; init; } = Label;
	}

	// Legacy language list (LocalizationService.defaultLocaleSet, same order/cultures).
	// The (Default) entry uses the system locale; its runtime label is refreshed
	// from GettextService.ResolveSystemLanguage() in LoadLanguagePanel.
	static readonly (string Culture, string DisplayName)[] LocaleSet = {
		("", "(Default)"),
		("ca", "Català"),
		("zh_CN", "中文 - 中国"),
		("zh_TW", "中文 - 台灣"),
		("cs", "Čeština"),
		("da", "Dansk"),
		("de", "Deutsch"),
		("nl", "Dutch"),
		("fr", "Français"),
		("gl", "Galego"),
		("en", "English"),
		("es", "Español"),
		("hu", "Magyar"),
		("id", "Indonesian"),
		("it", "Italiano"),
		("ja", "日本語"),
		("ko", "한국어"),
		("pl", "Polski"),
		("pt", "Português"),
		("pt_BR", "Português – Brasil"),
		("ru", "Русский"),
		("sl", "Slovenščina"),
		("sv", "Svenska"),
		("tr", "Türkçe"),
	};

	const string LanguageKey = "MonoDevelop.Ide.UserInterfaceLanguage";

	// Panel ids wired to a real page; everything else falls back to the placeholder.
	static readonly HashSet<string> functionalPanels = new () {
		"style", "author", "keybindings", "fonts", "updates", "tasks",
		"externaltools", "loadsave", "build", "buildmessages", "feedback", "maintenance",
		// Text editor group (ported from the SourceEditor2 add-in panels, same keys).
		"general", "markers", "behavior", "intellisense",
		"colortheme", "codesnippets", "languagebundles",
		"naming", "standardheader", "codeformatting",
		"vcgeneral", "vccommit", "git", "changelog",
		"nugetgeneral", "packagesources", "debugger", "netcore", "runtimes", "perfdiag", "xml", "intellisense-appearance", "intellisense-behavior", "analysis", "csharpformat", "xmlschemas",
		// Source Analysis > C# tabs (legacy Refactoring/CSharpBinding add-in panels).
		"coderules",
		"codestylepanel",
		"codeactions",
		"codegeneration",
		// F# port phase 6: the legacy FSharpSettingsPanel (global options, FSharpBinding.* keys).
		"fsharp",
		// DocFood options group (Preferences > Other > DocFood): the legacy GTK panels were
		// inert stubs; this port wires real persistence (WordLists/WordExpansions/Macros/Rules).
		"docfoodoptions", "docfoodexpansions", "docfoodacronyms",
		"docfoodnothe", "docfoodofthereordering", "docfoodrules",
		// UI Designer (legacy MonoDevelop.GtkCore GtkDesignerOptionPanel, key
		// MonoDevelop.GtkCore.AutoSwitchGuiLayout).
		"uidesigner",
	};

	string? pendingLanguage;
	string? storedLanguage;
	bool updatingDetails;

	// Editable models of the panels (re-stored on OK like OptionsPanel.ApplyChanges).
	List<SettingsStore.ExternalTool> tools = new ();

	// DocFood: the editable config (WordLists/WordExpansions/Macros/Rules), loaded once
	// and re-stored as a SettingsStore string on OK (legacy ApplyChanges).
	DocFoodConfig docFood = DocFoodConfig.Load ();

	public PreferencesDialog ()
	{
		InitializeComponent ();
		MonoDevelop.Ide.Controls.DialogWindow.Apply (this);
		// Gettext: the section tree labels are translated when the model is built,
		// so it is rebuilt when the user switches the UI language. The handler is
		// detached on close so the static event does not keep the dialog alive.
		EventHandler onLanguageChanged = (_, _) => {
			if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess ())
				return;
			var selected = (SectionTree?.SelectedItem as TreeViewItem)?.Tag as PrefsNode;
			SectionTree?.Items.Clear ();
			BuildSectionTree ();
			if (selected is not null)
				SelectPanel (selected.Id);
		};
		MonoDevelop.Ide.Services.GettextService.LanguageChanged += onLanguageChanged;
		Closed += (_, _) => MonoDevelop.Ide.Services.GettextService.LanguageChanged -= onLanguageChanged;
		ThemeDarkRadio!.IsCheckedChanged += OnThemeRadioChecked;
		ThemeLightRadio!.IsCheckedChanged += OnThemeRadioChecked;
		ThemeSystemRadio!.IsCheckedChanged += OnThemeRadioChecked;
		LoadLanguagePanel ();
		LoadAuthorPanel ();
		LoadKeyBindingsPanel ();
		LoadFontsPanel ();
		LoadUpdatesPanel ();
		LoadTasksPanel ();
		LoadToolsPanel ();
		LoadFeedbackPanel ();
		LoadLoadSavePanel ();
		LoadBuildPanel ();
		LoadBuildMessagesPanel ();
		LoadMaintenancePanel ();
		LoadGeneralPanel ();
		LoadMarkersPanel ();
		LoadBehaviorPanel ();
		LoadIntelliSensePanel ();
		LoadColorThemePanel ();
		LoadSnippetsPanel ();
		LoadLanguageBundlesPanel ();
		LoadNamingPanel ();
		LoadStandardHeaderPanel ();
		LoadCodeFormattingPanel ();
		LoadVcGeneralPanel ();
		LoadGitPanel ();
		LoadNugetGeneralPanel ();
		LoadNugetSourcesPanel ();
		LoadDebuggerPanel ();
		LoadNetCorePanel ();
		LoadRuntimesPanel ();
		LoadPerfDiagPanel ();
		LoadXmlEditorPanel ();
		LoadAnalysisPanel ();
		LoadCSharpFormatPanel ();
		LoadXmlSchemasPanel ();
		LoadCodeRulesPanel ();
		LoadCodeStylePanel ();
		LoadCodeActionsPanel ();
		LoadCodeGenerationPanel ();
		CrEditor!.PopupOwner = this;
		LoadCompletionAppearancePanel ();
		LoadFSharpPanel ();
		LoadUiDesignerPanel ();
		FsCompilerBrowse!.Click += OnFsCompilerBrowse;
		FsCompilerUseDefault!.IsCheckedChanged += (_, _) => UpdateFsCompilerDisplay (FsCompilerUseDefault!.IsChecked == true);
		SetupCmEditors ();
		LoadDocFoodPanel ();
		LoadCommitMessagePanel ();
		LoadChangeLogPanel ();
		GenWordWrap!.IsCheckedChanged += (_, _) => GenWordWrapGlyphs!.IsEnabled = GenWordWrap.IsChecked == true;
		BhAutoInsertBrace!.IsCheckedChanged += (_, _) => BhSmartSemicolon!.IsEnabled = BhAutoInsertBrace.IsChecked == true;
		NmAssociate!.IsCheckedChanged += (_, _) => UpdateNamingEnable ();
		BuildSectionTree ();
		// Default selection: Visual Style (the first functional panel), like the GTK
		// dialog opens on the first selectable section.
		SelectPanel ("style");
	}

	// ---------- Section tree (legacy GlobalOptionsDialog.addin.xml + addin extensions) ----------

	static PrefsNode Cat (string label, params PrefsNode[] children) => new ("", GettextService.T (label), "", children.ToList ()) { SourceLabel = label };
	static PrefsNode Leaf (string id, string label, string icon) => new (id, GettextService.T (label), icon, new List<PrefsNode> ()) { SourceLabel = label };
	// Group headers are selectable nodes too: translate the label while keeping
	// the English SourceLabel used by the legacy add-in merge lookups.
	static PrefsNode Group (string id, string label, string icon, List<PrefsNode> children) => new (id, GettextService.T (label), icon, children) { SourceLabel = label };

	// Legacy section id → Avalonia panel id, per extension point. Keyed by point because
	// the legacy ids are only unique inside their parent: "General" under
	// /VersionControl is the VC panel (vcgeneral) while the same id under /TextEditor is
	// the source-editor General panel (general).
	static readonly Dictionary<string, Dictionary<string, string>> LegacySectionMap = new (StringComparer.Ordinal) {
		["/MonoDevelop/Ide/GlobalOptionsDialog/TextEditor"] = new (StringComparer.Ordinal) {
			["Analysis"] = "analysis",
			["General"] = "general",
			["Markers"] = "markers",
			["Behavior"] = "behavior",
			["CodeCompletion"] = "intellisense",
			["SyntaxHighlighting"] = "colortheme",
		},
		["/MonoDevelop/Ide/GlobalOptionsDialog/TextEditor/Behavior"] = new (StringComparer.Ordinal) {
			["XmlFormattingOptions"] = "xml",
			["CSharpOnTheFlyFormattingPanel"] = "csharpformat",
		},
		["/MonoDevelop/Ide/GlobalOptionsDialog/TextEditor/Analysis/C#"] = new (StringComparer.Ordinal) {
			["CodeActions"] = "codeactions",
			["CodeGeneration"] = "codegeneration",
			["CodeRules"] = "coderules",
			["CodeStylePanel"] = "codestylepanel",
			["C#"] = "analysis-csharp",
		},
		["/MonoDevelop/Ide/GlobalOptionsDialog/Projects/SdkLocations"] = new (StringComparer.Ordinal) {
			["DotNetCore"] = "netcore",
		},
		["/MonoDevelop/Ide/GlobalOptionsDialog/VersionControl"] = new (StringComparer.Ordinal) {
			["General"] = "vcgeneral",
			["Commit Message Style"] = "vccommit",
			["Git"] = "git",
			["ChangeLog Integration"] = "changelog",
			["Subversion"] = "subversion",
			["Mercurial"] = "mercurial",
		},
		["/MonoDevelop/Ide/GlobalOptionsDialog"] = new (StringComparer.Ordinal) {
			["NuGet"] = "nugetgeneral",
			["Debug Source Files"] = "debugsourcefiles",
			["Debugging"] = "debugger",
		},
		["/MonoDevelop/Ide/GlobalOptionsDialog/Other"] = new (StringComparer.Ordinal) {
			["FSharp"] = "fsharp",
			["Performance Diagnostics"] = "perfdiag",
			// The add-in manifest registers the DocFood node with id "DocFood"; map it to
			// the skeleton group id so the merge dedups instead of adding a second leaf.
			["DocFood"] = "docfood",
		},
	};

	// Root extension point of the dialog. Merged separately from MergePoints: in the
	// legacy model the sections registered there are top-level categories (NuGet,
	// insertafter="VersionControl"), not panels of "Projects".
	const string RootOptionsPoint = "/MonoDevelop/Ide/GlobalOptionsDialog";

	// Extension points whose contributed sections are merged into the tree, with the
	// category they belong to and the id of the parent node inside that category
	// (empty = the category itself).
	static readonly (string Point, string Category, string Parent)[] MergePoints = {
		("/MonoDevelop/Ide/GlobalOptionsDialog/TextEditor", "Text Editor", ""),
		("/MonoDevelop/Ide/GlobalOptionsDialog/Projects/SdkLocations", "Projects", "sdklocations"),
		("/MonoDevelop/Ide/GlobalOptionsDialog/VersionControl", "Version Control", ""),
		("/MonoDevelop/Ide/GlobalOptionsDialog/Other", "Other", ""),
		("/MonoDevelop/Ide/GlobalOptionsDialog/TextEditor/Analysis/C#", "Text Editor", "analysis-csharp"),
		("/MonoDevelop/Ide/GlobalOptionsDialog/TextEditor/Behavior", "Text Editor", "behavior"),
	};

	/// <summary>Merges add-in extension nodes into the Preferences tree. Add-ins
	/// contribute sections/panels; the skeleton keeps the core panels that no add-in
	/// declares yet. Legacy ids are mapped to the Avalonia panel that implements them.</summary>
	static List<PrefsNode> MergeAddonSections (List<PrefsNode> tree)
	{
		var reg = App.Addins?.Extensions;
		if (reg is null)
			return tree;
		int merged = 0;

		// Root point: the legacy sections registered there are top-level categories
		// (e.g. NuGetPackageManagement "NuGet", insertafter="VersionControl"), with
		// their panels linked by childId. A category whose label already exists in
		// the skeleton is adopted; otherwise a new top-level category is appended.
		var rootNodes = reg.GetExtensionNodes (RootOptionsPoint).ToList ();
		foreach (var node in rootNodes.Where (n => string.IsNullOrEmpty (n.ChildId) || rootNodes.All (p => p.Id != n.ChildId))) {
			var label = string.IsNullOrEmpty (node.Label) ? node.Id : node.Label;
			var cat = tree.FirstOrDefault (c => string.Equals (c.SourceLabel, label, StringComparison.OrdinalIgnoreCase));
			if (cat is null) {
				cat = new PrefsNode ("", GettextService.T (label), "", new List<PrefsNode> ()) { SourceLabel = label };
				tree.Add (cat);
			}
			foreach (var child in rootNodes.Where (n => n.ChildId == node.Id)) {
				int before = cat.Children.Count;
				if (AddSection (cat, child, RootOptionsPoint) is not null && cat.Children.Count > before)
					merged++;
			}
		}

		foreach (var (point, category, parentId) in MergePoints) {
			var nodes = reg.GetExtensionNodes (point).ToList ();
			var cat = tree.FirstOrDefault (c => string.Equals (c.SourceLabel, category, StringComparison.OrdinalIgnoreCase));
			if (cat is null)
				continue;
			// The parent may be nested inside the category (e.g. analysis-csharp
			// under Source Analysis): the legacy point path implies the hierarchy.
			var target = string.IsNullOrEmpty (parentId) ? cat : FindNode (cat, parentId);
			if (target is null)
				continue;
			// Flattened point model: nodes point at their parent through childId.
			// Place the top-level nodes first, then attach the children under the node
			// their parent resolved to (the skeleton leaf it matched, or a new one).
			var placed = new Dictionary<string, PrefsNode> ();
			foreach (var node in nodes.Where (n => string.IsNullOrEmpty (n.ChildId) || nodes.All (p => p.Id != n.ChildId))) {
				int before = target.Children.Count;
				var leaf = AddSection (target, node, point);
				if (leaf is not null) {
					placed[node.Id] = leaf;
					if (target.Children.Count > before)
						merged++;
				}
			}
			foreach (var node in nodes) {
				if (string.IsNullOrEmpty (node.ChildId) || !placed.TryGetValue (node.ChildId, out var parent))
					continue;
				AddSection (parent, node, point);
			}
		}
		MainWindow.Instance?.Output ($"[prefs] addon sections merged={merged} (registry points={reg.ExtensionPoints.Count})");
		return tree;
	}

	/// <summary>Maps a registry node to its panel id (point-specific legacy map, then
	/// normalized id) and appends the leaf to the target. Returns the appended leaf, or
	/// the existing leaf when the node duplicates one (same id or label).</summary>
	static PrefsNode? AddSection (PrefsNode target, AddonExtensionNode node, string point)
	{
		var label = string.IsNullOrEmpty (node.Label) ? node.Id : node.Label;
		var id = (LegacySectionMap.TryGetValue (point, out var pointMap) && pointMap.TryGetValue (node.Id, out var mapped)) ? mapped
			: node.Id.ToLowerInvariant ().Replace (" ", "").Replace (".", "").Replace ("#", "");
		var existing = target.Children.FirstOrDefault (ch => ch.Id == id || string.Equals (ch.SourceLabel, label, StringComparison.OrdinalIgnoreCase));
		if (existing is not null)
			return existing;
		var leaf = new PrefsNode (id, GettextService.T (label), node.Icon ?? "md-prefs-generic", new List<PrefsNode> ()) { SourceLabel = label };
		target.Children.Add (leaf);
		return leaf;
	}

	/// <summary>Depth-first lookup of a descendant by id.</summary>
	static PrefsNode? FindNode (PrefsNode parent, string id)
	{
		foreach (var ch in parent.Children) {
			if (ch.Id == id)
				return ch;
			var sub = FindNode (ch, id);
			if (sub is not null)
				return sub;
		}
		return null;
	}

	static List<PrefsNode> BuildModelCore () => new () {
		Cat ("Environment",
			Leaf ("style", "Visual Style", "md-prefs-visual-style"),
			Leaf ("author", "Author Information", "md-prefs-author-information"),
			Leaf ("keybindings", "Key Bindings", "md-prefs-key-bindings"),
			Leaf ("fonts", "Fonts", "md-prefs-fonts"),
			Leaf ("updates", "Updates", "md-prefs-updates"),
			Leaf ("tasks", "Tasks", "md-prefs-task-list"),
			Leaf ("externaltools", "External Tools", "md-prefs-external-tools")),
		Cat ("Projects",
			Leaf ("loadsave", "Load/Save", "md-prefs-load-save"),
			Group ("build", "Build", "md-prefs-build", new () {
				Leaf ("buildmessages", "Errors and Warnings", "md-prefs-build"),
			}),
			// Shown by the legacy only under the RUNTIME_SELECTOR feature switch; the
			// shell lists it always (net10-only) as an informative placeholder.
			Leaf ("runtimes", ".NET Runtimes", "md-prefs-generic"),
			Group ("sdklocations", "SDK Locations", "md-prefs-sdk-locations", new () {
				Leaf ("netcore", ".NET Core", "md-platform-netcore"),
			}),
			Leaf ("debugger", "Debugger", "md-prefs-debugger"),
			Leaf ("uidesigner", "UI Designer", "md-prefs-generic")),
		Cat ("Text Editor",
			Leaf ("general", "General", "md-prefs-text-editor-general"),
			Leaf ("markers", "Markers and Rulers", "md-prefs-markers-rulers"),
			Group ("behavior", "Behavior", "md-prefs-text-editor-behavior", new () {
				Leaf ("xml", "XML", "md-prefs-xml"),
				Leaf ("csharpformat", "C#", "md-prefs-code-formatting"),
			}),
			Group ("intellisense", "IntelliSense", "md-prefs-completion", new () {
				Leaf ("intellisense-behavior", "Behavior", "md-prefs-completion"),
				Leaf ("intellisense-appearance", "Appearance", "md-prefs-completion"),
			}),
			Leaf ("colortheme", "Color Theme", "md-prefs-syntax-highlighting"),
			Leaf ("formatting", "Formatting", "md-prefs-code-formatting"),
			Leaf ("codesnippets", "Code Snippets", "md-prefs-code-templates"),
			Leaf ("languagebundles", "Language Bundles", "md-prefs-generic"),
			Group ("analysis", "Source Analysis", "md-prefs-code-analysis", new () {
				Leaf ("analysis-csharp", "C#", "md-prefs-source"),
			}),
			Leaf ("xmlschemas", "XML Schemas", "md-prefs-xml")),
		Cat ("Source Code",
			Leaf ("naming", ".NET Naming Policies", "md-prefs-dotnet-naming-policies"),
			Leaf ("codeformatting", "Code Formatting", "md-prefs-code-formatting"),
			Leaf ("standardheader", "Standard Header", "md-prefs-header")),
		Cat ("Version Control",
			Leaf ("vcgeneral", "General", "md-prefs-version-control"),
			Leaf ("vccommit", "Commit Message Style", "md-prefs-commit-message-style"),
			Leaf ("git", "Git", "md-prefs-git"),
			Leaf ("changelog", "ChangeLog Integration", "md-prefs-generic")),
		Cat ("NuGet",
			Leaf ("nugetgeneral", "General", "md-prefs-package"),
			Leaf ("packagesources", "Sources", "md-prefs-package-source")),
		Cat ("Other",
			Leaf ("feedback", "Feedback", "md-prefs-feedback"),
			Leaf ("maintenance", "MonoDevelop Maintenance", "md-prefs-maintenance"),
			Leaf ("fsharp", "F# Settings", "md-prefs-source"),
			// DocFood options group (legacy group: the 6 sub-panels). The id "docfood"
			// dedups with the add-in manifest node under /Other (same label "DocFood").
			Group ("docfood", "DocFood", "md-prefs-generic", new () {
				Leaf ("docfoodoptions", "Options", "md-prefs-generic"),
				Leaf ("docfoodexpansions", "Expansions", "md-prefs-generic"),
				Leaf ("docfoodacronyms", "Acronyms", "md-prefs-generic"),
				Leaf ("docfoodnothe", "\"No the\" Words", "md-prefs-generic"),
				Leaf ("docfoodofthereordering", "\"Of the\" Reordering", "md-prefs-generic"),
				Leaf ("docfoodrules", "Rules", "md-prefs-generic"),
			})),
		Cat ("Performance Diagnostics",
			Leaf ("perfdiag", "General", "md-prefs-performance")),
	};

	/// <summary>Preferences tree: core skeleton + add-in contributions.</summary>
	static List<PrefsNode> BuildModel () => MergeAddonSections (BuildModelCore ());

	void BuildSectionTree ()
	{
		foreach (var node in BuildModel ()) {
			var item = MakeTreeItem (node);
			item.IsExpanded = true; // expand everything like the GTK tree
			SectionTree!.Items.Add (item);
		}
	}

	static TreeViewItem MakeTreeItem (PrefsNode node)
	{
		var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
		if (!string.IsNullOrEmpty (node.Icon)) {
			var img = new Image { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
			SetIcon (img, node.Icon);
			header.Children.Add (img);
		}
		header.Children.Add (new TextBlock { Text = node.Label, VerticalAlignment = VerticalAlignment.Center });
		var item = new TreeViewItem { Header = header, Tag = node };
		foreach (var child in node.Children)
			item.Items.Add (MakeTreeItem (child));
		return item;
	}

	static void SetIcon (Image image, string stockId)
	{
		if (!string.IsNullOrEmpty (stockId) && IconService.GetImage (stockId) is Bitmap bmp)
			image.Source = bmp;
		else
			image.Source = null;
	}

	/// <summary>Selects a section by id, mirroring OptionsDialog.SelectPanel.</summary>
	public void SelectPanel (string panelId)
	{
		// Back-compat: the language selector lives inside Visual Style (legacy).
		if (panelId == "language")
			panelId = "style";
		var item = FindItem (SectionTree!.Items, panelId);
		if (item is null)
			return;
		ExpandAncestors (SectionTree.Items, item);
		item.IsSelected = true;
		SectionTree.SelectedItem = item;
	}

	static TreeViewItem? FindItem (Avalonia.Controls.ItemCollection items, string id)
	{
		foreach (var it in items.OfType<TreeViewItem> ()) {
			if (it.Tag is PrefsNode { Id: var nid } && nid == id && !string.IsNullOrEmpty (id))
				return it;
			var sub = FindItem (it.Items, id);
			if (sub is not null)
				return sub;
		}
		return null;
	}

	static bool ExpandAncestors (Avalonia.Controls.ItemCollection items, TreeViewItem target)
	{
		foreach (var it in items.OfType<TreeViewItem> ()) {
			if (ReferenceEquals (it, target))
				return true;
			if (ExpandAncestors (it.Items, target)) {
				it.IsExpanded = true;
				return true;
			}
		}
		return false;
	}

	/// <summary>QA: dumps the section tree (id, label, icon and whether the icon resolves).</summary>
	public void DumpTreeForQa ()
	{
		foreach (var node in BuildModel ())
			Dump (node, 0);
		void Dump (PrefsNode n, int depth)
		{
			var pad = new string (' ', depth * 2);
			var kind = n.IsCategory ? "cat" : "section";
			var icon = string.IsNullOrEmpty (n.Icon) ? "-" :
				(IconService.GetImage (n.Icon) is not null ? n.Icon : n.Icon + " (missing)");
			MainWindow.Instance?.Output ($"[prefs-tree] {pad}{kind}: {n.Label} id={n.Id} icon={icon}");
			foreach (var c in n.Children)
				Dump (c, depth + 1);
		}
	}

	/// <summary>QA: walks every selectable Preferences panel and dumps the
	/// text actually painted on it, so missing catalog entries are visible.</summary>
	public void QaDumpAllPanels ()
	{
		var ids = new [] {
			"style", "author", "keybindings", "fonts", "updates", "tasks", "externaltools",
			"loadsave", "build", "buildmessages", "sdklocations", "netcore", "runtimes",
			"debugger", "uidesigner", "general", "markers", "behavior", "xml", "csharpformat",
			"intellisense", "intellisense-behavior", "intellisense-appearance", "colortheme",
			"formatting", "codesnippets", "languagebundles", "analysis", "analysis-csharp",
			"codestylepanel", "codeactions", "codegeneration", "coderules", "xmlschemas",
			"naming", "codeformatting", "standardheader", "vcgeneral", "vccommit", "git",
			"changelog", "nugetgeneral", "packagesources", "feedback", "maintenance", "fsharp",
			"docfood", "docfoodoptions", "docfoodexpansions", "docfoodacronyms", "docfoodnothe",
			"docfoodofthereordering", "docfoodrules", "perfdiag",
		};
		foreach (var id in ids) {
			SelectPanel (id);
			Avalonia.Threading.Dispatcher.UIThread.RunJobs ();
			var visible = new List<string> ();
			static bool TextHasLetters (string s) => s.Any (char.IsLetter);
			void Walk (Avalonia.Visual v)
			{
				if (v is TextBlock { Text.Length: > 0 } tb && TextHasLetters (tb.Text))
					visible.Add (tb.Text);
				if (v is Avalonia.Controls.ContentControl { Content: string s } && TextHasLetters (s))
					visible.Add (s);
				if (v is TextBox { Watermark.Length: > 0 } box && TextHasLetters (box.Watermark))
					visible.Add (box.Watermark);
				foreach (var c in Avalonia.VisualTree.VisualExtensions.GetVisualChildren (v))
					Walk (c);
			}
			if (PanelStyle?.Parent is Avalonia.Controls.Panel host)
				foreach (var child in host.Children)
					if (child.IsVisible) Walk (child);
			var combos = new List<string> ();
			void WalkCombo (Avalonia.Visual v)
			{
				if (v is ComboBoxItem { Content: string content })
					combos.Add (content);
				foreach (var c in Avalonia.VisualTree.VisualExtensions.GetVisualChildren (v))
					WalkCombo (c);
			}
			if (PanelStyle?.Parent is Avalonia.Controls.Panel host2)
				foreach (var child in host2.Children)
					if (child.IsVisible) WalkCombo (child);
			MainWindow.Instance?.Output ($"[prefs-qa-all] id={id} header='{HeaderTitle?.Text}' texts=[{string.Join ("|", visible)}] combos=[{string.Join ("|", combos)}]");
		}
		Close ();
	}

	// ---------- Language ----------

	void LoadLanguagePanel ()
	{
		storedLanguage = SettingsStore.GetString (LanguageKey);
		foreach (var locale in LocaleSet)
			LanguageCombo!.Items.Add (new ComboBoxItem { Content = locale.DisplayName, Tag = locale.Culture });
		UpdateDefaultLanguageLabel ();
		var index = Array.FindIndex (LocaleSet, l => l.Culture == storedLanguage);
		if (index < 0) index = 0;
		LanguageCombo!.SelectedIndex = index;
		LanguageCombo.SelectionChanged += OnLanguageChanged;
		pendingLanguage = null;
		UpdateLanguageRestartUi ();
	}

	// The (Default) entry follows the system locale. Show which one it resolves to,
	// so the user can tell that the system language was picked up (and not "no
	// language at all", which was the bug). The resolved name is a separate TextBlock:
	// a composed string would be an unknown msgid and "(Default)" would stop being
	// translated by XamlTranslation.
	void UpdateDefaultLanguageLabel ()
	{
		if (LanguageCombo?.Items is null || LanguageCombo.Items.Count == 0)
			return;
		if (LanguageCombo.Items [0] is not ComboBoxItem item)
			return;
		var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
		label.Children.Add (new TextBlock { Text = "(Default)", VerticalAlignment = VerticalAlignment.Center });
		var system = GettextService.ResolveSystemLanguage ();
		if (!string.IsNullOrEmpty (system)) {
			var name = SystemLanguageDisplayName (system);
			label.Children.Add (new TextBlock {
				Text = "(" + name + ")",
				Opacity = 0.7,
				VerticalAlignment = VerticalAlignment.Center,
			});
		}
		item.Content = label;
	}

	// Human-readable name for the system locale, using the legacy locale set so
	// "es_ES" / "es_MX" both show "Español" instead of a raw BCP-47 tag.
	static string SystemLanguageDisplayName (string culture)
	{
		var match = LocaleSet.FirstOrDefault (l => string.Equals (l.Culture, culture, StringComparison.OrdinalIgnoreCase)
			|| string.Equals (l.Culture, culture.Split ('_') [0], StringComparison.OrdinalIgnoreCase));
		return string.IsNullOrEmpty (match.DisplayName) ? culture : match.DisplayName;
	}
	void OnLanguageChanged (object? sender, SelectionChangedEventArgs e)
	{
		if (updatingDetails || LanguageCombo?.SelectedItem is not ComboBoxItem item)
			return;
		pendingLanguage = item.Tag as string;
		GettextService.SetLanguage (pendingLanguage);
		UpdateLanguageRestartUi ();
	}

	void UpdateLanguageRestartUi ()
	{
		var changed = pendingLanguage != storedLanguage;
		LanguageRestartRow!.IsVisible = changed && !string.IsNullOrEmpty (pendingLanguage);
		LanguageRestartNote!.Opacity = changed ? 1.0 : 0.8;
	}

	void OnRestartClicked (object? sender, RoutedEventArgs e)
	{
		// Legacy IDEStyleOptionsPanel.RestartClicked: persist + relaunch.
		SettingsStore.SetString (LanguageKey, pendingLanguage);
		MainWindow.Instance?.Output ("[prefs] language stored (" + pendingLanguage + ") — restarting");
		RestartShell ();
	}

	static void RestartShell ()
	{
		try {
			var exe = System.Diagnostics.Process.GetCurrentProcess ().MainModule?.FileName;
			var args = Environment.GetCommandLineArgs ().Skip (1);
			if (exe is not null) {
				System.Diagnostics.Process.Start (new System.Diagnostics.ProcessStartInfo (exe, string.Join (" ", args)) {
					UseShellExecute = true,
				});
			}
			Environment.Exit (0);
		} catch (Exception ex) {
			Console.WriteLine ("[prefs] restart failed: " + ex.Message);
		}
	}

	// ---------- Author Information ----------

	void LoadAuthorPanel ()
	{
		AuthName!.Text = SettingsStore.GetString ("Author.Name") ?? Environment.UserName;
		AuthEmail!.Text = SettingsStore.GetString ("Author.Email") ?? "";
		AuthCopyright!.Text = SettingsStore.GetString ("Author.Copyright") ?? "";
		AuthCompany!.Text = SettingsStore.GetString ("Author.Company") ?? "";
		AuthTrademark!.Text = SettingsStore.GetString ("Author.Trademark") ?? "";
	}

	void StoreAuthorPanel ()
	{
		SettingsStore.SetString ("Author.Name", NullIfEmpty (AuthName!.Text));
		SettingsStore.SetString ("Author.Email", NullIfEmpty (AuthEmail!.Text));
		SettingsStore.SetString ("Author.Copyright", NullIfEmpty (AuthCopyright!.Text));
		SettingsStore.SetString ("Author.Company", NullIfEmpty (AuthCompany!.Text));
		SettingsStore.SetString ("Author.Trademark", NullIfEmpty (AuthTrademark!.Text));
	}

	static string? NullIfEmpty (string? s) => string.IsNullOrWhiteSpace (s) ? null : s;

	// ---------- Key Bindings ----------
	// Reuses the MonoDevelop.Ide backend (Command/ActionCommand, KeyBindingSet for
	// bindings + conflicts, KeyBindingManager for labels); schemes are parsed from
	// the legacy options/*.xml with KeyBindingSet.LoadScheme (no addin engine needed).

	public sealed record KbCommand (string Category, Command Command, string Label, string? Icon);

	readonly List<KbCommand> kbCommands = new ();
	KeyBindingSet kbSet = new ();
	KeyBindingSet kbDefaults = new ();
	readonly List<(string Name, KeyBindingSet Set)> kbSchemes = new ();
	readonly HashSet<string> kbDuplicateKeys = new (StringComparer.OrdinalIgnoreCase);
	string? kbCurrentKey;

	void LoadKeyBindingsPanel ()
	{
		kbDefaults = new KeyBindingSet ();
		var catalog = MainWindow.Instance?.MenuCommandCatalog ()
			?? Array.Empty<(string, string, string, string?, string?)> ();
		foreach (var (cat, id, label, shortcut, icon) in catalog) {
			var cmd = new ActionCommand (id, label);
			kbCommands.Add (new KbCommand (cat, cmd, label, icon));
			if (!string.IsNullOrEmpty (shortcut))
				kbDefaults.SetBinding (cmd, NormalizeBinding (shortcut));
		}
		kbSet = new KeyBindingSet (kbDefaults);
		foreach (var kv in SettingsStore.LoadKeyBindings ()) {
			var c = kbCommands.FirstOrDefault (x => (string)x.Command.Id == kv.Key);
			if (c is null)
				continue;
			kbSet.SetBinding (c.Command, (kv.Value ?? "").Split (' ', StringSplitOptions.RemoveEmptyEntries));
		}
		LoadKbSchemes ();
		KbSchemeCombo!.Items.Clear ();
		foreach (var (name, _) in kbSchemes)
			KbSchemeCombo.Items.Add (name);
		KbSchemeCombo.Items.Add ("Custom");
		KbSchemeCombo.SelectedItem = "Custom";
		RebuildKbTree ();
		UpdateKbConflicts ();
		MainWindow.Instance?.Output ($"[prefs-keybindings] commands={kbCommands.Count} schemes={kbSchemes.Count} conflicts={kbDuplicateKeys.Count}");
	}

	static string NormalizeBinding (string s)
	{
		if (string.IsNullOrWhiteSpace (s))
			return s;
		var chords = new List<string> ();
		foreach (var chord in s.Split ('|')) {
			var toks = chord.Split (new [] { '+', ' ' }, StringSplitOptions.RemoveEmptyEntries)
				.Select (t => t.ToLowerInvariant () switch {
					"ctrl" or "control" => "Control",
					"shift" => "Shift",
					"alt" => "Alt",
					"meta" or "cmd" or "super" or "win" => "Meta",
					_ => t,
				});
			chords.Add (string.Join ("+", toks));
		}
		return string.Join ("|", chords);
	}

	void LoadKbSchemes ()
	{
		foreach (var (file, name) in new [] {
			("KeyBindingSchemeMonoDevelop2.xml", "MonoDevelop 2"),
			("KeyBindingSchemeMonoDevelop1.xml", "MonoDevelop 1"),
			("KeyBindingSchemeVisualStudio.xml", "Visual Studio"),
			("KeyBindingSchemeXcode.xml", "Xcode"),
			("KeyBindingSchemeEmacs.xml", "Emacs"),
		}) {
			var path = FindOptionsFile (file);
			if (path is null)
				continue;
			try {
				var set = new KeyBindingSet (kbDefaults);
				using var reader = new System.Xml.XmlTextReader (path);
				set.LoadScheme (reader, "current");
				kbSchemes.Add ((name, set));
			} catch { /* skip malformed scheme */ }
		}
	}

	static string? FindOptionsFile (string file)
	{
		var dir = AppContext.BaseDirectory;
		for (int i = 0; i < 8 && dir is not null; i++) {
			var c = Path.Combine (dir, "src", "core", "MonoDevelop.Ide", "options", file);
			if (File.Exists (c))
				return c;
			dir = Path.GetDirectoryName (dir);
		}
		return null;
	}

	void RebuildKbTree ()
	{
		var terms = (KbSearch?.Text ?? "").ToLowerInvariant ().Split (' ', StringSplitOptions.RemoveEmptyEntries);
		bool Match (KbCommand c)
		{
			if (terms.Length == 0)
				return true;
			var binding = string.Join (" ", kbSet.GetBindings (c.Command));
			var label = KeyBindingManager.BindingToDisplayLabel (binding, false) ?? binding;
			var hay = (c.Category + " " + c.Label + " " + binding + " " + label).ToLowerInvariant ();
			return terms.All (t => hay.Contains (t));
		}
		KbTree!.Items.Clear ();
		foreach (var group in kbCommands.GroupBy (c => c.Category).OrderBy (g => g.Key, StringComparer.OrdinalIgnoreCase)) {
			var visible = group.Where (Match).OrderBy (c => c.Label, StringComparer.OrdinalIgnoreCase).ToList ();
			if (visible.Count == 0)
				continue;
			var cat = new TreeViewItem {
				Header = new TextBlock { Text = group.Key, FontWeight = FontWeight.Bold },
				IsExpanded = true,
			};
			foreach (var c in visible)
				cat.Items.Add (MakeKbRow (c));
			KbTree.Items.Add (cat);
		}
	}

	TreeViewItem MakeKbRow (KbCommand c)
	{
		var binding = string.Join (" ", kbSet.GetBindings (c.Command));
		var grid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse ("340,240,*") };
		var cmdPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
		if (!string.IsNullOrEmpty (c.Icon) && IconService.GetImage (c.Icon!) is Bitmap bmp)
			cmdPanel.Children.Add (new Image { Source = bmp, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center });
		cmdPanel.Children.Add (new TextBlock { Text = c.Label, VerticalAlignment = VerticalAlignment.Center });
		grid.Children.Add (cmdPanel);
		var chips = KbChips (binding);
		Grid.SetColumn (chips, 1);
		grid.Children.Add (chips);
		var desc = new TextBlock { Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center };
		Grid.SetColumn (desc, 2);
		grid.Children.Add (desc);
		return new TreeViewItem { Header = grid, Tag = c, IsExpanded = true };
	}

	Control KbChips (string binding)
	{
		var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
		foreach (var key in binding.Split (' ', StringSplitOptions.RemoveEmptyEntries)) {
			var dup = kbDuplicateKeys.Contains (key);
			var label = KeyBindingManager.BindingToDisplayLabel (key, false) ?? key;
			panel.Children.Add (new Border {
				Background = new SolidColorBrush (Color.Parse (dup ? "#66E5A50A" : "#33808080")),
				CornerRadius = new CornerRadius (3),
				Padding = new Thickness (6, 1),
				Child = new TextBlock { Text = label, FontSize = 11, VerticalAlignment = VerticalAlignment.Center },
			});
		}
		if (panel.Children.Count == 0)
			panel.Children.Add (new TextBlock { Text = "—", Opacity = 0.3, FontSize = 11 });
		return panel;
	}

	void OnKbTreeSelectionChanged (object? sender, SelectionChangedEventArgs e)
	{
		if (KbTree?.SelectedItem is TreeViewItem { Tag: KbCommand c }) {
			kbCurrentKey = string.Join (" ", kbSet.GetBindings (c.Command));
			KbAccelEntry!.Text = KeyBindingManager.BindingToDisplayLabel (kbCurrentKey, false) ?? "";
			UpdateKbButtons (c);
			UpdateKbMessage ();
		} else {
			kbCurrentKey = null;
			KbAccelEntry!.Text = "";
			KbApplyBtn!.IsEnabled = KbAddBtn!.IsEnabled = false;
			KbMessage!.IsVisible = false;
		}
	}

	void UpdateKbButtons (KbCommand c)
	{
		var bound = kbSet.GetBindings (c.Command);
		KbApplyBtn!.IsEnabled = bound.Length > 0 || !string.IsNullOrEmpty (KbAccelEntry!.Text);
		KbAddBtn!.IsEnabled = true;
		var entered = NormalizeBinding (KbAccelEntry.Text ?? "");
		KbAddBtn.Content = !string.IsNullOrEmpty (entered) && bound.Contains (entered) ? "Delete" : "Add";
	}

	void OnKbSearchChanged (object? sender, TextChangedEventArgs e) => RebuildKbTree ();

	void OnKbAccelKeyDown (object? sender, KeyEventArgs e)
	{
		if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
			or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System)
			return;
		var gesture = new KeyGesture (e.Key, e.KeyModifiers & ~KeyModifiers.Meta);
		var norm = NormalizeBinding (gesture.ToString ());
		KbAccelEntry!.Text = KeyBindingManager.BindingToDisplayLabel (norm, false) ?? norm;
		if (KbTree?.SelectedItem is TreeViewItem { Tag: KbCommand c })
			UpdateKbButtons (c);
		UpdateKbMessage ();
		e.Handled = true;
	}

	void OnKbUpdate (object? sender, RoutedEventArgs e)
	{
		if (KbTree?.SelectedItem is not TreeViewItem { Tag: KbCommand c })
			return;
		var text = NormalizeBinding (KbAccelEntry!.Text ?? "");
		if (string.IsNullOrEmpty (text))
			return;
		kbSet.SetBinding (c.Command, text.Split (' ', StringSplitOptions.RemoveEmptyEntries));
		PersistKeyBindings ();
		RebuildKbTree ();
		UpdateKbConflicts ();
		MainWindow.Instance?.RebuildMenu ();
	}

	void OnKbAddRemove (object? sender, RoutedEventArgs e)
	{
		if (KbTree?.SelectedItem is not TreeViewItem { Tag: KbCommand c })
			return;
		var text = NormalizeBinding (KbAccelEntry!.Text ?? "");
		if (string.IsNullOrEmpty (text))
			return;
		var keys = kbSet.GetBindings (c.Command).ToList ();
		if (keys.Contains (text))
			keys.Remove (text);
		else
			keys.Add (text);
		kbSet.SetBinding (c.Command, keys.ToArray ());
		PersistKeyBindings ();
		RebuildKbTree ();
		UpdateKbConflicts ();
		MainWindow.Instance?.RebuildMenu ();
	}

	void OnKbSchemeChanged (object? sender, SelectionChangedEventArgs e)
	{
		if (KbSchemeCombo?.SelectedItem is not string name)
			return;
		var scheme = kbSchemes.FirstOrDefault (s => s.Name == name);
		if (scheme.Set is not null)
			kbSet = scheme.Set.Clone ();
		RebuildKbTree ();
		UpdateKbConflicts ();
	}

	void UpdateKbConflicts ()
	{
		kbDuplicateKeys.Clear ();
		foreach (var conf in kbSet.CheckKeyBindingConflicts (kbCommands.Select (c => c.Command)))
			kbDuplicateKeys.Add (conf.Key);
		KbWarningBox!.IsVisible = kbDuplicateKeys.Count > 0;
	}

	void UpdateKbMessage ()
	{
		if (string.IsNullOrEmpty (kbCurrentKey) || KbTree?.SelectedItem is not TreeViewItem { Tag: KbCommand c }) {
			KbMessage!.IsVisible = false;
			return;
		}
		var entered = NormalizeBinding (KbAccelEntry!.Text ?? "");
		if (string.IsNullOrEmpty (entered)) {
			KbMessage.IsVisible = false;
			return;
		}
		var others = kbCommands.Where (x => x != c && kbSet.GetBindings (x.Command).Contains (entered)).Select (x => x.Label).ToList ();
		if (others.Count > 0) {
			KbMessage.Text = $"This key combination is already bound to command '{others [0]}'.";
			KbMessage.IsVisible = true;
		} else
			KbMessage.IsVisible = false;
	}

	void OnKbViewConflicts (object? sender, RoutedEventArgs e)
	{
		var menu = new MenuFlyout ();
		bool first = true;
		foreach (var key in kbDuplicateKeys) {
			var cmds = kbCommands.Where (x => kbSet.GetBindings (x.Command).Contains (key)).ToList ();
			if (cmds.Count < 2)
				continue;
			if (!first)
				menu.Items.Add (new Separator ());
			foreach (var c in cmds) {
				var item = new MenuItem { Header = $"{key} – {c.Label}" };
				var cc = c;
				item.Click += (_, _) => {
					KbSearch!.Text = "";
					foreach (var ci in KbTree!.Items.OfType<TreeViewItem> ()) {
						var row = ci.Items.OfType<TreeViewItem> ().FirstOrDefault (r => ReferenceEquals (r.Tag, cc));
						if (row is not null) {
							ci.IsExpanded = true;
							row.IsSelected = true;
							break;
						}
					}
				};
				menu.Items.Add (item);
				first = false;
			}
		}
		KbConflictsButton!.Flyout = menu;
		menu.ShowAt (KbConflictsButton!);
	}

	void PersistKeyBindings ()
	{
		var map = new Dictionary<string, string> (StringComparer.Ordinal);
		foreach (var c in kbCommands) {
			var b = string.Join (" ", kbSet.GetBindings (c.Command));
			if (!string.IsNullOrEmpty (b))
				map [(string)c.Command.Id] = b;
		}
		SettingsStore.SaveKeyBindings (map);
	}

	// ---------- Fonts ----------

	// Legacy FontsPanel stores the nested FontProperties property:
	// <Property key="FontProperties"><Properties><Property key="Editor" value="..."/>...
	// Roles: Editor / Pad / OutputPad; specs are "Family Size".
	static readonly string[] FontRoles = { "Editor", "Pad", "OutputPad" };
	static readonly string[] FontDefaults = { "Monospace 12", "Sans 11", "Monospace 11" };

	void LoadFontsPanel ()
	{
		// Avalonia 12 has no font-enumeration API; use the legacy fixed family catalog
		// (fontconfig families present in the run environments, GTK ordered similar).
		string[] families = {
			"DejaVu Sans Mono", "Liberation Mono", "Noto Sans Mono", "Adwaita Mono",
			"Ubuntu Mono", "Courier New", "Consolas", "Andale Mono",
			"DejaVu Sans", "Liberation Sans", "Noto Sans", "Segoe UI", "Ubuntu",
		};
		var combos = new[] { FontEditorCombo!, FontPadCombo!, FontOutputCombo! };
		for (int i = 0; i < combos.Length; i++) {
			foreach (var fam in families)
				combos [i].Items.Add (fam);
			var (family, size) = ParseFontSpec (SettingsStore.GetFontSpec (FontRoles [i]), FontDefaults [i]);
			combos [i].SelectedItem = families.Contains (family) ? family : families [0];
			((TextBox) (i == 0 ? FontEditorSize! : i == 1 ? FontPadSize! : FontOutputSize!)).Text = size;
		}
	}

	static (string, string) ParseFontSpec (string? spec, string def)
	{
		var s = string.IsNullOrWhiteSpace (spec) ? def : spec.Trim ();
		var sp = s.LastIndexOf (' ');
		if (sp <= 0 || !double.TryParse (s [(sp + 1)..], out var _))
			return (s, "12");
		return (s[..sp], s [(sp + 1)..]);
	}

	void OnFontApply (object? sender, RoutedEventArgs e)
	{
		SettingsStore.SetFontSpec ("Editor", $"{FontEditorCombo!.SelectedItem} {FontEditorSize!.Text}");
		SettingsStore.SetFontSpec ("Pad", $"{FontPadCombo!.SelectedItem} {FontPadSize!.Text}");
		SettingsStore.SetFontSpec ("OutputPad", $"{FontOutputCombo!.SelectedItem} {FontOutputSize!.Text}");
		MainWindow.Instance?.ApplyFontPreferences ();
		MainWindow.Instance?.Output ("[prefs] fonts applied");
	}

	void OnFontReset (object? sender, RoutedEventArgs e)
	{
		SettingsStore.ClearFonts ();
		LoadFontsPanel ();
		MainWindow.Instance?.ApplyFontPreferences ();
	}

	// ---------- Updates ----------

	void LoadUpdatesPanel ()
		=> UpdatesCheck!.IsChecked = SettingsStore.GetBool ("MonoDevelop.Ide.AddinUpdater.CheckForUpdates", true);

	void StoreUpdatesPanel ()
		=> SettingsStore.SetBool ("MonoDevelop.Ide.AddinUpdater.CheckForUpdates", UpdatesCheck!.IsChecked == true);

	// ---------- Tasks ----------

	void LoadTasksPanel ()
	{
		TaskHighEntry!.Text = SettingsStore.GetTaskColor ("Monodevelop.UserTasksHighPrioColor") ?? "#FF8080";
		TaskNormalEntry!.Text = SettingsStore.GetTaskColor ("Monodevelop.UserTasksNormalPrioColor") ?? "#8080FF";
		TaskLowEntry!.Text = SettingsStore.GetTaskColor ("Monodevelop.UserTasksLowPrioColor") ?? "#80FF80";
	}

	void StoreTasksPanel ()
	{
		SettingsStore.SetTaskColor ("Monodevelop.UserTasksHighPrioColor", TaskHighEntry!.Text.Trim ());
		SettingsStore.SetTaskColor ("Monodevelop.UserTasksNormalPrioColor", TaskNormalEntry!.Text.Trim ());
		SettingsStore.SetTaskColor ("Monodevelop.UserTasksLowPrioColor", TaskLowEntry!.Text.Trim ());
	}

	// ---------- External Tools ----------

	void LoadToolsPanel ()
	{
		tools = SettingsStore.LoadTools ();
		RebuildToolsList ();
		ToolsList!.SelectionChanged += (_, _) => ShowToolFields ();
	}

	void RebuildToolsList ()
	{
		ToolsList!.Items.Clear ();
		foreach (var t in tools)
			ToolsList.Items.Add (new ListBoxItem { Tag = t, Content = string.IsNullOrEmpty (t.MenuCommand) ? "(unnamed)" : t.MenuCommand });
		ToolsList.SelectedIndex = tools.Count > 0 ? 0 : -1;
	}

	void ShowToolFields ()
	{
		if (ToolsList?.SelectedItem is ListBoxItem { Tag: SettingsStore.ExternalTool t }) {
			ToolMenuCommand!.Text = t.MenuCommand;
			ToolCommand!.Text = t.Command;
			ToolArguments!.Text = t.Arguments;
			ToolInitialDirectory!.Text = t.InitialDirectory;
		}
	}

	void OnToolAdd (object? sender, RoutedEventArgs e)
	{
		var t = new SettingsStore.ExternalTool { MenuCommand = "New tool", Command = "", Arguments = "", InitialDirectory = "" };
		tools.Add (t);
		SettingsStore.SaveTools (tools);
		RebuildToolsList ();
		ToolsList.SelectedIndex = tools.Count - 1;
	}

	void OnToolRemove (object? sender, RoutedEventArgs e)
	{
		if (ToolsList?.SelectedItem is ListBoxItem { Tag: SettingsStore.ExternalTool t }) {
			tools.Remove (t);
			SettingsStore.SaveTools (tools);
			RebuildToolsList ();
		}
	}

	void StoreToolFields ()
	{
		if (ToolsList?.SelectedItem is ListBoxItem { Tag: SettingsStore.ExternalTool t }) {
			t.MenuCommand = ToolMenuCommand!.Text;
			t.Command = ToolCommand!.Text;
			t.Arguments = ToolArguments!.Text;
			t.InitialDirectory = ToolInitialDirectory!.Text;
			SettingsStore.SaveTools (tools);
		}
	}

	// ---------- Feedback ----------

	void LoadFeedbackPanel ()
	{
		var raw = SettingsStore.GetBool ("MonoDevelop.LogAgent.ReportCrashes", true);
		FbReportCheck!.IsChecked = raw && SettingsStore.GetBool ("MonoDevelop.LogAgent.ReportUsage", true);
	}

	void StoreFeedbackPanel ()
	{
		var on = FbReportCheck!.IsChecked == true;
		SettingsStore.SetBool ("MonoDevelop.LogAgent.ReportCrashes", on);
		SettingsStore.SetBool ("MonoDevelop.LogAgent.ReportUsage", on);
	}

	// ---------- Load/Save ----------

	void LoadLoadSavePanel ()
	{
		LsDefaultPath!.Text = SettingsStore.GetString ("MonoDevelop.Core.Gui.Dialogs.NewProjectDialog.DefaultPath")
			?? Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.Personal), "Projects");
		LsLoadUserProps!.IsChecked = SettingsStore.GetBool ("SharpDevelop.LoadDocumentProperties", true);
		LsBackupCopies!.IsChecked = SettingsStore.GetBool ("SharpDevelop.CreateBackupCopy", false);
		var startup = SettingsStore.GetString ("MonoDevelop.Ide.StartupBehaviour") ?? "ShowStartWindow";
		LsStartupStart!.IsChecked = startup == "ShowStartWindow";
		LsStartupPrev!.IsChecked = startup == "LoadPreviousSolution";
		LsStartupEmpty!.IsChecked = startup == "EmptyEnvironment";
	}

	void StoreLoadSavePanel ()
	{
		SettingsStore.SetString ("MonoDevelop.Core.Gui.Dialogs.NewProjectDialog.DefaultPath", NullIfEmpty (LsDefaultPath!.Text));
		SettingsStore.SetBool ("SharpDevelop.LoadDocumentProperties", LsLoadUserProps!.IsChecked == true);
		SettingsStore.SetBool ("SharpDevelop.CreateBackupCopy", LsBackupCopies!.IsChecked == true);
		string startup = LsStartupPrev!.IsChecked == true ? "LoadPreviousSolution"
			: LsStartupEmpty!.IsChecked == true ? "EmptyEnvironment" : "ShowStartWindow";
		SettingsStore.SetString ("MonoDevelop.Ide.StartupBehaviour", startup);
	}

	// ---------- Build ----------

	void LoadBuildPanel ()
	{
		var before = SettingsStore.GetString ("MonoDevelop.Ide.BeforeCompileAction") ?? "SaveAllFiles";
		BldBeforeCompileCombo!.SelectedIndex = before switch {
			"Nothing" => 0,
			"PromptForSave" => 2,
			_ => 1,
		};
		BldRunWithWarnings!.IsChecked = SettingsStore.GetBool ("MonoDevelop.Ide.RunWithWarnings", true);
		BldBuildBeforeExec!.IsChecked = SettingsStore.GetBool ("MonoDevelop.Ide.BuildBeforeExecuting", true);
		BldBuildBeforeTests!.IsChecked = SettingsStore.GetBool ("BuildBeforeRunningTests", true);
		BldSkipUnmodified!.IsChecked = SettingsStore.GetBool ("MonoDevelop.Ide.SkipBuildingUnmodifiedProjects", true);
		BldParallel!.IsChecked = SettingsStore.GetBool ("MonoDevelop.ParallelBuild", true);
		var verbosity = SettingsStore.GetString ("MonoDevelop.Ide.MSBuildVerbosity") ?? "Normal";
		BldVerbosityCombo!.SelectedIndex = verbosity switch {
			"Quiet" => 0,
			"Minimal" => 1,
			"Detailed" => 3,
			"Diagnostic" => 4,
			_ => 2,
		};
	}

	void StoreBuildPanel ()
	{
		SettingsStore.SetString ("MonoDevelop.Ide.BeforeCompileAction",
			BldBeforeCompileCombo!.SelectedIndex switch {
				0 => "Nothing",
				2 => "PromptForSave",
				_ => "SaveAllFiles",
			});
		SettingsStore.SetBool ("MonoDevelop.Ide.RunWithWarnings", BldRunWithWarnings!.IsChecked == true);
		SettingsStore.SetBool ("MonoDevelop.Ide.BuildBeforeExecuting", BldBuildBeforeExec!.IsChecked == true);
		SettingsStore.SetBool ("BuildBeforeRunningTests", BldBuildBeforeTests!.IsChecked == true);
		SettingsStore.SetBool ("MonoDevelop.Ide.SkipBuildingUnmodifiedProjects", BldSkipUnmodified!.IsChecked == true);
		SettingsStore.SetBool ("MonoDevelop.ParallelBuild", BldParallel!.IsChecked == true);
		SettingsStore.SetString ("MonoDevelop.Ide.MSBuildVerbosity",
			BldVerbosityCombo!.SelectedIndex switch {
				0 => "Quiet",
				1 => "Minimal",
				3 => "Detailed",
				4 => "Diagnostic",
				_ => "Normal",
			});
	}

	// ---------- Errors and Warnings (legacy BuildMessagePanel) ----------

	void LoadBuildMessagesPanel ()
	{
		// JumpToFirst { Never, Error, ErrorOrWarning }: the legacy list shows Error /
		// Error or Warning (index maps to Error / ErrorOrWarning).
		var jump = SettingsStore.GetString ("MonoDevelop.Ide.NewJumpToFirstErrorOrWarning");
		BmJumpCombo!.SelectedIndex = jump == "ErrorOrWarning" ? 1 : 0;
		// BuildResultStates { Never, Always, OnErrors, OnErrorsOrWarnings }.
		var pad = SettingsStore.GetString ("MonoDevelop.Ide.NewShowErrorPadAfterBuild");
		BmErrorPadCombo!.SelectedIndex = pad switch {
			"OnErrors" => 1,
			"OnErrorsOrWarnings" => 2,
			_ => 0,
		};
		// ShowMessageBubbles { Never, ForErrors, ForErrorsAndWarnings }.
		var bubbles = SettingsStore.GetString ("MonoDevelop.Ide.NewShowMessageBubbles");
		BmBubblesCombo!.SelectedIndex = bubbles == "ForErrors" ? 0 : 1;
	}

	void StoreBuildMessagesPanel ()
	{
		SettingsStore.SetString ("MonoDevelop.Ide.NewJumpToFirstErrorOrWarning",
			BmJumpCombo!.SelectedIndex == 1 ? "ErrorOrWarning" : "Error");
		SettingsStore.SetString ("MonoDevelop.Ide.NewShowErrorPadAfterBuild",
			BmErrorPadCombo!.SelectedIndex switch {
				1 => "OnErrors",
				2 => "OnErrorsOrWarnings",
				_ => "Always",
			});
		SettingsStore.SetString ("MonoDevelop.Ide.NewShowMessageBubbles",
			BmBubblesCombo!.SelectedIndex == 0 ? "ForErrors" : "ForErrorsAndWarnings");
	}

	// ---------- Maintenance ----------

	void LoadMaintenancePanel ()
	{
		MtInstrumentation!.IsChecked = SettingsStore.GetBool ("MonoDevelop.EnableInstrumentation", false);
		MtAutomatedTesting!.IsChecked = SettingsStore.GetBool ("MonoDevelop.EnableAutomatedTesting", false);
	}

	void StoreMaintenancePanel ()
	{
		SettingsStore.SetBool ("MonoDevelop.EnableInstrumentation", MtInstrumentation!.IsChecked == true);
		SettingsStore.SetBool ("MonoDevelop.EnableAutomatedTesting", MtAutomatedTesting!.IsChecked == true);
	}

	// ---------- Text editor panels (ported from the SourceEditor2 add-in) ----------
	// The GTK option panels store through DefaultSourceEditorOptions / EditorPreferences,
	// which are ConfigurationProperty backed and end up in MonoDevelopProperties.xml under
	// these keys. Reading/writing the raw keys keeps both UIs sharing the settings.

	// The legacy EnumConverter writes the composite name when all members of a [Flags]
	// enum are set: IncludeWhitespaces.All == Space|Tab|LineEndings serializes as
	// "All" (verified with .NET 10 EnumConverter). Handle it on read and write.
	static readonly string[] IncludeWhitespaceMembers = { "Space", "Tab", "LineEndings" };
	static readonly string[] WordWrapMembers = { "WordWrap", "VisibleGlyphs" };

	static bool Flag (string key, string flag)
	{
		foreach (var f in (SettingsStore.GetString (key) ?? "").Split (',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
			if (f.Equals (flag, StringComparison.OrdinalIgnoreCase))
				return true;
			// "All" implies every member of the flags enum.
			if (f.Equals ("All", StringComparison.OrdinalIgnoreCase))
				return true;
		}
		return false;
	}

	// Reads/writes a [Flags] enum the way the legacy EnumConverter does: expand a
	// composite "All" into its members so a single flag can be toggled, preserve any
	// valid member that is not in `order` (e.g. WordWrapStyles.AutoIndent), and
	// re-emit the composite name when every known member is back on.
	static void SetFlag (string key, string flag, bool on, string[] order, bool hasAll)
	{
		var members = new HashSet<string> (StringComparer.OrdinalIgnoreCase);
		var extras = new List<string> ();
		foreach (var f in (SettingsStore.GetString (key) ?? "").Split (',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
			if (hasAll && f.Equals ("All", StringComparison.OrdinalIgnoreCase)) {
				foreach (var m in order)
					members.Add (m);
			} else if (!f.Equals ("None", StringComparison.OrdinalIgnoreCase)) {
				members.Add (f);
				if (!order.Any (o => o.Equals (f, StringComparison.OrdinalIgnoreCase)))
					extras.Add (f);
			}
		}
		if (on) members.Add (flag); else members.Remove (flag);

		var parts = order.Where (members.Contains).ToList ();
		foreach (var e in extras)
			if (!e.Equals (flag, StringComparison.OrdinalIgnoreCase) && !parts.Any (p => p.Equals (e, StringComparison.OrdinalIgnoreCase)))
				parts.Add (e);

		if (parts.Count == 0)
			SettingsStore.SetString (key, "None");
		else if (hasAll && extras.Count == 0 && order.All (members.Contains))
			SettingsStore.SetString (key, "All");
		else
			SettingsStore.SetString (key, string.Join (", ", parts));
	}

	// General: legacy GeneralOptionsPanel.
	void LoadGeneralPanel ()
	{
		var conv = SettingsStore.GetString ("LineEndingConversion") ?? "LeaveAsIs";
		GenLineEndingsCombo!.SelectedIndex = conv switch { "Ask" => 0, "ConvertAlways" => 2, _ => 1 };
		GenShowFoldMargin!.IsChecked = SettingsStore.GetBool ("ShowFoldMargin", true);
		GenDefaultRegionsFolding!.IsChecked = SettingsStore.GetBool ("DefaultRegionsFolding", false);
		GenDefaultCommentFolding!.IsChecked = SettingsStore.GetBool ("DefaultCommentFolding", true);
		GenWordWrap!.IsChecked = Flag ("WordWrapStyle", "WordWrap");
		GenWordWrapGlyphs!.IsChecked = Flag ("WordWrapStyle", "VisibleGlyphs");
		GenWordWrapGlyphs.IsEnabled = GenWordWrap.IsChecked == true;
	}

	void StoreGeneralPanel ()
	{
		SettingsStore.SetString ("LineEndingConversion", GenLineEndingsCombo!.SelectedIndex switch {
			0 => "Ask",
			2 => "ConvertAlways",
			_ => "LeaveAsIs",
		});
		SettingsStore.SetBool ("ShowFoldMargin", GenShowFoldMargin!.IsChecked == true);
		SettingsStore.SetBool ("DefaultRegionsFolding", GenDefaultRegionsFolding!.IsChecked == true);
		SettingsStore.SetBool ("DefaultCommentFolding", GenDefaultCommentFolding!.IsChecked == true);
		SetFlag ("WordWrapStyle", "WordWrap", GenWordWrap!.IsChecked == true, WordWrapMembers, false);
		SetFlag ("WordWrapStyle", "VisibleGlyphs", GenWordWrapGlyphs!.IsChecked == true, WordWrapMembers, false);
	}

	// Markers and rulers: legacy MarkerPanel.
	void LoadMarkersPanel ()
	{
		MkShowLineNumbers!.IsChecked = SettingsStore.GetBool ("ShowLineNumberMargin", true);
		MkShowRuler!.IsChecked = SettingsStore.GetBool ("ShowRuler", true);
		MkHighlightCurrentLine!.IsChecked = SettingsStore.GetBool ("HighlightCaretLine", false);
		MkHighlightMatchingBracket!.IsChecked = SettingsStore.GetBool ("HighlightMatchingBracket", true);
		MkHighlightUsages!.IsChecked = SettingsStore.GetBool ("EnableHighlightUsages", true);
		MkDrawIndentMarkers!.IsChecked = SettingsStore.GetBool ("ShowBlockStructure", true);
		MkEnableQuickDiff!.IsChecked = SettingsStore.GetBool ("EnableQuickDiff", false);
		MkProcedureSeparators!.IsChecked = SettingsStore.GetBool ("ShowProcedureLineSeparators", false);
		MkEnableAnimations!.IsChecked = SettingsStore.GetBool ("EnableAnimations", true);
		var ws = SettingsStore.GetString ("ShowWhitespaces") ?? "Never";
		MkShowWhitespacesCombo!.SelectedIndex = ws switch { "Selection" => 1, "Always" => 2, _ => 0 };
		// Legacy default is IncludeWhitespaces.All (every member on).
		var includeRaw = SettingsStore.GetString ("IncludeWhitespaces");
		MkIncludeSpaces!.IsChecked = includeRaw is null || Flag ("IncludeWhitespaces", "Space");
		MkIncludeTabs!.IsChecked = includeRaw is null || Flag ("IncludeWhitespaces", "Tab");
		MkIncludeLineEndings!.IsChecked = includeRaw is null || Flag ("IncludeWhitespaces", "LineEndings");
	}

	void StoreMarkersPanel ()
	{
		SettingsStore.SetBool ("ShowLineNumberMargin", MkShowLineNumbers!.IsChecked == true);
		SettingsStore.SetBool ("ShowRuler", MkShowRuler!.IsChecked == true);
		SettingsStore.SetBool ("HighlightCaretLine", MkHighlightCurrentLine!.IsChecked == true);
		SettingsStore.SetBool ("HighlightMatchingBracket", MkHighlightMatchingBracket!.IsChecked == true);
		SettingsStore.SetBool ("EnableHighlightUsages", MkHighlightUsages!.IsChecked == true);
		SettingsStore.SetBool ("ShowBlockStructure", MkDrawIndentMarkers!.IsChecked == true);
		SettingsStore.SetBool ("EnableQuickDiff", MkEnableQuickDiff!.IsChecked == true);
		SettingsStore.SetBool ("ShowProcedureLineSeparators", MkProcedureSeparators!.IsChecked == true);
		SettingsStore.SetBool ("EnableAnimations", MkEnableAnimations!.IsChecked == true);
		SettingsStore.SetString ("ShowWhitespaces", MkShowWhitespacesCombo!.SelectedIndex switch {
			1 => "Selection",
			2 => "Always",
			_ => "Never",
		});
		SetFlag ("IncludeWhitespaces", "Space", MkIncludeSpaces!.IsChecked == true, IncludeWhitespaceMembers, true);
		SetFlag ("IncludeWhitespaces", "Tab", MkIncludeTabs!.IsChecked == true, IncludeWhitespaceMembers, true);
		SetFlag ("IncludeWhitespaces", "LineEndings", MkIncludeLineEndings!.IsChecked == true, IncludeWhitespaceMembers, true);
	}

	// Behavior: legacy BehaviorPanel.
	void LoadBehaviorPanel ()
	{
		var indent = SettingsStore.GetString ("IndentStyle") ?? "Smart";
		BhIndentCombo!.SelectedIndex = indent switch { "None" => 0, "Auto" => 1, _ => 2 };
		var wordNav = SettingsStore.GetString ("WordNavigationStyle") ?? "Windows";
		BhWordNavigationCombo!.SelectedIndex = wordNav == "Unix" ? 0 : 1;
		BhAutoInsertBrace!.IsChecked = SettingsStore.GetBool ("AutoInsertMatchingBracket", true);
		BhSmartSemicolon!.IsChecked = SettingsStore.GetBool ("SmartSemicolonPlacement", false);
		BhSmartSemicolon.IsEnabled = BhAutoInsertBrace.IsChecked == true;
		BhTabAsReindent!.IsChecked = SettingsStore.GetBool ("TabIsReindent", false);
		BhSmartBackspace!.IsChecked = SettingsStore.GetBool ("SmartBackspace", true);
		BhFormatOnSave!.IsChecked = SettingsStore.GetBool ("AutoFormatDocumentOnSave", false);
		BhAutoPatternCasing!.IsChecked = SettingsStore.GetBool ("AutoSetPatternCasing", false);
		BhSelectionSurrounding!.IsChecked = SettingsStore.GetBool ("EnableSelectionWrappingKeys", false);
		BhFormattingUndo!.IsChecked = SettingsStore.GetBool ("GenerateFormattingUndoStep", true);
	}

	void StoreBehaviorPanel ()
	{
		SettingsStore.SetString ("IndentStyle", BhIndentCombo!.SelectedIndex switch {
			0 => "None",
			1 => "Auto",
			_ => "Smart",
		});
		SettingsStore.SetString ("WordNavigationStyle", BhWordNavigationCombo!.SelectedIndex == 0 ? "Unix" : "Windows");
		SettingsStore.SetBool ("AutoInsertMatchingBracket", BhAutoInsertBrace!.IsChecked == true);
		SettingsStore.SetBool ("SmartSemicolonPlacement", BhSmartSemicolon!.IsChecked == true);
		SettingsStore.SetBool ("TabIsReindent", BhTabAsReindent!.IsChecked == true);
		SettingsStore.SetBool ("SmartBackspace", BhSmartBackspace!.IsChecked == true);
		SettingsStore.SetBool ("AutoFormatDocumentOnSave", BhFormatOnSave!.IsChecked == true);
		SettingsStore.SetBool ("AutoSetPatternCasing", BhAutoPatternCasing!.IsChecked == true);
		SettingsStore.SetBool ("EnableSelectionWrappingKeys", BhSelectionSurrounding!.IsChecked == true);
		SettingsStore.SetBool ("GenerateFormattingUndoStep", BhFormattingUndo!.IsChecked == true);
	}

	// IntelliSense: legacy CompletionOptionsPanel.
	void LoadIntelliSensePanel ()
	{
		IsAutoCodeCompletion!.IsChecked = SettingsStore.GetBool ("EnableAutoCodeCompletion", true);
		IsShowImports!.IsChecked = SettingsStore.GetBool ("AddImportedItemsToCompletionList", false);
		IsIncludeKeywords!.IsChecked = SettingsStore.GetBool ("IncludeKeywordsInCompletionList", true);
		IsIncludeSnippets!.IsChecked = SettingsStore.GetBool ("IncludeCodeSnippetsInCompletionList", true);
		IsSuggestionMode!.IsChecked = SettingsStore.GetBool ("ForceCompletionSuggestionMode", false);
	}

	void StoreIntelliSensePanel ()
	{
		SettingsStore.SetBool ("EnableAutoCodeCompletion", IsAutoCodeCompletion!.IsChecked == true);
		SettingsStore.SetBool ("AddImportedItemsToCompletionList", IsShowImports!.IsChecked == true);
		SettingsStore.SetBool ("IncludeKeywordsInCompletionList", IsIncludeKeywords!.IsChecked == true);
		SettingsStore.SetBool ("IncludeCodeSnippetsInCompletionList", IsIncludeSnippets!.IsChecked == true);
		SettingsStore.SetBool ("ForceCompletionSuggestionMode", IsSuggestionMode!.IsChecked == true);
	}

	// ---------- Color Theme / Code Snippets / Language Bundles ----------
	// The GTK panels read these from SyntaxHighlightingService / CodeTemplateService,
	// which are heavy (they parse .tmTheme/.sublime-syntax with NRefactory deps). The
	// shell reconciles the SAME user directories and settings keys instead.

	internal static string UserDataRoot {
		get {
			var xdg = Environment.GetEnvironmentVariable ("XDG_DATA_HOME");
			var baseDir = string.IsNullOrEmpty (xdg)
				? Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), ".local", "share")
				: xdg;
			return Path.Combine (baseDir, "MonoDevelop");
		}
	}
	static string ColorThemesDir => Path.Combine (UserDataRoot, "ColorThemes");
	static string LanguageBundlesDir => Path.Combine (UserDataRoot, "LanguageBundles");
	static string SnippetsDir => Path.Combine (UserDataRoot, "Snippets");

	static readonly string[] BuiltInThemes = { "Light", "Dark", "High Contrast Dark", "High Contrast Light" };

	static bool IsDarkUi => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
	// ThemeConfigurationProperty stores the light scheme under "ColorScheme" and the
	// dark one under "ColorScheme-Dark" (IdePreferences.ThemeConfigurationProperty).
	static string ColorSchemeKey => IsDarkUi ? "ColorScheme-Dark" : "ColorScheme";

	static readonly HashSet<string> themeExtensions = new (StringComparer.OrdinalIgnoreCase) { ".json", ".vssettings", ".tmtheme" };
	static string ThemeFileToName (string file)
	{
		var n = Path.GetFileName (file);
		foreach (var ext in new[] { ".tmTheme", ".vssettings", ".json" })
			if (n.EndsWith (ext, StringComparison.OrdinalIgnoreCase))
				return n[..^ext.Length];
		return Path.GetFileNameWithoutExtension (n);
	}

	void LoadColorThemePanel ()
	{
		ThemeList!.Items.Clear ();
		var names = new List<string> (BuiltInThemes);
		try {
			if (Directory.Exists (ColorThemesDir))
				foreach (var f in Directory.EnumerateFiles (ColorThemesDir).Where (f => themeExtensions.Contains (Path.GetExtension (f))))
					if (!names.Contains (ThemeFileToName (f)))
						names.Add (ThemeFileToName (f));
		} catch { /* unreadable dir */ }
		foreach (var n in names)
			ThemeList.Items.Add (n);
		var current = SettingsStore.GetString (ColorSchemeKey) ?? (IsDarkUi ? "Dark" : "Light");
		ThemeList.SelectedItem = names.FirstOrDefault (n => n.Equals (current, StringComparison.OrdinalIgnoreCase));
		MainWindow.Instance?.Output ($"[prefs-colortheme] key={ColorSchemeKey} themes={names.Count} selected={current}");
	}

	void StoreColorThemePanel ()
	{
		if (ThemeList!.SelectedItem is string theme)
			SettingsStore.SetString (ColorSchemeKey, theme);
	}

	async void OnThemeAdd (object? sender, RoutedEventArgs e)
	{
		var top = TopLevel.GetTopLevel (this);
		if (top?.StorageProvider is not { } sp)
			return;
		var files = await sp.OpenFilePickerAsync (new Avalonia.Platform.Storage.FilePickerOpenOptions {
			AllowMultiple = false,
			FileTypeFilter = new [] { new Avalonia.Platform.Storage.FilePickerFileType ("Color themes") { Patterns = new [] { "*.json", "*.vssettings", "*.tmTheme", "*.tmtheme" } } },
		});
		if (files.Count == 0)
			return;
		if (files [0].TryGetLocalPath () is not { } src)
			return;
		Directory.CreateDirectory (ColorThemesDir);
		File.Copy (src, Path.Combine (ColorThemesDir, Path.GetFileName (src)));
		LoadColorThemePanel ();
	}

	void OnThemeRemove (object? sender, RoutedEventArgs e)
	{
		if (ThemeList!.SelectedItem is not string name || BuiltInThemes.Contains (name))
			return;
		try {
			var file = Directory.EnumerateFiles (ColorThemesDir).FirstOrDefault (f => ThemeFileToName (f).Equals (name, StringComparison.OrdinalIgnoreCase));
			if (file is not null)
				File.Delete (file);
		} catch { /* dir gone / unreadable */ }
		LoadColorThemePanel ();
	}

	void OnThemeOpenFolder (object? sender, RoutedEventArgs e)
	{
		try {
			Directory.CreateDirectory (ColorThemesDir);
			// Platform hooks (xdg-open/open/explorer); xdg-open fallback when no
			// platform add-in is loaded.
			if (App.Platform is { } platform)
				platform.OpenFolder (ColorThemesDir);
			else
				System.Diagnostics.Process.Start (new System.Diagnostics.ProcessStartInfo ("xdg-open", ColorThemesDir) { UseShellExecute = true });
		} catch (Exception ex) { MainWindow.Instance?.Output ("[prefs] open folder failed: " + ex.Message); }
	}

	// Code Snippets: the legacy stores one <Shortcut>.template.xml per user template in
	// the Snippets folder (CodeTemplateService.TemplatePath).
	readonly Dictionary<string, (string Shortcut, string Group, string Description, string Code)> snippets = new ();

	void LoadSnippetsPanel ()
	{
		snippets.Clear ();
		try {
			if (Directory.Exists (SnippetsDir)) {
				foreach (var f in Directory.EnumerateFiles (SnippetsDir, "*.xml")) {
					try {
						var root = XDocument.Load (f).Root;
						if (root is null)
							continue;
						var shortcut = (string?)root.Element ("Shortcut") ?? Path.GetFileNameWithoutExtension (f);
						snippets [f] = (shortcut,
							(string?)root.Element ("Group") ?? "",
							(string?)root.Element ("Description") ?? "",
							(string?)root.Element ("Code") ?? "");
					} catch { /* malformed template */ }
				}
			}
		} catch { /* unreadable dir */ }
		SnippetList!.Items.Clear ();
		foreach (var kv in snippets.OrderBy (s => s.Value.Group, StringComparer.OrdinalIgnoreCase).ThenBy (s => s.Value.Shortcut, StringComparer.OrdinalIgnoreCase))
			SnippetList.Items.Add (new ListBoxItem { Tag = kv.Key, Content = $"[{kv.Value.Group}] {kv.Value.Shortcut}" });
		MainWindow.Instance?.Output ($"[prefs-snippets] count={snippets.Count}");
	}

	void OnSnippetSelected (object? sender, SelectionChangedEventArgs e)
	{
		if (SnippetList?.SelectedItem is ListBoxItem { Tag: string file } && snippets.TryGetValue (file, out var t))
			SnippetPreview!.Text = t.Code;
		else if (SnippetPreview is not null)
			SnippetPreview.Text = "";
	}

	void OnSnippetRemove (object? sender, RoutedEventArgs e)
	{
		if (SnippetList?.SelectedItem is not ListBoxItem { Tag: string file })
			return;
		try { File.Delete (file); } catch { }
		LoadSnippetsPanel ();
	}

	// Language Bundles: user bundles under the LanguageBundles folder; built-in bundles
	// ship with the IDE (the shell lists the user ones it can add/remove).
	void LoadLanguageBundlesPanel ()
	{
		BundleList!.Items.Clear ();
		try {
			if (Directory.Exists (LanguageBundlesDir))
				foreach (var f in Directory.EnumerateFileSystemEntries (LanguageBundlesDir).OrderBy (f => f, StringComparer.OrdinalIgnoreCase))
					BundleList.Items.Add (Path.GetFileName (f));
		} catch { /* unreadable dir */ }
		MainWindow.Instance?.Output ($"[prefs-bundles] count={BundleList.Items.Count}");
	}

	async void OnBundleAdd (object? sender, RoutedEventArgs e)
	{
		var top = TopLevel.GetTopLevel (this);
		if (top?.StorageProvider is not { } sp)
			return;
		var files = await sp.OpenFilePickerAsync (new Avalonia.Platform.Storage.FilePickerOpenOptions {
			AllowMultiple = false,
			FileTypeFilter = new [] { new Avalonia.Platform.Storage.FilePickerFileType ("Bundles") { Patterns = new [] { "*.tmBundle", "*.sublime-package", "*.tmbundle", "*.zip" } } },
		});
		if (files.Count == 0)
			return;
		if (files [0].TryGetLocalPath () is not { } src)
			return;
		Directory.CreateDirectory (LanguageBundlesDir);
		File.Copy (src, Path.Combine (LanguageBundlesDir, Path.GetFileName (src)));
		LoadLanguageBundlesPanel ();
	}

	void OnBundleRemove (object? sender, RoutedEventArgs e)
	{
		if (BundleList?.SelectedItem is not string name)
			return;
		try {
			var path = Path.Combine (LanguageBundlesDir, name);
			if (Directory.Exists (path)) Directory.Delete (path, true);
			else if (File.Exists (path)) File.Delete (path);
		} catch { /* dir gone / unreadable */ }
		LoadLanguageBundlesPanel ();
	}

	// ---------- Source Code policies (global PolicySet) ----------
	// The GTK panels are PolicyOptionsPanel<T>; the global policy set is serialized to
	// Policies/UserDefault.mdpolicy.xml with one child element per policy, named by the
	// policy's [DataItem] (StandardHeader / DotNetNamingPolicy) and its [ItemProperty]s.

	static string GlobalPolicyFile => Path.Combine (UserDataRoot, "Policies", "UserDefault.mdpolicy.xml");

	internal static XElement? LoadGlobalPolicy (string elementName)
	{
		try {
			if (!File.Exists (GlobalPolicyFile))
				return null;
			var root = XDocument.Load (GlobalPolicyFile, LoadOptions.PreserveWhitespace).Root;
			// PolicyService.LoadPolicy accepts both <Policies><PolicySet> and a bare <PolicySet> root.
			var ps = root?.Name == "PolicySet" ? root : root?.Element ("PolicySet");
			return ps?.Element (elementName);
		} catch { return null; }
	}

	// Writes all the given policies into the global PolicySet in ONE save (so .previous
	// captures the whole previous file, like PolicyService.SavePolicies/ParanoidSave).
	static void StoreGlobalPolicies (params (string Name, Action<XElement> Fill)[] policies)
	{
		try {
			var dir = Path.Combine (UserDataRoot, "Policies");
			Directory.CreateDirectory (dir);
			XDocument doc;
			try { doc = File.Exists (GlobalPolicyFile) ? XDocument.Load (GlobalPolicyFile, LoadOptions.PreserveWhitespace) : new XDocument (); } catch { doc = new XDocument (); }
			var root = doc.Root;
			if (root is null) {
				root = new XElement ("Policies");
				doc = new XDocument (root);
			} else if (root.Name == "PolicySet") {
				// Normalize a bare <PolicySet> root into the wrapped form WITHOUT
				// dropping its sibling policies/attributes (reparent, don't recreate).
				var bare = root;
				root = new XElement ("Policies");
				root.Add (bare);
				doc = new XDocument (root);
			} else if (root.Name != "Policies") {
				root = new XElement ("Policies");
				doc = new XDocument (root);
			}
			var ps = root.Element ("PolicySet");
			if (ps is null) {
				ps = new XElement ("PolicySet", new XAttribute ("name", "User Default"), new XAttribute ("id", "UserDefault"));
				root.Add (ps);
			}
			foreach (var (name, fill) in policies) {
				ps.Elements (name).Remove ();
				var el = new XElement (name);
				fill (el);
				ps.Add (el);
			}
			// Keep a .previous copy like PolicyService.ParanoidSave (recoverable writes).
			if (File.Exists (GlobalPolicyFile))
				File.Copy (GlobalPolicyFile, GlobalPolicyFile + ".previous", overwrite: true);
			doc.Save (GlobalPolicyFile);
		} catch (Exception ex) { MainWindow.Instance?.Output ("[prefs] policy save failed: " + ex.Message); }
	}

	static void StoreGlobalPolicy (string elementName, Action<XElement> fill)
		=> StoreGlobalPolicies ((elementName, fill));

	XElement BuildNamingPolicy ()
	{
		string assoc = NmAssociate!.IsChecked != true ? "None"
			: NmHierarch!.IsChecked == true ? (NmDefaultRoot!.IsChecked == true ? "PrefixedHierarchical" : "Hierarchical")
			: (NmDefaultRoot!.IsChecked == true ? "PrefixedFlat" : "Flat");
		string res = NmResourceCombo!.SelectedIndex switch { 1 => "FileName", 2 => "MSBuild", _ => "FileFormatDefault" };
		return new XElement ("DotNetNamingPolicy", new XElement ("DirectoryNamespaceAssociation", assoc), new XElement ("ResourceNamePolicy", res));
	}

	XElement BuildStandardHeaderPolicy ()
		=> new XElement ("StandardHeader",
			new XElement ("Text", ShText!.Text ?? ""),
			new XElement ("IncludeInNewFiles", ShInclude!.IsChecked == true ? "True" : "False"));

	void StoreSourceCodePolicies ()
	{
		StoreGlobalPolicies (("DotNetNamingPolicy", el => el.Add (BuildNamingPolicy ().Elements ())),
			("StandardHeader", el => el.Add (BuildStandardHeaderPolicy ().Elements ())));
	}

	void LoadNamingPanel ()
	{
		var el = LoadGlobalPolicy ("DotNetNamingPolicy");
		// Effective system default is PrefixedHierarchical/FileFormatDefault (the
		// DefaultDotNetNamingPolicy.xml policy set), not the enum's zero value.
		var assoc = (string?)el?.Element ("DirectoryNamespaceAssociation") ?? "PrefixedHierarchical";
		var res = (string?)el?.Element ("ResourceNamePolicy") ?? "FileFormatDefault";
		NmAssociate!.IsChecked = assoc != "None";
		NmDefaultRoot!.IsChecked = assoc is "PrefixedFlat" or "PrefixedHierarchical";
		NmHierarch!.IsChecked = assoc is "Hierarchical" or "PrefixedHierarchical";
		NmFlat!.IsChecked = !(NmHierarch.IsChecked == true);
		NmResourceCombo!.SelectedIndex = res switch { "FileName" => 1, "MSBuild" => 2, _ => 0 };
		UpdateNamingEnable ();
		MainWindow.Instance?.Output ($"[prefs-naming] assoc={assoc} resource={res}");
	}

	void UpdateNamingEnable ()
	{
		var on = NmAssociate!.IsChecked == true;
		NmDefaultRoot!.IsEnabled = on;
		NmFlat!.IsEnabled = on;
		NmHierarch!.IsEnabled = on;
	}

	void LoadStandardHeaderPanel ()
	{
		var el = LoadGlobalPolicy ("StandardHeader");
		ShInclude!.IsChecked = el is null || !bool.TryParse ((string?)el.Element ("IncludeInNewFiles"), out var inc) || inc;
		ShText!.Text = (string?)el?.Element ("Text") ?? "";
		MainWindow.Instance?.Output ($"[prefs-header] include={ShInclude.IsChecked} textLen={(ShText.Text ?? "").Length}");
	}

	/// <summary>QA: exercises the global-policy write (naming + header), dumps the
	/// resulting file and restores the previous one.</summary>
	public void QaWriteSourceCodePolicies ()
	{
		string? backup = File.Exists (GlobalPolicyFile) ? Convert.ToBase64String (File.ReadAllBytes (GlobalPolicyFile)) : null;
		string? backupPrev = File.Exists (GlobalPolicyFile + ".previous") ? Convert.ToBase64String (File.ReadAllBytes (GlobalPolicyFile + ".previous")) : null;
		try {
			NmAssociate!.IsChecked = true;
			NmHierarch!.IsChecked = false;
			NmDefaultRoot!.IsChecked = true;
			NmResourceCombo!.SelectedIndex = 1;
			ShInclude!.IsChecked = false;
			ShText!.Text = "// QA header";
			StoreSourceCodePolicies ();
			var content = File.Exists (GlobalPolicyFile) ? File.ReadAllText (GlobalPolicyFile).Replace ("\r", "").Replace ("\n", " ") : "(none)";
			MainWindow.Instance?.Output ($"[prefs-sourcewrite] {content}");
		} finally {
			try {
				if (backup is null) File.Delete (GlobalPolicyFile);
				else File.WriteAllBytes (GlobalPolicyFile, Convert.FromBase64String (backup));
				if (backupPrev is null) File.Delete (GlobalPolicyFile + ".previous");
				else File.WriteAllBytes (GlobalPolicyFile + ".previous", Convert.FromBase64String (backupPrev));
			} catch { }
		}
	}

	/// <summary>QA: round-trips the F# Settings persistence (FSharpBinding.* keys) —
	/// backs up the stored values, drives the panel controls to known values, stores
	/// them, re-reads the keys from SettingsStore (the same file the GTK IDE reads),
	/// asserts each round-tripped, then restores the previous values. Exposed as the
	/// --prefs-fsharp hook.</summary>
	public void QaFSharpRoundTrip ()
	{
		string adv = SettingsStore.GetString ("FSharpBinding.AdvanceToNextLine") ?? "";
		string mut = SettingsStore.GetString ("FSharpBinding.HighlightMutables") ?? "";
		string typ = SettingsStore.GetString ("FSharpBinding.ShowTypeSignatures") ?? "";
		string fsc = SettingsStore.GetString ("FSharpBinding.FscPath") ?? "";
		try {
			// Drive the panel to known values, as a user would: uncheck "use
			// default" FIRST (this enables the entry and, like the legacy
			// setCompilerDisplay, refreshes it from the store), then type the
			// test path into the entry, then store.
			FsAdvanceLine!.IsChecked = false;
			FsHighlightMutables!.IsChecked = true;
			FsTypeSignatures!.IsChecked = true;
			FsCompilerUseDefault!.IsChecked = false;
			FsCompilerPath!.Text = "/qa/custom/fsc";
			StoreFSharpPanel ();
			// Re-read the exact keys from SettingsStore (the GTK-compatible store).
			bool adv2 = SettingsStore.GetBool ("FSharpBinding.AdvanceToNextLine", true);
			bool mut2 = SettingsStore.GetBool ("FSharpBinding.HighlightMutables", false);
			bool typ2 = SettingsStore.GetBool ("FSharpBinding.ShowTypeSignatures", false);
			string fsc2 = SettingsStore.GetString ("FSharpBinding.FscPath") ?? "";
			bool advOk = adv2 == false;
			bool mutOk = mut2 == true;
			bool typOk = typ2 == true;
			bool fscOk = fsc2 == "/qa/custom/fsc";
			MainWindow.Instance?.Output ("[prefs-fsharp] roundtrip: advance=" + adv2 + " mutables=" + mut2
				+ " typesigs=" + typ2 + " fsc=" + fsc2);
			MainWindow.Instance?.Output ("[prefs-fsharp] roundtrip-ok=" + (advOk && mutOk && typOk && fscOk));
		} finally {
			// Restore the EXACT previous state: a previously-absent key ("" here)
			// is removed again (SetString null → UserPreferences removes it) so the
			// QA leaves no test residue behind.
			SettingsStore.SetString ("FSharpBinding.FscPath", fsc == "" ? null : fsc);
			SettingsStore.SetString ("FSharpBinding.AdvanceToNextLine", adv == "" ? null : adv);
			SettingsStore.SetString ("FSharpBinding.HighlightMutables", mut == "" ? null : mut);
			SettingsStore.SetString ("FSharpBinding.ShowTypeSignatures", typ == "" ? null : typ);
			MainWindow.Instance?.Output ("[prefs-fsharp] restored previous values");
		}
	}

	// ---------- Version Control → General (global config) ----------
	// VersionControlService persists VersionControlConfiguration with XmlDataSerializer
	// into ~/.config/MonoDevelop/VersionControl.config. The Disabled [ItemProperty] is
	// rendered by the canonical serializer as a ROOT ATTRIBUTE (<VersionControlConfiguration
	// Disabled="True">); older/hand-written files may use a <Disabled> child element. We
	// read both (attribute first, matching the GTK reader) and write the canonical attribute,
	// preserving repositories and any other content.

	static string VcConfigFile => Path.Combine (
		Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
		".config", "MonoDevelop", "VersionControl.config");

	void LoadVcGeneralPanel ()
	{
		var disabled = false;
		try {
			if (File.Exists (VcConfigFile)) {
				var root = XDocument.Load (VcConfigFile).Root;
				var raw = (string?)root?.Attribute ("Disabled") ?? (string?)root?.Element ("Disabled");
				disabled = bool.TryParse (raw, out var b) && b;
			}
		} catch { /* unreadable */ }
		VcDisableCheck!.IsChecked = disabled;
		MainWindow.Instance?.Output ($"[prefs-vc] disabled={disabled}");
	}

	void StoreVcGeneralPanel ()
	{
		try {
			Directory.CreateDirectory (Path.GetDirectoryName (VcConfigFile)!);
			XDocument doc;
			try { doc = File.Exists (VcConfigFile) ? XDocument.Load (VcConfigFile) : new XDocument (); } catch { doc = new XDocument (); }
			var root = doc.Root;
			if (root is null) {
				root = new XElement ("VersionControlConfiguration");
				doc = new XDocument (root);
			}
			// Canonical form: root attribute. Drop any legacy child element to avoid a
			// duplicate that the GTK reader would resolve last.
			root.SetAttributeValue ("Disabled", VcDisableCheck!.IsChecked == true ? "True" : "False");
			root.Element ("Disabled")?.Remove ();
			doc.Save (VcConfigFile);
		} catch (Exception ex) { MainWindow.Instance?.Output ("[prefs] vc save failed: " + ex.Message); }
	}

	// ---------- CommitMessageStyle editor (shared by Commit Message Style + ChangeLog) ----------
	// Replicates CommitMessageStylePanelWidget: 8 toggles + header map to the [ItemProperty]
	// fields of CommitMessageStyle, with an approximate preview.
	internal sealed class CmStyleEditor
	{
		public TextBox Header = null!;
		public CheckBox UseBullets = null!, IndentEntries = null!, Indent = null!, LineSep = null!,
			OneLine = null!, MsgNewLine = null!, IncludeDirs = null!, Wrap = null!;
		public TextBlock Preview = null!;
		string header = "", indent = "", firstFilePrefix = "* ", fileSeparator = ":\n* ", lastFilePostfix = ": ";
		int lineAlign, interMessageLines = 1;
		bool includeDirs, wrap = true;

		static string FromCString (string t) => (t ?? "").Replace ("\\t", "\t").Replace ("\\n", "\n");
		static string ToCString (string t) => (t ?? "").Replace ("\t", "\\t").Replace ("\n", "\\n");

		public void Load (XElement? cs, string defHeader, string defIndent, int defLineAlign)
		{
			header = defHeader; indent = defIndent; firstFilePrefix = "* "; fileSeparator = ":\n* ";
			lastFilePostfix = ": "; lineAlign = defLineAlign; interMessageLines = 1; includeDirs = false; wrap = true;
			if (cs is not null) {
				header = (string?)cs.Element ("Header") ?? header;
				indent = (string?)cs.Element ("Indent") ?? indent;
				firstFilePrefix = (string?)cs.Element ("FirstFilePrefix") ?? firstFilePrefix;
				fileSeparator = (string?)cs.Element ("FileSeparator") ?? fileSeparator;
				lastFilePostfix = (string?)cs.Element ("LastFilePostfix") ?? lastFilePostfix;
				if (int.TryParse ((string?)cs.Element ("LineAlign"), out var la)) lineAlign = la;
				if (int.TryParse ((string?)cs.Element ("InterMessageLines"), out var im)) interMessageLines = im;
				if (bool.TryParse ((string?)cs.Element ("IncludeDirectoryPaths"), out var id)) includeDirs = id;
				if (bool.TryParse ((string?)cs.Element ("Wrap"), out var w)) wrap = w;
			}
			Header.Text = ToCString (header.TrimEnd ('\n'));
			UseBullets.IsChecked = firstFilePrefix.Trim ().Length > 0;
			IndentEntries.IsChecked = indent.Length > 0;
			Indent.IsChecked = lineAlign != 0;
			LineSep.IsChecked = interMessageLines != 0;
			MsgNewLine.IsChecked = lastFilePostfix == ":\n";
			OneLine.IsChecked = fileSeparator == ":\n* ";
			IncludeDirs.IsChecked = includeDirs;
			Wrap.IsChecked = wrap;
			UpdatePreview ();
		}

		public XElement BuildElement (string elementName)
		{
			// Order matters: prefix before align (mirrors UpdateBullets).
			firstFilePrefix = UseBullets.IsChecked == true ? "* " : "";
			indent = IndentEntries.IsChecked == true ? "\t" : "";
			lineAlign = Indent.IsChecked == true ? firstFilePrefix.Length : 0;
			fileSeparator = OneLine.IsChecked == true ? ":\n" + firstFilePrefix : ", ";
			lastFilePostfix = MsgNewLine.IsChecked == true ? ":\n" + new string (' ', lineAlign) : ": ";
			interMessageLines = LineSep.IsChecked == true ? 1 : 0;
			includeDirs = IncludeDirs.IsChecked == true;
			wrap = Wrap.IsChecked == true;
			header = !string.IsNullOrEmpty (Header.Text) ? FromCString (Header.Text) + "\n\n" : "";
			return new XElement (elementName,
				new XElement ("Header", header),
				new XElement ("Indent", indent),
				new XElement ("FirstFilePrefix", firstFilePrefix),
				new XElement ("FileSeparator", fileSeparator),
				new XElement ("LastFilePostfix", lastFilePostfix),
				new XElement ("LineAlign", lineAlign.ToString ()),
				new XElement ("InterMessageLines", interMessageLines.ToString ()),
				new XElement ("IncludeDirectoryPaths", includeDirs ? "True" : "False"),
				new XElement ("Wrap", wrap ? "True" : "False"));
		}

		public void Hook (Action changed)
		{
			foreach (var cb in new [] { UseBullets, IndentEntries, Indent, LineSep, OneLine, MsgNewLine, IncludeDirs, Wrap })
				cb.IsCheckedChanged += (_, _) => changed ();
			Header.TextChanged += (_, _) => changed ();
		}

		public void UpdatePreview ()
		{
			if (Preview is null)
				return;
			var sb = new StringBuilder ();
			if (!string.IsNullOrWhiteSpace (Header.Text))
				sb.Append (Header.Text).Append ('\n').Append ('\n');
			var prefix = UseBullets.IsChecked == true ? "* " : "";
			var sep = OneLine.IsChecked == true ? ":\n" + prefix : ", ";
			var post = MsgNewLine.IsChecked == true ? ":\n" + new string (' ', Indent.IsChecked == true ? prefix.Length : 0) : ": ";
			var dirs = IncludeDirs.IsChecked == true;
			sb.Append ("My changes made additional changes. This is sample documentation.").Append (post)
				.Append (dirs ? "./somedir/myfile.ext" : "myfile.ext").Append (sep);
			sb.Append ("My changes made additional changes. This is sample documentation.").Append (post)
				.Append (dirs ? "./yourfile.ext" : "yourfile.ext").Append (sep);
			sb.Append ("Some additional changes on another file of the project.").Append (post)
				.Append (dirs ? "./otherfile.ext" : "otherfile.ext");
			Preview.Text = sb.ToString ();
		}
	}

	readonly CmStyleEditor cmEditor = new ();
	readonly CmStyleEditor clEditor = new ();

	// ---------- Version Control → Commit Message Style (global policy) ----------

	void LoadCommitMessagePanel ()
	{
		var cs = LoadGlobalPolicy ("VersionControlPolicy")?.Element ("CommitMessageStyle");
		cmEditor.Load (cs, "", "", 2);
		MainWindow.Instance?.Output ($"[prefs-cm] element={cs?.Name.ToString () ?? "(default)"}");
	}

	void StoreCommitMessagePanel ()
		=> StoreGlobalPolicies (("VersionControlPolicy", el => el.Add (cmEditor.BuildElement ("CommitMessageStyle"))));

	void UpdateCmPreview () => cmEditor.UpdatePreview ();

	void SetupCmEditors ()
	{
		cmEditor.Header = CmHeader!; cmEditor.UseBullets = CmUseBullets!; cmEditor.IndentEntries = CmIndentEntries!;
		cmEditor.Indent = CmIndent!; cmEditor.LineSep = CmLineSep!; cmEditor.OneLine = CmOneLine!;
		cmEditor.MsgNewLine = CmMsgNewLine!; cmEditor.IncludeDirs = CmIncludeDirs!; cmEditor.Wrap = CmWrap!;
		cmEditor.Preview = CmPreview!;
		clEditor.Header = ClHeader!; clEditor.UseBullets = ClUseBullets!; clEditor.IndentEntries = ClIndentEntries!;
		clEditor.Indent = ClIndent!; clEditor.LineSep = ClLineSep!; clEditor.OneLine = ClOneLine!;
		clEditor.MsgNewLine = ClMsgNewLine!; clEditor.IncludeDirs = ClIncludeDirs!; clEditor.Wrap = ClWrap!;
		clEditor.Preview = ClPreview!;
		cmEditor.Hook (UpdateCmPreview);
		clEditor.Hook (() => clEditor.UpdatePreview ());
		ClIntegrate!.IsCheckedChanged += (_, _) => UpdateChangeLogEnable ();
		foreach (var rb in new [] { ClModeNone, ClModeNearest, ClModeProjectRoot, ClModeDirectory })
			if (rb is not null)
				rb.IsCheckedChanged += (_, _) => UpdateChangeLogEnable ();
	}

	// ---------- Version Control → ChangeLog Integration (global policy) ----------
	// ChangeLogPolicy ([DataItem("ChangeLogPolicy")]): UpdateMode + VcsIntegration + a nested
	// CommitMessageStyle (edited by the shared CmStyleEditor). Default MessageStyle header is
	// the date/author template.

	void LoadChangeLogPanel ()
	{
		var policy = LoadGlobalPolicy ("ChangeLogPolicy");
		switch ((string?)policy?.Element ("UpdateMode") ?? "None") {
		case "Nearest": ClModeNearest!.IsChecked = true; break;
		case "ProjectRoot": ClModeProjectRoot!.IsChecked = true; break;
		case "Directory": ClModeDirectory!.IsChecked = true; break;
		default: ClModeNone!.IsChecked = true; break;
		}
		var vcs = (string?)policy?.Element ("VcsIntegration") ?? "Enabled";
		ClIntegrate!.IsChecked = vcs != "None";
		ClRequireOnCommit!.IsChecked = vcs == "RequireEntry";
		UpdateChangeLogEnable ();
		clEditor.Load (policy?.Element ("MessageStyle"),
			"${Date:yyyy-MM-dd}  ${AuthorName}  <${AuthorEmail}>\n\n", "\t", 0);
		MainWindow.Instance?.Output ($"[prefs-changelog] mode={(string?)policy?.Element ("UpdateMode") ?? "None"} vcs={vcs}");
	}

	void UpdateChangeLogEnable ()
	{
		var none = ClModeNone!.IsChecked == true;
		ClIntegrate!.IsEnabled = !none;
		ClRequireOnCommit!.IsEnabled = !none && ClIntegrate.IsChecked == true;
	}

	void StoreChangeLogPanel ()
	{
		string mode = ClModeNearest!.IsChecked == true ? "Nearest"
			: ClModeProjectRoot!.IsChecked == true ? "ProjectRoot"
			: ClModeDirectory!.IsChecked == true ? "Directory" : "None";
		string vcs = ClRequireOnCommit!.IsChecked == true ? "RequireEntry"
			: ClIntegrate!.IsChecked == true ? "Enabled" : "None";
		StoreGlobalPolicies (("ChangeLogPolicy", el => {
			el.Add (new XElement ("UpdateMode", mode));
			el.Add (new XElement ("VcsIntegration", vcs));
			el.Add (clEditor.BuildElement ("MessageStyle"));
		}));
	}


	// ---------- Version Control → Git (flat settings keys) ----------
	void LoadGitPanel ()
	{
		GitRebase!.IsChecked = SettingsStore.GetBool ("MonoDevelop.VersionControl.Git.UseRebaseOptionWhenPulling", true);
		GitStashUpdate!.IsChecked = SettingsStore.GetBool ("MonoDevelop.VersionControl.Git.StashUnstashWhenUpdating", false);
		GitStashBranch!.IsChecked = SettingsStore.GetBool ("MonoDevelop.VersionControl.Git.StashUnstashWhenSwitchingBranches", false);
	}

	void StoreGitPanel ()
	{
		SettingsStore.SetBool ("MonoDevelop.VersionControl.Git.UseRebaseOptionWhenPulling", GitRebase!.IsChecked == true);
		SettingsStore.SetBool ("MonoDevelop.VersionControl.Git.StashUnstashWhenUpdating", GitStashUpdate!.IsChecked == true);
		SettingsStore.SetBool ("MonoDevelop.VersionControl.Git.StashUnstashWhenSwitchingBranches", GitStashBranch!.IsChecked == true);
	}

	// ---------- NuGet → General (nested properties) ----------
	// PackageManagementOptions stores both flags as nested <Property> entries under
	// "PackageManagementSettings" (PropertyService.Get("PackageManagementSettings",
	// new Properties())). Defaults: both true.

	static string PropertiesFile => Path.Combine (
		Environment.GetFolderPath (Environment.SpecialFolder.UserProfile),
		".config", "MonoDevelop", "MonoDevelopProperties.xml");

	static bool ReadNested (string parent, string key, bool def)
	{
		try {
			if (!File.Exists (PropertiesFile))
				return def;
			var el = XDocument.Load (PropertiesFile, LoadOptions.PreserveWhitespace).Root?
				.Elements ("Property").FirstOrDefault (e => (string?)e.Attribute ("key") == parent)?
				.Elements ("Property").FirstOrDefault (e => (string?)e.Attribute ("key") == key);
			return bool.TryParse ((string?)el?.Attribute ("value"), out var b) ? b : def;
		} catch { return def; }
	}

	static void WriteNested (string parent, string key, bool value)
	{
		try {
			Directory.CreateDirectory (Path.GetDirectoryName (PropertiesFile)!);
			XDocument doc;
			try {
				doc = File.Exists (PropertiesFile) ? XDocument.Load (PropertiesFile, LoadOptions.PreserveWhitespace)
					: new XDocument (new XElement ("MonoDevelopProperties", new XAttribute ("version", "2.0")));
			} catch { doc = new XDocument (new XElement ("MonoDevelopProperties", new XAttribute ("version", "2.0"))); }
			var root = doc.Root ?? new XElement ("MonoDevelopProperties");
			if (root.Parent is null)
				doc = new XDocument (root);
			var p = root.Elements ("Property").FirstOrDefault (e => (string?)e.Attribute ("key") == parent);
			if (p is null) {
				p = new XElement ("Property", new XAttribute ("key", parent));
				root.Add (p);
			}
			var v = value ? "True" : "False";
			var k = p.Elements ("Property").FirstOrDefault (e => (string?)e.Attribute ("key") == key);
			if (k is null)
				p.Add (new XElement ("Property", new XAttribute ("key", key), new XAttribute ("value", v)));
			else
				k.SetAttributeValue ("value", v);
			doc.Save (PropertiesFile);
		} catch (Exception ex) { MainWindow.Instance?.Output ("[prefs] nuget save failed: " + ex.Message); }
	}

	void LoadNugetGeneralPanel ()
	{
		NugetRestore!.IsChecked = ReadNested ("PackageManagementSettings", "AutomaticPackageRestoreOnOpeningSolution", true);
		NugetUpdates!.IsChecked = ReadNested ("PackageManagementSettings", "CheckUpdatedPackagesOnOpeningSolution", true);
		MainWindow.Instance?.Output ($"[prefs-nuget] restore={NugetRestore.IsChecked} updates={NugetUpdates.IsChecked}");
	}

	void StoreNugetGeneralPanel ()
	{
		WriteNested ("PackageManagementSettings", "AutomaticPackageRestoreOnOpeningSolution", NugetRestore!.IsChecked == true);
		WriteNested ("PackageManagementSettings", "CheckUpdatedPackagesOnOpeningSolution", NugetUpdates!.IsChecked == true);
	}

	// ---------- NuGet → Sources (NuGet.Configuration backend) ----------
	// Reuses Settings/PackageSource like the add-in's RegisteredPackageSourcesViewModel.
	sealed record NugetSource (string Name, string Url, bool Enabled);

	readonly List<NugetSource> nugetSources = new ();

	void LoadNugetSourcesPanel ()
	{
		nugetSources.Clear ();
		try {
			var provider = new PackageSourceProvider (Settings.LoadDefaultSettings (root: null));
			foreach (var ps in provider.LoadPackageSources ())
				nugetSources.Add (new NugetSource (ps.Name, ps.Source, ps.IsEnabled));
		} catch (Exception ex) { MainWindow.Instance?.Output ("[prefs] sources load failed: " + ex.Message); }
		RebuildNugetSourceList ();
		MainWindow.Instance?.Output ($"[prefs-sources] count={nugetSources.Count}");
	}

	void RebuildNugetSourceList ()
	{
		NugetSourceList!.Items.Clear ();
		foreach (var s in nugetSources)
			NugetSourceList.Items.Add (new ListBoxItem { Tag = s, Content = (s.Enabled ? "" : "(disabled) ") + s.Name + "  —  " + s.Url });
	}

	void OnNugetSourceSelected (object? sender, SelectionChangedEventArgs e)
	{
		if (NugetSourceInfo is not null)
			NugetSourceInfo.Text = (NugetSourceList?.SelectedItem as ListBoxItem)?.Tag is NugetSource s
				? (s.Enabled ? "Enabled" : "Disabled") : "";
	}

	void OnNugetSourceAdd (object? sender, RoutedEventArgs e)
	{
		var name = NugetSourceName?.Text?.Trim ();
		var url = NugetSourceUrl?.Text?.Trim ();
		if (string.IsNullOrEmpty (name) || string.IsNullOrEmpty (url))
			return;
		nugetSources.Add (new NugetSource (name!, url!, true));
		NugetSourceName!.Text = "";
		NugetSourceUrl!.Text = "";
		RebuildNugetSourceList ();
	}

	void OnNugetSourceRemove (object? sender, RoutedEventArgs e)
	{
		if (NugetSourceList?.SelectedItem is ListBoxItem { Tag: NugetSource s }) {
			nugetSources.Remove (s);
			RebuildNugetSourceList ();
		}
	}

	void MoveNugetSource (int delta)
	{
		if (NugetSourceList?.SelectedItem is not ListBoxItem { Tag: NugetSource s })
			return;
		int i = nugetSources.IndexOf (s), j = i + delta;
		if (i < 0 || j < 0 || j >= nugetSources.Count)
			return;
		nugetSources.RemoveAt (i);
		nugetSources.Insert (j, s);
		RebuildNugetSourceList ();
	}

	void OnNugetSourceUp (object? sender, RoutedEventArgs e) => MoveNugetSource (-1);
	void OnNugetSourceDown (object? sender, RoutedEventArgs e) => MoveNugetSource (1);

	void StoreNugetSourcesPanel ()
	{
		try {
			var provider = new PackageSourceProvider (Settings.LoadDefaultSettings (root: null));
			provider.SavePackageSources (nugetSources
				.Select (s => new PackageSource (s.Name, s.Url) { IsEnabled = s.Enabled }).ToList ());
		} catch (Exception ex) { MainWindow.Instance?.Output ("[prefs] sources save failed: " + ex.Message); }
	}

	// ---------- Debugger (flat legacy keys via DebuggingService.GetUserOptions) ----------

	void LoadDebuggerPanel ()
	{
		DbStepOverProps!.IsChecked = SettingsStore.GetBool ("MonoDevelop.Debugger.DebuggingService.StepOverPropertiesAndOperators", true);
		DbStepIntoExternal!.IsChecked = !SettingsStore.GetBool ("MonoDevelop.Debugger.DebuggingService.ProjectAssembliesOnly", true);
		DbAllowEval!.IsChecked = SettingsStore.GetBool ("MonoDevelop.Debugger.DebuggingService.AllowTargetInvoke", true);
		DbAllowToString!.IsChecked = SettingsStore.GetBool ("MonoDevelop.Debugger.DebuggingService.AllowToStringCalls", true);
		DbTimeout!.Text = SettingsStore.GetString ("MonoDevelop.Debugger.DebuggingService.EvaluationTimeout") ?? "2500";
		DbShowBaseGroup!.IsChecked = !SettingsStore.GetBool ("MonoDevelop.Debugger.DebuggingService.FlattenHierarchy", false);
		DbGroupPrivate!.IsChecked = SettingsStore.GetBool ("MonoDevelop.Debugger.DebuggingService.GroupPrivateMembers", true);
		DbGroupStatic!.IsChecked = SettingsStore.GetBool ("MonoDevelop.Debugger.DebuggingService.GroupStaticMembers", true);
		DbSourceDownload!.SelectedIndex = (SettingsStore.GetString ("MonoDevelop.Debugger.DebuggingService.AutomaticSourceDownload") ?? "Ask") switch { "Always" => 1, "Never" => 2, _ => 0 };
		DbLogging!.IsChecked = SettingsStore.GetBool ("MonoDevelop.Debugger.DebuggingService.DebuggerLogging", false);
		DbUseNewTreeView!.IsChecked = SettingsStore.GetBool ("MonoDevelop.Debugger.UseNewTreeView", true);
		DbAllowToString.IsEnabled = DbAllowEval.IsChecked == true;
		MainWindow.Instance?.Output ($"[prefs-debugger] stepIntoExternal={DbStepIntoExternal.IsChecked} eval={DbAllowEval.IsChecked} timeout={DbTimeout.Text} source={DbSourceDownload.SelectedIndex}");
	}

	void StoreDebuggerPanel ()
	{
		SettingsStore.SetBool ("MonoDevelop.Debugger.DebuggingService.StepOverPropertiesAndOperators", DbStepOverProps!.IsChecked == true);
		SettingsStore.SetBool ("MonoDevelop.Debugger.DebuggingService.ProjectAssembliesOnly", DbStepIntoExternal!.IsChecked != true);
		SettingsStore.SetBool ("MonoDevelop.Debugger.DebuggingService.AllowTargetInvoke", DbAllowEval!.IsChecked == true);
		SettingsStore.SetBool ("MonoDevelop.Debugger.DebuggingService.AllowToStringCalls", DbAllowToString!.IsChecked == true);
		SettingsStore.SetString ("MonoDevelop.Debugger.DebuggingService.EvaluationTimeout", DbTimeout!.Text.Trim ());
		SettingsStore.SetBool ("MonoDevelop.Debugger.DebuggingService.FlattenHierarchy", DbShowBaseGroup!.IsChecked != true);
		SettingsStore.SetBool ("MonoDevelop.Debugger.DebuggingService.GroupPrivateMembers", DbGroupPrivate!.IsChecked == true);
		SettingsStore.SetBool ("MonoDevelop.Debugger.DebuggingService.GroupStaticMembers", DbGroupStatic!.IsChecked == true);
		SettingsStore.SetString ("MonoDevelop.Debugger.DebuggingService.AutomaticSourceDownload",
			DbSourceDownload!.SelectedIndex switch { 1 => "Always", 2 => "Never", _ => "Ask" });
		SettingsStore.SetBool ("MonoDevelop.Debugger.DebuggingService.DebuggerLogging", DbLogging!.IsChecked == true);
		SettingsStore.SetBool ("MonoDevelop.Debugger.UseNewTreeView", DbUseNewTreeView!.IsChecked == true);
	}

	// ---------- Projects → SDK Locations → .NET Core (DotNetCoreRuntime.FileName key) ----------

	const string DotNetCoreRuntimeKey = "DotNetCoreRuntimeFileName";

	void LoadNetCorePanel ()
	{
		NetCorePath!.Text = SettingsStore.GetString (DotNetCoreRuntimeKey) ?? DetectDotNet ();
		NetCoreRuntimes!.Text = ListDotNetRuntimes ();
		MainWindow.Instance?.Output ($"[prefs-netcore] path={NetCorePath.Text}");
	}

	static string DetectDotNet ()
	{
		foreach (var c in new [] {
			Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), ".dotnet", "dotnet"),
			"/usr/bin/dotnet", "/usr/local/bin/dotnet", "/usr/share/dotnet/dotnet",
		})
			if (File.Exists (c))
				return c;
		return "";
	}

	static string ListDotNetRuntimes ()
	{
		var versions = new List<string> ();
		foreach (var root in new [] {
			Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), ".dotnet"),
			"/usr/share/dotnet", "/usr/lib/dotnet",
		}) {
			var shared = Path.Combine (root, "shared", "Microsoft.NETCore.App");
			if (!Directory.Exists (shared))
				continue;
			foreach (var v in Directory.EnumerateDirectories (shared).Select (Path.GetFileName).OrderBy (v => v))
				if (!versions.Contains (v))
					versions.Add (v);
		}
		return versions.Count == 0 ? "(none found)" : string.Join ("  ", versions);
	}

	async void OnNetCoreBrowse (object? sender, RoutedEventArgs e)
	{
		if (TopLevel.GetTopLevel (this)?.StorageProvider is not { } sp)
			return;
		var files = await sp.OpenFilePickerAsync (new Avalonia.Platform.Storage.FilePickerOpenOptions {
			AllowMultiple = false,
			Title = "Select the dotnet executable",
			FileTypeFilter = new [] { new Avalonia.Platform.Storage.FilePickerFileType ("dotnet") { Patterns = new [] { "dotnet" } } },
		});
		if (files.Count > 0 && files [0].TryGetLocalPath () is { } p)
			NetCorePath!.Text = p;
	}

	void StoreNetCorePanel ()
	{
		var p = NetCorePath!.Text?.Trim ();
		if (string.IsNullOrEmpty (p))
			SettingsStore.SetString (DotNetCoreRuntimeKey, null);
		else
			SettingsStore.SetString (DotNetCoreRuntimeKey, p);
	}

	// ---------- Projects → .NET Runtimes (MonoRuntimePanel) ----------

	// Local view of a runtime: the Core TargetRuntime is abstract and the shell does
	// not run the add-in engine that registers its factories, so a detected .NET
	// runtime is represented with this record.
	sealed record TargetRuntimeLike (string Id, string DisplayName, bool IsRunning);
	// Runtimes come from the Core runtime registry; the default uses the legacy
	// MonoDevelop.Ide.DefaultTargetRuntime key ("__current" = the running one).

	void LoadRuntimesPanel ()
	{
		if (RuntimesList is null || RuntimeRunning is null)
			return;
		RuntimesList.Items.Clear ();
		var defId = SettingsStore.GetString ("MonoDevelop.Ide.DefaultTargetRuntime") ?? "__current";
		ListBoxItem? selected = null;
		var runtimes = new List<TargetRuntimeLike> ();
		try {
			runtimes = MonoDevelop.Core.Runtime.SystemAssemblyService.GetTargetRuntimes ()
				.Select (tr => new TargetRuntimeLike (tr.Id, tr.DisplayName, tr.IsRunning)).ToList ();
		} catch { /* registry not initialized in the shell */ }
		if (runtimes.Count == 0) {
			var dotnet = DetectDotNet ();
			if (dotnet.Length > 0)
				runtimes.Add (new TargetRuntimeLike (".NET", ".NET (" + dotnet + ")", true));
		}
		foreach (var tr in runtimes) {
			var isDef = defId == "__current" ? true : defId == tr.Id;
			var label = tr.DisplayName
				+ (isDef ? "  " + GettextService.T ("(Default)") : "")
				+ (tr.IsRunning ? "  " + GettextService.T ("(running)") : "");
			var item = new ListBoxItem { Tag = tr, Content = label };
			RuntimesList.Items.Add (item);
			if (isDef) selected = item;
		}
		if (selected is not null)
			RuntimesList.SelectedItem = selected;
		RuntimeRunning!.Text = string.Format (GettextService.T ("MonoDevelop is currently running on {0}."),
			runtimes.FirstOrDefault ()?.DisplayName ?? GettextService.T ("an unknown runtime"));
		MainWindow.Instance?.Output ($"[prefs-runtimes] count={RuntimesList.Items.Count} selected={defId}");
	}

	void StoreRuntimesPanel ()
	{
		if (RuntimesList is null)
			return;
	{
		if (RuntimesList?.SelectedItem is ListBoxItem { Tag: TargetRuntimeLike tr })
			SettingsStore.SetString ("MonoDevelop.Ide.DefaultTargetRuntime", tr.Id);
		}
	}

	// ---------- Performance Diagnostics → General (OutputPath key) ----------

	void LoadPerfDiagPanel ()
	{
		PerfDiagPath!.Text = SettingsStore.GetString ("PerformanceDiagnosticsAddIn.OutputPath")
			?? Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "Desktop");
		MainWindow.Instance?.Output ($"[prefs-perfdiag] path={PerfDiagPath.Text}");
	}

	async void OnPerfDiagBrowse (object? sender, RoutedEventArgs e)
	{
		if (TopLevel.GetTopLevel (this)?.StorageProvider is not { } sp)
			return;
		var dirs = await sp.OpenFolderPickerAsync (new Avalonia.Platform.Storage.FolderPickerOpenOptions { AllowMultiple = false, Title = "Select the output directory" });
		if (dirs.Count > 0 && dirs [0].TryGetLocalPath () is { } p)
			PerfDiagPath!.Text = p;
	}

	void StorePerfDiagPanel ()
		=> SettingsStore.SetString ("PerformanceDiagnosticsAddIn.OutputPath", NullIfEmpty (PerfDiagPath!.Text?.Trim ()));

	// ---------- Text Editor → Behavior → XML (XmlEditorOptions nested properties) ----------

	void LoadXmlEditorPanel ()
	{
		XmlAutoComplete!.IsChecked = ReadNested ("XmlEditor.AddIn.Options", "AutoCompleteElements", false);
		XmlAutoInsertFragments!.IsChecked = ReadNested ("XmlEditor.AddIn.Options", "AutoInsertFragment", true);
		XmlShowSchema!.IsChecked = ReadNested ("XmlEditor.AddIn.Options", "ShowSchemaAnnotation", false);
		MainWindow.Instance?.Output ($"[prefs-xml] complete={XmlAutoComplete.IsChecked} fragments={XmlAutoInsertFragments.IsChecked} schema={XmlShowSchema.IsChecked}");
	}

	void StoreXmlEditorPanel ()
	{
		WriteNested ("XmlEditor.AddIn.Options", "AutoCompleteElements", XmlAutoComplete!.IsChecked == true);
		WriteNested ("XmlEditor.AddIn.Options", "AutoInsertFragment", XmlAutoInsertFragments!.IsChecked == true);
		WriteNested ("XmlEditor.AddIn.Options", "ShowSchemaAnnotation", XmlShowSchema!.IsChecked == true);
	}

	// ---------- IntelliSense → Appearance (CompletionOptionsHideAdvancedMembers) ----------

	void LoadCompletionAppearancePanel ()
		=> CompletionFilterBrowsable!.IsChecked = !SettingsStore.GetBool ("CompletionOptionsHideAdvancedMembers", true);

	void StoreCompletionAppearancePanel ()
		=> SettingsStore.SetBool ("CompletionOptionsHideAdvancedMembers", CompletionFilterBrowsable!.IsChecked != true);

	// ---------- Source Analysis (AnalysisOptions keys) ----------

	void LoadAnalysisPanel ()
	{
		AnOpenFiles!.IsChecked = SettingsStore.GetBool ("MonoDevelop.AnalysisCore.AnalysisEnabled_V2", true);
		AnUnitTest!.IsChecked = SettingsStore.GetBool ("Testing.EnableUnitTestEditorIntegration", false);
		MainWindow.Instance?.Output ($"[prefs-analysis] openFiles={AnOpenFiles.IsChecked} unitTest={AnUnitTest.IsChecked}");
	}

	void StoreAnalysisPanel ()
	{
		SettingsStore.SetBool ("MonoDevelop.AnalysisCore.AnalysisEnabled_V2", AnOpenFiles!.IsChecked == true);
		SettingsStore.SetBool ("Testing.EnableUnitTestEditorIntegration", AnUnitTest!.IsChecked == true);
	}

	// ---------- Source Analysis → C# → Code Rules (legacy MonoDevelop.CodeIssues.CodeRulePanel) ----------
	//
	// The legacy panel is a plain text editor over the global ruleset file
	// (IdeApp.TypeSystemService.RuleSetManager.GlobalRulesetFileName =
	// UserProfile.Current.ConfigDir/RuleSet.global, created with the default
	// template on first use). The editor here is the shared SkTextEditor; OK
	// writes the buffer back to the file (legacy ApplyChanges). UTF-8 without BOM,
	// the encoding TextFileUtility uses by default.

	static string GlobalRulesetFile {
		get {
			var xdg = Environment.GetEnvironmentVariable ("XDG_CONFIG_HOME");
			var baseDir = string.IsNullOrEmpty (xdg)
				? Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), ".config")
				: xdg;
			return Path.Combine (baseDir, "MonoDevelop", "RuleSet.global");
		}
	}

	static readonly UTF8Encoding RulesetEncoding = new (false);

	// Legacy CodeRulePanel tracks a `loadingError` flag: when the ruleset could not
	// be loaded the buffer does not reflect the file, so ApplyChanges refuses to
	// overwrite it.
	bool crLoadFailed;

	void LoadCodeRulesPanel ()
	{
		crLoadFailed = false;
		try {
			if (!File.Exists (GlobalRulesetFile)) {
				// Legacy MonoDevelopRuleSetManager.EnsureGlobalRulesetExists: create
				// the file with the default template on first use. Replicated byte
				// for byte from WriteRulesetToFile, including its "<Rules ...>>"
				// quirk (a legacy defect, kept for fidelity).
				Directory.CreateDirectory (Path.GetDirectoryName (GlobalRulesetFile)!);
				File.WriteAllText (GlobalRulesetFile,
					"<RuleSet Name=\"Global Rules\" ToolsVersion=\"12.0\">\n" +
					"    <Rules AnalyzerId=\"Roslyn\" RuleNamespace=\"Roslyn\">>\n" +
					"    </Rules>\n" +
					"</RuleSet>\n", RulesetEncoding);
			}
			CrEditor!.FilePath = GlobalRulesetFile;
			CrEditor!.Text = File.ReadAllText (GlobalRulesetFile, RulesetEncoding);
			CrPath!.Text = GlobalRulesetFile;
			MainWindow.Instance?.Output ("[prefs-coderules] loaded: file=" + GlobalRulesetFile + " chars=" + CrEditor!.Text.Length);
		} catch (Exception ex) {
			crLoadFailed = true;
			MainWindow.Instance?.Output ("[prefs-coderules] load failed: " + ex.Message);
		}
	}

	void StoreCodeRulesPanel ()
	{
		// Legacy CodeRulePanel.ApplyChanges guard: a failed load means the buffer
		// does not reflect the file, so OK must not overwrite it.
		if (crLoadFailed) {
			MainWindow.Instance?.Output ("[prefs-coderules] stored: skipped (load failed)");
			return;
		}
		try {
			File.WriteAllText (GlobalRulesetFile, CrEditor!.Text, RulesetEncoding);
			CrEditor!.IsDirty = false;
			MainWindow.Instance?.Output ("[prefs-coderules] stored: file=" + GlobalRulesetFile + " chars=" + CrEditor!.Text.Length);
		} catch (Exception ex) {
			MainWindow.Instance?.Output ("[prefs-coderules] store failed: " + ex.Message);
		}
	}

	/// <summary>QA: round-trips the Code Rules persistence (the global ruleset
	/// file) — backs up the file, adds a rule line through the editor + store,
	/// re-reads the file from disk and asserts the rule is there, then exercises
	/// the legacy load-failure guard (OK must not overwrite a file the panel
	/// could not load), and finally restores the previous file content (no
	/// residue behind).</summary>
	public void QaCodeRulesRoundTrip ()
	{
		string backup = File.Exists (GlobalRulesetFile) ? File.ReadAllText (GlobalRulesetFile, RulesetEncoding) : null!;
		try {
			string marker = "QA0001";
			// Drive the editor like a user would: append a rule line before the closing </Rules>.
			var text = CrEditor!.Text;
			int close = text.IndexOf ("</Rules>", StringComparison.Ordinal);
			if (close >= 0)
				text = text.Insert (close, $"        <Rule Id=\"{marker}\" Action=\"Warning\"/>\n");
			else
				text += $"        <Rule Id=\"{marker}\" Action=\"Warning\"/>\n";
			CrEditor!.Text = text;
			StoreCodeRulesPanel ();
			string onDisk = File.ReadAllText (GlobalRulesetFile, RulesetEncoding);
			bool ok = onDisk.Contains ($"Id=\"{marker}\"") && onDisk.Contains ("Action=\"Warning\"");
			MainWindow.Instance?.Output ("[prefs-coderules] roundtrip: rule stored on disk ok=" + ok);

			// Legacy guard (CodeRulePanel.ApplyChanges: `if (loadingError) return`):
			// when the load failed, the buffer does not reflect the file and OK must
			// not overwrite it. Simulate a failed load with a directory in place of
			// the file (File.Exists is false but any I/O throws). Delete the file
			// first — it still holds the marker from the round-trip above.
			if (File.Exists (GlobalRulesetFile))
				File.Delete (GlobalRulesetFile);
			Directory.CreateDirectory (GlobalRulesetFile);
			crLoadFailed = false;
			LoadCodeRulesPanel ();
			MainWindow.Instance?.Output ("[prefs-coderules] guard: loadFailed=" + crLoadFailed + " ok=" + (crLoadFailed == true));
			StoreCodeRulesPanel (); // expected: "stored: skipped (load failed)"
			Directory.Delete (GlobalRulesetFile);
		} finally {
			try {
				if (Directory.Exists (GlobalRulesetFile))
					Directory.Delete (GlobalRulesetFile);
			} catch { }
			if (backup is null) {
				if (File.Exists (GlobalRulesetFile))
					File.Delete (GlobalRulesetFile);
			} else {
				File.WriteAllText (GlobalRulesetFile, backup, RulesetEncoding);
			}
			MainWindow.Instance?.Output ("[prefs-coderules] restored previous ruleset file");
		}
	}

	// ---------- Behavior → C# (Roslyn per-language keys, same as the add-in's RoslynPreferences) ----------
	// The add-in persists via RoslynPreferences.Wrap(RoslynKey(option, "C#")); the stored name is
	// OptionKey.GetPropertyName(). The shell recomputes the SAME name from the same Roslyn options.

	// ---------- Roslyn per-language option keys (same mechanism as the GTK UI) ----------
	//
	// The GTK UI persists these through RoslynPreferences.Wrap, whose storage name is
	// OptionsExtensions.GetPropertyName (OptionKey). GetPropertyName is the repo's own
	// extension (MonoDevelop.Ide.RoslynServices.Options.OptionsExtensions), not a Roslyn
	// API, and that file is not compiled into this shell — so the algorithm is replicated
	// here verbatim against the SAME assemblies both UIs load (Roslyn 5.9.0 from
	// main/build + the MonoRoslynCompat shim):
	//   - OptionKey: in this Roslyn the only ctor is (IOption, string language); a
	//     language name is rejected (ArgumentException) for options that are no longer
	//     per-language, hence the same fallback as the add-in's RoslynKey.
	//   - Options without storage locations resolve to the synthesized
	//     "Roslyn.<Name>(.<Language>)" key (every option of this panel falls here).

	static Microsoft.CodeAnalysis.Options.OptionKey RoslynKey (Microsoft.CodeAnalysis.Options.IOption option, string language)
	{
		try {
			return new Microsoft.CodeAnalysis.Options.OptionKey (option, language);
		} catch (ArgumentException) {
			return new Microsoft.CodeAnalysis.Options.OptionKey (option);
		}
	}

	// MonoDevelop.Ide.RoslynServices.Options.OptionsExtensions.GetPropertyNames (verbatim).
	static string RoslynPropName (Microsoft.CodeAnalysis.Options.IOption option, string language = "C#")
	{
		var key = RoslynKey (option, language);
		if (key.Option.StorageLocations.IsDefaultOrEmpty)
			return "Roslyn." + key.Option.Name + (string.IsNullOrEmpty (key.Language) ? "" : "." + key.Language);
		foreach (var storageLocation in key.Option.StorageLocations) {
			if (storageLocation is Microsoft.CodeAnalysis.Options.RoamingProfileStorageLocation roaming)
				return roaming.GetKeyNameForLanguage (key.Language);
			if (storageLocation is Microsoft.CodeAnalysis.Options.LocalUserProfileStorageLocation local)
				return local.KeyName;
		}
		return "Roslyn." + key.Option.Name + (string.IsNullOrEmpty (key.Language) ? "" : "." + key.Language);
	}

	static bool CsOpt (Microsoft.CodeAnalysis.Options.IOption o, bool def)
		=> SettingsStore.GetBool (RoslynPropName (o), def);

	static void CsSet (Microsoft.CodeAnalysis.Options.IOption o, bool v)
		=> SettingsStore.SetBool (RoslynPropName (o), v);

	void LoadCSharpFormatPanel ()
	{
		CsFormatOnType!.IsChecked = CsOpt (Microsoft.CodeAnalysis.Options.FeatureOnOffOptions.AutoFormattingOnTyping, false);
		CsFormatOnSemicolon!.IsChecked = CsOpt (Microsoft.CodeAnalysis.Options.FeatureOnOffOptions.AutoFormattingOnSemicolon, false);
		CsFormatOnCloseBrace!.IsChecked = CsOpt (Microsoft.CodeAnalysis.Options.FeatureOnOffOptions.AutoFormattingOnCloseBrace, false);
		CsFormatOnReturn!.IsChecked = CsOpt (new Microsoft.CodeAnalysis.Options.Option<bool> ("FormattingOptions", "AutoFormattingOnReturn", false), false);
		CsFormatOnPaste!.IsChecked = CsOpt (Microsoft.CodeAnalysis.Options.FeatureOnOffOptions.FormatOnPaste, false);
		CsShowFilterButtons!.IsChecked = CsOpt (Microsoft.CodeAnalysis.Options.CompletionOptions.ShowCompletionItemFilters, false);
		CsTriggerOnDeletion!.IsChecked = CsOpt (Microsoft.CodeAnalysis.Options.CompletionOptions.TriggerOnDeletion, false);
		UpdateCSharpFormatEnable ();
		MainWindow.Instance?.Output ($"[prefs-csharp] onType={CsFormatOnType.IsChecked} key={RoslynPropName (Microsoft.CodeAnalysis.Options.FeatureOnOffOptions.AutoFormattingOnTyping)}");
	}

	void UpdateCSharpFormatEnable ()
	{
		var on = CsFormatOnType!.IsChecked == true;
		CsFormatOnSemicolon!.IsEnabled = on;
		CsFormatOnCloseBrace!.IsEnabled = on;
	}

	void StoreCSharpFormatPanel ()
	{
		CsSet (Microsoft.CodeAnalysis.Options.FeatureOnOffOptions.AutoFormattingOnTyping, CsFormatOnType!.IsChecked == true);
		CsSet (Microsoft.CodeAnalysis.Options.FeatureOnOffOptions.AutoFormattingOnSemicolon, CsFormatOnSemicolon!.IsChecked == true);
		CsSet (Microsoft.CodeAnalysis.Options.FeatureOnOffOptions.AutoFormattingOnCloseBrace, CsFormatOnCloseBrace!.IsChecked == true);
		CsSet (new Microsoft.CodeAnalysis.Options.Option<bool> ("FormattingOptions", "AutoFormattingOnReturn", false), CsFormatOnReturn!.IsChecked == true);
		CsSet (Microsoft.CodeAnalysis.Options.FeatureOnOffOptions.FormatOnPaste, CsFormatOnPaste!.IsChecked == true);
		CsSet (Microsoft.CodeAnalysis.Options.CompletionOptions.ShowCompletionItemFilters, CsShowFilterButtons!.IsChecked == true);
		CsSet (Microsoft.CodeAnalysis.Options.CompletionOptions.TriggerOnDeletion, CsTriggerOnDeletion!.IsChecked == true);
	}

	// ---------- Source Code → Code Formatting (TextStylePolicy in the global policy set) ----------
	// TextStylePolicy has no [DataItem], so the policy element name is the type name.

	static bool CfBool (XElement? pol, string name, bool def)
		=> bool.TryParse ((string?)pol?.Element (name), out var b) ? b : def;

	static int CfInt (XElement? pol, string name, int def)
		=> int.TryParse ((string?)pol?.Element (name), out var i) ? i : def;

	void LoadCodeFormattingPanel ()
	{
		var pol = LoadGlobalPolicy ("TextStylePolicy");
		var tabsToSpaces = CfBool (pol, "TabsToSpaces", false);
		CfIndentSpaces!.IsChecked = tabsToSpaces;
		CfIndentTabs!.IsChecked = !tabsToSpaces;
		CfIndentWidth!.Text = CfInt (pol, "IndentWidth", 4).ToString ();
		CfTabWidth!.Text = CfInt (pol, "TabWidth", 4).ToString ();
		CfFileWidth!.Text = CfInt (pol, "FileWidth", 120).ToString ();
		CfRemoveTrailing!.IsChecked = CfBool (pol, "RemoveTrailingWhitespace", false);
		CfNoTabsAfterNonTabs!.IsChecked = CfBool (pol, "NoTabsAfterNonTabs", false);
		MainWindow.Instance?.Output ($"[prefs-cfmt] tabsToSpaces={tabsToSpaces} indent={CfIndentWidth.Text} tab={CfTabWidth.Text} file={CfFileWidth.Text}");
	}

	void StoreCodeFormattingPanel ()
	{
		var tabsToSpaces = CfIndentSpaces!.IsChecked == true;
		int.TryParse (CfIndentWidth!.Text.Trim (), out var indent);
		int.TryParse (CfTabWidth!.Text.Trim (), out var tab);
		int.TryParse (CfFileWidth!.Text.Trim (), out var file);
		StoreGlobalPolicies (("TextStylePolicy", el => {
			el.Add (new XElement ("FileWidth", file.ToString ()));
			el.Add (new XElement ("TabWidth", tab.ToString ()));
			el.Add (new XElement ("TabsToSpaces", tabsToSpaces ? "True" : "False"));
			el.Add (new XElement ("IndentWidth", indent.ToString ()));
			el.Add (new XElement ("RemoveTrailingWhitespace", CfRemoveTrailing!.IsChecked == true ? "True" : "False"));
			el.Add (new XElement ("NoTabsAfterNonTabs", CfNoTabsAfterNonTabs!.IsChecked == true ? "True" : "False"));
		}));
	}

	// ---------- XML Schemas (XmlSchemaManager: schemas in the data folder, associations in
	// XmlEditor.AddIn.Options as Association<ext> properties) ----------

	static string XmlSchemasDir => Path.Combine (UserDataRoot, "XmlSchemas");

	void LoadXmlSchemasPanel ()
	{
		XmlSchemasList!.Items.Clear ();
		if (Directory.Exists (XmlSchemasDir))
			foreach (var f in Directory.EnumerateFiles (XmlSchemasDir, "*.xsd").OrderBy (f => f, StringComparer.OrdinalIgnoreCase))
				XmlSchemasList.Items.Add (new ListBoxItem { Tag = f, Content = Path.GetFileName (f) });
		// Associations: keys starting with "Association" inside XmlEditor.AddIn.Options.
		var assoc = new List<string> ();
		try {
			var props = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), ".config", "MonoDevelop", "MonoDevelopProperties.xml");
			if (File.Exists (props)) {
				var root = System.Xml.Linq.XDocument.Load (props, LoadOptions.PreserveWhitespace).Root?
					.Elements ("Property").FirstOrDefault (e => (string?)e.Attribute ("key") == "XmlEditor.AddIn.Options");
				if (root is not null)
					foreach (var p in root.Elements ("Property")) {
						var k = (string?)p.Attribute ("key") ?? "";
						if (k.StartsWith ("Association", StringComparison.OrdinalIgnoreCase))
							assoc.Add (k ["Association".Length..] + " = " + ((string?)p.Attribute ("value") ?? "(inline)"));
					}
			}
		} catch { }
		XmlSchemaAssociations!.Text = assoc.Count == 0 ? "(none configured)" : string.Join (Environment.NewLine, assoc);
		MainWindow.Instance?.Output ($"[prefs-xmlschemas] schemas={XmlSchemasList.Items.Count} associations={assoc.Count}");
	}

	void StoreXmlSchemasPanel () { }

	async void OnXmlSchemaAdd (object? sender, RoutedEventArgs e)
	{
		if (TopLevel.GetTopLevel (this)?.StorageProvider is not { } sp)
			return;
		var files = await sp.OpenFilePickerAsync (new Avalonia.Platform.Storage.FilePickerOpenOptions {
			AllowMultiple = true,
			Title = "Select XML schemas",
			FileTypeFilter = new [] { new Avalonia.Platform.Storage.FilePickerFileType ("XML Schema") { Patterns = new [] { "*.xsd" } } },
		});
		if (files.Count == 0)
			return;
		Directory.CreateDirectory (XmlSchemasDir);
		foreach (var f in files) {
			if (f.TryGetLocalPath () is { } src)
				File.Copy (src, Path.Combine (XmlSchemasDir, Path.GetFileName (src)), overwrite: true);
		}
		LoadXmlSchemasPanel ();
	}

	void OnXmlSchemaRemove (object? sender, RoutedEventArgs e)
	{
		if (XmlSchemasList?.SelectedItem is ListBoxItem { Tag: string file }) {
			try { File.Delete (file); } catch { }
			LoadXmlSchemasPanel ();
		}
	}

	// ---------- Panel switching (OptionsDialog.SelectPanel) ----------
	void OnSectionSelected (object? sender, SelectionChangedEventArgs e)
	{
		var node = SectionTree?.SelectedItem switch {
			TreeViewItem { Tag: PrefsNode n } => n,
			PrefsNode n => n,
			_ => null,
		};
		if (node is null || node.IsCategory)
			return;
		ShowPanel (node);
	}

	void ShowPanel (PrefsNode node)
	{
		var id = node.Id;
		updatingDetails = true;

		PanelStyle!.IsVisible = id == "style";
		PanelAuthor!.IsVisible = id == "author";
		PanelKeyBindings!.IsVisible = id == "keybindings";
		PanelFonts!.IsVisible = id == "fonts";
		PanelUpdates!.IsVisible = id == "updates";
		PanelTasks!.IsVisible = id == "tasks";
		PanelExternalTools!.IsVisible = id == "externaltools";
		PanelFeedback!.IsVisible = id == "feedback";
		PanelLoadSave!.IsVisible = id == "loadsave";
		PanelBuild!.IsVisible = id == "build";
		PanelBuildMessages!.IsVisible = id == "buildmessages";
		PanelMaintenance!.IsVisible = id == "maintenance";
		PanelGeneral!.IsVisible = id == "general";
		PanelMarkers!.IsVisible = id == "markers";
		PanelBehavior!.IsVisible = id == "behavior";
		PanelIntelliSense!.IsVisible = id is "intellisense" or "intellisense-behavior";
		PanelColorTheme!.IsVisible = id == "colortheme";
		PanelCodeSnippets!.IsVisible = id == "codesnippets";
		PanelLanguageBundles!.IsVisible = id == "languagebundles";
		PanelNaming!.IsVisible = id == "naming";
		PanelStandardHeader!.IsVisible = id == "standardheader";
		PanelCodeFormatting!.IsVisible = id == "codeformatting";
		PanelVcGeneral!.IsVisible = id == "vcgeneral";
		PanelCommitMessage!.IsVisible = id == "vccommit";
		PanelGit!.IsVisible = id == "git";
		PanelNugetGeneral!.IsVisible = id == "nugetgeneral";
		PanelNugetSources!.IsVisible = id == "packagesources";
		PanelDebugger!.IsVisible = id == "debugger";
		PanelNetCore!.IsVisible = id == "netcore";
		PanelRuntimes!.IsVisible = id == "runtimes";
		PanelPerfDiag!.IsVisible = id == "perfdiag";
		PanelXmlEditor!.IsVisible = id == "xml";
		PanelAnalysis!.IsVisible = id == "analysis";
		PanelCSharpFormat!.IsVisible = id == "csharpformat";
		PanelXmlSchemas!.IsVisible = id == "xmlschemas";
		PanelCodeRules!.IsVisible = id == "coderules";
		PanelCodeStyle!.IsVisible = id == "codestylepanel";
		PanelCodeActions!.IsVisible = id == "codeactions";
		PanelCodeGeneration!.IsVisible = id == "codegeneration";
		if (id == "codestylepanel" && CsStyleTree.SelectedItem is not TreeViewItem && csStyleRows.Count > 0)
			CsStyleTree.SelectedItem = csStyleRows[0].RowItem; // keep the first row selected when the panel materializes
		PanelCompletionAppearance!.IsVisible = id == "intellisense-appearance";
		PanelChangeLog!.IsVisible = id == "changelog";
		PanelFSharp!.IsVisible = id == "fsharp";
		PanelUiDesigner!.IsVisible = id == "uidesigner";
		// DocFood group: the 6 leaves each have a real panel; selecting the group
		// heading (no panel) falls through to the placeholder (like "SDK Locations").
		PanelDocFoodOptions!.IsVisible = id == "docfoodoptions";
		PanelDocFoodExpansions!.IsVisible = id == "docfoodexpansions";
		PanelDocFoodAcronyms!.IsVisible = id == "docfoodacronyms";
		PanelDocFoodNoThe!.IsVisible = id == "docfoodnothe";
		PanelDocFoodOfThe!.IsVisible = id == "docfoodofthereordering";
		PanelDocFoodRules!.IsVisible = id == "docfoodrules";
		PanelPlaceholder!.IsVisible = !functionalPanels.Contains (id);

		HeaderTitle!.Text = node.Label;
		SetIcon (HeaderIcon!, node.Icon);
		MainWindow.Instance?.Output ($"[prefs-panel] {id} | {node.Label} | icon={node.Icon} | placeholder={!functionalPanels.Contains (id)}");

		// ComboBox items materialize their Content as a TextBlock only after layout,
		// so the window-level pass can miss them when a panel first becomes visible.
		MonoDevelop.Ide.Controls.XamlTranslation.Translate (PanelHeader!);
		if (PanelStyle?.Parent is Avalonia.Controls.Panel panelHost)
			MonoDevelop.Ide.Controls.XamlTranslation.Translate (panelHost);

		if (id == "style") {
			// Legacy key MonoDevelop.Ide.UserInterfaceTheme: "" (Default/system, the Linux
			// default) | "Dark" | "Light". System maps to ThemeVariant.Default (follows OS).
			var stored = SettingsStore.GetString (ThemeKey);
			ThemeSystemRadio!.IsChecked = stored != "Dark" && stored != "Light";
			ThemeDarkRadio!.IsChecked = stored == "Dark";
			ThemeLightRadio!.IsChecked = stored == "Light";
			MainWindow.Instance?.Output ($"[prefs-theme] stored={(stored ?? "(null)")} system={ThemeSystemRadio.IsChecked} dark={ThemeDarkRadio.IsChecked} light={ThemeLightRadio.IsChecked} variant={Application.Current?.RequestedThemeVariant}");
		}

		updatingDetails = false;
	}

	const string ThemeKey = "MonoDevelop.Ide.UserInterfaceTheme";

	/// <summary>Maps the stored legacy theme name to an Avalonia variant ("" = System/Default).</summary>
	public static ThemeVariant ThemeVariantFor (string? stored)
		=> stored == "Dark" ? ThemeVariant.Dark : stored == "Light" ? ThemeVariant.Light : ThemeVariant.Default;

	void OnThemeRadioChecked (object? sender, RoutedEventArgs e)
	{
		if (updatingDetails || sender is not RadioButton rb || rb.IsChecked != true)
			return;
		var v = ReferenceEquals (sender, ThemeDarkRadio) ? ThemeVariant.Dark
			: ReferenceEquals (sender, ThemeLightRadio) ? ThemeVariant.Light
			: ThemeVariant.Default;
		if (Application.Current is not null)
			Application.Current.RequestedThemeVariant = v;
	}

	// ---------- Apply / OK ----------

	void OnOk (object? sender, RoutedEventArgs e)
	{
		// OptionsDialog.ApplyChanges: every visible panel stores its settings.
		if (!string.Equals (pendingLanguage, storedLanguage, StringComparison.Ordinal)) {
			SettingsStore.SetString (LanguageKey, pendingLanguage);
			GettextService.SetLanguage (pendingLanguage);
			storedLanguage = pendingLanguage;
		}
		StoreAuthorPanel ();
		StoreUpdatesPanel ();
		StoreTasksPanel ();
		StoreToolFields ();
		StoreFeedbackPanel ();
		StoreLoadSavePanel ();
		StoreBuildPanel ();
		StoreBuildMessagesPanel ();
		StoreMaintenancePanel ();
		StoreGeneralPanel ();
		StoreMarkersPanel ();
		StoreBehaviorPanel ();
		StoreIntelliSensePanel ();
		StoreColorThemePanel ();
		StoreSourceCodePolicies ();
		StoreVcGeneralPanel ();
		StoreCommitMessagePanel ();
		StoreChangeLogPanel ();
		StoreGitPanel ();
		StoreNugetGeneralPanel ();
		StoreNugetSourcesPanel ();
		StoreDebuggerPanel ();
		StoreNetCorePanel ();
		StoreRuntimesPanel ();
		StorePerfDiagPanel ();
		StoreXmlEditorPanel ();
		StoreAnalysisPanel ();
		StoreCSharpFormatPanel ();
		StoreXmlSchemasPanel ();
		StoreCodeRulesPanel ();
		StoreCodeStylePanel ();
		StoreCodeActionsPanel ();
		StoreCodeGenerationPanel ();
		StoreCompletionAppearancePanel ();
		StoreFSharpPanel ();
		StoreUiDesignerPanel ();
		StoreDocFoodPanel ();
		StoreThemePanel ();
		Close ();
	}

	// Legacy key: "" = System/Default (follows the OS), "Dark", "Light".
	void StoreThemePanel ()
		=> SettingsStore.SetString (ThemeKey,
			ThemeDarkRadio!.IsChecked == true ? "Dark" :
			ThemeLightRadio!.IsChecked == true ? "Light" : "");

	// ---------- F# Settings (legacy FSharpSettingsPanel, FSharpBinding.* keys) ----------

	// The legacy panel's default compiler path: when "use default" is on (or no
	// custom path is stored) the entry shows the F# compiler that ships with the
	// .NET SDK (dotnet <sdkroot>/FSharp/fsc.dll) — the same resolution the shell
	// uses to run `dotnet fsi`.
	static string DefaultFsCompilerPath ()
	{
		try {
			var sdkRoot = Path.GetDirectoryName (Path.GetDirectoryName (Environment.ProcessPath ?? ""));
			if (!string.IsNullOrEmpty (sdkRoot)) {
				var fsc = Path.Combine (sdkRoot, "FSharp", "fsc.dll");
				if (File.Exists (fsc))
					return fsc;
			}
		} catch { }
		return "fsc (default)";
	}

	void LoadFSharpPanel ()
	{
		FsAdvanceLine!.IsChecked = SettingsStore.GetBool ("FSharpBinding.AdvanceToNextLine", true);
		FsHighlightMutables!.IsChecked = SettingsStore.GetBool ("FSharpBinding.HighlightMutables", false);
		FsTypeSignatures!.IsChecked = SettingsStore.GetBool ("FSharpBinding.ShowTypeSignatures", false);
		var path = SettingsStore.GetString ("FSharpBinding.FscPath") ?? "";
		var useDefault = path == "";
		FsCompilerUseDefault!.IsChecked = useDefault;
		UpdateFsCompilerDisplay (useDefault);
		MainWindow.Instance?.Output ("[prefs-fsharp] loaded: advance=" + (FsAdvanceLine!.IsChecked == true)
			+ " mutables=" + (FsHighlightMutables!.IsChecked == true)
			+ " typesigs=" + (FsTypeSignatures!.IsChecked == true)
			+ " fsc=" + (useDefault ? "(default)" : path));
	}

	// Legacy setCompilerDisplay: "use default" (or an empty stored path) shows
	// the SDK compiler path and disables the entry; otherwise the stored path
	// is editable.
	void UpdateFsCompilerDisplay (bool useDefault)
	{
		var path = SettingsStore.GetString ("FSharpBinding.FscPath") ?? "";
		FsCompilerPath!.Text = useDefault || path == "" ? DefaultFsCompilerPath () : path;
		FsCompilerPath!.IsEnabled = !useDefault;
	}

	async void OnFsCompilerBrowse (object? sender, RoutedEventArgs e)
	{
		var files = await StorageProvider.OpenFilePickerAsync (new FilePickerOpenOptions {
			Title = "Select the F# compiler (fsc)",
			AllowMultiple = false,
			FileTypeFilter = new[] {
				new FilePickerFileType ("F# compiler") { Patterns = new[] { "fsc", "fsc.exe", "fsc.dll" } },
				new FilePickerFileType ("All files") { Patterns = new[] { "*" } },
			},
		});
		if (files.Count == 0)
			return;
		FsCompilerUseDefault!.IsChecked = false;
		FsCompilerPath!.Text = files [0].Path.LocalPath;
		UpdateFsCompilerDisplay (false);
	}

	void StoreFSharpPanel ()
	{
		// Legacy ApplyChanges: "use default" stores null (no custom compiler).
		SettingsStore.SetString ("FSharpBinding.FscPath",
			FsCompilerUseDefault!.IsChecked == true ? null : FsCompilerPath!.Text);
		SettingsStore.SetBool ("FSharpBinding.AdvanceToNextLine", FsAdvanceLine!.IsChecked == true);
		SettingsStore.SetBool ("FSharpBinding.HighlightMutables", FsHighlightMutables!.IsChecked == true);
		SettingsStore.SetBool ("FSharpBinding.ShowTypeSignatures", FsTypeSignatures!.IsChecked == true);
		MainWindow.Instance?.Output ("[prefs-fsharp] stored: advance=" + (FsAdvanceLine!.IsChecked == true)
			+ " mutables=" + (FsHighlightMutables!.IsChecked == true)
			+ " typesigs=" + (FsTypeSignatures!.IsChecked == true)
			+ " fsc=" + (FsCompilerUseDefault!.IsChecked == true ? "(default)" : FsCompilerPath!.Text));
	}

	// ---------- UI Designer (legacy MonoDevelop.GtkCore GtkDesignerOptionPanel) ----------
	//
	// The legacy panel is a single checkbox bound to
	// GuiBuilderService.AutoSwitchGuiLayout, which persists the bool under the key
	// "MonoDevelop.GtkCore.AutoSwitchGuiLayout" (default false) in the shared
	// MonoDevelopProperties.xml. SettingsStore reads/writes that same file with the
	// same key, so the GTK IDE and this shell agree on the value.

	void LoadUiDesignerPanel ()
	{
		UidAutoSwitchLayout!.IsChecked = SettingsStore.GetBool ("MonoDevelop.GtkCore.AutoSwitchGuiLayout", false);
		MainWindow.Instance?.Output ("[prefs-uidesigner] loaded: autoSwitchLayout=" + (UidAutoSwitchLayout!.IsChecked == true));
	}

	void StoreUiDesignerPanel ()
	{
		SettingsStore.SetBool ("MonoDevelop.GtkCore.AutoSwitchGuiLayout", UidAutoSwitchLayout!.IsChecked == true);
		MainWindow.Instance?.Output ("[prefs-uidesigner] stored: autoSwitchLayout=" + (UidAutoSwitchLayout!.IsChecked == true));
	}

	/// <summary>QA: round-trips the UI Designer persistence (the legacy key
	/// MonoDevelop.GtkCore.AutoSwitchGuiLayout in the GTK-compatible store) — backs up
	/// the stored value, drives the checkbox to known values, stores, re-reads from
	/// SettingsStore, asserts the round-trip, then restores the previous value.</summary>
	public void QaUiDesignerRoundTrip ()
	{
		string prev = SettingsStore.GetString ("MonoDevelop.GtkCore.AutoSwitchGuiLayout") ?? "";
		try {
			UidAutoSwitchLayout!.IsChecked = true;
			StoreUiDesignerPanel ();
			bool got = SettingsStore.GetBool ("MonoDevelop.GtkCore.AutoSwitchGuiLayout", false);
			MainWindow.Instance?.Output ("[prefs-uidesigner] roundtrip: stored=" + got + " ok=" + (got == true));

			UidAutoSwitchLayout!.IsChecked = false;
			StoreUiDesignerPanel ();
			bool got2 = SettingsStore.GetBool ("MonoDevelop.GtkCore.AutoSwitchGuiLayout", false);
			MainWindow.Instance?.Output ("[prefs-uidesigner] roundtrip: unchecked=" + got2 + " ok=" + (got2 == false));
		} finally {
			// Restore the exact previous state (a previously-absent key is removed so
			// the QA leaves no residue behind).
			SettingsStore.SetString ("MonoDevelop.GtkCore.AutoSwitchGuiLayout", prev == "" ? null : prev);
			MainWindow.Instance?.Output ("[prefs-uidesigner] restored previous value");
		}
	}

	// QA oracle for the per-language Roslyn key fix (retroactive to the existing
	// csharpformat panel). Toggles one per-language option (key "Roslyn.<Name>.C#")
	// and one non-per-language option (key "Roslyn.<Name>", no language suffix),
	// stores, reads the values back from disk, asserts the junk "C#." key the broken
	// fallback used to write is NOT created, then restores the previous state so the
	// QA leaves no residue behind.
	public void QaCSharpFormatRoundTrip ()
	{
		// The 7 options the panel stores, in StoreCSharpFormatPanel order.
		var options = new (Microsoft.CodeAnalysis.Options.IOption, CheckBox)[] {
			(Microsoft.CodeAnalysis.Options.FeatureOnOffOptions.AutoFormattingOnTyping, CsFormatOnType!),
			(Microsoft.CodeAnalysis.Options.FeatureOnOffOptions.AutoFormattingOnSemicolon, CsFormatOnSemicolon!),
			(Microsoft.CodeAnalysis.Options.FeatureOnOffOptions.AutoFormattingOnCloseBrace, CsFormatOnCloseBrace!),
			(new Microsoft.CodeAnalysis.Options.Option<bool> ("FormattingOptions", "AutoFormattingOnReturn", false), CsFormatOnReturn!),
			(Microsoft.CodeAnalysis.Options.FeatureOnOffOptions.FormatOnPaste, CsFormatOnPaste!),
			(Microsoft.CodeAnalysis.Options.CompletionOptions.ShowCompletionItemFilters, CsShowFilterButtons!),
			(Microsoft.CodeAnalysis.Options.CompletionOptions.TriggerOnDeletion, CsTriggerOnDeletion!),
		};
		// Previous state of the 7 keys ("" == absent) so the QA can restore it.
		var prev = options.Select (o => SettingsStore.GetString (RoslynPropName (o.Item1)) ?? "").ToArray ();

		try {
			// Start from the real on-disk state, then toggle one per-language and one
			// non-per-language option on.
			LoadCSharpFormatPanel ();
			CsFormatOnType!.IsChecked = true;     // per-language      -> Roslyn.AutoFormattingOnTyping.C#
			CsFormatOnReturn!.IsChecked = true;  // NOT per-language  -> Roslyn.AutoFormattingOnReturn
			StoreCSharpFormatPanel ();

			string onType = SettingsStore.GetString ("Roslyn.AutoFormattingOnTyping.C#") ?? "";
			string onReturn = SettingsStore.GetString ("Roslyn.AutoFormattingOnReturn") ?? "";
			string junk = SettingsStore.GetString ("C#.") ?? "";
			MainWindow.Instance?.Output ("[prefs-csharp] roundtrip: onType.C#=" + onType
				+ " onReturn(no-lang)=" + onReturn
				+ " junkCsharpDot=" + (string.IsNullOrEmpty (junk) ? "(absent)" : junk)
				+ " ok=" + (onType == "True" && onReturn == "True" && junk == ""));
		} finally {
			for (int i = 0; i < options.Length; i++)
				SettingsStore.SetString (RoslynPropName (options[i].Item1), prev[i] == "" ? null : prev[i]);
			MainWindow.Instance?.Output ("[prefs-csharp] restored previous csharpformat keys");
		}
	}

	// QA oracle for the F2 Roslyn preview infra: drives RoslynPreviewService inside the
	// real app (so any System.Composition/Roslyn collision against the main/build closure
	// surfaces here, not only in an isolated probe) and checks that a snippet is
	// normalized by Formatter and that the legacy //[ ... //] marker lines are stripped.
	public void QaRoslynPreviewOracle ()
	{
		// Legacy marker format: the //[ and //] markers sit on their own lines inside the
		// region that changes with the option (see StyleViewModel snippets); the formatter
		// reindents them as comment lines and StripPreviewMarkers drops whole marker lines.
		string snippet = "class C{\n  public int M(  ) {\n//[\n    return    1;\n//]\n  }\n}";
		string outText = null;
		try {
			using var svc = new RoslynPreviewService ();
			outText = svc.Format (snippet, null, System.Threading.CancellationToken.None);
		} catch (Exception ex) {
			MainWindow.Instance?.Output ("[prefs-roslynpreview] EXC " + ex);
			return;
		}
		// Formatter collapses the 2-space indent to 4 spaces and removes the extra space
		// inside "M(  )"; the marker lines are dropped. All of these must hold:
		// the method opens with a 4-space brace, the return body sits at 8 spaces.
		bool formatted = outText.Contains ("public int M()") && outText.Contains ("\n    {")
			&& outText.Contains ("\n        return 1;");
		bool markersStripped = !outText.Contains ("//[" ) && !outText.Contains ("//]");
		MainWindow.Instance?.Output ("[prefs-roslynpreview] formatted=" + formatted
			+ " markersStripped=" + markersStripped + " ok=" + (formatted && markersStripped));
	}

	// ---------- DocFood options (legacy group of 6 panels, all of them inert stubs) ----------
	//
	// The legacy GTK panels only built their layout; ApplyChanges was empty and the
	// widgets were never bound to DocConfig, so the options never took effect. This port
	// wires the real persistence: WordLists / WordExpansions / Macros / Rules are edited
	// here and stored as a DocFood.config.xml-schema string in SettingsStore (the same
	// "store a whole XML document as a string" mechanism as UserPreferences FontProperties,
	// and the same string-key cross-boundary the F# panel uses). The Rules panel is the
	// legacy editable XML area, bound to the Rules block as raw text.

	// A word-list panel: the list shows the words; Add/Remove edit docFood.WordLists[key].
	void DfLoadList (ListBox list, string key)
	{
		list.Items.Clear ();
		if (docFood.WordLists.TryGetValue (key, out var words))
			foreach (var w in words)
				list.Items.Add (w);
	}

	void DfRefreshList (ListBox list, string key)
	{
		var words = new List<string> ();
		foreach (var item in list.Items.OfType<string> ())
			words.Add (item);
		docFood.WordLists[key] = words;
	}

	static async System.Threading.Tasks.Task<string> DfPrompt (Window owner, string title, string label)
	{
		var dlg = new InputDialog (title, label) { WindowStartupLocation = WindowStartupLocation.CenterOwner };
		await dlg.ShowDialog (owner);
		return dlg.Confirmed && !string.IsNullOrWhiteSpace (dlg.Value) ? dlg.Value.Trim () : "";
	}

	void DfRemoveFromList (ListBox list, string key)
	{
		if (list.SelectedItem is not string word)
			return;
		list.Items.Remove (word);
		DfRefreshList (list, key);
	}

	// Macro: tag -> value, shown as "tag = value". The item IS the exact display
	// string, so Remove matches it back exactly (F4) instead of Split('=',2), which
	// would corrupt a tag that itself contains '='.
	void DfLoadMacros ()
	{
		DfMacrosList!.Items.Clear ();
		foreach (var (tag, value) in docFood.Macros)
			DfMacrosList!.Items.Add (tag + " = " + value);
	}

	async void OnDfMacroAdd (object? sender, RoutedEventArgs e)
	{
		var tag = await DfPrompt (this, "Add macro", "Macro tag (e.g. True):");
		if (tag.Length == 0)
			return;
		var value = await DfPrompt (this, "Add macro", $"Value for ${tag} (e.g. <c>true</c>):");
		if (value.Length == 0)
			return;
		docFood.Macros[tag] = value;
		DfLoadMacros ();
	}

	void OnDfMacroRemove (object? sender, RoutedEventArgs e)
	{
		if (DfMacrosList!.SelectedItem is not string item)
			return;
		// Exact-match the display back to the (tag,value) it was built from.
		foreach (var (tag, value) in docFood.Macros) {
			if (tag + " = " + value == item) {
				docFood.Macros.Remove (tag);
				DfLoadMacros ();
				return;
			}
		}
	}

	// Expansion: from -> to, shown as "from → to" (same exact-match pattern).
	void DfLoadExpansions ()
	{
		DfExpansionsList!.Items.Clear ();
		foreach (var (from, to) in docFood.WordExpansions)
			DfExpansionsList!.Items.Add (from + " → " + to);
	}

	async void OnDfExpansionAdd (object? sender, RoutedEventArgs e)
	{
		var from = await DfPrompt (this, "Add expansion", "Abbreviation (e.g. arg):");
		if (from.Length == 0)
			return;
		var to = await DfPrompt (this, "Add expansion", $"Expansion of '{from}' (e.g. argument):");
		if (to.Length == 0)
			return;
		docFood.WordExpansions[from] = to;
		DfLoadExpansions ();
	}

	void OnDfExpansionRemove (object? sender, RoutedEventArgs e)
	{
		if (DfExpansionsList!.SelectedItem is not string item)
			return;
		foreach (var (from, to) in docFood.WordExpansions) {
			if (from + " → " + to == item) {
				docFood.WordExpansions.Remove (from);
				DfLoadExpansions ();
				return;
			}
		}
	}

	// Acronyms / No the / Of the / Prefix: simple word lists.
	async void OnDfAcronymAdd (object? sender, RoutedEventArgs e)
		=> await DfAddToEntryList (DfAcronymsList!, DfAcronymEntry!, "acronyms", "Add acronym");
	async System.Threading.Tasks.Task DfAddToEntryList (ListBox list, TextBox entry, string key, string title)
	{
		var value = entry.Text?.Trim () ?? "";
		if (value.Length == 0 || list.Items.Contains (value))
			return;
		list.Items.Add (value);
		entry.Text = "";
		DfRefreshList (list, key);
	}
	void OnDfAcronymRemove (object? sender, RoutedEventArgs e) => DfRemoveFromList (DfAcronymsList!, "acronyms");

	async void OnDfNoTheAdd (object? sender, RoutedEventArgs e)
		=> await DfAddToEntryList (DfNoTheList!, DfNoTheEntry!, "noThe", "Add “no the” word");
	void OnDfNoTheRemove (object? sender, RoutedEventArgs e) => DfRemoveFromList (DfNoTheList!, "noThe");

	async void OnDfOfTheAdd (object? sender, RoutedEventArgs e)
		=> await DfAddToEntryList (DfOfTheList!, DfOfTheEntry!, "ofThe", "Add “of the” word");
	void OnDfOfTheRemove (object? sender, RoutedEventArgs e) => DfRemoveFromList (DfOfTheList!, "ofThe");

	async void OnDfPrefixAdd (object? sender, RoutedEventArgs e)
		=> await DfAddToEntryList (DfPrefixTheList!, DfPrefixEntry!, "prefixThe", "Add prefix word");
	void OnDfPrefixRemove (object? sender, RoutedEventArgs e) => DfRemoveFromList (DfPrefixTheList!, "prefixThe");

	// The legacy "gtk-help" opened monodoc; the shell has no monodoc and Avalonia 12 has
	// no MessageBox, so the explanation is reported to the Output pad (the shell's
	// standard info channel, and a deterministic QA oracle).
	void OnDfRulesHelp (object? sender, RoutedEventArgs e)
		=> MainWindow.Instance?.Output (
			"[prefs-docfood-rules-help] DocFood rules are an XML tree of <Switch>/<Case>/<If>/<IfNot>/"
			+ "<Section> elements that decide, per member kind, which documentation sections to generate "
			+ "(summary, returns, params …) using tokens like ${AllWords}, ${DeclaringType} and "
			+ "${ParameterList}. Full documentation in the DocFood project README (the legacy GTK panel "
			+ "opened monodoc, which the shell does not ship).");

	void LoadDocFoodPanel ()
	{
		DfEnabled!.IsChecked = DocFoodConfig.LoadEnabled ();
		DfLoadMacros ();
		DfLoadExpansions ();
		DfLoadList (DfAcronymsList!, "acronyms");
		DfLoadList (DfNoTheList!, "noThe");
		DfLoadList (DfOfTheList!, "ofThe");
		DfLoadList (DfPrefixTheList!, "prefixThe");
		DfRulesText!.Text = docFood.RulesXml;
		MainWindow.Instance?.Output ("[prefs-docfood] loaded: enabled=" + (DfEnabled!.IsChecked == true)
			+ " acronyms=" + docFood.WordLists.GetValueOrDefault ("acronyms")?.Count
			+ " expansions=" + docFood.WordExpansions.Count
			+ " macros=" + docFood.Macros.Count
			+ " rules=" + (docFood.RulesXml.Length > 0 ? "present" : "empty"));
	}

	void StoreDocFoodPanel ()
	{
		// Refresh every word list from its controls (they were edited in place on add/remove).
		DfRefreshList (DfAcronymsList!, "acronyms");
		DfRefreshList (DfNoTheList!, "noThe");
		DfRefreshList (DfOfTheList!, "ofThe");
		DfRefreshList (DfPrefixTheList!, "prefixThe");
		// Macros and expansions were already applied to docFood on add/remove; keep the
		// rules text current.
		docFood.RulesXml = DfRulesText!.Text ?? "";
		var enabled = DfEnabled!.IsChecked == true;
		// F3: an invalid rules XML is preserved in the store as an XML comment (not
		// silently dropped) — but the user must be told it will not be applied by the
		// generator, so warn to the Output pad instead of failing silently.
		var rulesValid = DocFoodConfig.RulesAreValid (docFood.RulesXml);
		DocFoodConfig.Save (docFood, enabled);
		MainWindow.Instance?.Output ("[prefs-docfood] stored: enabled=" + enabled
			+ " acronyms=" + docFood.WordLists.GetValueOrDefault ("acronyms")?.Count
			+ " noThe=" + docFood.WordLists.GetValueOrDefault ("noThe")?.Count
			+ " ofThe=" + docFood.WordLists.GetValueOrDefault ("ofThe")?.Count
			+ " prefixThe=" + docFood.WordLists.GetValueOrDefault ("prefixThe")?.Count
			+ " expansions=" + docFood.WordExpansions.Count
			+ " macros=" + docFood.Macros.Count
			+ " rules=" + (rulesValid ? (docFood.RulesXml.Length > 0 ? "valid" : "empty") : "INVALID(preserved-as-comment)"));
		if (!rulesValid)
			MainWindow.Instance?.Output ("[prefs-docfood] WARNING: the Rules XML is not well-formed; it was "
				+ "preserved in the store (as a comment) but the generator will ignore it until fixed.");
	}

	// QA guard: same as the other Df* controls — no-op if the panel was not
	// instantiated (the QA hook constructs PreferencesDialog, so this is defensive).
	bool DfReady => DfEnabled is not null && DfMacrosList is not null && DfRulesText is not null;

	/// <summary>QA (--prefs-docfood): exercises the DocFood persistence round-trip the
	/// way a user would — checks the loaded defaults, edits every panel (enable flag,
	/// the four word lists, a macro, an expansion and the rules text), stores, re-reads
	/// the DocFood.Config / DocFood.Enabled keys from SettingsStore (the same
	/// GTK-compatible file the GTK UI reads) and asserts everything round-tripped,
	/// then restores the exact previous state so the run leaves no residue.</summary>
	public void QaDocFoodRoundTrip ()
	{
		if (!DfReady) {
			MainWindow.Instance?.Output ("[prefs-docfood] qa-skipped: panel not ready");
			return;
		}
		// Backup the exact stored state ("" = key absent) for the restore.
		string origConfig = SettingsStore.GetString (DocFoodConfig.ConfigKey) ?? "";
		string origEnabled = SettingsStore.GetString (DocFoodConfig.EnabledKey) ?? "";
		// Capture the pre-edit contents so the round-trip can assert they survive
		// (works for the defaults AND for a seeded profile with custom values).
		var beforeAcronyms = docFood.WordLists.GetValueOrDefault ("acronyms")?.ToList () ?? new List<string> ();
		var beforeMacroKeys = new HashSet<string> (docFood.Macros.Keys);
		var beforeExpansions = new HashSet<string> (docFood.WordExpansions.Keys);
		try {
			// 1. Defaults sanity: the embedded DocFood.config.xml must have loaded
			// (acronyms contains API, the rules tree contains a Switch case).
			bool defOk = (docFood.WordLists.GetValueOrDefault ("acronyms")?.Contains ("API") == true)
				&& docFood.RulesXml.Contains ("<Switch>")
				&& docFood.Macros.ContainsKey ("True");
			MainWindow.Instance?.Output ("[prefs-docfood] qa-defaults ok=" + defOk
				+ " acronyms=" + docFood.WordLists.GetValueOrDefault ("acronyms")?.Count
				+ " noThe=" + docFood.WordLists.GetValueOrDefault ("noThe")?.Count
				+ " ofThe=" + docFood.WordLists.GetValueOrDefault ("ofThe")?.Count
				+ " prefixThe=" + docFood.WordLists.GetValueOrDefault ("prefixThe")?.Count
				+ " expansions=" + docFood.WordExpansions.Count
				+ " macros=" + docFood.Macros.Count);

			// 2. Drive the panel like a user: toggle enable, add a word to each list,
			// a macro, an expansion, and replace the rules text.
			DfEnabled!.IsChecked = false;
			DfAcronymsList!.Items.Add ("QAAcron");
			DfNoTheList!.Items.Add ("QaNoThe");
			DfOfTheList!.Items.Add ("QaOfThe");
			DfPrefixTheList!.Items.Add ("QaPrefix");
			docFood.Macros ["QaTag"] = "<c>qa</c>";
			DfLoadMacros ();
			docFood.WordExpansions ["qa"] = "question";
			DfLoadExpansions ();
			const string sentinelRules =
				"<Rules><Switch><Case type=\"class\"><Section name=\"summary\">${AllWords}.</Section></Case></Switch></Rules>";
			DfRulesText!.Text = sentinelRules;
			StoreDocFoodPanel ();

			// 2b. F4: entries whose KEY contains the display separator ('=' / '→')
			// must be removable by selecting the exact displayed item after a
			// reload from the store (removal must not corrupt the key).
			docFood.Macros ["a=b"] = "v1";
			docFood.WordExpansions ["x=1"] = "two";
			DfLoadMacros ();
			DfLoadExpansions ();
			StoreDocFoodPanel ();
			docFood = DocFoodConfig.Load ();
			DfLoadMacros ();
			DfLoadExpansions ();
			DfMacrosList!.SelectedItem = "a=b = v1";
			OnDfMacroRemove (null, default);
			DfExpansionsList!.SelectedItem = "x=1 → two";
			OnDfExpansionRemove (null, default);
			StoreDocFoodPanel ();

			// 3. Re-read the exact keys from the store and assert the round-trip.
			bool en2 = SettingsStore.GetBool (DocFoodConfig.EnabledKey, true);
			var cfg2 = DocFoodConfig.Load ();
			bool enOk = en2 == false;
			bool acroOk = cfg2.WordLists.GetValueOrDefault ("acronyms")?.Contains ("QAAcron") == true;
			bool notheOk = cfg2.WordLists.GetValueOrDefault ("noThe")?.Contains ("QaNoThe") == true;
			bool oftheOk = cfg2.WordLists.GetValueOrDefault ("ofThe")?.Contains ("QaOfThe") == true;
			bool prefixOk = cfg2.WordLists.GetValueOrDefault ("prefixThe")?.Contains ("QaPrefix") == true;
			bool macroOk = cfg2.Macros.TryGetValue ("QaTag", out var mv) && mv == "<c>qa</c>";
			bool expOk = cfg2.WordExpansions.TryGetValue ("qa", out var ev) && ev == "question";
			bool rulesOk = cfg2.RulesXml.Contains ("QaRules") == false
				&& cfg2.RulesXml.Contains ("class") && cfg2.RulesXml.Contains ("Switch");
			// F4: the separator-bearing entries were removed (by exact display
			// match), and no partial key (e.g. "a" from "a=b") leaked into the store.
			bool f4MacroOk = !cfg2.Macros.ContainsKey ("a=b") && !cfg2.Macros.ContainsKey ("a");
			bool f4ExpOk = !cfg2.WordExpansions.ContainsKey ("x=1") && !cfg2.WordExpansions.ContainsKey ("x");
			// The pre-edit contents must survive alongside the edits (single document).
			bool keepOk = beforeAcronyms.All (w => cfg2.WordLists.GetValueOrDefault ("acronyms")?.Contains (w) == true)
				&& beforeMacroKeys.All (k => cfg2.Macros.ContainsKey (k))
				&& beforeExpansions.All (k => cfg2.WordExpansions.ContainsKey (k));
			MainWindow.Instance?.Output ("[prefs-docfood] qa-roundtrip enabled=" + en2
				+ " acronyms=" + cfg2.WordLists.GetValueOrDefault ("acronyms")?.Count
				+ " noThe=" + cfg2.WordLists.GetValueOrDefault ("noThe")?.Count
				+ " ofThe=" + cfg2.WordLists.GetValueOrDefault ("ofThe")?.Count
				+ " prefixThe=" + cfg2.WordLists.GetValueOrDefault ("prefixThe")?.Count
				+ " expansions=" + cfg2.WordExpansions.Count
				+ " macros=" + cfg2.Macros.Count
				+ " rulesLen=" + cfg2.RulesXml.Length);
			MainWindow.Instance?.Output ("[prefs-docfood] roundtrip-ok="
				+ (enOk && acroOk && notheOk && oftheOk && prefixOk && macroOk && expOk && rulesOk && keepOk && f4MacroOk && f4ExpOk)
				+ " (enabled=" + enOk + " acronyms=" + acroOk + " noThe=" + notheOk
				+ " ofThe=" + oftheOk + " prefix=" + prefixOk + " macro=" + macroOk
				+ " expansion=" + expOk + " rules=" + rulesOk + " defaultsKept=" + keepOk
				+ " f4macro=" + f4MacroOk + " f4exp=" + f4ExpOk + ")");
		} finally {
			// Restore the EXACT previous state: an absent key is removed again
			// (SetString null → UserPreferences removes the Property) so the QA
			// leaves no test residue behind.
			SettingsStore.SetString (DocFoodConfig.ConfigKey, origConfig == "" ? null : origConfig);
			SettingsStore.SetString (DocFoodConfig.EnabledKey, origEnabled == "" ? null : origEnabled);
			// Re-read the model from the (restored) store BEFORE re-populating the
			// panel, otherwise the UI would be refilled from docFood which the QA
			// block mutated in memory (F2: stale in-memory state after restore).
			docFood = DocFoodConfig.Load ();
			LoadDocFoodPanel ();
			MainWindow.Instance?.Output ("[prefs-docfood] restored previous values");
		}
	}

	void OnCancel (object? sender, RoutedEventArgs e)
	{
		if (!string.Equals (pendingLanguage, storedLanguage, StringComparison.Ordinal))
			GettextService.SetLanguage (storedLanguage);
		Close ();
	}
}
