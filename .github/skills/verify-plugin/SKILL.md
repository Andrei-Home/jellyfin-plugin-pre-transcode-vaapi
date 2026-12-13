---
name: verify-plugin
description: Verify this plugin with the minimum commands that cover the change
---

# Verify plugin

Run commands only when the relevant source is available locally.

1. Target first:
   `dotnet test --configuration Release --filter "FullyQualifiedName~<TestClass>"`
2. If no exact class exists, use the smallest namespace/filter that covers the changed behavior.
3. Final CI-equivalent check:
   `dotnet build --configuration Release`
   `dotnet test --configuration Release --no-build --verbosity minimal`
4. If ffmpeg or mkvtoolnix integration behavior changed, record whether those binaries ran; do not claim a skipped integration passed.
5. For UI pages, rebuild the plugin, install it in a throwaway/server test instance, and report observed HTML or API behavior.
6. Return concise evidence: command, pass/fail, skipped suites, and the first actionable error.
