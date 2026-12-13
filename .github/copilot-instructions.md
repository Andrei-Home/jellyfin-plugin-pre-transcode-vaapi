# Copilot instructions

## Work narrowly
- Read only the files needed to answer or change the request.
- Use `rg` or symbol search for exact names before opening neighbouring files.
- Prefer one focused edit and one focused verification over broad refactors.
- Do not summarize unchanged code or repeat file contents back to the user.
- Do not add dependencies or touch release files unless explicitly requested.

## Project invariants
- .NET 10 SDK, `net10.0`; Jellyfin packages are pinned to `12.0.x`.
- `TreatWarningsAsErrors=true`, analyzers enabled, nullable enabled.
- Public members require XML documentation in the plugin project.
- Preserve pure, dependency-light logic and the existing naming/test patterns.
- Configuration pages are embedded, plain ES5-era HTML/JavaScript, with no build step.
- Do not edit `manifest.json`, `build.yaml`, `build-plugin.ps1`, `Directory.Build.props`, or release version strings.
- Keep source media, queue state, and replacement behavior conservative; test data-loss paths.

## Build and test
- Smallest useful test: `dotnet test ... --filter FullyQualifiedName~Subject.Tests` or the relevant xUnit class.
- Final code verification: `dotnet build --configuration Release` and `dotnet test --configuration Release`.
- Use `dotnet test --configuration Release --no-build` only after a successful build.
- Integration tests may require real ffmpeg; CI installs ffmpeg and mkvtoolnix.
- Name tests `Subject_Behaviour`; protect observable behaviour, boundaries, state changes and error paths.

## Changes
- Update README for user-visible settings or behaviour.
- Update directly related tests with the implementation.
- Use conventional imperative commit subjects when asked to commit.
- Report verification evidence and any test that could not run.
