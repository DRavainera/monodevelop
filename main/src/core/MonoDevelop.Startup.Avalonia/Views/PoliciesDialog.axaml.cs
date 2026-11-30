using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using MonoDevelop.Ide.Services;

namespace MonoDevelop.AvaloniaShell.Views;

/// <summary>
/// Avalonia port of the GTK DefaultPolicyOptionsDialog + its OptionsDialog body:
/// the top bar manages user policy sets and the section tree edits each set's
/// policies, using the same *.mdpolicy.xml format as the GTK UI.
/// </summary>
public partial class PoliciesDialog : Window
{
	sealed record SectionNode (string Id, string Label, string Icon, List<SectionNode> Children)
	{
		public bool IsCategory => string.IsNullOrEmpty (Id);
	}

	readonly List<PolicySetModel> sets = new ();
	readonly Dictionary<PolicySetModel, string> originalFiles = new ();
	readonly List<string> solutionPaths;
	readonly PreferencesDialog.CmStyleEditor cmEditor = new ();
	readonly PreferencesDialog.CmStyleEditor clEditor = new ();
	readonly List<(string Mime, ComboBox Combo)> mimeRows = new ();
	PolicySetModel? editingSet;
	PolicySetModel? currentSet;
	bool loading;
	bool qaMode;

	public PoliciesDialog () : this (false)
	{
	}

	public PoliciesDialog (bool qaMode, IEnumerable<string>? solutionPaths = null)
	{
		this.qaMode = qaMode;
		this.solutionPaths = (solutionPaths ?? Enumerable.Empty<string> ()).ToList ();
		InitializeComponent ();
		MonoDevelop.Ide.Controls.DialogWindow.Apply (this);
		SetupEditors ();

		editingSet = new PolicySetModel ();
		if (!Directory.Exists (PolicySetModel.PoliciesDirectory))
			Directory.CreateDirectory (PolicySetModel.PoliciesDirectory);
		foreach (var file in Directory.GetFiles (PolicySetModel.PoliciesDirectory, "*.mdpolicy.xml")) {
			try {
				var ps = PolicySetModel.Load (file);
				sets.Add (ps);
				originalFiles [ps] = file;
			} catch { }
		}

		BuildSectionTree ();
		FillPolicySets ();
		PoliciesCombo!.SelectionChanged += OnPolicyChanged;
		DeleteButton!.Click += OnDelete;
		AddNewItem!.Click += OnAddNew;
		AddFromFileItem!.Click += OnAddFromFile;
		AddFromProjectItem!.Click += OnAddFromProject;
		ExportToFileItem!.Click += OnExportToFile;
		ExportToProjectItem!.Click += OnExportToProject;
		SectionTree!.SelectionChanged += OnSectionSelected;
		OkButton!.Click += OnOk;
		CancelButton!.Click += OnCancel;
	}

	// ---------- Section tree (DefaultPolicyPanels.addin.xml) ----------

	static SectionNode Cat (string label, params SectionNode[] children) => new ("", GettextService.T (label), "", children.ToList ());
	static SectionNode Leaf (string id, string label, string icon) => new (id, GettextService.T (label), icon, new List<SectionNode> ());

	static List<SectionNode> BuildSectionsCore () => new () {
		Cat ("Source Code",
			Leaf ("DefaultDotNetNamingPolicies", ".NET Naming Policies", "md-prefs-dotnet-naming-policies"),
			Leaf ("CodeFormattingPolicies", "Code Formatting", "md-prefs-code-formatting"),
			Leaf ("DefaultStandardHeader", "Standard Header", "md-prefs-header")),
		Cat ("Version Control",
			Leaf ("DefaultChangeLogIntegration", "ChangeLog Integration", "md-prefs-generic"),
			Leaf ("VersionControlGeneral", "Commit Message Style", "md-prefs-commit-message-style")),
	};

	static void SetIcon (Image image, string stockId)
	{
		if (!string.IsNullOrEmpty (stockId) && IconService.GetImage (stockId) is Bitmap bmp)
			image.Source = bmp;
		else
			image.Source = null;
	}

