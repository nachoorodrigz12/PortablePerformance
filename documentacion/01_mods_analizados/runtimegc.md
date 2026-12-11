# RuntimeGC (sin licencia, legacy 1.0)

- **Repo:** `Performance X mod\RimWorld-RuntimeGC`; **sin LICENSE** (copyright reservado) → no se puede copiar ni derivar. Solo lectura conceptual.
- **Versión:** target 1.0.2059; no carga en 1.7.
- **Inventario:** limpieza de world pawns heurística/destructiva, filth/corpses/snow, battle log, `CleanModMetaData`/`CleanLanguageData`, `Mute` por detour de bytes del JIT, botón/UI de RAM.
- **Defaults:** limpieza automática al cargar, mute de `WorldPawnGCTick` ON; sin guards. Escribe/destruye save.
- **Riesgos 1.7:** detour de bytes inválido en CoreCLR/Waylith; APIs 1.0 inexistentes; sin licencia.
- **Candidatos:** ninguno implementable. Solo política: limpieza **manual, opt-in, nunca por tick**; y memoria one-shot en carga como idea no prioritaria.
- **Decisión:** no se copia nada; se documenta como anti-patrón.
