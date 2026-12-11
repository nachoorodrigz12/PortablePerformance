# Guía simple de Portable Performance

## 1. Qué es Portable Performance

Portable Performance es un mod de rendimiento para RimWorld 1.7. Un mod es una ampliación hecha por terceros que se suma al juego sin modificar los archivos originales.

Su objetivo es reducir el trabajo repetido del juego: en lugar de recalcular lo mismo muchas veces, guarda resultados y los reutiliza cuando corresponde. No cambia las reglas del juego ni el equilibrio entre facciones, objetos o personajes. El resultado esperado se mantiene; cambia el costo de obtenerlo.

## 2. Cómo se usa

El mod se controla desde su propia ventana de configuración dentro del juego. Esa ventana muestra interruptores, es decir, opciones para encender o apagar cada mejora por separado.

- Las mejoras exactas quedan activadas. Una mejora exacta es aquella que produce el mismo resultado que el juego original, solo que con menos trabajo.
- Las mejoras experimentales o aproximadas quedan apagadas. Experimental significa que todavía no está suficientemente probada, y aproximada significa que puede dar un resultado ligeramente distinto al original. En ambos casos, el motivo queda visible en la propia ventana.
- Si otro mod ya está optimizando la misma parte del juego, la mejora de Portable Performance se apaga sola. Esto evita que dos mods intenten hacer el mismo cambio al mismo tiempo y se produzcan conflictos.

## 3. Qué se hizo hasta ahora

- Se leyeron los 11 mods de referencia, con un total de 1.634 archivos y 245.516 líneas, y se documentaron en `01_mods_analizados/`. Esos mods son proyectos existentes de rendimiento que sirvieron como material de estudio.
- Se hizo un plan maestro con 60 mejoras candidatas y 16 etapas, que se publicará en `04_plan/` cuando se consolide. Una mejora candidata es una idea de optimización todavía no necesariamente aplicada.
- Se ordenó el código en módulos: Core (la base común), Fish (una parte heredada del estudio de Performance-Fish), Features (las mejoras puntuales), Compat (la convivencia con otros mods), Diagnostics (las herramientas de medición y registro) y UI (la interfaz visible para el jugador).
- Se corrigieron dos mejoras que estaban activadas sin haber sido validadas —`listerthings` y `noopgates`— y se corrigieron avisos legales que atribuían código inexistente. Validar significa comprobar que una mejora funciona bien y no altera el resultado.
- Se agregó la portada para la tienda: `Preview.gif`, una imagen animada para Steam Workshop de 940.917 B (menos de 1 MB), y `Preview.png`, una imagen fija para el listado del juego de 1280×720 píxeles.

## 4. Qué se está corrigiendo ahora

Estas correcciones resuelven problemas internos del propio mod. No cambian las reglas visibles del juego.

- **Esperas innecesarias:** había una sola «puerta con llave» para consultar datos que ya se pueden leer en paralelo. Consultar en paralelo significa que varias partes pueden leer la misma información al mismo tiempo. Ahora se puede leer sin hacer fila y la llave se usa solo al escribir, que es el momento en que hay que evitar que dos partes pisen el mismo dato.
- **Parche frágil:** se modificaba la segunda llamada a una función del juego. Una función es un bloque de instrucciones que el juego ejecuta con un nombre. Si otro mod agregaba una llamada antes, se podía terminar modificando la equivocada. Ahora se valida el contexto (qué código rodea a esa llamada) y, si no coincide con lo esperado, no se toca nada.
- **Lista que no se vaciaba:** el mod anotaba cachés —resultados guardados para no recalcular— y nunca borraba las que ya no se usaban. Con el tiempo, esa lista solo crecía. Ahora se usan referencias débiles, que apuntan a un dato sin impedir que el juego lo elimine cuando ya no hace falta, y se purga la lista, es decir, se retiran las anotaciones que ya no sirven.
- **Basura y tirones:** se creaban objetos temporales en cada llamada y se reconstruía todo el mapa por una sola celda mal. Una celda es cada casilla individual del mapa. Esos objetos temporales se descartan enseguida y obligan al juego a recogerlos después, lo que puede causar tirones, es decir, pausas breves en la fluidez. Ahora se usan funciones fijas, que no necesitan crear esos objetos, y se corrige solo la celda afectada en lugar de rehacer el mapa completo.