	static TreeViewItem MakeTreeItem (SectionNode node)
	{
		var header = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
		if (!string.IsNullOrEmpty (node.Icon)) {
			var img = new Image { Width = 16, Height = 16, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
			SetIcon (img, node.Icon);
			header.Children.Add (img);
		}
		header.Children.Add (new TextBlock { Text = node.Label, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
		return new TreeViewItem { Header = header, Tag = node };
	}

	void BuildSectionTree ()
	{
		foreach (var cat in BuildSectionsCore ()) {
			var item = MakeTreeItem (cat);
			foreach (var leaf in cat.Children)
				item.Items.Add (MakeTreeItem (leaf));
			SectionTree!.Items.Add (item);
		}
		SelectSection ("DefaultDotNetNamingPolicies");
	}

	void SelectSection (string id)
	{
		foreach (var catItem in SectionTree!.Items.OfType<TreeViewItem> ())
			foreach (var leaf in catItem.Items.OfType<TreeViewItem> ())
				if ((leaf.Tag as SectionNode)?.Id == id) {
					SectionTree.SelectedItem = leaf;
					return;
				}
	}

	void OnSectionSelected (object? sender, SelectionChangedEventArgs e)
	{
		var node = SectionTree?.SelectedItem switch {
			TreeViewItem { Tag: SectionNode n } => n,
			SectionNode n => n,
			_ => null,
		};
		if (node is null || node.IsCategory)
			return;
		ShowPanel (node.Id, node.Label);
	}

	void ShowPanel (string id, string label)
	{
		HeaderTitle!.Text = label;
		SetIcon (HeaderIcon!, BuildSectionsCore ().SelectMany (c => c.Children).FirstOrDefault (s => s.Id == id)?.Icon ?? "");
		PanelNaming!.IsVisible = id == "DefaultDotNetNamingPolicies";
		PanelStandardHeader!.IsVisible = id == "DefaultStandardHeader";
		PanelCodeFormatting!.IsVisible = id == "CodeFormattingPolicies";
		PanelCommit!.IsVisible = id == "VersionControlGeneral";
		PanelChangeLog!.IsVisible = id == "DefaultChangeLogIntegration";
		LoadPanel (id);
	}

	// ---------- Panels (same XML policy elements as the GTK/Preferences UI) ----------

	void SetupEditors ()
	{
		cmEditor.Header = CmHeader!; cmEditor.UseBullets = CmUseBullets!; cmEditor.IndentEntries = CmIndentEntries!;
		cmEditor.Indent = CmIndent!; cmEditor.LineSep = CmLineSep!; cmEditor.OneLine = CmOneLine!;
		cmEditor.MsgNewLine = CmMsgNewLine!; cmEditor.IncludeDirs = CmIncludeDirs!; cmEditor.Wrap = CmWrap!;
		cmEditor.Preview = CmPreview!;
		clEditor.Header = ClHeader!; clEditor.UseBullets = ClUseBullets!; clEditor.IndentEntries = ClIndentEntries!;
		clEditor.Indent = ClIndent!; clEditor.LineSep = ClLineSep!; clEditor.OneLine = ClOneLine!;
		clEditor.MsgNewLine = ClMsgNewLine!; clEditor.IncludeDirs = ClIncludeDirs!; clEditor.Wrap = ClWrap!;
		clEditor.Preview = ClPreview!;
		cmEditor.Hook (() => cmEditor.UpdatePreview ());
		clEditor.Hook (() => clEditor.UpdatePreview ());
		NmAssociate!.IsCheckedChanged += (_, _) => { UpdateNamingEnable (); UpdateNamingPreview (); };
		NmDefaultRoot!.IsCheckedChanged += (_, _) => UpdateNamingPreview ();
		NmFlat!.IsCheckedChanged += (_, _) => UpdateNamingPreview ();
		NmHierarch!.IsCheckedChanged += (_, _) => UpdateNamingPreview ();
		NmResourceCombo!.SelectionChanged += (_, _) => UpdateNamingPreview ();
		MimeAddButton!.Click += OnMimeAdd;
		ClIntegrate!.IsCheckedChanged += (_, _) => UpdateChangeLogEnable ();
		foreach (var rb in new [] { ClModeNone, ClModeNearest, ClModeProjectRoot, ClModeDirectory })
			if (rb is not null)
				rb.IsCheckedChanged += (_, _) => UpdateChangeLogEnable ();
		InsertTemplateButton!.Click += OnInsertTemplate;
	}

	void OnInsertTemplate (object? sender, RoutedEventArgs e)
	{
		if (TemplateCombo?.SelectedItem is ComboBoxItem { Content: string template })
			ShText!.Text = (ShText.Text ?? "") + template;
	}

	// GTK stores the policy properties as attributes; the shell's Preferences
	// dialog uses child elements. Both are read, and both are written so the
	// file stays readable by either UI.
	static string? ReadProp (XElement? el, string name)
		=> (string?)el?.Attribute (name) ?? (string?)el?.Element (name);

	static void WriteProp (XElement el, string name, string value)
	{
		el.SetAttributeValue (name, value);
		el.SetElementValue (name, value);
	}

	void UpdateChangeLogEnable ()
	{
		bool none = ClModeNone!.IsChecked == true;
		ClIntegrate!.IsEnabled = !none;
		ClRequireOnCommit!.IsEnabled = !none && ClIntegrate.IsChecked == true;
	}

	void LoadPanel (string id)
	{
		if (editingSet is null)
			return;
		switch (id) {
			case "DefaultDotNetNamingPolicies": {
				var el = editingSet.Policy ("DotNetNamingPolicy");
				string assoc = ReadProp (el, "DirectoryNamespaceAssociation") ?? "PrefixedHierarchical";
				string res = ReadProp (el, "ResourceNamePolicy") ?? "FileFormatDefault";
				NmAssociate!.IsChecked = assoc != "None";
				NmDefaultRoot!.IsChecked = assoc is "PrefixedFlat" or "PrefixedHierarchical";
				NmHierarch!.IsChecked = assoc is "Hierarchical" or "PrefixedHierarchical";
				NmFlat!.IsChecked = NmHierarch.IsChecked != true;
				NmResourceCombo!.SelectedIndex = res switch { "FileName" => 1, "MSBuild" => 2, _ => 0 };
				UpdateNamingEnable ();
				UpdateNamingPreview ();
				break;
			}
			case "DefaultStandardHeader": {
				var el = editingSet.Policy ("StandardHeader");
				string include = ReadProp (el, "IncludeInNewFiles") ?? "True";
				ShInclude!.IsChecked = include != "False";
				ShText!.Text = ReadProp (el, "Text") ?? "";
				break;
			}
			case "CodeFormattingPolicies": {
				var el = editingSet.Policy ("TextStylePolicy");
				string tabs = ReadProp (el, "TabsToSpaces") ?? "False";
				bool tabsToSpaces = tabs == "True";
				CfIndentSpaces!.IsChecked = tabsToSpaces;
				CfIndentTabs!.IsChecked = !tabsToSpaces;
				CfIndentWidth!.Text = (ReadProp (el, "IndentWidth") ?? "4");
				CfTabWidth!.Text = (ReadProp (el, "TabWidth") ?? "4");
				CfFileWidth!.Text = (ReadProp (el, "FileWidth") ?? "120");
				CfRemoveTrailing!.IsChecked = ReadProp (el, "RemoveTrailingWhitespace") == "True";
				CfNoTabsAfterNonTabs!.IsChecked = ReadProp (el, "NoTabsAfterNonTabs") == "True";
				BuildMimeRows ();
				break;
			}
			case "VersionControlGeneral": {
				var cs = NormalizeAttributes (editingSet.Policy ("VersionControlPolicy")?.Element ("CommitMessageStyle"));
				cmEditor.Load (cs, "", "", 2);
				break;
			}
			case "DefaultChangeLogIntegration": {
				var policy = editingSet.Policy ("ChangeLogPolicy");
				switch (ReadProp (policy, "UpdateMode") ?? "None") {
				case "Nearest": ClModeNearest!.IsChecked = true; break;
				case "ProjectRoot": ClModeProjectRoot!.IsChecked = true; break;
				case "Directory": ClModeDirectory!.IsChecked = true; break;
				default: ClModeNone!.IsChecked = true; break;
				}
				string vcs = ReadProp (policy, "VcsIntegration") ?? "Enabled";
				ClIntegrate!.IsChecked = vcs != "None";
				ClRequireOnCommit!.IsChecked = vcs == "RequireEntry";
				UpdateChangeLogEnable ();
				clEditor.Load (NormalizeAttributes (policy?.Element ("MessageStyle")),
					"${Date:yyyy-MM-dd}  ${AuthorName}  <${AuthorEmail}>\n\n", "\t", 0);
				break;
			}
		}
	}

	void UpdateNamingEnable ()
	{
		bool on = NmAssociate!.IsChecked == true;
		NmDefaultRoot!.IsEnabled = on;
		NmFlat!.IsEnabled = on;
		NmHierarch!.IsEnabled = on;
	}

	void UpdateNamingPreview ()
	{
		var root = new TreeViewItem { Header = GettextService.T ("Project") };
		if (NmAssociate!.IsChecked != true) {
			root.Items.Add (new TreeViewItem { Header = "MyProject" });
		} else {
			var folder = new TreeViewItem { Header = "MyProject/Source" };
			string ns = NmDefaultRoot!.IsChecked == true ? "MyProject" : "Source";
			if (NmHierarch!.IsChecked == true)
				ns += ".Nested";
			folder.Items.Add (new TreeViewItem { Header = ns + ".MyClass" });
			root.Items.Add (folder);
		}
		NmPreview!.Items.Clear ();
		NmPreview.Items.Add (root);
	}

	static XElement NormalizeAttributes (XElement? source)
	{
		var el = source is null ? new XElement ("Policy") : new XElement (source);
		foreach (var attr in el.Attributes ().ToList ())
			if (attr.Name != "scope" && el.Element (attr.Name) is null)
				el.Add (new XElement (attr.Name, attr.Value));
		return el;
	}

	static void CopyChildrenToAttributes (XElement el)
	{
		foreach (var child in el.Elements ())
			el.SetAttributeValue (child.Name, child.Value);
	}

	static string MimePolicyName (string mime) => mime switch {
		"text/x-csharp" => "CSharpFormattingPolicy",
		"application/xml" => "XmlFormattingPolicy",
		"text/x-fsharp" => "FSharpFormattingPolicy",
		_ => "TextStylePolicy",
	};

	void BuildMimeRows ()
	{
		mimeRows.Clear ();
		MimeRows!.Children.Clear ();
		var policies = editingSet!.ScopedPolicies.ToList ();
		if (policies.Count == 0) {
			foreach (var mime in new [] { "text/plain", "text/x-csharp", "application/xml" })
				AddMimeRow (mime, "System Default");
			return;
		}
		foreach (var p in policies) {
			string mime = (string?)p.Attribute ("scope") ?? "";
			string selection = (string?)p.Attribute ("policy") ?? "Custom";
			AddMimeRow (mime, selection);
		}
	}

	void AddMimeRow (string mime, string selection)
	{
		var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 6 };
		row.Children.Add (new TextBlock { Text = mime, Width = 220, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
		var combo = new ComboBox { Width = 180, Tag = mime };
		combo.Items.Add ("System Default");
		combo.Items.Add ("Custom");
		foreach (var ps in sets.OrderBy (p => p.Name, StringComparer.CurrentCulture))
			if (ps != currentSet)
				combo.Items.Add (ps.Name);
		combo.SelectedItem = combo.Items.Contains (selection) ? selection : "Custom";
		row.Children.Add (combo);
		var remove = new Button { Content = "Remove" };
		remove.Click += (_, _) => {
			mimeRows.RemoveAll (r => r.Mime == mime);
			MimeRows!.Children.Remove (row);
			editingSet!.ScopedPolicies
				.Where (p => (string?)p.Attribute ("scope") == mime)
				.ToList ().ForEach (p => p.Remove ());
		};
		row.Children.Add (remove);
		MimeRows!.Children.Add (row);
		mimeRows.Add ((mime, combo));
	}

	void OnMimeAdd (object? sender, RoutedEventArgs e)
	{
		string mime = MimeNewBox!.Text?.Trim () ?? "";
		if (mime.Length == 0 || mimeRows.Any (r => r.Mime == mime))
			return;
		AddMimeRow (mime, "System Default");
		MimeNewBox.Text = "";
	}

	void StoreMimeRows ()
	{
		foreach (var (mime, combo) in mimeRows) {
			string selection = combo.SelectedItem as string ?? "System Default";
			if (selection == "System Default") {
				editingSet!.ScopedPolicies
					.Where (p => (string?)p.Attribute ("scope") == mime)
					.ToList ().ForEach (p => p.Remove ());
				continue;
			}
			var pol = editingSet!.EnsureScopedPolicy (MimePolicyName (mime), mime);
			pol.SetAttributeValue ("policy", selection);
			if (selection == "Custom" && !pol.Elements ().Any ()) {
				WriteProp (pol, "TabsToSpaces", CfIndentSpaces!.IsChecked == true ? "True" : "False");
				WriteProp (pol, "IndentWidth", CfIndentWidth!.Text?.Trim () ?? "4");
			}
		}
	}

	void StorePanel (string id)
	{
		if (editingSet is null)
			return;
		switch (id) {
			case "DefaultDotNetNamingPolicies": {
				string assoc = "None";
				if (NmAssociate!.IsChecked == true)
					assoc = NmHierarch!.IsChecked == true
						? (NmDefaultRoot!.IsChecked == true ? "PrefixedHierarchical" : "Hierarchical")
						: (NmDefaultRoot!.IsChecked == true ? "PrefixedFlat" : "Flat");
				string res = NmResourceCombo!.SelectedIndex switch { 1 => "FileName", 2 => "MSBuild", _ => "FileFormatDefault" };
				var el = editingSet.EnsurePolicy ("DotNetNamingPolicy");
				WriteProp (el, "DirectoryNamespaceAssociation", assoc);
				WriteProp (el, "ResourceNamePolicy", res);
				break;
			}
			case "DefaultStandardHeader": {
				var el = editingSet.EnsurePolicy ("StandardHeader");
				WriteProp (el, "Text", ShText!.Text ?? "");
				WriteProp (el, "IncludeInNewFiles", ShInclude!.IsChecked == true ? "True" : "False");
				break;
			}
			case "CodeFormattingPolicies": {
				var el = editingSet.EnsurePolicy ("TextStylePolicy");
				WriteProp (el, "TabsToSpaces", CfIndentSpaces!.IsChecked == true ? "True" : "False");
				WriteProp (el, "IndentWidth", CfIndentWidth!.Text?.Trim () ?? "4");
				WriteProp (el, "TabWidth", CfTabWidth!.Text?.Trim () ?? "4");
				WriteProp (el, "FileWidth", CfFileWidth!.Text?.Trim () ?? "120");
				WriteProp (el, "RemoveTrailingWhitespace", CfRemoveTrailing!.IsChecked == true ? "True" : "False");
				WriteProp (el, "NoTabsAfterNonTabs", CfNoTabsAfterNonTabs!.IsChecked == true ? "True" : "False");
				StoreMimeRows ();
				break;
			}
			case "VersionControlGeneral": {
				var el = editingSet.EnsurePolicy ("VersionControlPolicy");
				el.SetElementValue ("CommitMessageStyle", null);
				var style = cmEditor.BuildElement ("CommitMessageStyle");
				CopyChildrenToAttributes (style);
				el.Add (style);
				break;
			}
			case "DefaultChangeLogIntegration": {
				string mode = ClModeNearest!.IsChecked == true ? "Nearest"
					: ClModeProjectRoot!.IsChecked == true ? "ProjectRoot"
					: ClModeDirectory!.IsChecked == true ? "Directory" : "None";
				string vcs = ClRequireOnCommit!.IsChecked == true ? "RequireEntry"
					: ClIntegrate!.IsChecked == true ? "Enabled" : "None";
				var el = editingSet.EnsurePolicy ("ChangeLogPolicy");
				WriteProp (el, "UpdateMode", mode);
				WriteProp (el, "VcsIntegration", vcs);
				el.SetElementValue ("MessageStyle", null);
				var style = clEditor.BuildElement ("MessageStyle");
				CopyChildrenToAttributes (style);
				el.Add (style);
				break;
			}
		}
	}

	void StoreAllPanels ()
	{
		foreach (var id in new [] { "DefaultDotNetNamingPolicies", "DefaultStandardHeader", "CodeFormattingPolicies", "VersionControlGeneral", "DefaultChangeLogIntegration" })
			StorePanel (id);
	}

	// ---------- Policy-set list ----------

	void FillPolicySets ()
	{
		loading = true;
		int current = PoliciesCombo!.SelectedIndex;
		PoliciesCombo.Items.Clear ();
		sets.Sort ((a, b) => string.Compare (a.Name, b.Name, StringComparison.CurrentCulture));
		foreach (var ps in sets)
			PoliciesCombo.Items.Add (new ComboBoxItem { Content = ps.Name ?? "" });
		if (sets.Count == 0) {
			PoliciesCombo.Items.Add (new ComboBoxItem { Content = GettextService.T ("No Selection") });
			PoliciesCombo.SelectedIndex = 0;
			loading = false;
			PoliciesCombo.IsEnabled = DeleteButton!.IsEnabled = false;
			AddNewItem!.IsEnabled = AddFromFileItem!.IsEnabled = true;
			ExportToFileItem!.IsEnabled = ExportToProjectItem!.IsEnabled = AddFromProjectItem!.IsEnabled = false;
			currentSet = null;
			return;
		}
		PoliciesCombo.SelectedIndex = current < 0 ? 0 : Math.Min (current, sets.Count - 1);
		loading = false;
		PoliciesCombo.IsEnabled = DeleteButton!.IsEnabled = true;
		ExportToFileItem!.IsEnabled = true;
		ExportToProjectItem!.IsEnabled = AddFromProjectItem!.IsEnabled = solutionPaths.Count > 0;
		currentSet = sets [PoliciesCombo.SelectedIndex];
		editingSet!.CopyFrom (currentSet);
		LoadPanel (SectionTree?.SelectedItem is TreeViewItem { Tag: SectionNode n } ? n.Id : "DefaultDotNetNamingPolicies");
	}

	void OnPolicyChanged (object? sender, SelectionChangedEventArgs e)
	{
		if (loading || PoliciesCombo?.SelectedIndex < 0 || PoliciesCombo.SelectedIndex >= sets.Count)
			return;
		if (currentSet is not null) {
			StoreAllPanels ();
			currentSet.CopyFrom (editingSet!);
		}
		currentSet = sets [PoliciesCombo.SelectedIndex];
		editingSet!.CopyFrom (currentSet);
		LoadPanel (SectionTree?.SelectedItem is TreeViewItem { Tag: SectionNode n } ? n.Id : "DefaultDotNetNamingPolicies");
		MainWindow.Instance?.Output ($"[policies] selected={currentSet.Name}");
	}

	string GetUnusedName (string name)
	{
		string final = name;
		int n = 1;
		while (sets.Any (ps => ps.Name == final))
			final = name + ++n;
		return final;
	}

	async void OnDelete (object? sender, RoutedEventArgs e)
	{
		if (currentSet is null)
			return;
		var dlg = new ConfirmDialog (GettextService.T ("Delete Policy"),
			GettextService.T ("Are you sure you want to delete the policy '{0}'?", currentSet.Name));
		if (await dlg.ShowDialog<bool> (this)) {
			sets.Remove (currentSet);
			currentSet = null;
			FillPolicySets ();
			MainWindow.Instance?.Output ("[policies] deleted");
		}
	}

	async void OnAddNew (object? sender, RoutedEventArgs e)
	{
		var dlg = new NewPolicySetDialog (sets);
		if (await dlg.ShowDialog<bool> (this)) {
			string name = GetUnusedName (dlg.PolicyName);
			var pset = new PolicySetModel { Name = name };
			if (dlg.SourceSet is { } src)
				pset.CopyFrom (src);
			pset.Name = name;
			sets.Add (pset);
			FillPolicySets ();
			PoliciesCombo!.SelectedIndex = sets.IndexOf (pset);
			MainWindow.Instance?.Output ($"[policies] added={pset.Name}");
		}
	}

	async void OnAddFromFile (object? sender, RoutedEventArgs e)
	{
		var files = await StorageProvider.OpenFilePickerAsync (new Avalonia.Platform.Storage.FilePickerOpenOptions {
			Title = GettextService.T ("Select Policy File"),
			AllowMultiple = false,
		});
		if (files.Count == 0)
			return;
		try {
			var pset = PolicySetModel.Load (files [0].Path.LocalPath);
			if (string.IsNullOrEmpty (pset.Name))
				pset.Name = Path.GetFileNameWithoutExtension (files [0].Name);
			pset.Name = GetUnusedName (pset.Name);
			sets.Add (pset);
			FillPolicySets ();
			PoliciesCombo!.SelectedIndex = sets.IndexOf (pset);
			MainWindow.Instance?.Output ($"[policies] imported file={pset.Name}");
		} catch (Exception ex) {
			MainWindow.Instance?.Output ($"[policies] load failed: {ex.Message}");
		}
	}

	async void OnAddFromProject (object? sender, RoutedEventArgs e)
	{
		var dlg = new ImportProjectPolicyDialog (solutionPaths);
		if (await dlg.ShowDialog<bool> (this)) {
			string name = GetUnusedName (dlg.PolicyName);
			var pset = new PolicySetModel { Name = name };
			if (dlg.SelectedPolicies is { } src)
				pset.CopyFrom (src);
			pset.Name = name;
			sets.Add (pset);
			FillPolicySets ();
			PoliciesCombo!.SelectedIndex = sets.IndexOf (pset);
			MainWindow.Instance?.Output ($"[policies] imported project={pset.Name}");
		}
	}

	async void OnExportToFile (object? sender, RoutedEventArgs e)
	{
		if (currentSet is null)
			return;
		var file = await StorageProvider.SaveFilePickerAsync (new Avalonia.Platform.Storage.FilePickerSaveOptions {
			Title = GettextService.T ("Select Policy File"),
			SuggestedFileName = (currentSet.Id ?? currentSet.Name ?? "Policy") + ".mdpolicy",
		});
		if (file is null)
			return;
		try {
			currentSet.Save (file.Path.LocalPath);
			MainWindow.Instance?.Output ($"[policies] exported={file.Name}");
		} catch (Exception ex) {
			MainWindow.Instance?.Output ($"[policies] save failed: {ex.Message}");
		}
	}

	async void OnExportToProject (object? sender, RoutedEventArgs e)
	{
		if (currentSet is null)
			return;
		var dlg = new ProjectSelectorDialog (solutionPaths);
		if (await dlg.ShowDialog<bool> (this) && dlg.SelectedItem is { } project) {
			var target = Path.Combine (Path.GetDirectoryName (project)!, (currentSet.Id ?? currentSet.Name ?? "Policy") + ".mdpolicy");
			currentSet.Save (target);
			MainWindow.Instance?.Output ($"[policies] applied to={dlg.SelectedName} file={Path.GetFileName (target)}");
		}
	}

	// ---------- OK / Apply (legacy ApplyChanges) ----------

	void ApplyChanges ()
	{
		StoreAllPanels ();
		if (currentSet is not null && PoliciesCombo?.SelectedIndex >= 0 && sets.Count > 0)
			sets [PoliciesCombo.SelectedIndex].CopyFrom (editingSet!);

		PolicySetModel.SaveUserSets (sets);
		foreach (var former in originalFiles.Keys.Where (p => !sets.Contains (p)))
			if (originalFiles.TryGetValue (former, out var file) && File.Exists (file))
				File.Delete (file);
		MainWindow.Instance?.Output ($"[policies] saved sets={sets.Count}");
	}

	void OnOk (object? sender, RoutedEventArgs e)
	{
		ApplyChanges ();
		Close ();
	}

	void OnCancel (object? sender, RoutedEventArgs e) => Close ();

	// ---------- QA oracle ----------

	public string QaDump ()
	{
		var lines = new List<string> {
			$"dialog=Policies qa={qaMode} sets={sets.Count} current={currentSet?.Name ?? "(none)"}",
			"sections=" + string.Join (",", BuildSectionsCore ().SelectMany (c => c.Children).Select (s => s.Id)),
			"icons=" + string.Join (",", BuildSectionsCore ().SelectMany (c => c.Children).Select (s => s.Icon + ":" + (IconService.GetImage (s.Icon) is not null))),
		};
		foreach (var ps in sets.OrderBy (p => p.Name, StringComparer.CurrentCulture))
			lines.Add ($"set name={ps.Name} id={ps.Id} policies={ps.PolicyCount}");
		return string.Join (Environment.NewLine, lines);
	}

	public string QaExercise ()
	{
		int before = sets.Count;
		var probe = new PolicySetModel { Name = GetUnusedName ("QaProbe") };
		sets.Add (probe);
		FillPolicySets ();
		sets.Remove (probe);
		FillPolicySets ();
		return $"qa-exercise before={before} after={sets.Count} dump={QaDump ()}";
	}

	/// <summary>Deterministically exercises all four ported policy dialogs
	/// against a fixture solution under ~/opencode, without touching user sets.</summary>
	public string QaExerciseAll ()
	{
		var lines = new List<string> ();
		string root = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), "opencode", "policies_qa_fixture");
		Directory.CreateDirectory (root);
		string sln = Path.Combine (root, "QaSolution.sln");
		string csproj = Path.Combine (root, "QaProject.csproj");
		string policyFile = Path.Combine (root, "QaProject.mdpolicy");
		File.WriteAllText (sln, "Microsoft Visual Studio Solution File, Format Version 12.00\n");
		File.WriteAllText (csproj, "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
		var fixture = new PolicySetModel { Name = "QaFixture", Id = "QaFixture" };
		fixture.SetPolicy ("TextStylePolicy", new XElement ("TabsToSpaces", "True"), new XElement ("IndentWidth", "4"));
		fixture.Save (policyFile);

		var newSet = new NewPolicySetDialog (sets);
		newSet.QaSet ("QaNew", 0);
		lines.Add (newSet.QaDump ());

		var import = new ImportProjectPolicyDialog (new [] { sln });
		import.QaSet ("QaImport", 0, 0);
		lines.Add (import.QaDump ());

		var selector = new ProjectSelectorDialog (new [] { sln });
		selector.QaSelect (0, 0);
		lines.Add (selector.QaDump ());

		IEnumerable<PolicySetModel> candidates = sets.Count > 0 ? sets : new [] { fixture };
		var apply = new ApplyPolicyDialog (candidates);
		apply.QaSetSet (0);
		lines.Add ("apply-set " + apply.QaDump ());
		apply.QaSetFile (policyFile);
		lines.Add ("apply-file " + apply.QaDump ());

		var export = new ExportProjectPolicyDialog (fixture, "QaExport");
		export.QaSetCustom ("QaExportNamed");
		lines.Add ("export-custom " + export.QaDump ());
		export.QaSetFile (Path.Combine (root, "exported.mdpolicy"));
		lines.Add ("export-file " + export.QaDump ());

		var confirm = new ConfirmDialog ("QaTitle", "QaMessage");
		lines.Add (confirm.QaDump ());
		confirm.Close ();
		lines.Add (QaPanels ());
		return string.Join (Environment.NewLine, lines);
	}

	/// <summary>Exercises every policy panel and dumps the resulting XML shape.</summary>
	public string QaPanels ()
	{
		var backup = editingSet!.Clone ();
		try {
			NmAssociate!.IsChecked = true;
			NmDefaultRoot!.IsChecked = true;
			NmHierarch!.IsChecked = true;
			NmResourceCombo!.SelectedIndex = 2;
			ShowPanel ("CodeFormattingPolicies", "Code Formatting");
			AddMimeRow ("text/x-csharp", "Custom");
			ShInclude!.IsChecked = false;
			ShText!.Text = "// QA header";
			CfIndentSpaces!.IsChecked = true;
			CfIndentWidth!.Text = "3";
			CfTabWidth!.Text = "5";
			CfFileWidth!.Text = "100";
			CfRemoveTrailing!.IsChecked = true;
			CfNoTabsAfterNonTabs!.IsChecked = true;
			CmHeader!.Text = "QA:\\tcommit";
			CmUseBullets!.IsChecked = true;
			CmIndent!.IsChecked = true;
			ClModeDirectory!.IsChecked = true;
			ClIntegrate!.IsChecked = true;
			ClRequireOnCommit!.IsChecked = true;
			ClHeader!.Text = "QA change";
			StoreAllPanels ();
			var lines = new List<string> {
				$"panel-buttons bottom-grid={OkButton?.Parent is Avalonia.Controls.Panel} icon={HeaderIcon?.Source is not null} mime-rows={mimeRows.Count}",
			};
			foreach (var name in new [] { "DotNetNamingPolicy", "StandardHeader", "TextStylePolicy", "VersionControlPolicy", "ChangeLogPolicy" }) {
				var el = editingSet.Policy (name);
				lines.Add ($"panel-policy {name} attrs={el?.Attributes ().Count () ?? -1} children={el?.Elements ().Count () ?? -1}");
			}
			string xml = editingSet.ToXml ();
			lines.Add ("panel-xml=" + xml.Replace ("\"", "'"));
			return string.Join (Environment.NewLine, lines);
		} finally {
			editingSet.CopyFrom (backup);
		}
	}
}
