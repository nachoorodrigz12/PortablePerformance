# SimplyMoreFPS — análisis completo (condensado)

Fuente: `Performance X mod\SimplyMoreFPS`, ~250 archivos, MIT, 1.6, C++/C# nativo. Renderer desacoplado: Unity sigue dibujando el mundo/HUD a 15-22 FPS; un worker nativo captura y recompone a la frecuencia del monitor; la cámara se mueve en un kernel nativo mientras Unity está bloqueado.

## Arquitectura
- **Windows:** captura de framebuffer/IMGUI a `RenderTexture`, composición con DirectComposition, hook de `IDXGISwapChain::Present/Present1` con MinHook, presentación por DWM. Hilos: main Unity, render thread, worker nativo, DWM y hook de rueda.
- **Linux:** reescritura del “swap slot” de `UnityPlayer.so` por build-id/patrones/offsets, contexto GLX propio, fences, superficie X11 oculta.
- **macOS:** bundle Metal con `CAMetalLayer`, pipeline propio y presentación por drawable.
- **Cámara:** kernel NativeAOT separado (`Smf.Camera`) con dolly, edge-scroll, zoom-to-mouse, inercia, pan easing séxtico, bounds por eje; ownership con `CameraDriver` y detección de mods de cámara.
- **Overlays/captura:** selección, bordes Camera+, efectos de imagen, atlas de mapa completo, captura de meshes screen-space.

## Ideas potentes
1. Presupuesto de frame/TPS boost: comparar `Stopwatch.ElapsedMilliseconds` contra `1000/targetFPS` en `TickManagerUpdate` (transpiler de un solo patrón; si no matchea, no parchea).
2. Desacople simulación / repaint / presentación en tres ritmos.
3. Budget activo solo si el renderer desacoplado funciona; fallback al presupuesto original.
4. Degradación/auto-pausa por efecto de imagen no soportado o cámara externa.
5. Auto-pausa ante control externo de cámara (FollowMe/PerspectiveShift).
6. Caché de mapa completo 2048px + recortes por afinidad.
7. Culling/overscan por cobertura de cámara.
8. Overlays world-anchored.
9. Input de rueda exclusivo del SO respetando UI/scrollviews.
10. Métricas honestas: FPS del presentador, TPS por conteo.
11. Contratos ABI versionados y verificación de offsets.
12. Curvas de cámara evaluadas fuera del main.
13. Scripted pan que sobrevive al bloqueo.

## Traslado a 1.7 Waylith/Vulkan
- **Sí (conceptual/managed):** matemática de cámara, presupuesto de frame con validación de IL + fallback, control de FPS/vsync, meter opcional, auto-pausa, bounds/culling lógico, API de cámara.
- **No:** hooks DXGI/GLX/Metal, DirectComposition, IMGUI redirect, shaders de `unity_builtin_extra`, PlayerLoop de Unity, kernel nativo.
- **Módulos propuestos:** `Camera.cs` (movimiento/ownership) y `Render.cs` (budget, FPS, auto-pausa, meter). Solo managed; sin C++.
- **Riesgos de IL:** `TickManagerUpdate` (patrón de presupuesto), `Root_Play.Update` (frame), `Widgets.BeginScrollView` (IMGUI), `CameraDriver` (campos privados y setters). Validar firma/IL exacto y fallback; no portar a ciegas.

## Toggles
`Enabled`, `TpsBoost`, `GameFpsTarget`, `ShowMeter`, `DetachedCamera`, `AutoPauseOnExternalCamera`, `AutoPauseOnUnsupportedEffect`, `CullOutsideBounds`, `SafeMode`.
