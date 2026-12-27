// Copyright (c) Files Community
// Licensed under the MIT License.

using CommunityToolkit.WinUI;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;

namespace Files.App.Views.Layouts
{
	public abstract partial class BaseLayoutPage
	{
		private void RightDragPointerPressed(object sender, PointerRoutedEventArgs e)
		{
			if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse || sender is not UIElement element)
				return;
			var point = e.GetCurrentPoint(element);
			if (!point.Properties.IsRightButtonPressed || point.Properties.IsLeftButtonPressed || point.Properties.IsMiddleButtonPressed)
				return;
			ClearRightDragCandidate();
			App.Logger.LogInformation("Right drag: right button pressed.");
			if (!AllowItemDrag || IsRenamingItem || rightDragSession is not null ||
				GetItemFromElement(element) is not { } item || !RightDragDropTarget.IsOrdinaryPath(item.ItemPath))
			{
				App.Logger.LogInformation("Right drag: source not eligible.");
				return;
			}
			// The list/grid may take pointer capture itself when handling a normal
			// right-click. Observe routed movement at the layout instead of competing
			// for capture (which can cancel the candidate before the first move).
			App.Logger.LogInformation("Right drag: pointer armed.");
			rightDragCandidate = element;
			rightDragPointer = e.Pointer;
			rightDragStart = point.Position;
		}

		private async void RightDragPointerMoved(object sender, PointerRoutedEventArgs e)
		{
			if (rightDragCandidate is not { } element ||
				rightDragPointer?.PointerId != e.Pointer.PointerId)
				return;
			var point = e.GetCurrentPoint(element);
			if (!point.Properties.IsRightButtonPressed || point.Properties.IsLeftButtonPressed || point.Properties.IsMiddleButtonPressed)
			{
				ClearRightDragCandidate();
				return;
			}
			// DIPs; a small normal right-click movement must not initiate a drag.
			if (Math.Abs(point.Position.X - rightDragStart.X) < 8 && Math.Abs(point.Position.Y - rightDragStart.Y) < 8)
				return;
			if (!AllowItemDrag || IsRenamingItem || element is FrameworkElement { IsLoaded: false } || GetItemFromElement(element) is not { } item)
			{
				ClearRightDragCandidate();
				return;
			}
			App.Logger.LogInformation("Right drag: movement threshold reached.");
			var selection = SelectedItems.Contains(item) ? SelectedItems.ToArray() : new[] { item };
			if (selection.Any(x => x.IsRecycleBinItem || x.IsShortcut || x.IsLinkItem || !RightDragDropTarget.IsOrdinaryPath(x.ItemPath)))
			{
				ClearRightDragCandidate();
				return;
			}
			using var session = RightDragSession.Begin(selection.Select(x => x.GetRequiredPath()));
			if (session is null)
			{
				ClearRightDragCandidate();
				return;
			}
			rightDragSession = session;
			rightDragTraceCount = 0;
			rightDragSource = element;
			e.Handled = true;
			ClearRightDragCandidate();
			try
			{
				itemDragging = true;
				MainWindow.Instance.SetCanWindowToFront(false);
				App.Logger.LogInformation("Right drag: starting native drag with {Count} item(s).", selection.Length);
				var result = await element.StartDragAsync(point);
				App.Logger.LogInformation("Right drag: native drag completed with {Result}.", result);
			}
			catch (Exception ex)
			{
				App.Logger.LogWarning(ex, "Unable to start right-button drag.");
			}
			finally
			{
				rightDragSource = null;
				rightDragSession = null;
				itemDragging = false;
				MainWindow.Instance.SetCanWindowToFront(true);
			}
		}

		private void ClearRightDragCandidate()
		{
			rightDragCandidate = null;
			rightDragPointer = null;
		}

		private void RightDragPointerEnded(object sender, PointerRoutedEventArgs e)
		{
			if (rightDragPointer?.PointerId == e.Pointer.PointerId)
			{
				App.Logger.LogInformation("Right drag: pending pointer ended.");
				ClearRightDragCandidate();
			}
		}

		private void RightDragPointerExited(object sender, PointerRoutedEventArgs e)
		{
			if (rightDragPointer?.PointerId != e.Pointer.PointerId)
				return;
			var position = e.GetCurrentPoint(this).Position;
			if (position.X < 0 || position.Y < 0 || position.X >= ActualWidth || position.Y >= ActualHeight)
				ClearRightDragCandidate();
		}

