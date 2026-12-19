# Files right-button drag/drop - Phase 0 spike

Standalone .NET 10 proof of concept created 19 December 2026. This is **not integrated into Files** and does not perform file operations. It verifies two small pieces of the intended implementation: input gesture state and single-execution/cancellation gating. The mock DropEffect is not an assertion about WinRT/OLE interoperability; an integration adapter must map the real effects explicitly and preserve payload lifetime, destination validation and source acknowledgment.

Run `dotnet run --project Files.RightDrag.Spike.csproj` in this directory. The initial run compiled with .NET SDK 10.0.405 and passed 22 checks. Native WinUI event handling, Files build, actual menu rendering and cross-window/app interaction have not been tested.

## Development checkpoint

The fork and feature/right-button-drop-menu branch now exist. This standalone code is an experimental checkpoint, not an upstream-ready patch. The local terminal cannot resolve github.com and authenticated browser source ZIP download timed out; full source checkout, baseline build, and integration remain unverified. Build Tools 2022 MSBuild 17.14, MSVC 14.44, Windows SDK 10.0.26100.0 and .NET 10.0.405 are present. WinUI workload/package restore is still unverified.

## Integration next steps

Read upstream AGENTS.md / current branch and the research prompt already saved in Library. Baseline build first. Reuse BaseLayoutPage's drag payload and selection logic, hook explicit mouse-gesture initiation scoped to a realized item and establish actual WinUI StartDragAsync event semantics. Adapt the Shelf MenuFlyout pattern in BaseLayoutViewModel, route only verified ordinary directory destinations through the chooser, and call the existing FilesystemHelpers with an exactly selected operation after validating payload lifetime. Keep special targets out of the scope. Never pass None into the filesystem operation helper; cancellation must bypass it. Test click, drag, menu dismiss, selection, actual file operations with a disposable fixture, and foreground/capture cleanup prior to expanding scope. The spike is disposable if the current upstream patterns make these helpers unnecessary.
