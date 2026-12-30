// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;
using System.Diagnostics;
using System.Security.Principal;
using System.Linq;
using System.Runtime.InteropServices;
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
			// UIA reports physical coordinates. Scope PMv2 awareness to this
			// synchronous test thread; never change the VM's display settings.
			var previous = SetThreadDpiAwarenessContext(new IntPtr(-4));
			Assert.AreNotEqual(IntPtr.Zero, previous, "Cannot enter per-monitor-v2 DPI context; no test input sent.");
			try
			{
				Console.WriteLine($"DPI-aware primary screen: {PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN)}x{PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSCREEN)}.");
				AssertNativeTestTokens();
				RunChoices();
			}
			finally
			{
				SetThreadDpiAwarenessContext(previous);
			}
		}

		[DllImport("user32.dll", SetLastError = true)]
		private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

		[DllImport("user32.dll", SetLastError = true)]
		private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
		[DllImport("advapi32.dll", SetLastError = true)]
		private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
		[DllImport("advapi32.dll", SetLastError = true)]
		private static extern bool GetTokenInformation(IntPtr token, int kind, IntPtr info, uint length, out uint required);
		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern bool CloseHandle(IntPtr handle);

		private static void AssertNativeTestTokens()
		{
			EnsureFilesForeground();
			var handle = Environment.GetEnvironmentVariable("FILES_TEST_WINDOW_HANDLE") ?? SessionManager.Session.CurrentWindowHandle;
			var hwnd = new IntPtr(Convert.ToInt64(handle, 16));
			Assert.AreNotEqual(0u, GetWindowThreadProcessId(hwnd, out var pid), "Cannot identify session window.");
			using var app = Process.GetProcessById(checked((int)pid));
			using var worker = Process.GetCurrentProcess();
			Assert.AreEqual(worker.SessionId, app.SessionId, "Worker and app are not on the same desktop session.");
			VerifyMediumToken(worker, "worker");
			VerifyMediumToken(app, "Files");
		}

		private static void VerifyMediumToken(Process process, string label)
		{
			Assert.IsTrue(OpenProcessToken(process.Handle, 8, out var token), "Cannot open token for " + label);
			IntPtr elevation = IntPtr.Zero, integrity = IntPtr.Zero;
			try
			{
				elevation = ReadToken(token, 20);
				integrity = ReadToken(token, 25);
				var elevated = Marshal.ReadInt32(elevation);
				var sid = new SecurityIdentifier(Marshal.ReadIntPtr(integrity));
				var rid = int.Parse(sid.Value.Split('-').Last());
				using var identity = new WindowsIdentity(token);
				using var current = WindowsIdentity.GetCurrent();
				Assert.AreEqual(current.User?.Value, identity.User?.Value, "Unexpected token owner");
				Console.WriteLine($"{label} TokenElevation={elevated}; integrity RID={rid}; session={process.SessionId}");
				Assert.AreEqual(0, elevated, label + " is not non-elevated; no native drag input sent.");
				Assert.AreEqual(8192, rid, label + " is not medium integrity; no native drag input sent.");
			}
			finally
			{
				if (elevation != IntPtr.Zero) Marshal.FreeHGlobal(elevation);
				if (integrity != IntPtr.Zero) Marshal.FreeHGlobal(integrity);
				CloseHandle(token);
			}
		}

		private static IntPtr ReadToken(IntPtr token, int kind)
		{
			GetTokenInformation(token, kind, IntPtr.Zero, 0, out var length);
			Assert.IsTrue(length > 0, "Missing token information size.");
			var buffer = Marshal.AllocHGlobal(checked((int)length));
			if (!GetTokenInformation(token, kind, buffer, length, out _))
			{
				Marshal.FreeHGlobal(buffer);
				throw new InvalidOperationException("Cannot read token info.");
			}
			return buffer;
		}

		private static void RunChoices()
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
				AssertSelectedFolder("CancelSource");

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
				ConfirmFixtureOperation(root, target, "CopySource", "Copy");
				WaitFor(() => HasExactContents(Path.Combine(target, "CopySource", "contents.txt"), "CopySource"), "complete copy destination contents");
				Assert.IsTrue(File.Exists(Path.Combine(root, "CopySource", "contents.txt")));

				Drag("MoveSource");
				AssertUntouched(root, target, "MoveSource");
				TestHelper.InvokeButtonByName("Move to Destination");
				ConfirmFixtureOperation(root, target, "MoveSource", "Move");
				WaitFor(() => !Directory.Exists(Path.Combine(root, "MoveSource")) &&
					HasExactContents(Path.Combine(target, "MoveSource", "contents.txt"), "MoveSource"), "complete move destination contents");

				Drag("LinkSource");
				AssertUntouched(root, target, "LinkSource");
				TestHelper.InvokeButtonByName("Create link in Destination");
				WaitFor(() => Directory.GetFiles(target, "*.lnk").Length == 1, "shortcut creation");
				Assert.IsTrue(File.Exists(Path.Combine(root, "LinkSource", "contents.txt")));
				Assert.IsFalse(Directory.Exists(Path.Combine(target, "LinkSource")));
				AssertShortcutTargets(target, Path.Combine(root, "LinkSource"));
				Console.WriteLine("VERIFIED: single folder copy, move, shortcut target, Cancel and Escape.");

				RunBatchChoice("Copy");
				RunBatchChoice("Move");
				RunBatchChoice("Link");
				RunInvalidDrops();
				RunSplitPaneChoices();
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

		// Use separate roots per operation: a conflict cannot silently turn a copy
		// or move into a rename/overwrite. Never touch a path outside the job fixtures.
		private static void RunBatchChoice(string operation)
		{
			var root = Path.Combine(TestHelper.TestDataRootPath, $"RightDrag-Batch-{operation}-{Guid.NewGuid():N}");
			var target = Path.Combine(root, "Destination");
			const string folder = "Batch folder";
			const string file = "Batch file";
			const string sentinel = "Unselected";
			Directory.CreateDirectory(target);
			Directory.CreateDirectory(Path.Combine(root, folder));
			File.WriteAllText(Path.Combine(root, folder, "contents.txt"), folder);
			File.WriteAllText(Path.Combine(root, file), file);
			File.WriteAllText(Path.Combine(root, sentinel), sentinel);
			TestHelper.NavigateToPath(root);

			void AssertOriginals()
			{
				Assert.AreEqual(folder, File.ReadAllText(Path.Combine(root, folder, "contents.txt")));
				Assert.AreEqual(file, File.ReadAllText(Path.Combine(root, file)));
				Assert.AreEqual(sentinel, File.ReadAllText(Path.Combine(root, sentinel)));
				Assert.AreEqual(0, Directory.GetFileSystemEntries(target).Length, "No transfer is permitted before an explicit choice.");
			}

			SelectPair(folder, file);
			Drag(folder);
			AssertOriginals();
			if (operation == "Copy")
			{
				CaptureDiagnostics("right-drag-multiple");
				TestHelper.InvokeButtonByName("Cancel");
				Thread.Sleep(400);
				AssertOriginals();
				Console.WriteLine("VERIFIED: mixed file/folder selection cancelled without changes.");
				SelectPair(folder, file);
				Drag(folder);
				AssertOriginals();
			}

			if (operation == "Link")
			{
				TestHelper.InvokeButtonByName("Create link in Destination");
				WaitFor(() => Directory.GetFiles(target, "*.lnk").Length == 2, "two shortcuts");
				AssertShortcutTargets(target, Path.Combine(root, folder), Path.Combine(root, file));
				Assert.AreEqual(folder, File.ReadAllText(Path.Combine(root, folder, "contents.txt")));
				Assert.AreEqual(file, File.ReadAllText(Path.Combine(root, file)));
			}
			else
			{
				TestHelper.InvokeButtonByName(operation + " to Destination");
				ConfirmFixtureOperation(root, target, new[] { folder, file }, operation, AssertOriginals);
				WaitFor(() => HasExactContents(Path.Combine(target, folder, "contents.txt"), folder) &&
					HasExactContents(Path.Combine(target, file), file) &&
					(operation != "Move" || (!Directory.Exists(Path.Combine(root, folder)) && !File.Exists(Path.Combine(root, file)))), "complete batch contents " + operation);
				if (operation == "Copy")
				{
					Assert.AreEqual(folder, File.ReadAllText(Path.Combine(root, folder, "contents.txt")));
					Assert.AreEqual(file, File.ReadAllText(Path.Combine(root, file)));
				}
			}
			Assert.AreEqual(2, Directory.GetFileSystemEntries(target).Length, "Only the selected pair may be transferred.");
			Assert.AreEqual(sentinel, File.ReadAllText(Path.Combine(root, sentinel)));
			Console.WriteLine($"VERIFIED: mixed file/folder {operation}; unselected item unchanged.");
		}

		private static void AssertShortcutTargets(string target, params string[] expected)
		{
			var links = Directory.GetFiles(target, "*.lnk");
			Assert.AreEqual(expected.Length, links.Length);
			object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", throwOnError: true));
			try
			{
				var actual = links.Select(path =>
				{
					// Read the existing .lnk through the Windows Shell; never save or launch it.
					object shortcut = ((dynamic)shell).CreateShortcut(path);
					try { return (string)((dynamic)shortcut).TargetPath; }
					finally { Marshal.FinalReleaseComObject(shortcut); }
				}).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
				Assert.IsTrue(expected.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
					.SequenceEqual(actual, StringComparer.OrdinalIgnoreCase), "Shortcut targets do not exactly match the fixture sources.");
			}
			finally { Marshal.FinalReleaseComObject(shell); }
		}

		private static void RunInvalidDrops()
		{
			var root = Path.Combine(TestHelper.TestDataRootPath, $"RightDrag-Invalid-{Guid.NewGuid():N}");
			var target = Path.Combine(root, "Destination");
			Directory.CreateDirectory(target);
			Directory.CreateDirectory(Path.Combine(root, "Source"));
			File.WriteAllText(Path.Combine(root, "Source", "contents.txt"), "Source");
			File.WriteAllText(Path.Combine(root, "Not a folder"), "Not a folder");
			TestHelper.NavigateToPath(root);
			foreach (var invalidTarget in new[] { "Not a folder", "Source" })
			{
				PerformDrag("Source", invalidTarget);
				// Allow the asynchronous native drop and deferred chooser to settle.
				var until = DateTime.UtcNow.AddSeconds(2);
				do
				{
					var xml = XDocument.Parse(SessionManager.Session.PageSource);
					Assert.IsFalse(xml.Descendants().Any(e =>
					{
						var name = (string)e.Attribute("Name") ?? string.Empty;
						return (string)e.Attribute("IsOffscreen") == "False" &&
							(name.StartsWith("Copy to ", StringComparison.Ordinal) || name.StartsWith("Move to ", StringComparison.Ordinal) ||
							 name.StartsWith("Create link in ", StringComparison.Ordinal));
					}), "An invalid destination must not display the right-drag chooser.");
					Thread.Sleep(200);
				} while (DateTime.UtcNow < until);
				AssertUntouched(root, target, "Source");
				Assert.AreEqual("Not a folder", File.ReadAllText(Path.Combine(root, "Not a folder")));
				Assert.AreEqual(0, Directory.GetFileSystemEntries(target).Length);
				Assert.AreEqual(3, Directory.GetFileSystemEntries(root).Length);
				TestHelper.SendEscKey();
				Console.WriteLine($"VERIFIED: invalid right drop onto '{invalidTarget}' left all fixtures unchanged.");
			}
		}

		// Open a fixture folder in the same window's secondary pane. The true
		// destination is a child that cannot appear in the primary directory,
		// so simultaneously visible source/destination rectangles prove a split.
		private static void RunSplitPaneChoices()
		{
			var root = Path.Combine(TestHelper.TestDataRootPath, $"RightDrag-Panes-{Guid.NewGuid():N}");
			var otherPane = Path.Combine(root, "OpenSecondPane");
			var target = Path.Combine(otherPane, "Destination");
			Directory.CreateDirectory(target);
			foreach (var source in new[] { "PaneCancel", "PaneCopy", "PaneMove", "PaneLink" })
			{
				Directory.CreateDirectory(Path.Combine(root, source));
				File.WriteAllText(Path.Combine(root, source, "contents.txt"), source);
			}
			TestHelper.NavigateToPath(root);
			RightClickFolder("OpenSecondPane");
			TestHelper.WaitForElementByName("Open in new pane");
			TestHelper.InvokeButtonByName("Open in new pane");
			TestHelper.WaitForElementByName("Split vertically");
			TestHelper.InvokeButtonByName("Split vertically");
			var sourcePoint = GetFolderPoint("PaneCancel");
			var destinationPoint = GetFolderPoint("Destination");
			Assert.AreNotEqual(sourcePoint, destinationPoint, "Both pane coordinates must be distinct.");
			EnsureFilesForeground();
			CaptureDiagnostics("right-drag-split-panes");

			Drag("PaneCancel");
			AssertUntouched(root, target, "PaneCancel");
			CaptureDiagnostics("right-drag-split-menu");
			TestHelper.InvokeButtonByName("Cancel");
			Thread.Sleep(400);
			AssertUntouched(root, target, "PaneCancel");
			Assert.AreEqual(0, Directory.GetFileSystemEntries(target).Length);

			Drag("PaneCopy");
			AssertUntouched(root, target, "PaneCopy");
			TestHelper.InvokeButtonByName("Copy to Destination");
			ConfirmFixtureOperation(root, target, "PaneCopy", "Copy");
			WaitFor(() => HasExactContents(Path.Combine(target, "PaneCopy", "contents.txt"), "PaneCopy"), "complete split-pane copy contents");
			Assert.AreEqual("PaneCopy", File.ReadAllText(Path.Combine(root, "PaneCopy", "contents.txt")));

			Drag("PaneMove");
			AssertUntouched(root, target, "PaneMove");
			TestHelper.InvokeButtonByName("Move to Destination");
			ConfirmFixtureOperation(root, target, "PaneMove", "Move");
			WaitFor(() => !Directory.Exists(Path.Combine(root, "PaneMove")) &&
				HasExactContents(Path.Combine(target, "PaneMove", "contents.txt"), "PaneMove"), "complete split-pane move contents");

			Drag("PaneLink");
			AssertUntouched(root, target, "PaneLink");
			TestHelper.InvokeButtonByName("Create link in Destination");
			WaitFor(() => Directory.GetFiles(target, "*.lnk").Length == 1, "split-pane shortcut");
			AssertShortcutTargets(target, Path.Combine(root, "PaneLink"));
			Assert.AreEqual("PaneLink", File.ReadAllText(Path.Combine(root, "PaneLink", "contents.txt")));
			Assert.AreEqual("PaneCancel", File.ReadAllText(Path.Combine(root, "PaneCancel", "contents.txt")));
			Assert.AreEqual(3, Directory.GetFileSystemEntries(target).Length);
			Console.WriteLine("VERIFIED: same-window split-pane Cancel, Copy, Move and exact shortcut target.");

			// Close only the active pane using Files' own default command.
			EnsureFilesForeground();
			TestHelper.SendKeyCombination(VIRTUAL_KEY.VK_CONTROL, VIRTUAL_KEY.VK_MENU, VIRTUAL_KEY.VK_W);
			TestHelper.NavigateToPath(root);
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
			EnsureFilesForeground();
			AssertCursorAt(x, y);
			SendMouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTDOWN);
			try { Thread.Sleep(100); }
			finally { SendMouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTUP); }
		}

		private static void AssertSelectedFolder(string name) => AssertSelectedItems(name);

		private static void AssertSelectedItems(params string[] names)
		{
			var source = XDocument.Parse(SessionManager.Session.PageSource);
			var selected = source.Descendants("ListItem")
				.Where(item => (string)item.Attribute("IsSelected") == "True")
				.SelectMany(item => item.Descendants("Text")
					.Where(text => (string)text.Attribute("AutomationId") == "ItemName"))
				.Select(text => (string)text.Attribute("Name")).ToArray();
			Console.WriteLine($"UIA selected items: {string.Join(", ", selected)}.");
			Assert.IsTrue(names.OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(selected.OrderBy(x => x, StringComparer.Ordinal)),
				$"Expected only '{string.Join(", ", names)}' selected; actual: {string.Join(", ", selected)}.");
		}

		private static void SelectPair(string first, string second)
		{
			LeftClickItem(first);
			AssertSelectedItems(first);
			SendControlKey(false);
			try { LeftClickItem(second); }
			finally { SendControlKey(true); }
			AssertSelectedItems(first, second);
		}

		private static void LeftClickItem(string name)
		{
			var (x, y) = GetFolderPoint(name);
			EnsureFilesForeground();
			MoveMouse(x, y);
			EnsureFilesForeground();
			AssertCursorAt(x, y);
			SendMouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTDOWN);
			try { Thread.Sleep(100); }
			finally { SendMouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP); }
			Thread.Sleep(300);
		}

		private static unsafe void SendControlKey(bool release)
		{
			if (!release) EnsureFilesForeground();
			INPUT input = default;
			input.type = INPUT_TYPE.INPUT_KEYBOARD;
			input.Anonymous.ki.wVk = VIRTUAL_KEY.VK_CONTROL;
			if (release) input.Anonymous.ki.dwFlags = KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP;
			Assert.AreEqual(1u, PInvoke.SendInput(1, &input, sizeof(INPUT)));
		}

		private static void PerformDrag(string name, string destination)
		{
			var (x, y) = GetFolderPoint(name);
			var (targetX, targetY) = GetFolderPoint(destination);
			EnsureFilesForeground();
			Console.WriteLine($"Right drag from ({x}, {y}) to ({targetX}, {targetY}).");
			MoveMouse(x, y);
			Thread.Sleep(150);
			EnsureFilesForeground();
			AssertCursorAt(x, y);
			SendMouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTDOWN);
			try
			{
				Thread.Sleep(150);
				MoveMouse(x + 20, y);
				Thread.Sleep(350);
				for (var i = 1; i <= 6; i++)
				{
					MoveMouse(x + 20 + (targetX - x - 20) * i / 6, y + (targetY - y) * i / 6);
					Thread.Sleep(80);
				}
				Thread.Sleep(450);
				AssertCursorAt(targetX, targetY);
			}
			finally
			{
				SendMouse(MOUSE_EVENT_FLAGS.MOUSEEVENTF_RIGHTUP);
			}
		}

		private static void Drag(string name)
		{
			PerformDrag(name, "Destination");
			TestHelper.WaitForElementByName("Copy to Destination");
			TestHelper.WaitForElementByName("Move to Destination");
			TestHelper.WaitForElementByName("Create link in Destination");
			if (name == "CopySource") CaptureDiagnostics("right-drag-menu");
		}

		[StructLayout(LayoutKind.Sequential)]
		private struct PhysicalPoint
		{
			public int X;
			public int Y;
		}

		[DllImport("user32.dll", SetLastError = true)]
		[return: MarshalAs(UnmanagedType.Bool)]
		private static extern bool GetPhysicalCursorPos(out PhysicalPoint point);

		private static unsafe void MoveMouse(int x, int y)
		{
			// The calling test thread is PMv2-aware, so screen dimensions are
			// physical pixels. Send actual mouse-movement packets during the drag.
			int width = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN);
			int height = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSCREEN);
			Assert.IsTrue(width > 1 && height > 1 && x >= 0 && x < width && y >= 0 && y < height,
				$"UIA point ({x}, {y}) outside DPI-aware primary screen {width}x{height}.");
			INPUT input = default;
			input.type = INPUT_TYPE.INPUT_MOUSE;
			input.Anonymous.mi.dx = (int)((x + 0.5) * 65536.0 / width);
			input.Anonymous.mi.dy = (int)((y + 0.5) * 65536.0 / height);
			input.Anonymous.mi.dwFlags = MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE;
			Assert.AreEqual(1u, PInvoke.SendInput(1, &input, sizeof(INPUT)));
			Thread.Sleep(30);
			AssertCursorAt(x, y);
		}

		private static void AssertCursorAt(int x, int y)
		{
			Assert.IsTrue(GetPhysicalCursorPos(out var actual), $"Could not read physical cursor position; Win32 error {Marshal.GetLastWin32Error()}.");
			Console.WriteLine($"Physical cursor: expected ({x}, {y}); actual ({actual.X}, {actual.Y}).");
			Assert.IsTrue(Math.Abs(actual.X - x) <= 1 && Math.Abs(actual.Y - y) <= 1,
				"Cursor is not over the verified UI Automation point; no further drag input.");
		}

		private static unsafe void SendMouse(MOUSE_EVENT_FLAGS flags)
		{
			INPUT input = default;
			input.type = INPUT_TYPE.INPUT_MOUSE;
			input.Anonymous.mi.dwFlags = flags;
			Assert.AreEqual(1u, PInvoke.SendInput(1, &input, sizeof(INPUT)));
		}

		// Files retains its normal confirmation dialog for Copy and Move.
		// Confirm only the exact, visible, non-conflicting test fixture operation.
		// Do not change any confirmation settings or accept arbitrary dialogs.
		private static void ConfirmFixtureOperation(string root, string target, string sourceName, string operation)
			=> ConfirmFixtureOperation(root, target, new[] { sourceName }, operation, () => AssertUntouched(root, target, sourceName));

		private static void ConfirmFixtureOperation(string root, string target, string[] sourceNames, string operation, Action assertUntouched)
		{
			var deadline = DateTime.UtcNow.AddSeconds(20);
			while (DateTime.UtcNow < deadline)
			{
				XDocument source;
				try { source = XDocument.Parse(SessionManager.Session.PageSource); }
				catch (OpenQA.Selenium.UnknownErrorException ex) when (
					ex.Message.Contains("status code 500", StringComparison.OrdinalIgnoreCase) && DateTime.UtcNow < deadline)
				{
					// WinAppDriver can transiently fail /source while a WinUI
					// confirmation opens. Retry only this read, never a click.
					Console.WriteLine("Transient HTTP 500 reading confirmation UI; retrying read only.");
					Thread.Sleep(300);
					continue;
				}
				var dialogs = source.Descendants("Window")
					.Where(e => (string)e.Attribute("Name") == operation + (sourceNames.Length == 1 ? " item" : " items") &&
						(string)e.Attribute("IsModal") == "True" &&
						(string)e.Attribute("IsOffscreen") == "False").ToArray();
				if (dialogs.Length == 1)
				{
					var dialog = dialogs[0];
					var texts = dialog.Descendants("Text").Select(e => (string)e.Attribute("Name")).ToArray();
					var buttons = source.Descendants("Button")
						.Where(e => (string)e.Attribute("AutomationId") == "PrimaryButton" &&
							(string)e.Attribute("IsEnabled") == "True" &&
							(string)e.Attribute("IsOffscreen") == "False").ToArray();
					Assert.IsTrue(sourceNames.All(texts.Contains) && texts.Contains(Path.GetFileName(root)) &&
						texts.Contains(Path.GetFileName(target)), "Confirmation does not identify the intended fixture paths.");
					Assert.IsTrue(buttons.Length == 1 && buttons[0].Ancestors().Contains(dialog) &&
						(string)buttons[0].Attribute("Name") == operation, "Unexpected file-operation confirmation button.");
					assertUntouched();
					Console.WriteLine($"Confirmed exact {operation} fixture dialog for {string.Join(", ", sourceNames)} -> Destination.");
					TestHelper.InvokeButtonById("PrimaryButton");
					return;
				}
				Thread.Sleep(200);
			}
			throw new TimeoutException($"No verified {operation} confirmation for {string.Join(", ", sourceNames)}; no confirmation sent.");
		}

		private static void AssertUntouched(string root, string target, string name)
		{
			Assert.AreEqual(name, File.ReadAllText(Path.Combine(root, name, "contents.txt")));
			Assert.IsFalse(Directory.Exists(Path.Combine(target, name)));
		}

		// A destination entry can exist while the shell still holds it open.
		// Poll read-only exact contents under the existing deadline, without
		// retrying the operation or accepting missing/partial data.
		private static bool HasExactContents(string path, string expected)
		{
			try { return File.ReadAllText(path) == expected; }
			catch (FileNotFoundException) { return false; }
			catch (DirectoryNotFoundException) { return false; }
			catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33) { return false; }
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
