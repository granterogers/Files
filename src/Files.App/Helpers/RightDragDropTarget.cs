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
			=> data is not null && (data.Contains(RightDragSession.DataFormat) ||
				data.Properties.ContainsKey(RightDragSession.DataFormat));

		// Within the same XAML island the source DataPackage is also available.
		// Native DataView can omit an app-specific property or custom format.
		internal static DataPackageView? GetRightDragData(DragEventArgs e)
		{
			if (IsRightDrag(e.DataView))
				return e.DataView;
			var localView = e.Data?.GetView();
			return IsRightDrag(localView) ? localView : null;
		}

		internal static async Task<string?> ReadTokenAsync(DataPackageView data)
		{
			try
			{
				if (data.Properties.TryGetValue(RightDragSession.DataFormat, out var marker) &&
					marker is string localToken && localToken.Length == 32)
					return localToken;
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
		{
			// Both forms contain only an opaque, one-time in-process token, never paths.
			data.Properties[RightDragSession.DataFormat] = token;
			data.SetData(RightDragSession.DataFormat, new MemoryStream(Encoding.UTF8.GetBytes(token)).AsRandomAccessStream());
			data.RequestedOperation = DataPackageOperation.Copy; // Transport only.
		}

		internal static bool IsOrdinaryPath(string? path) => RightDragPathPolicy.IsOrdinaryPath(path);

		internal static bool CanDrop(IReadOnlyList<string>? paths, string? destination)
			=> RightDragPathPolicy.CanDrop(paths, destination);

		internal static async Task ChooseAndExecuteAsync(FrameworkElement anchor, Point position,
			IReadOnlyList<string> paths, string destination, IShellPage shellPage, Func<bool> isCurrent)
		{
			if (!isCurrent() || !RightDragPathPolicy.CanExecute(paths, destination))
				return;

			var name = Path.GetFileName(destination.TrimEnd('\\'));
			var choice = await RightDropChoiceFlyout.ChooseAsync(anchor, position,
				string.IsNullOrEmpty(name) ? destination : name,
				DataPackageOperation.Copy | DataPackageOperation.Move | DataPackageOperation.Link);

			if (choice is not (DataPackageOperation.Copy or DataPackageOperation.Move or DataPackageOperation.Link) ||
				!isCurrent() || !RightDragPathPolicy.CanExecute(paths, destination))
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
				!isCurrent() || !RightDragPathPolicy.CanExecute(paths, destination))
				return;

			await shellPage.FilesystemHelpers.PerformOperationTypeAsync(choice.Value, view, destination, true, true);
			await shellPage.RefreshIfNoWatcherExistsAsync();
		}
	}
}
