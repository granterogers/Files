// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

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
			SessionManager.Session.ExecuteScript("windows: clickAndDrag", new Dictionary<string, object>
			{
				["startElementId"] = source.Id,
				["endElementId"] = destination.Id,
				["button"] = "right",
				["durationMs"] = 1000,
			});
			TestHelper.WaitForElementByName("Copy to Destination");
			TestHelper.WaitForElementByName("Move to Destination");
			TestHelper.WaitForElementByName("Create link in Destination");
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
