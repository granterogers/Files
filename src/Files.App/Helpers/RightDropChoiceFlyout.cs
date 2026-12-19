// Copyright (c) Files Community
// Licensed under the MIT License.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;

namespace Files.App.Helpers
{
	/// <summary>
	/// Presents an explicit drop choice. The caller owns the payload, destination validation
	/// and file operation; a dismissed menu never implies an operation.
	/// </summary>
	internal static class RightDropChoiceFlyout
	{
		public static async Task<DataPackageOperation?> ChooseAsync(
			FrameworkElement anchor,
			Point position,
			string destinationName,
			DataPackageOperation allowedOperations)
		{
			// The caller negotiates which operations are valid for this particular drop.
			const DataPackageOperation choices = DataPackageOperation.Copy |
				DataPackageOperation.Move | DataPackageOperation.Link;
			allowedOperations &= choices;
			if (allowedOperations == DataPackageOperation.None || !anchor.IsLoaded)
				return null;

			var completion = new TaskCompletionSource<DataPackageOperation?>(
				TaskCreationOptions.RunContinuationsAsynchronously);
			var flyout = new MenuFlyout();

			AddChoice(DataPackageOperation.Copy, Strings.CopyToFolderCaptionText.GetLocalizedResource());
			AddChoice(DataPackageOperation.Move, Strings.MoveToFolderCaptionText.GetLocalizedResource());
			AddChoice(DataPackageOperation.Link, Strings.LinkToFolderCaptionText.GetLocalizedResource());
			if (flyout.Items.Count == 0)
				return null;

			flyout.Items.Add(new MenuFlyoutSeparator());
			var cancel = new MenuFlyoutItem { Text = Strings.Cancel.GetLocalizedResource() };
			cancel.Click += (_, _) => completion.TrySetResult(null);
			flyout.Items.Add(cancel);

			flyout.Closed += OnClosed;
			anchor.Unloaded += OnUnloaded;
			try
			{
				flyout.ShowAt(anchor, position);
				return await completion.Task;
			}
			finally
			{
				anchor.Unloaded -= OnUnloaded;
				flyout.Closed -= OnClosed;
				flyout.Hide();
			}

			void AddChoice(DataPackageOperation operation, string caption)
			{
				if ((allowedOperations & operation) != operation)
					return;

				var item = new MenuFlyoutItem
				{
					Text = string.Format(caption, destinationName)
				};
				item.Click += (_, _) => completion.TrySetResult(operation);
				flyout.Items.Add(item);
			}

			void OnClosed(object? sender, object args) => completion.TrySetResult(null);
			void OnUnloaded(object sender, RoutedEventArgs args) => completion.TrySetResult(null);
		}
	}
}