		private void RightDragStarting(UIElement sender, DragStartingEventArgs e)
		{
			if (!ReferenceEquals(sender, rightDragSource) || rightDragSession is not { } session)
				return;
			try
			{
				RightDragDropTarget.SetToken(e.Data, session.Token);
				e.AllowedOperations = DataPackageOperation.Copy;
				App.Logger.LogInformation("Right drag: native data marker set.");
			}
			catch (Exception ex)
			{
				e.Cancel = true;
				App.Logger.LogWarning(ex, "Unable to set right-drag token.");
			}
		}

		private void RightDragContextRequested(UIElement sender, ContextRequestedEventArgs e)
		{
			if (ReferenceEquals(sender, rightDragSource))
				e.Handled = true;
		}

		private string? GetRightDragFolder(ListedItem? item)
			=> item is not null && item.PrimaryItemAttribute == Windows.Storage.StorageItemTypes.Folder &&
				!item.IsShortcut && !item.IsLinkItem && !item.IsRecycleBinItem && !item.IsArchive ? item.ItemPath : null;

		private string? GetRightDragBackground()
			=> InstanceViewModel?.IsPageTypeSearchResults == false ? ParentShellPageInstance?.ShellViewModel?.WorkingDirectory : null;

		private bool GetRightDragDataWithTrace(DragEventArgs e, out DataPackageView? data)
		{
			data = RightDragDropTarget.GetRightDragData(e);
			if (rightDragSession is not null && rightDragTraceCount++ < 16)
				App.Logger.LogInformation("Right drag: routed target event; direct package: {Direct}; view formats: {Formats}; marker present: {Marker}.",
					e.Data is not null, e.DataView?.AvailableFormats.Count ?? 0, data is not null);
			return data is not null;
		}

		private async Task RightDragOverAsync(DragEventArgs e, DataPackageView data, string? destination)
		{
			e.Handled = true;
			e.AcceptedOperation = DataPackageOperation.None;
			var token = await RightDragDropTarget.ReadTokenAsync(data);
			var valid = RightDragDropTarget.CanDrop(RightDragSession.Peek(token), destination);
			if (rightDragSession is not null && rightDragTraceCount <= 16)
				App.Logger.LogInformation("Right drag: target over; token read: {TokenRead}; valid destination: {Valid}.", token is not null, valid);
			if (valid)
			{
				e.AcceptedOperation = DataPackageOperation.Copy; // Transport acknowledgement only.
				e.DragUIOverride.IsCaptionVisible = false;
			}
		}

		private async Task RightDragDropAsync(DragEventArgs e, DataPackageView data, string? destination)
		{
			e.Handled = true;
			e.AcceptedOperation = DataPackageOperation.None;
			var deferral = e.GetDeferral();
			IReadOnlyList<string>? claimed = null;
			var shell = ParentShellPageInstance;
			var workingDirectory = shell?.ShellViewModel?.WorkingDirectory;
			var position = e.GetPosition(this);
			try
			{
				var token = await RightDragDropTarget.ReadTokenAsync(data);
				var valid = RightDragDropTarget.CanDrop(RightDragSession.Peek(token), destination);
				App.Logger.LogInformation("Right drag: drop received; token read: {TokenRead}; valid destination: {Valid}.", token is not null, valid);
				if (shell is not null && valid)
				{
					claimed = RightDragSession.Claim(token);
					if (claimed is not null)
						e.AcceptedOperation = DataPackageOperation.Copy;
				}
			}
			finally { deferral.Complete(); }
			if (claimed is null || shell is null || destination is null)
				return;
			// The native drag must complete before its chooser appears. Only a frozen snapshot survives.
			_ = DispatcherQueue.EnqueueDeferredAsync(() => SafetyExtensions.IgnoreExceptions(
				() => RightDragDropTarget.ChooseAndExecuteAsync(this, position, claimed, destination, shell,
					() => !isDisposed && IsLoaded && ReferenceEquals(ParentShellPageInstance, shell) &&
						shell.ShellViewModel?.WorkingDirectory == workingDirectory), App.Logger));
		}
	}
}
