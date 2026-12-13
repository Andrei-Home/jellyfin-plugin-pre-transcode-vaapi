---
name: dotnet-change
description: Make a narrow, analyzer-safe C# change in this Jellyfin plugin
---

# Dotnet change

Use only after identifying the exact implementation and test files.

1. Inspect one neighbouring implementation and one matching test file.
2. Preserve existing types, interfaces, DI registration, logging, and naming.
3. Prefer adding or changing a focused xUnit fact/theory over a broad suite.
4. Make the smallest complete edit.
5. Run the narrowest xUnit filter.
6. If the edit touches public API, add XML docs; if it touches concurrency, files, ffmpeg, probing or replacement, run integration coverage or report that the binary/environment is unavailable.
7. Finish with `dotnet build --configuration Release`.
