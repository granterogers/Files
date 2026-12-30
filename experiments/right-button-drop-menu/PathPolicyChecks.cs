using Files.App.Helpers;

namespace Files.RightDrag.Spike;

internal static class PathPolicyChecks
{
    internal static void Run(Action<bool, string> check)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.WriteLine("SKIP: real filesystem path-policy fixtures require Windows.");
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), "FilesRightDragPolicy-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(root, "Source");
        var nested = Path.Combine(source, "Nested");
        var target = Path.Combine(root, "Target");
        var sibling = Path.Combine(root, "SourceSibling");
        var file = Path.Combine(source, "item.txt");
        var other = Path.Combine(source, "other.txt");
        var link = Path.Combine(root, "TargetLink");
        bool linkCreated = false;
        try
        {
            Directory.CreateDirectory(nested);
            Directory.CreateDirectory(target);
            Directory.CreateDirectory(sibling);
            File.WriteAllText(file, "right-drag fixture");
            File.WriteAllText(other, "second fixture");

            bool Can(string[] paths, string dst) => RightDragPathPolicy.CanExecute(paths, dst);
            check(Can([file], target), "existing ordinary file to unrelated directory");
            check(Can([source], target), "existing ordinary directory to unrelated directory");
            check(Can([file, other], target), "complete ordinary multiple selection");
            check(Can([source], sibling), "similarly named sibling is not a descendant");
            check(Can([file], target + "\\"), "ordinary directory with trailing separator");
            check(!RightDragPathPolicy.CanDrop(null, target), "null selection rejected");
            check(!Can([], target), "empty selection rejected");
            check(!Can([file], source), "same-parent file drop rejected");
            check(!Can([source], root), "same-parent folder drop rejected");
            check(!Can([source], source), "folder self-drop rejected");
            check(!Can([source], nested), "folder-to-descendant drop rejected");
            check(!Can([source.ToUpperInvariant()], nested.ToLowerInvariant()), "case-insensitive ancestor drop rejected");
            check(!Can([file, file], target), "duplicate source rejected");
            check(!Can([file, file.ToUpperInvariant()], target), "case-insensitive duplicate rejected");
            check(!Can([source, file], target), "overlapping parent and child selection rejected");
            check(!Can([nested, source], target), "overlapping selection rejected in either order");
            check(!Can([Path.GetPathRoot(root)!], target), "drive-root source rejected");
            check(!Can([file], other), "a file is not a directory destination");
            check(!Can([file], Path.Combine(root, "Missing")), "missing destination rejected");
            check(!Can([Path.Combine(source, "Missing.txt")], target), "missing source rejected");
            check(!Can([file, Path.Combine(source, "Missing.txt")], target), "partially missing selection rejected");
            check(!Can([file], Path.Combine(target, "..", "Target")), "noncanonical destination rejected");
            check(!Can([source + "\\.\\item.txt"], target), "noncanonical source rejected");
            check(!RightDragPathPolicy.IsOrdinaryPath(@"C:relative"), "drive-relative path rejected");
            check(!RightDragPathPolicy.IsOrdinaryPath(@"\\server\share\item"), "UNC source rejected");
            check(!RightDragPathPolicy.IsOrdinaryPath(@"\\?\C:\file.txt"), "extended namespace rejected");
            check(!RightDragPathPolicy.IsOrdinaryPath(@"\\.\C:"), "device namespace rejected");
            check(!RightDragPathPolicy.IsOrdinaryPath(file.Replace('\\', '/')), "forward slash path rejected");
            check(!RightDragPathPolicy.IsOrdinaryPath(file + ":stream"), "alternate data stream rejected");
            check(!RightDragPathPolicy.IsOrdinaryPath(file + "."), "trailing dot rejected");
            check(!RightDragPathPolicy.IsOrdinaryPath(file + " "), "trailing space rejected");
            check(!RightDragPathPolicy.IsOrdinaryPath(Path.Combine(root, "$Recycle.Bin", "item")), "recycle-bin path rejected");

            // Use only the disposable fixture. No policy, privilege or security-setting
            // changes are permitted to enable this test; unavailable symlink creation
            // fails the Windows job rather than silently claiming reparse coverage.
            Directory.CreateSymbolicLink(link, target);
            linkCreated = true;
            var linkChild = Path.Combine(target, "Child");
            Directory.CreateDirectory(linkChild);
            check(Directory.Exists(link) && File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint),
                "actual directory reparse point fixture established");
            check(!Can([file], link), "reparse destination rejected");
            check(!Can([file], Path.Combine(link, "Child")), "destination with reparse ancestor rejected");
            check(!Can([link], source), "reparse source rejected");
            check(!Can([Path.Combine(link, "Child")], source), "source with reparse ancestor rejected");

            check(Can([other], target), "source exists at initial validation");
            File.Delete(other);
            check(!Can([file, other], target), "selection invalidated when source disappears");
            var disappearing = Directory.CreateDirectory(Path.Combine(root, "Disappearing")).FullName;
            check(Can([file], disappearing), "destination exists at initial validation");
            Directory.Delete(disappearing);
            check(!Can([file], disappearing), "destination invalidated when removed");
            check(File.ReadAllText(file) == "right-drag fixture", "validation leaves source content intact");
        }
        finally
        {
            // Delete the symlink itself first; never recurse through it.
            if (linkCreated)
                Directory.Delete(link);
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
