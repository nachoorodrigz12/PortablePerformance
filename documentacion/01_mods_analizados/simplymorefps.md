# SimplyMoreFPS (smf)

- **Licencia / versión:** MIT (`LICENSE`). Solo 1.6 (`About/About.xml`; `modVersion 0.3.13`).
- **Commit:** `0a826c92359bb10fe10bb7c1a21d4f8baa4e6b6b`.
- **Técnicas:**
  - Renderer nativo por plataforma que toma el present de Unity y dibuja cámara/mapa en un hilo aparte.
  - Kernel de cámara nativo (incluye assembly ARM64) para movimiento suave.
  - TPS boost: transpiler que sustituye el presupuesto por frame de `TickManager` por `1000/targetFPS`.
  - Captura de mapa/overlay con caché de vistas.
  - Pausa automática y fallback ante efectos no soportados.
  - Adaptadores por mod: FpsStabilizer, CameraPlus, SimpleCameraSetting, FollowMe, VehicleMapFramework, AsAboveSoBelow.
  - API pública de cámara.
- **Métodos parcheados:** `TickManager.TickManagerUpdate`; `Verse.Root_Play.Update`; `Widgets.BeginScrollView`; `NativeCameraControls`/`CameraOwnershipAdapter`.
- **Dependencias:** Harmony, nativo D3D11/OpenGL/Metal, .NET 10 + Python; sin Prepatcher/Cecil.
- **Defaults:** `Enabled=true`, `TpsBoost=false`, `ShowMeter=false`, `GameFpsTarget=15`.
- **Copiable:** SOLO CONCEPTOS. El valor está en el renderer nativo acoplado al swapchain de Unity; no aplica al Vulkan/Waylith y no se copia C++.
- **Riesgos:** enganche nativo sensible a versión; `TickManagerUpdate` cambió; conflictos de cámara; builds nativos por plataforma.
