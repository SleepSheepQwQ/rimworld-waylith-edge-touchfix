# Release process

`WTIOEdgeTouchFix.zip` is produced by the `release` GitHub Actions workflow
(`.github/workflows/release.yml`), never by a local build.

## Trigger

- Push a tag `vX.Y.Z` → the workflow runs on that tag. For example, tag `v0.1.3` builds and
  packages the `0.1.3` mod version (About.xml / csproj must match the tag).
- Or run it manually from the Actions tab (`workflow_dispatch`).

## What the workflow does

1. Fetches the Waylith 0.0.58 runtime DLLs from the `rimworld-waylith-dlls`
   `v0.0.58` release (`ci/fetch-dlls.sh`), restoring a `dlls/` cache first.
2. Builds `mod/AgentTouchFix.csproj` with .NET 10 → `WTIOEdgeTouchFix.dll`.
3. Stages the mod folder, rejecting any game assembly staged into the package.
4. Verifies the English / 简体中文 / Русский localization keys match.
5. Zips `WTIOEdgeTouchFix.zip` and uploads it as a workflow artifact.
6. On a tag push, creates a GitHub release and attaches the zip as its asset.

## Package layout

```text
WTIOEdgeTouchFix/
  About/About.xml
  Assemblies/WTIOEdgeTouchFix.dll
  Languages/{English,ChineseSimplified,Russian}/Keyed/WTIO_Edge.xml
```

## Verifying a release

- Download the `WTIOEdgeTouchFix` artifact (or the release asset) and check the
  zip contains only `About.xml`, the mod DLL, and the three language folders.
- The DLL must not reference game assemblies by path; `contract-0058` (fast `ci`)
  is the companion gate that asserts the 0.0.58 input-layer contracts.

No game binaries are committed; DLLs come from the published release.
