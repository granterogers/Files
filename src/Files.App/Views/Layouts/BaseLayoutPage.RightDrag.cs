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
			if (!AllowItemDrag || IsRenamingItem || rightDragSession is not null ||
				e.Pointer.PointerDeviceType != PointerDeviceType.Mouse || sender is not UIElement element ||
				GetItemFromElement(element) is not { } item || !RightDragDropTarget.IsOrdinaryPath(item.ItemPath))
				return;
			var point = e.GetCurrentPoint(element);
			if (!point.Properties.IsRightButtonPressed || point.Properties.IsLeftButtonPressed || point.Properties.IsMiddleButtonPressed)
				return;
			ClearRightDragCandidate();
			if (!element.CapturePointer(e.Pointer))
				return;
			rightDragCandidate = element;
			rightDragPointer = e.Pointer;
			rightDragStart = point.Position;
		}

		private async void RightDragPointerMoved(object sender, PointerRoutedEventArgs e)
		{
			if (rightDragCandidate is not { } element || !ReferenceEquals(sender, element) ||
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
			if (GetItemFromElement(element) is not { } item)
			{
				ClearRightDragCandidate();
				return;
			}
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
			rightDragSource = element;
			e.Handled = true;
			ClearRightDragCandidate();
			try
			{
				itemDragging = true;
				MainWindow.Instance.SetCanWindowToFront(false);
				await element.StartDragAsync(point);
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
			var element = rightDragCandidate;
			var pointer = rightDragPointer;
			rightDragCandidate = null;
			rightDragPointer = null;
			if (element is not null && pointer is not null)
				element.ReleasePointerCapture(pointer);
		}

		private void RightDragPointerEnded(object sender, PointerRoutedEventArgs e)
		{
			if (ReferenceEquals(sender, rightDragCandidate) && rightDragPointer?.PointerId == e.Pointer.PointerId)
				ClearRightDragCandidate();
		}

		private void RightDragStarting(UIElement sender, DragStartingEventArgs e)
		{
			if (!ReferenceEquals(sender, rightDragSource) || rightDragSession is not { } session)
				return;
			RightDragDropTarget.SetToken(e.Data, session.Token);
			e.AllowedOperations = DataPackageOperation.Copy;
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

		private static async Task RightDragOverAsync(DragEventArgs e, string? destination)
		{
			e.Handled = true;
			e.AcceptedOperation = DataPackageOperation.None;
			var token = await RightDragDropTarget.ReadTokenAsync(e.DataView);
			if (RightDragDropTarget.CanDrop(RightDragSession.Peek(token), destination))
			{
				e.AcceptedOperation = DataPackageOperation.Copy; // Transport acknowledgement only.
				e.DragUIOverride.IsCaptionVisible = false;
			}
		}

		private async Task RightDragDropAsync(DragEventArgs e, string? destination)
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
				var token = await RightDragDropTarget.ReadTokenAsync(e.DataView);
				if (shell is not null && RightDragDropTarget.CanDrop(RightDragSession.Peek(token), destination))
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
