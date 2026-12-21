# WTIO Edge Touch Fix

Runtime Harmony patch layer for **RimWorld 1.7** on **Waylith Android 0.0.58**. Skeleton release
`0.1.0`: buildable scaffold and 0.0.58 evidence only. The actual edge-touch fixes land in later
versions. Runtime-only; no game DLL is replaced.

This is the successor of the archived 0.0.47 fix (`SleepSheepQwQ/rimworld-waylith-touchfix`),
whose fixes were absorbed into the game as `PortUI.Wtio.*`. This repo targets the 0.0.58
regressions and coexists with the embedded fixes using a distinct Harmony id.

### What it will fix (0.0.58 regressions)

- Phantom finger at screen edges.
- Drag turning into scale / box-select near edges.
- Edge-scroll switch that cannot be opened.

See `docs/DESIGN.md` for the plan and `docs/0.0.58-evidence.md` for the verified contracts.

**Languages:** [English](#english) · [简体中文](#中文) · [Русский](#русский)

<a id="english"></a>
## English

### Status

- Target line: Waylith 0.0.58; version `0.1.0` (skeleton).
- The `ci` workflow builds the mod, stages and zips it, and runs `contract-0058` against the real
  0.0.58 DLLs (fetched from the `rimworld-waylith-dlls` v0.0.58 release or a local `dlls/` checkout).
- DLLs are never committed; provenance and SHA-256 live in `docs/0.0.58-evidence.md`.

### Install

Unpack `WTIOEdgeTouchFix.zip` into `Mods/`:

```text
Mods/WTIOEdgeTouchFix/About/About.xml
Mods/WTIOEdgeTouchFix/Assemblies/WTIOEdgeTouchFix.dll
Mods/WTIOEdgeTouchFix/Languages/<English|ChineseSimplified|Russian>/Keyed/WTIO_Edge.xml
```

### License

MIT. See [LICENSE](LICENSE).

<a id="中文"></a>
## 中文

### 状态

- 目标：Waylith 0.0.58；版本 `0.1.0`（骨架）。
- `ci` 工作流构建 mod、打包，并针对真实 0.0.58 DLL 运行 `contract-0058`。
- DLL 不入库；来源与 SHA-256 见 `docs/0.0.58-evidence.md`。

### 安装

将 `WTIOEdgeTouchFix.zip` 解压到 `Mods/`，结构同上。

### 许可

MIT，见 [LICENSE](LICENSE)。

<a id="русский"></a>
## Русский

### Статус

- Цель: Waylith 0.0.58; версия `0.1.0` (заготовка).
- Рабочий процесс `ci` собирает мод, упаковывает и запускает `contract-0058` для реальных DLL 0.0.58.
- DLL не хранятся в репозитории; происхождение и SHA-256 — в `docs/0.0.58-evidence.md`.

### Установка

Распакуйте `WTIOEdgeTouchFix.zip` в `Mods/`.

### Лицензия

MIT, см. [LICENSE](LICENSE).

### Release

`WTIOEdgeTouchFix.zip` is produced by the `release` GitHub Actions workflow on a
`v*` tag or manual dispatch — see `docs/RELEASE.md`. No local build is required.
