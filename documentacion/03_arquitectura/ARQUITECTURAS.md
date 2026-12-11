# ARQUITECTURAS — candidatas y elección

## Contexto
RimWorld 1.7 sobre Waylith/.NET 10, sin Prepatcher ni Fishery. Base: Performance-Fish (MPL-2.0) re-enganchado a Harmony 3; integración de ideas de Optimizer/Modular/YaOpt; APE/MissileGirl/SimplyMoreFPS solo como concepto. Sin hilos nuevos, sin save writes, sin cambios aproximados.

## Candidata A — Monolito de parches
Todo el código en un archivo/ensamblado con `[HarmonyPatch]` y un único `PatchAll`.
- Ventajas: mínimo ceremony, arranque simple.
- Desventajas: sin dueño por método, sin toggles granulares, difícil de auditar y de apagar un parche que falla; el árbol de archivos queda fuera de control.
- Riesgo: alto ante conflictos de otros mods y ante un solo target que no matchea.
- Veredicto: descartada.

## Candidata B — Módulos por subsistema + Registry + guardas (ELEGIDA)
`Mod.cs` (ciclo de vida), `Settings.cs` (toggles), `Registry.cs` (dueño), `Compat.cs` (dueños externos y guardas), `Ports.cs` (MPL: cachés y parches Fish), `Diagnostics.cs` (estado y motivo). Instalación manual por subsistema tras `PatchAll`.
- Ventajas: un dueño por método verificable antes de parchear; toggles y diagnóstico por optimización; fallback vanilla por guard; MPL separado; árbol cerrado y auditable.
- Desventajas: más archivos y una capa de instalación propia.
- Riesgo: medio-bajo; cada subsistema se puede apagar sin tocar el resto.
- Veredicto: **ELEGIDA**. Es la única que cumple reglas 1-7 de la misión con evidencia por parche.

## Candidata C — Capa nativa/transpiler Waylith
Usar `WaylithClr.MethodBodyTransformer` para reescribir cuerpos y un cache nativo de render/tick.
- Ventajas: potencial de ganancia mayor en render y tick.
- Desventajas: sin mapa de call sites Waylith ni harness de medición; API nativa no verificada para estos targets; riesgo de corrupción de IL y de crashes difíciles de aislar.
- Riesgo: alto; viola la regla de “nada aproximado” sin medición.
- Veredicto: descartada para esta corrida; queda como fase posterior en `HUECOS.md`.

## Decisión
B. El paquete se organiza en 6 fuentes (≤25), con `Ports.cs` como único archivo MPL. La instalación ocurre en dos fases: `PatchAll` para los dos transpilers/prefixes con atributos y `FishPatchBootstrap.Install` para los parches manuales, siempre después de reclamar el target. Cualquier fallo de firma, IL o dueño deja vanilla y registra el motivo.

## Invariantes
- Ningún parche escribe estado serializado.
- Ningún toggle cambia el comportamiento sin reinstalar/limpiar caches.
- Un target con dueño externo no se toca.
- La fuente MPL viaja en el paquete desplegado.
