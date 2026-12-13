using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor.TestTools.TestRunner.Api;

namespace AgentBridge
{
	public static class TestNameResolver
	{
		[Serializable]
		public sealed class CatalogData
		{
			public List<Node> Nodes = new List<Node>();
		}

		[Serializable]
		public sealed class Node
		{
			public string Name;
			public string FullName;
			public string Assembly;
			public bool IsSuite;
			// True when RunState.Explicit is set on this node or any ancestor.
			public bool Explicit;
			public List<string> Ancestors = new List<string>();
			public List<string> Categories = new List<string>();
		}

		public static List<Node> Catalog(ITestAdaptor root)
		{
			var nodes = new List<Node>();
			Collect(root, "", new List<string>(), new List<string>(), false, nodes);
			return nodes;
		}

		// The test-assembly node is "Name.dll" (a path on some versions) before Unity 7 and plain
		// "Name" from Unity 7 on. Only a real .dll suffix is cut: "AgentBridge.ProbeTests" keeps
		// its dotted name instead of losing ".ProbeTests" as an extension.
		public static string AssemblyName(string testAssemblyFullName)
		{
			string name = Path.GetFileName((testAssemblyFullName ?? "").Replace('\\', '/').TrimEnd('/'));
			if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
			return name;
		}

		private static void Collect(ITestAdaptor test, string assembly, List<string> ancestors,
			List<string> categories, bool underExplicit, List<Node> nodes)
		{
			if (test == null) return;
			if (test.IsTestAssembly) assembly = AssemblyName(test.FullName);
			var inherited = new List<string>(categories);
			if (test.Categories != null) inherited.AddRange(test.Categories);
			bool isExplicit = underExplicit || test.RunState == RunState.Explicit;
			nodes.Add(new Node { Name = test.Name, FullName = test.FullName, Assembly = assembly,
				IsSuite = test.IsSuite, Explicit = isExplicit, Ancestors = new List<string>(ancestors), Categories = inherited });
			var parents = new List<string>(ancestors) { test.FullName };
			if (test.HasChildren)
				foreach (ITestAdaptor child in test.Children) Collect(child, assembly, parents, inherited, isExplicit, nodes);
		}

		// A request selects [Explicit] tests only by naming a test or by an including category.
		// Any '!Name' exclusion puts a NotFilter into Unity's AndFilter, and that clears the explicit
		// match of every node, named ones included.
		public static bool SelectsExplicitly(string[] names, string[] categories)
		{
			bool selects = names != null && names.Length > 0;
			foreach (string category in categories ?? new string[0])
			{
				if (IsExclusion(category))
				{
					return false;
				}
				selects = true;
			}
			return selects;
		}

		public static bool IsExclusion(string category)
		{
			return category != null && category.StartsWith("!", StringComparison.Ordinal);
		}

		public static bool TryResolve(List<Node> nodes, string[] names, string[] assemblies, string[] categories,
			out string[] resolved, out string status, out string message)
		{
			var result = new List<string>();
			resolved = new string[0];
			status = null;
			message = null;
			bool selectsExplicit = SelectsExplicitly(names, categories);
			foreach (string name in names ?? new string[0])
			{
				var exact = new List<Node>();
				var shortNames = new List<Node>();
				foreach (Node node in nodes)
				{
					if (!Includes(assemblies, node.Assembly)) continue;
					if (node.FullName == name) exact.Add(node);
					else if (node.Name == name) shortNames.Add(node);
				}
				List<Node> matches = exact.Count > 0 ? exact : shortNames;
				if (matches.Count != 1)
				{
					status = matches.Count == 0 ? "no_tests_matched" : "ambiguous_test_filter";
					var candidates = new List<string>();
					foreach (Node node in matches) candidates.Add(node.FullName + " [" + node.Assembly + "]");
					candidates.Sort(StringComparer.Ordinal);
					message = "--test '" + name + "': " + (matches.Count == 0
						? "no matching test or fixture. Check the full name, --mode and --assembly."
						: "ambiguous; use a full name and, if needed, --assembly: " + string.Join(", ", candidates));
					return false;
				}
				string fullName = matches[0].FullName;
				bool hasCase = nodes.Exists(node => !node.IsSuite && Includes(assemblies, node.Assembly)
					&& (node.FullName == fullName || node.Ancestors.Contains(fullName)) && HasCategory(categories, node.Categories)
					&& (!node.Explicit || selectsExplicit));
				if (!hasCase)
				{
					status = "no_tests_matched";
					message = "--test '" + name + "' has no test cases matching the assembly/category filters.";
					return false;
				}
				if (!result.Contains(fullName)) result.Add(fullName);
			}
			resolved = result.ToArray();
			return true;
		}

		public static List<Node> SelectCases(List<Node> nodes, string[] resolved, string[] assemblies, string[] categories)
		{
			return nodes.FindAll(node => !node.IsSuite && Includes(assemblies, node.Assembly)
				&& HasCategory(categories, node.Categories)
				&& (!node.Explicit || SelectsExplicitly(resolved, categories))
				&& (resolved == null || resolved.Length == 0 || Array.Exists(resolved,
					name => node.FullName == name || node.Ancestors.Contains(name))));
		}

		private static bool Includes(string[] values, string value)
		{
			return values == null || values.Length == 0 || Array.IndexOf(values, value) >= 0;
		}

		// Same as Unity: inclusions are OR-ed, '!Name' exclusions are AND-ed.
		private static bool HasCategory(string[] requested, List<string> categories)
		{
			if (requested == null || requested.Length == 0)
			{
				return true;
			}
			bool hasInclusion = false;
			bool included = false;
			foreach (string category in requested)
			{
				if (IsExclusion(category))
				{
					if (categories.Contains(category.Substring(1)))
					{
						return false;
					}
				}
				else
				{
					hasInclusion = true;
					if (categories.Contains(category))
					{
						included = true;
					}
				}
			}
			return !hasInclusion || included;
		}
	}
}
