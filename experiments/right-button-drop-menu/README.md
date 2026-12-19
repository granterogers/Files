# Files right-button drag/drop — validation checkpoint

This standalone .NET 10 harness complements the experimental integration in the feature branch. Run `dotnet run --project Files.RightDrag.Spike.csproj` in this directory. It contains isolated gesture and choice models (not native WinUI), the actual production session/token class, and the actual production destination-validation policy.

On Windows, the path-policy suite creates a private disposable directory containing ordinary files/folders and a directory symlink. It checks valid and rejected destinations, ambiguous or stale selections, path canonicalization, and reparse points including ancestors. It does not invoke the Files operation dispatcher. The Windows CI job must fail if the symlink fixture cannot be created with existing permissions. No security configuration is changed. On non-Windows hosts, the filesystem suite is explicitly skipped.

## What has and has not been verified

- Earlier development CI at commit `6b70534d8fe4c69f5ac1838ba1f70483ae441049` compiled Files and passed 31 isolated checks ([run 50540214427](https://github.com/granterogers/Files/actions/runs/50540214427)).
- The new production path-policy fixtures require a successful Windows CI run; a compile or unit-test result is not a live drag/drop result.
- The actual menu, right-button input, copy/move/link/cancel behavior and resulting file contents remain unverified until the live standard-user desktop interaction test passes.
- Hosted Windows runner experiments have not established a supported non-elevated GUI session capable of activating a stock packaged app. The independent QEMU/TCG boot probe reached the Windows installation-media boot prompt, then the display stopped progressing ([run 50540214420](https://github.com/granterogers/Files/actions/runs/50540214420)). No Windows installation or license acceptance was performed.

The feature is experimental, not ready for upstream submission. Maintain the elevation guard, avoid modifying Windows security settings, and do not treat lexical checks or repeated filesystem checks as an atomic guarantee against external filesystem changes between validation and operation. The existing Files operation pipeline handles actual operations and conflicts.
