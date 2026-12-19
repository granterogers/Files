// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.IO;
using System.Threading;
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

			TestHelper.NavigateToPath(root);
			try
			{
				TestHelper.ContextClickElementByName("CancelSource");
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
			}
			catch
			{
				try { SessionManager.Session.GetScreenshot().SaveAsFile(Path.Combine(Path.GetTempPath(), "right-drag-failure.png")); } catch (Exception) { }
				try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "right-drag-ui.xml"), SessionManager.Session.PageSource); } catch (Exception) { }
				throw;
			}
			finally
			{
				TestHelper.SendEscKey();
				TestHelper.InvokeButtonById("Home");
			}
		}

		private static void Drag(string name)
		{
			var source = TestHelper.GetElementByName(name);
			var destination = TestHelper.GetElementByName("Destination");
			var x = source.Location.X + source.Size.Width / 2;
			var y = source.Location.Y + source.Size.Height / 2;
			var targetX = destination.Location.X + destination.Size.Width / 2;
			var targetY = destination.Location.Y + destination.Size.Height / 2;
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
		}

		private static unsafe void MoveMouse(int x, int y)
		{
			int width = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN);
			int height = PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSCREEN);
			Assert.IsTrue(width > 1 && height > 1);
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
