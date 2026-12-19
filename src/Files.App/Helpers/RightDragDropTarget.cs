// Copyright (c) Files Community
// Licensed under the MIT License.

using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using System.IO;
using System.Text;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Files.App.Helpers
{
	internal static class RightDragDropTarget
	{
		internal static bool IsRightDrag(DataPackageView? data)
			=> data is not null && data.Contains(RightDragSession.DataFormat);

		internal static async Task<string?> ReadTokenAsync(DataPackageView data)
		{
			try
			{
				var value = await data.GetDataAsync(RightDragSession.DataFormat);
				if (value is string token && token.Length == 32)
					return token;
				if (value is not IRandomAccessStream stream || stream.Size != 32)
					return null;
				using var reader = new DataReader(stream.GetInputStreamAt(0));
				return await reader.LoadAsync(32) == 32 ? reader.ReadString(32) : null;
			}
			catch (Exception ex)
			{
				App.Logger.LogDebug(ex, "Unable to read right-drag token.");
				return null;
			}
		}

		internal static void SetToken(DataPackage data, string token)
			=> data.SetData(RightDragSession.DataFormat, new MemoryStream(Encoding.UTF8.GetBytes(token)).AsRandomAccessStream());

		internal static bool IsOrdinaryPath(string? path)
		{
			// The initial implementation excludes virtual locations, UNC and device paths.
			if (string.IsNullOrEmpty(path) || path.Length < 3 || !char.IsAsciiLetter(path[0]) ||
				path[1] != ':' || path[2] != '\\' || !Path.IsPathFullyQualified(path))
				return false;
			try
			{
				var fullPath = Path.GetFullPath(path);
				return string.Equals(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(fullPath), StringComparison.OrdinalIgnoreCase) &&
					!path.Split('\\').Contains("$Recycle.Bin", StringComparer.OrdinalIgnoreCase);
			}
			catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
			{
				return false;
			}
		}

		internal static bool CanDrop(IReadOnlyList<string>? paths, string? destination)
			=> paths is { Count: > 0 } && IsOrdinaryPath(destination) &&
				paths.All(IsOrdinaryPath) && Directory.Exists(destination) &&
				!paths.Any(path => string.Equals(Path.GetDirectoryName(path)?.TrimEnd('\\'), destination!.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) &&
				!paths.ContainsDestinationOrAncestor(destination);

		private static bool HasNoReparsePoints(string path)
		{
			try
			{
				for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
				{
					if (File.GetAttributes(current).HasFlag(System.IO.FileAttributes.ReparsePoint))
						return false;
				}
				return true;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
			{
				return false;
			}
		}

		internal static async Task ChooseAndExecuteAsync(FrameworkElement anchor, Point position,
			IReadOnlyList<string> paths, string destination, IShellPage shellPage, Func<bool> isCurrent)
		{
			if (!isCurrent() || !CanDrop(paths, destination))
				return;

			var name = Path.GetFileName(destination.TrimEnd('\\'));
			var choice = await RightDropChoiceFlyout.ChooseAsync(anchor, position,
				string.IsNullOrEmpty(name) ? destination : name,
				DataPackageOperation.Copy | DataPackageOperation.Move | DataPackageOperation.Link);

			if (choice is not (DataPackageOperation.Copy or DataPackageOperation.Move or DataPackageOperation.Link) ||
				!isCurrent() || !CanDrop(paths, destination) || !HasNoReparsePoints(destination) || !paths.All(HasNoReparsePoints))
				return;

			// Resolve every item afresh; never perform a partial operation on a stale selection.
			var items = new List<IStorageItem>(paths.Count);
			foreach (var path in paths)
			{
				if (VirtualStorageItem.FromPath(path) is not { } item)
					return;
				items.Add(item);
			}
			var package = new DataPackage();
			package.SetStorageItems(items, false);
			var view = package.GetView();
			// The existing drag pipeline may filter unavailable items; check the entire snapshot first.
			var resolved = (await FilesystemHelpers.GetDraggedStorageItems(view)).Select(item => item.Path).ToArray();
			if (resolved.Length != paths.Count || !new HashSet<string>(resolved, StringComparer.OrdinalIgnoreCase).SetEquals(paths) ||
				!isCurrent() || !CanDrop(paths, destination))
				return;

			await shellPage.FilesystemHelpers.PerformOperationTypeAsync(choice.Value, view, destination, true, true);
			await shellPage.RefreshIfNoWatcherExistsAsync();
		}
	}
}
