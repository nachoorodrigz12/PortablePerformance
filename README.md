# Portable Performance for RimWorld 1.7

**Designed by Gota.**

A small, conservative performance mod for RimWorld 1.7 (Waylith engine, .NET 10).

The game repeats a lot of the same work every second: searching where to store
items, scanning pawns for injuries, recalculating temperature, carried weight,
prices and reservations. Portable Performance caches the answers that have not
changed and reuses them, so the game does less busywork. The results stay the
same; only the repeated calculations go away.

Part of it is based on Performance Fish, but read this clearly: **this is not a
complete port of Fish**. It includes only the exact subset that ports cleanly to
1.7 and could be verified with Harmony. Some of Fish relies on systems that no
longer exist in the new engine, and that part is simply not here.

## Requirements

- RimWorld 1.7
- [Harmony](https://steamcommunity.com/sharedfiles/filedetails/?id=2009463077)
- .NET 10 SDK (only to compile from source)
- PurePatcher (fixed fork): **optional**. The mod works without it, through
  Harmony; the PurePatcher-body features stay inactive. Note: PurePatcher is
  still listed as a dependency in `About/About.xml` for load order — if it is
  missing, RimWorld shows the usual missing-dependency warning, nothing worse.
  (One honest build note: compiling references `PurePatcher.Annotations.dll`
  from your local PurePatcher install — annotations only, the DLL is not
  shipped with the mod.)

No other downloads. The mod contains no code that downloads anything or runs
external payloads; you can check that yourself with a text search in `Source/`.

## Building from source

```
dotnet build Source/PortablePerformance/PortablePerformance.csproj -c Release
```

The project references your local RimWorld install (`Assembly-CSharp.dll`,
`UnityStubs.dll`, `Waylith.dll`) and the Harmony mod DLL. Point them at your
install either way you prefer:

- MSBuild properties:

  ```
  dotnet build Source/PortablePerformance/PortablePerformance.csproj -c Release -p:GameDir="C:\Games\RimWorld" -p:HarmonyModDir="C:\Games\RimWorld\Mods\Harmony\1.7\Assemblies"
  ```

- Environment variables: set `RIMWORLD_PATH` to your RimWorld folder and
  `HARMONY_PATH` to the folder containing `0Harmony.dll`, then build normally.

Without any override, the original absolute paths in the `.csproj` are used, so
existing local builds keep working as-is. The output DLL lands in
`1.7/Assemblies/` (see `OutputPath` in the project file).

## Repository structure

- `Source/PortablePerformance/` — the mod's C# source (Core, Features, Fish, UI).
- `About/` — `About.xml` and preview images.
- `1.7/Assemblies/PortablePerformance.dll` — prebuilt DLL.
- `documentacion/` — the full project documentation (architecture, audits,
  third-party analysis, load-check logs). This folder is the documentation;
  there is no separate wiki.
- `tools/` — small standalone helper tools, not part of the mod.

## Compatibility

Works well with most mods, including YetAnotherOptimizer: where another mod
already owns a method, this one steps aside instead of stacking patches (one
owner per method). Don't run it together with RimThreaded, the original
Performance Fish, or other all-in-one optimizers that replace the same methods
— pick one main optimizer. Removing it mid-save is safe: it stores nothing in
your save file.

How much you gain depends on your colony and mod list. I have not measured TPS
figures, so I won't quote any.

## License and credits

This project's own code is released under the MIT License (see `LICENSE`).
Files derived from Performance Fish and Kingfisher carry MPL-2.0 headers and
keep that license; see `documentacion/05_legal/THIRD_PARTY_NOTICES.md` for the
full list (including the MIT-licensed FreePerformance work this builds on).

<small>Built with AI assistance under human direction.</small>
