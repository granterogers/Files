// Copyright (c) Files Community
// Licensed under the MIT License.
using OpenQA.Selenium;
using OpenQA.Selenium.Appium;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;

namespace Files.InteractionTests.Tests
{
	[TestClass]
	public sealed class IndependentSidebarTests
	{
		[TestMethod]
		public void OppositeFocusNavigationAndSelection()
		{
			var suffix = Guid.NewGuid().ToString("N")[..8];
			var root = Path.Combine(TestHelper.TestDataRootPath, "Sidebar-" + suffix);
			var names = new[] { "A-" + suffix, "B-" + suffix, "C-" + suffix, "D-" + suffix };
			var markers = new[] { "MarkerA-" + suffix, "MarkerB-" + suffix, "MarkerC-" + suffix, "MarkerD-" + suffix };
			var rootMarker = "RootMarker-" + suffix;
			Directory.CreateDirectory(Path.Combine(root, rootMarker));
			for (int i = 0; i < names.Length; i++)
				Directory.CreateDirectory(Path.Combine(root, names[i], markers[i]));
			try
			{
				TestHelper.NavigateToPath(root);
				foreach (var name in names)
				{
					TestHelper.ContextClickElement(UniqueFixture(name));
					TestHelper.InvokeButtonByName("Pin to Sidebar");
					Wait(() => VisibleSidebarRows(name).Length == 1, "new pinned fixture");
				}

				TestHelper.InvokeButtonById("SettingsButton");
				TestHelper.InvokeButtonByName("Appearance");
				var toggle = WaitToggle();
				Assert.IsTrue(IsOff(toggle), "Independent sidebar must default off.");
				toggle.Click();
				Wait(() => !IsOff(WaitToggle()), "setting enabled");
				// Settings occupies the current tab. Leave it through a pinned folder, then go up.
				// The address-bar helper can report an entered path before navigation commits.
				TestHelper.InvokeButtonByName(names[1]);
				UniqueFixture(markers[1]);
				TestHelper.InvokeButtonById("Up");
				UniqueFixture(rootMarker);
				TestHelper.ContextClickElement(UniqueFixture(names[1]));
				TestHelper.InvokeButtonByName("Open in new pane");
				TestHelper.InvokeButtonByName("Split vertically");
				AssertPanes(rootMarker, markers[1], "initial split");
				UniqueFixture(markers[1]).Click();
				ClickSidebar(names[0], false);
				AssertPanes(markers[0], markers[1], "left sidebar while right active");
				UniqueFixture(markers[0]).Click();
				ClickSidebar(names[2], true);
				AssertPanes(markers[0], markers[2], "right sidebar while left active");
				AssertSelection(names[0], names[2]);
				UniqueFixture(markers[2]).Click();
				ClickSidebar(names[3], false);
				AssertPanes(markers[3], markers[2], "repeat left navigation");
				AssertSelection(names[3], names[2]);

				// Context menus must follow the clicked sidebar, not the previously focused pane.
				UniqueFixture(markers[3]).Click();
				TestHelper.ContextClickElement(SidebarRow(names[0], true));
				TestHelper.WaitForElementByName("Unpin from Sidebar");
				Capture("right-sidebar-context-menu");
				TestHelper.InvokeButtonByName("Open in other pane");
				AssertPanes(markers[0], markers[2], "right sidebar context opens in left pane");
				AssertSelection(names[0], names[2]);

				UniqueFixture(markers[2]).Click();
				TestHelper.ContextClickElement(SidebarRow(names[1], false));
				TestHelper.WaitForElementByName("Unpin from Sidebar");
				Capture("left-sidebar-context-menu");
				TestHelper.InvokeButtonByName("Open in other pane");
				AssertPanes(markers[0], markers[1], "left sidebar context opens in right pane");
				AssertSelection(names[0], names[1]);
				Capture("independent-sidebar-pass");
			}
			catch { Capture("independent-sidebar-failure"); throw; }
		}

