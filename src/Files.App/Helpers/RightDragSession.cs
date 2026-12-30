// Copyright (c) Files Community
// Licensed under the MIT License.

namespace Files.App.Helpers
{
	/// <summary>
	/// Owns the in-process payload of a right-button drag. Only an opaque token is
	/// advertised to the drag system; a normal shell file payload is never exported.
	/// </summary>
	internal sealed class RightDragSession : IDisposable
	{
		internal const string DataFormat = "Files.RightButtonDrag.Session.v1";

		private static readonly object Gate = new();
		private static RightDragSession? current;
		private readonly IReadOnlyList<string> paths;

		internal string Token { get; } = Guid.NewGuid().ToString("N");

		private RightDragSession(string[] paths)
		{
			this.paths = Array.AsReadOnly(paths);
		}

		internal static RightDragSession? Begin(IEnumerable<string> sourcePaths)
		{
			var snapshot = sourcePaths.ToArray();
			if (snapshot.Length == 0 || snapshot.Any(string.IsNullOrWhiteSpace))
				return null;

			lock (Gate)
			{
				if (current is not null)
					return null;

				return current = new RightDragSession(snapshot);
			}
		}

		internal static IReadOnlyList<string>? Peek(string? token)
		{
			lock (Gate)
				return current is not null && current.Token == token ? current.paths : null;
		}

		internal static IReadOnlyList<string>? Claim(string? token)
		{
			lock (Gate)
			{
				if (current is null || current.Token != token)
					return null;

				var snapshot = current.paths;
				current = null;
				return snapshot;
			}
		}

		public void Dispose()
		{
			lock (Gate)
			{
				if (ReferenceEquals(current, this))
					current = null;
			}
		}
	}
}
