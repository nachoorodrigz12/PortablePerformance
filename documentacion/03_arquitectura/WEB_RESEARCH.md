# Investigación web — RimWorld 1.7 Waylith (resumen)

## Motor
- Waylith: motor propio de Ludeon sobre BRUTAL (RocketWerkz), Vulkan 1.2, .NET 10, multiplataforma. 1.7 salió 2026-12-03.
- Assemblies: `Assembly-CSharp.dll` (casi igual), `Waylith.dll` (render/input/frame/audio/assets), `UnityStubs.dll` (shim Unity), `RimWorld.dll` (host, Render Features, UI). Target net10.0.
- 1.6 mods: ~99% funcionan; excepciones Prepatcher y mods que alteran carga de assets. Waylith.Jobs reemplaza Unity Jobs/Burst.
- APIs extra en `WaylithClr` (p. ej. `MethodBodyUpdater`), solo runtime vía `[UnsafeAccessor]`.

## Harmony 3
- Obligatorio Harmony 3.0; enforce type checks en `__instance`/`__result`; `PatchAll()` sin assembly deprecado.
- `HarmonyMethod`: priority/before/after/category/debug/reversePatchType/uncheckedReferenceBinding (no en transpiler).
- Prioridad default 400; mayor corre antes; `[HarmonyBefore/After]` por ID.
- Genéricos: suelen compartirse; value types no siempre; `TargetMethods()` para familias.
- Infix (v3): prefijo/postfijo/finalizer sobre una operación interna (getter/setter/field/constructor), evita transpilers posicionales.
- Finalizers envuelven todo; pueden correr dos veces.
- Transpilers: no depender de posiciones/counts; usar `CodeMatcher`, verificar patrón y fallar a original.
- `GetPatchInfo` expone Owners/Prefixes/Postfixes/Transpilers/Finalizers; `GetAllPatchedMethods`.

## Modding 1.7
- About: packageId único, supportedVersions 1.7, dependencies/loadAfter/incompatible.
- LoadFolders por versión; IfModActive/NotActive/All.
- Args: `-mod=<ids>` (solo Core+DLC+lista, no toca ModsConfig), `-savedatafolder`, `-quicktest`, `-Headless`, `-NoWindow`, `-ColdBoot`, `-Verbose`, `-DisableLogStackTraces`.
- Render sigue UnityStubs; no migrar a ImGui/Waylith directo sin necesidad.
- Waylith.Rendering existe; shaders GLSL 450; bundles 1.6 solo con bytecode Linux/Vulkan.
- TickManager/Root_Play siguen en Verse; sin contrato público documentado.
- `DrawItemFactory`/`FinalDrawItem`/`MeshDrawSubmission`: sin documentación pública; requieren decompilar `Waylith.dll` y validar runtime.

## Prácticas
- Seguras: prefijos/postfijos con caché sin allocs, Waylith.Jobs para CPU puro, Infix en lugar de transpiler posicional, `GetPatchInfo` y before/after.
- Prohibidas/alto riesgo: Prepatcher (roto), Cecil/IL en disco/carga, hilos propios tocando estado/Unity, alterar carga de assets, migrar a Waylith/ImGui por rendimiento.
