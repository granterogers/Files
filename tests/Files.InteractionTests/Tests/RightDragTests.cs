// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml.Linq;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Files.InteractionTests.Tests
{
	[TestClass]
	public sealed class RightDragTests
	{
		[TestMethod]
		public void ExplicitRightDragChoices()
		{
			var root = Path.Combine(TestHelper.TestDataRootPath, $"RightDrag-{Guid.NewGuid():N}");
			var target = Path.Combine(root, "Destination");
			Directory.CreateDirectory(target);
			foreach (var name in new[] { "CancelSource", "EscapeSource", "CopySource", "MoveSource", "LinkSource" })
			{
				Directory.CreateDirectory(Path.Combine(root, name));
				File.WriteAllText(Path.Combine(root, name, "contents.txt"), name);
			}

			bool completed = false;
			try
			{
				TestHelper.NavigateToPath(root);
				RightClickFolder("CancelSource");
				TestHelper.WaitForElementByName("Open in new tab");
				TestHelper.SendEscKey();
				TestHelper.WaitUntilElementGoneByName("Open in new tab");

				Drag("CancelSource");
				AssertUntouched(root, target, "CancelSource");
				TestHelper.InvokeButtonByName("Cancel");
				Thread.Sleep(400);
				AssertUntouched(root, target, "CancelSource");

				Drag("EscapeSource");
				TestHelper.SendEscKey();
				Thread.Sleep(400);
				AssertUntouched(root, target, "EscapeSource");
				Assert.AreEqual(0, Directory.GetFileSystemEntries(target).Length, "Cancellation must leave the destination completely empty.");

				Drag("CopySource");
				AssertUntouched(root, target, "CopySource");
				TestHelper.InvokeButtonByName("Copy to Destination");
				WaitFor(() => File.Exists(Path.Combine(target, "CopySource", "contents.txt")), "copy destination");
				Assert.AreEqual("CopySource", File.ReadAllText(Path.Combine(target, "CopySource", "contents.txt")));
				Assert.IsTrue(File.Exists(Path.Combine(root, "CopySource", "contents.txt")));

				Drag("MoveSource");
				AssertUntouched(root, target, "MoveSource");
				TestHelper.InvokeButtonByName("Move to Destination");
				WaitFor(() => !Directory.Exists(Path.Combine(root, "MoveSource")) && File.Exists(Path.Combine(target, "MoveSource", "contents.txt")), "move destination");
				Assert.AreEqual("MoveSource", File.ReadAllText(Path.Combine(target, "MoveSource", "contents.txt")));

				Drag("LinkSource");
				AssertUntouched(root, target, "LinkSource");
				TestHelper.InvokeButtonByName("Create link in Destination");
				WaitFor(() => Directory.GetFiles(target, "*.lnk").Length == 1, "shortcut creation");
				Assert.IsTrue(File.Exists(Path.Combine(root, "LinkSource", "contents.txt")));
				Assert.IsFalse(Directory.Exists(Path.Combine(target, "LinkSource")));
				completed = true;
			}
			catch
			{
				CaptureDiagnostics("right-drag-failure");
				throw;
			}
			finally
			{
				// On failure leave the UI intact for diagnostics; session/job cleanup closes Files.
				if (completed)
				{
					TestHelper.SendEscKey();
					TestHelper.InvokeButtonById("Home");
				}
			}
		}

		private static void CaptureDiagnostics(string name)
		{
			var dir = Environment.GetEnvironmentVariable("FILES_TEST_DIAGNOSTICS_DIR") ?? Path.GetTempPath();
			try { SessionManager.Session.GetScreenshot().SaveAsFile(Path.Combine(dir, name + ".png")); } catch (Exception) { }
			try { File.WriteAllText(Path.Combine(dir, name == "right-drag-failure" ? "right-drag-ui.xml" : name + ".xml"), SessionManager.Session.PageSource); } catch (Exception) { }
		}

		// WinAppDriver can find a WinUI item by name yet return HTTP 500 from
		// /element/{id}/location. Its page source still exposes the item's visible
		// screen rectangle. Use the exact, unique ItemName TextBlock rather than
		// hard-coded coordinates or the centre of the full details row.
		private static (int X, int Y) GetFolderPoint(string name)
		{
			var deadline = DateTime.UtcNow.AddSeconds(20);
			while (DateTime.UtcNow < deadline)
			{
				var source = XDocument.Parse(SessionManager.Session.PageSource);
				var matches = source.Descendants("Text")
					.Where(e => (string)e.Attribute("AutomationId") == "ItemName" &&
						(string)e.Attribute("Name") == name &&
						(string)e.Attribute("IsOffscreen") == "False" &&
						(string)e.Attribute("IsEnabled") == "True")
					.ToArray();
				if (matches.Length == 1)
				{
					var item = matches[0];
					if (int.TryParse((string)item.Attribute("x"), out int x) &&
						int.TryParse((string)item.Attribute("y"), out int y) &&
						int.TryParse((string)item.Attribute("width"), out int width) &&
						int.TryParse((string)item.Attribute("height"), out int height) &&
						width > 0 && height > 0)
						return (x + width / 2, y + height / 2);
				}
				Thread.Sleep(200);
			}
			throw new TimeoutException($"No unique visible rectangle for fixture folder '{name}'.");
		}

		private static unsafe void EnsureFilesForeground()
		{
			var handle = Environment.GetEnvironmentVariable("FILES_TEST_WINDOW_HANDLE")
				?? SessionManager.Session.CurrentWindowHandle;
			var expected = new IntPtr(Convert.ToInt64(handle, 16));
			WaitFor(() => new IntPtr(PInvoke.GetForegroundWindow().Value) == expected, "Files main window to be foreground");
		}

		private static void RightClickFolder(string name)
		{
			var (x, y) = GetFolderPoint(name);
			EnsureFilesForeground();
			Console.WriteLine($"Right click on '{name}' at ({x}, {y}).");
			MoveMouse(x, y);
			Thread.Sleep(150);
			SendMouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTDOWN);
			try { Thread.Sleep(100); }
			finally { SendMouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTUP); }
		}

		private static void Drag(string name)
		{
			var (x, y) = GetFolderPoint(name);
			var (targetX, targetY) = GetFolderPoint("Destination");
			EnsureFilesForeground();
			Console.WriteLine($"Right drag from ({x}, {y}) to ({targetX}, {targetY}).");
			MoveMouse(x, y);
			Thread.Sleep(150);
			SendMouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTDOWN);
			try
			{
				Thread.Sleep(150);
				MoveMouse(x + 12, y);
				Thread.Sleep(350);
				for (var i = 1; i <= 6; i++)
				{
					MoveMouse(x + 12 + (targetX - x - 12) * i / 6, y + (targetY - y) * i / 6);
					Thread.Sleep(80);
				}
				Thread.Sleep(450);
			}
			finally
			{
				SendMouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTUP);
			}
			TestHelper.WaitForElementByName("Copy to Destination");
			TestHelper.WaitForElementByName("Move to Destination");
			TestHelper.WaitForElementByName("Create link in Destination");
			if (name == "CopySource") CaptureDiagnostics("right-drag-menu");
		}

		private static unsafe void MoveMouse(int x, int y)
		{
			int width = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN);
			int height = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSCREEN);
			Assert.IsTrue(width > 1 && height > 1);
			Assert.IsTrue(x >= 0 && x < width && y >= 0 && y < height, $"Input point ({x}, {y}) is outside the primary desktop.");
			INPUT input = default;
			input.type = INPUT_TYPE.INPUT_MOUSE;
			input.Anonymous.mi.dx = (int)Math.Round(x * 65535.0 / (width - 1));
			input.Anonymous.mi.dy = (int)Math.Round(y * 65535.0 / (height - 1));
			input.Anonymous.mi.dwFlags = MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE;
			Assert.AreEqual(1u, PInvoke.SendInput(1, &input, sizeof(INPUT)));
		}

		private static unsafe void SendMouse(MOUSE_EVENT_FLAGS flags)
		{
			INPUT input = default;
			input.type = INPUT_TYPE.INPUT_MOUSE;
			input.Anonymous.mi.dwFlags = flags;
			Assert.AreEqual(1u, PInvoke.SendInput(1, &input, sizeof(INPUT)));
		}

		private static void AssertUntouched(string root, string target, string name)
		{
			Assert.AreEqual(name, File.ReadAllText(Path.Combine(root, name, "contents.txt")));
			Assert.IsFalse(Directory.Exists(Path.Combine(target, name)));
		}

		private static void WaitFor(Func<bool> condition, string description)
		{
			var deadline = DateTime.UtcNow.AddSeconds(20);
			while (!condition() && DateTime.UtcNow < deadline)
				Thread.Sleep(200);
			Assert.IsTrue(condition(), $"Timed out waiting for {description}.");
		}
	}
}
