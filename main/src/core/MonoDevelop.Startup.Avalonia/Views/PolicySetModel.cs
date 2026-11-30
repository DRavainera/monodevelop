using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace MonoDevelop.AvaloniaShell.Views;

/// <summary>
/// Avalonia-shell policy-set model. It reads/writes the *.mdpolicy.xml shape used
/// by MonoDevelop.Core.PolicyService without depending on Mono.Addins (the shell
/// does not initialise the add-in engine). Policy properties are attributes in
/// the GTK persistence format; unknown attributes and child elements are kept
/// verbatim so opening OK never destroys data authored by the GTK UI.
/// </summary>
public sealed class PolicySetModel
{
	public string Name { get; set; } = "";
	public string Id { get; set; } = "";
	public bool Visible { get; set; } = true;
	public XElement Policies { get; } = new ("PolicySet");

	public PolicySetModel Clone ()
	{
		var p = new PolicySetModel { Name = Name, Id = Id, Visible = Visible };
		p.Policies.ReplaceNodes (new XElement (Policies));
		return p;
	}

	public void CopyFrom (PolicySetModel other)
	{
		Name = other.Name;
		Id = other.Id;
		Visible = other.Visible;
		Policies.ReplaceNodes (new XElement (other.Policies));
	}

	/// <summary>Returns a policy element from the effective (possibly unwrapped) container.</summary>
	XElement? FindPolicy (string name)
	{
		var nested = Policies.Element ("PolicySet");
		var scope = nested ?? Policies;
		var el = scope.Element (name);
		if (el is not null)
			return el;
		return scope.Elements ().FirstOrDefault (e => e.Name.LocalName == name || e.Attribute ("type")?.Value == name);
	}

	public XElement? Policy (string name) => FindPolicy (name);

	/// <summary>Returns child policy elements, unwrapping the legacy nested
	/// &lt;PolicySet&gt; container written by earlier Avalonia-shell builds.</summary>
	IEnumerable<XElement> PolicyChildren ()
	{
		var nested = Policies.Element ("PolicySet");
		return nested is null ? Policies.Elements () : nested.Elements ();
	}

	/// <summary>Updates only the supplied attributes/children of a policy,
	/// preserving every other property and the policy's scope/inheritance attrs.</summary>
	public void UpdatePolicy (string name, params XAttribute[] attributes)
	{
		var el = FindPolicy (name);
		if (el is null) {
			el = new XElement (name);
			(Policies.Element ("PolicySet") ?? Policies).Add (el);
		}
		foreach (var attr in attributes)
			el.SetAttributeValue (attr.Name, attr.Value);
	}

	public int PolicyCount => PolicyChildren ().Count ();

	public IEnumerable<XElement> ScopedPolicies => PolicyChildren ().Where (e => e.Attribute ("scope") is not null);

	public XElement EnsureScopedPolicy (string name, string scope)
	{
		var el = ScopedPolicies.FirstOrDefault (e => e.Name.LocalName == name && (string?)e.Attribute ("scope") == scope);
		if (el is not null)
			return el;
		el = new XElement (name, new XAttribute ("scope", scope));
		(Policies.Element ("PolicySet") ?? Policies).Add (el);
		return el;
	}

	public XElement EnsurePolicy (string name)
	{
		var el = FindPolicy (name);
		if (el is not null)
			return el;
		el = new XElement (name);
		var nested = Policies.Element ("PolicySet");
		(nested ?? Policies).Add (el);
		return el;
	}

	public void SetPolicy (string name, params XElement[] values)
	{
		var el = FindPolicy (name);
		if (el is null) {
			el = new XElement (name);
			(Policies.Element ("PolicySet") ?? Policies).Add (el);
		}
		foreach (var value in values) {
			var existing = el.Element (value.Name);
			if (existing is null)
				el.Add (new XElement (value));
			else
				existing.ReplaceWith (new XElement (value));
		}
	}

	public void RemovePolicy (string name) => FindPolicy (name)?.Remove ();

	public void Save (string file)
	{
		var ps = new XElement ("PolicySet", new XAttribute ("name", Name), new XAttribute ("id", Id));
		ps.Add (PolicyChildren ());
		var root = new XElement ("Policies", ps);
		Directory.CreateDirectory (Path.GetDirectoryName (file)!);
		if (File.Exists (file))
			File.Copy (file, file + ".previous", true);
		new XDocument (root).Save (file);
	}

	public static PolicySetModel Load (string file)
	{
		var p = new PolicySetModel ();
		var root = XDocument.Load (file).Root!;
		var ps = root.Name == "PolicySet" ? root : root.Element ("PolicySet");
		if (ps is null)
			return p;
		// The shell wrapped user sets in an extra <PolicySet>; flatten it on load
		// so the next save writes the canonical GTK-compatible shape.
		if (ps.Name == "Policies")
			ps = ps.Element ("PolicySet") ?? ps;
		var nested = ps.Element ("PolicySet");
		if (nested is not null)
			ps = nested;
		p.Name = (string?)ps.Attribute ("name") ?? Path.GetFileNameWithoutExtension (file);
		p.Id = (string?)ps.Attribute ("id") ?? "";
		p.Visible = !bool.TryParse ((string?)ps.Attribute ("visible"), out var vis) || vis;
		var children = ps.Elements ().ToList ();
		// Older shell writes wrapped the set in an extra <PolicySet>; flatten it.
		if (children.Count == 1 && children [0].Name == "PolicySet")
			children = children [0].Elements ().ToList ();
		p.Policies.ReplaceNodes (children);
		return p;
	}

	public string ToXml ()
	{
		var ps = new XElement ("PolicySet", new XAttribute ("name", Name), new XAttribute ("id", Id));
		ps.Add (PolicyChildren ());
		return ps.ToString (SaveOptions.DisableFormatting);
	}

	public static string PoliciesDirectory => Path.Combine (PreferencesDialog.UserDataRoot, "Policies");

	public static List<PolicySetModel> LoadUserSets ()
	{
		var result = new List<PolicySetModel> ();
		if (!Directory.Exists (PoliciesDirectory))
			return result;
		foreach (var file in Directory.GetFiles (PoliciesDirectory, "*.mdpolicy.xml").OrderBy (f => f))
			try { result.Add (Load (file)); } catch { }
		return result;
	}

	public static void SaveUserSets (IEnumerable<PolicySetModel> sets)
	{
		Directory.CreateDirectory (PoliciesDirectory);
		foreach (var p in sets) {
			string id = string.IsNullOrEmpty (p.Id) ? p.Name.Replace (' ', '_') : p.Id;
			p.Save (Path.Combine (PoliciesDirectory, id + ".mdpolicy.xml"));
		}
	}
}
