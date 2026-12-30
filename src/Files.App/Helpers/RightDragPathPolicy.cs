// Copyright (c) Files Community
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Files.App.Helpers
{
	/// <summary>
	/// Conservative filesystem policy for the initial, local-path-only right drag.
	/// Kept independent of WinUI so the exact production checks can run in CI.
	/// </summary>
	internal static class RightDragPathPolicy
	{
		internal static bool IsOrdinaryPath(string? path)
		{
			if (string.IsNullOrEmpty(path) || path.Length < 3 || !char.IsAsciiLetter(path[0]) ||
				path[1] != ':' || path[2] != '\\' || !Path.IsPathFullyQualified(path))
				return false;

			try
			{
				var normalized = Path.TrimEndingDirectorySeparator(path);
				if (!string.Equals(normalized, Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),
					StringComparison.OrdinalIgnoreCase))
					return false;
				// Do not accept alternate data streams, ambiguous trailing dots/spaces,
				// special recycle-bin paths or other non-ordinary path components.
				if (normalized.Length > 3)
				{
					foreach (var component in normalized[3..].Split('\\'))
					{
						if (component.Length == 0 || component.EndsWith('.') || component.EndsWith(' ') ||
							component.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
							string.Equals(component, "$Recycle.Bin", StringComparison.OrdinalIgnoreCase))
							return false;
					}
				}
				return true;
			}
			catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
			{
				return false;
			}
		}

		internal static bool CanDrop(IReadOnlyList<string>? paths, string? destination)
		{
			if (paths is not { Count: > 0 } || !IsOrdinaryPath(destination) || !Directory.Exists(destination))
				return false;

			var target = Path.TrimEndingDirectorySeparator(destination!);
			var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var path in paths)
			{
				if (!IsOrdinaryPath(path))
					return false;
				var source = Path.TrimEndingDirectorySeparator(path);
				var parent = Path.GetDirectoryName(source);
				// A drive root is not a draggable item. Reject duplicate entries,
				// same-directory drops, self-drops and all ancestor-to-descendant drops.
				if (parent is null || !sources.Add(source) ||
					string.Equals(Path.TrimEndingDirectorySeparator(parent), target, StringComparison.OrdinalIgnoreCase) ||
					string.Equals(source, target, StringComparison.OrdinalIgnoreCase) ||
					target.StartsWith(source + "\\", StringComparison.OrdinalIgnoreCase))
					return false;
			}

			// An overlapping selection (e.g. folder plus its child from search
			// results) is ambiguous for a single operation; do not partially execute.
			foreach (var source in sources)
				for (var parent = Path.GetDirectoryName(source); parent is not null; parent = Path.GetDirectoryName(parent))
					if (sources.Contains(parent))
						return false;

			return true;
		}

		internal static bool CanExecute(IReadOnlyList<string>? paths, string? destination)
			=> CanDrop(paths, destination) && HasNoReparsePoints(destination!) &&
				paths!.All(HasNoReparsePoints);

		private static bool HasNoReparsePoints(string path)
		{
			try
			{
				for (string? current = Path.TrimEndingDirectorySeparator(path); current is not null; current = Path.GetDirectoryName(current))
					if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
						return false;
				return true;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
			{
				// Missing or inaccessible source/target must fail as a whole.
				return false;
			}
		}
	}
}