## 5. Qué viene

El trabajo restante está ordenado en etapas. Cada etapa se describe aquí en lenguaje simple:

- **L2:** ciclo de vida de las cachés y eventos, es decir, que los resultados guardados se limpien solos cuando dejan de servir y no crezcan sin control. Un evento es algo que ocurre en el juego, como que un personaje entre en una celda.
- **L3:** mejoras exactas de bajo riesgo en listas, defs (las definiciones que describen cada tipo de objeto o ser del juego), hediffs (las condiciones de salud de un personaje) y comps (los componentes de comportamiento agregados a un objeto).
- **L4:** las mejores mejoras que faltaban del mod FreePerformance, en temperatura, viento, dibujo de pawns (los personajes controlables vistos en pantalla) y stats (las estadísticas numéricas que el juego calcula para cada cosa).
- **L5:** almacenamiento y búsqueda de lugares para guardar cosas, es decir, cómo decide el juego dónde hay espacio libre y qué objeto conviene mover. Es la parte más grande del trabajo restante.
- **L6:** mejoras que necesitan medición antes de activarse, porque su efecto real solo se conoce probándolas.
- **L7:** modo de verificación y medición A/B, que consiste en comparar el juego con la mejora encendida y apagada para decidir, con datos, qué queda encendido.
- **L8-L9:** mejoras opcionales o aproximadas, apagadas por defecto, y las mejoras exactas de PerformanceOptimizer, otro de los mods de referencia estudiados.
- **L10:** cierre documental, es decir, dejar solo la carpeta `documentacion/`, borrar `planes/` y los archivos `.md` viejos, y hacer la verificación final.

## 6. Cómo saber si funciona

Cada etapa debe compilar sin errores, es decir, traducirse correctamente al formato que el juego puede ejecutar. Después se despliega, lo que significa copiar el mod a la carpeta desde donde el juego lo carga, y se prueba con una carga del juego, es decir, abriendo una partida guardada.

Los resultados quedan registrados en `06_reportes/`, en archivos de registro (logs) que describen qué ocurrió durante la prueba. Si una mejora no se puede verificar, se apaga y se explica por qué en el propio registro y en la ventana de configuración.

## 7. Glosario breve

- **TPS:** ticks por segundo (la velocidad de la simulación, es decir, cuántas veces por segundo el juego actualiza lo que está pasando).
- **FPS:** cuadros por segundo (la fluidez visual, es decir, cuántas imágenes nuevas se muestran por segundo).
- **Caché:** resultado guardado para no recalcular (se conserva una respuesta ya obtenida y se la reutiliza en lugar de obtenerla de nuevo).
- **Parche:** cambio que un mod hace al comportamiento del juego (una modificación puntual aplicada sobre una parte del código del juego).
- **Harmony:** herramienta estándar para aplicar esos cambios (es la biblioteca que permite a los mods modificar el juego sin tocar sus archivos originales).
- **A/B:** comparar con la mejora encendida y apagada (medir el mismo escenario en dos condiciones para ver si la mejora ayuda).

## 8. Estado actual

El análisis y el plan están terminados, el código está ordenado y la corrección derivada de la revisión está en curso. La implementación de mejoras nuevas está pendiente. En conjunto, es aproximadamente la mitad del trabajo total.

Una aclaración sobre el módulo Fish: no está completo. Tiene 21 de 110 filas verificadas; el resto está pendiente o cerrado por limitaciones del motor del juego (el motor es el programa base que ejecuta el juego y tiene funciones que no se pueden modificar desde un mod).