		private static XElement[] VisibleRows(XDocument document, string name, string automationId)
			=> document.Descendants().Where(e => (string)e.Attribute("Name") == name &&
				(string)e.Attribute("AutomationId") == automationId && (string)e.Attribute("IsOffscreen") == "False").ToArray();
		private static XDocument Page() => XDocument.Parse(SessionManager.Session.PageSource);
		private static int X(XElement element) => int.Parse((string)element.Attribute("x"));
		private static int Width(XElement element) => int.Parse((string)element.Attribute("width"));
		private static bool Visible(XElement element) => (string)element.Attribute("IsOffscreen") == "False" && Width(element) > 0;
		private static XElement[] VisibleSidebarRows(string name) => Page().Descendants("ListItem")
			.Where(e => (string)e.Attribute("Name") == name && Visible(e) &&
				e.Ancestors().Any(a => (string)a.Attribute("Name") == "Sidebar pane"))
			.OrderBy(X).ToArray();
		private static AppiumElement UniqueFixture(string name)
		{
			AppiumElement found = null;
			Wait(() => {
				var rows = SessionManager.Session.FindElements(By.XPath($"//Text[@AutomationId='ItemName' and @Name='{name}' and @IsOffscreen='False']"));
				if (rows.Count != 1) return false;
				found = rows[0];
				return true;
			}, "unique visible fixture " + name);
			return found;
		}
		private static void ClickSidebar(string name, bool right)
			=> SidebarRow(name, right).Click();

		private static AppiumElement SidebarRow(string name, bool right)
		{
			Wait(() => VisibleSidebarRows(name).Length == 2, "two visible sidebar rows for " + name);
			var rows = VisibleSidebarRows(name);
			Assert.IsTrue(X(rows[0]) + Width(rows[0]) < X(rows[1]), "Sidebar bounds overlap.");
			var position = X(rows[right ? 1 : 0]);
			var controls = SessionManager.Session.FindElements(By.XPath($"//ListItem[@Name='{name}' and @IsOffscreen='False' and @x='{position}'][ancestor::*[@Name='Sidebar pane']]"));
			Assert.AreEqual(1, controls.Count, "Exact sidebar row identity is ambiguous.");
			return controls[0];
		}
		private static void AssertPanes(string left, string right, string label)
		{
			Wait(() => {
				var page = Page();
				var l = VisibleRows(page, left, "ItemName");
				var r = VisibleRows(page, right, "ItemName");
				return l.Length == 1 && r.Length == 1 && X(l[0]) + Width(l[0]) < X(r[0]);
			}, label);
			Console.WriteLine($"Verified: {label}: {left} | {right}");
		}
		private static void AssertSelection(string left, string right)
		{
			Wait(() => {
				var l = VisibleSidebarRows(left);
				var r = VisibleSidebarRows(right);
				return l.Length == 2 && r.Length == 2 &&
					(string)l[0].Attribute("IsSelected") == "True" && (string)l[1].Attribute("IsSelected") == "False" &&
					(string)r[0].Attribute("IsSelected") == "False" && (string)r[1].Attribute("IsSelected") == "True";
			}, "independent selected sidebar rows");
		}
		private static AppiumElement WaitToggle()
		{
			AppiumElement found = null;
			Wait(() => {
				var candidates = SessionManager.Session.FindElements(MobileBy.Name("Independent navigation sidebars"))
					.Where(e => string.Equals(e.GetAttribute("IsTogglePatternAvailable"), "True", StringComparison.OrdinalIgnoreCase)).ToArray();
				if (candidates.Length != 1) return false;
				found = candidates[0];
				return true;
			}, "unique Appearance toggle");
			return found;
		}
		private static bool IsOff(AppiumElement toggle)
		{
			var state = toggle.GetAttribute("Toggle.ToggleState");
			if (state == "0" || string.Equals(state, "Off", StringComparison.OrdinalIgnoreCase)) return true;
			if (state == "1" || string.Equals(state, "On", StringComparison.OrdinalIgnoreCase)) return false;
			throw new InvalidOperationException("Unknown toggle state: " + state);
		}
		private static void Wait(Func<bool> check, string description)
		{
			var until = DateTime.UtcNow.AddSeconds(30);
			do
			{
				try { if (check()) return; }
				catch (WebDriverException) { }
				Thread.Sleep(250);
			} while (DateTime.UtcNow < until);
			Assert.Fail("Timed out: " + description);
		}
		private static void Capture(string label)
		{
			var dir = Environment.GetEnvironmentVariable("FILES_TEST_DIAGNOSTICS_DIR") ?? Path.GetTempPath();
			try { Directory.CreateDirectory(dir); SessionManager.Session.GetScreenshot().SaveAsFile(Path.Combine(dir, label + ".png")); } catch { }
			try { File.WriteAllText(Path.Combine(dir, label + ".xml"), SessionManager.Session.PageSource); } catch { }
		}
	}
}
