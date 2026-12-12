# Glowline — Constructor de diseños: inventario, brechas y propuesta (Fase 1)

Fecha: 2026-12-12 · Rama base: `main` (sin cambios de código en esta fase).
Capturas "antes" (modo `--snapshot`, datos aislados): `docs/handoff-opus/out/designer-before/` (carpeta ignorada por git).

---

## 1. Inventario actual (verificado en código y capturas)

**Hallazgo principal:** la hipótesis del prompt era casi correcta, pero con un matiz. La letra **no** es una capa de la escena, pero ya es un elemento posicionable de primera clase en el visualizer: tiene X/Y, ancho, alto, orden de apilado (`LyricsOrder`, se mezcla con las capas) y su propio menú flotante "Letra". En el dock de Capas aparece como fila ("Lyrics"), pero al seleccionarla el inspector dice "elige una capa": sus opciones viven en otro menú. Lo que falta no es posicionarla, sino **cómo se dibuja y cómo se mueve**.

### Letra en el visualizer (`DesignVisualizer`, menú Letra)
| Se puede | Control |
|---|---|
| Fuente del sistema (lista + "Más fuentes") | `LyricsFont` |
| **Fuente propia .ttf/.otf** (≤ 20 MB, se empaqueta en el `.glow`) | `LyricsFontFile` — **ya existe** |
| Peso Light/Normal/SemiBold/Bold/Black | `LyricsWeight` |
| Tamaño (escala 0,6–1,8×) | `LyricsScale` |
| Mayúsculas / minúsculas / normal | `LyricsCase` — **ya se aplica a la letra** |
| Alineación izq./centro/der. | `LyricsAlign` |
| Interlineado 80–200 %, espacio entre versos 0–80 | `LyricsLineHeight`, `LyricsSpacing` |
| Posición X/Y (arrastrando), ancho 25–95 %, alto 20–90 % | `LyricsX/Y`, `LyricsWidthPercent`, `LyricsHeightPercent` |
| Color del texto (auto/blanco/negro/propio) | `LyricsColorMode`, `LyricsColor` |
| Color de la palabra cantada | `LyricsHighlightColor` (solo cambia el color del texto) |
| Opacidad de las otras líneas 5–100 % | `LyricsInactiveOpacity` |
| Sombra; velo detrás (fuerza, ancho, alto, suavidad, color) | `LyricsShadow`, `Veil*` |
| Transición entre versos Fade/Slide/Rise/Scale/Blur/None | `VerseTransition` |
| Orden frente/detrás de capas | `LyricsOrder` |

**No se puede (cableado en código):**
- Siempre es una **lista que se desplaza** con la línea activa **centrada** (`CenterTarget`). No hay modo "página/estrofa".
- **Desvanecido por distancia fijo**: `fade = 1 − distancia / (alto·0,42)` en `FullscreenWindow.xaml.cs:~1008`. Aunque pongas "otras líneas" al 100 %, las de arriba/abajo se aclaran (se ve en ref 1 y 3).
- Escala de líneas inactivas fija (0,96), desenfoque por línea no configurable.
- Resaltado = solo color del texto por palabra (`WordHighlightLine` con `Run`s). No hay marcador detrás, subrayado, caja, escala de palabra, ni resaltar la línea entera.
- Sin espejo, rotación, sesgo, tracking (espaciado entre letras), escala vertical, trazo/contorno, relleno degradado.
- Tamaño máximo 1,8× → en 1600×900 la letra llega a ~50 px; la ref 1 necesita ~130 px.
- La caja no puede salirse de la ventana (X 0–1, margen interno) → no hay texto "cortado por el borde".
- La reacción al sonido (`SceneReaction`) solo existe para capas, no para la letra.

### Escena (dock "Capas", `SceneLayer`)
Tipos: Portada, Imagen (PNG/JPG; GIF no), Texto, Forma (rect/elipse/línea con degradado de 2 colores), Espectro (5 estilos).
Comunes: nombre, X/Y/ancho/alto, rotación, opacidad, esquinas, desenfoque, sombra (opacidad/suavidad/color), borde (grosor/color), visible, bloqueo, orden, duplicar, borrar, hasta 8 reacciones al sonido (bajos/medios/agudos/energía/beat/pulso → escala/opacidad/desplazamiento/rotación/blur/glow/esquinas/temblor). Texto: texto con `{title}/{artist}/{album}`, fuente, tamaño 8–400, peso, cursiva, alineación, mayúsculas.
Constructor: deshacer (sí), modo demo con audio simulado (sí), guardar en biblioteca (sí). **No hay** rehacer visible, guías/ajuste a rejilla, copiar/pegar estilo ni multiselección.

### Fondo
Color plano, imagen, GIF, video; encuadre (llenar/ajustar/estirar/original), zoom, foco X/Y, oscurecer, desenfoque, viñeta, velocidad. **No hay** degradado ni grano/ruido procedural (la forma con degradado puede hacer de fondo).

---

## 2. Brechas por referencia

Prueba real: configuré cada referencia **solo con opciones de hoy** (ver capturas `ref1-hoy.png`, `ref2-hoy.png`, `ref3-hoy-40s/52s.png`).

### Ref 1 — brat espejado (verde `#8ACE00`, negro, Arial, der., minúsculas)
| Elemento | ¿Hoy? | Cómo / qué falta |
|---|---|---|
| Fondo verde plano | ✅ | Color o imagen; poner "oscurecer" a 0 |
| Negro, minúsculas, alineado a la derecha, sin negrita | ✅ | Color propio, `LyricsCase=Lower`, `Align=Right`, peso Normal |
| Tipografía estrecha (Arial Narrow) | ⚠️ | Fuente propia sí; falta **escala horizontal/tracking** para estrechar cualquier fuente |
| Texto enorme (~1/7 del alto), interlineado ~0,95 | ❌ | Tope 1,8× y 0,8 de interlineado mínimo. Falta subir el tope de tamaño |
| Una palabra o dos por línea, pegado al borde | ⚠️ | Ancho mínimo 25 % + margen interno; falta "sin margen" |
| **Espejo horizontal** | ❌ | No existe |
| Ligero desenfoque del texto | ❌ | Falta desenfoque del bloque (las capas sí lo tienen) |
| Todas las líneas igual de negras | ❌ | Desvanecido por distancia cableado |
| Estrofa fija (página) en lugar de scroll | ❌ | Falta **modo página** |

### Ref 2 — lyric video rosa (Impact blanco mayúsculas centrado, palmeras)
| Elemento | ¿Hoy? | Cómo / qué falta |
|---|---|---|
| Blanco, MAYÚSCULAS, Impact, centrado | ✅ | Funciona (captura `ref2-hoy`) |
| Tamaño grande (≈ 1/8 del alto por línea) | ⚠️ | Al límite de 1,8× |
| Fondo rosa→naranja | ✅/⚠️ | Imagen propia o capa Forma con degradado; falta degradado nativo del fondo |
| Textura/grano | ❌ | Solo si viene en la imagen; falta **grano procedural** |
| Palmeras negras en los bordes | ✅ (por confirmar) | Capas Imagen PNG con transparencia, orden por encima de la letra |
| Solo se ve el bloque actual (3–4 líneas), sin líneas atenuadas | ❌ | Falta **modo página** (o "otras líneas" a 0 % y sin scroll) |
| Sombra suave del texto | ✅ | Sombra |

### Ref 3 — página con marcador amarillo (serif negro, fondo claro)
| Elemento | ¿Hoy? | Cómo / qué falta |
|---|---|---|
| Serif negro sobre fondo claro, muchas líneas | ✅ | Georgia + color propio + fondo claro (captura `ref3-hoy`) |
| **Marcador amarillo detrás** que avanza por palabra, esquinas redondeadas | ❌ | Hoy la palabra solo se pinta amarilla (ilegible sobre claro). Falta **estilo de resaltado "marcador"** |
| Texto del verso activo sigue negro | ❌ | Depende del anterior |
| Líneas iguales de oscuras (página) | ❌ | Desvanecido cableado; las lejanas se aclaran |
| Texto cortado por los bordes de la pantalla | ❌ | La caja no puede salirse; falta "sangrado" |
| Perspectiva suave arriba/abajo | ❌ | Falta efecto por distancia configurable (escala/rotación) |
| Línea que se parte con resaltado en varias partes | ⚠️ | El ajuste de línea existe; el marcador debe seguir el *wrap* |

**Resumen:** ninguna de las tres se puede clonar hoy. Ref 2 está más cerca (~70 %), ref 3 (~50 %), ref 1 (~40 %). Las fuentes propias y las mayúsculas **ya existen**, así que la hipótesis (e) sale gratis.

---

## 3. Funciones propuestas

Riesgos: **Rend.** = coste por fotograma; **Seg.** = riesgo al importar `.glow`. Todas con valor por defecto = comportamiento actual (diseños existentes no cambian).

| # | Función | Desbloquea | Esf. | Rend. | Seg. | Dónde |
|---|---|---|---|---|---|---|
| **F1** | **Perfil de líneas configurable**: desvanecido por distancia (0 = todas iguales), escala de inactivas, desenfoque por distancia, y "atenuar la parte no cantada de la línea activa" sí/no | 1, 2, 3 | S | nulo (ya se calcula; solo cambian constantes) | bajo: 3–4 números con `Clamp` | `DesignVisualizer`, `DesignService.Normalize`, `FullscreenWindow.xaml.cs` (bucle de opacidad), `LyricsLayout.cs` (`InactiveLineScale`, `_lineBlur`), menú en `VisualizerOptions.cs` |
| **F2** | **Modo página**: muestra la estrofa/bloque actual fijo (N líneas, p. ej. 1–8), sin scroll; cambia de página cuando el verso sale del bloque; anclaje arriba/centro/abajo; las demás ocultas. Opción "líneas antes/después visibles" | 1, 2 (y 3 opcional) | M | bajo: menos bloques visibles que hoy | bajo: entero con tope (≤ 12) + enum | `LyricsLayout.cs` (`CenterTarget`/`LayoutBlocks`), modelo, menú |
| **F3** | **Estilos de resaltado**: Color (hoy) · **Marcador** (rect. redondeado detrás de las palabras cantadas, color, relleno, radio, barrido animado, sigue el *wrap*) · Subrayado · Palabra que crece. Más "resaltar línea entera" | 3 | M–L | medio: un `Geometry` por línea activa, solo se recalcula al cambiar de palabra; 0 si está en "Color" | bajo: enum + colores hex + números | `WordHighlightLine.cs` (posiciones de palabra con `TextPointer.GetCharacterRect`), adorno detrás del `TextBlock` activo, modelo, menú |
| **F4** | **Transformaciones del bloque de letra**: espejo H/V, rotación, sesgo, desenfoque del bloque, tracking (espaciado entre letras), escala horizontal (condensar) | 1 | S–M | bajo: `RenderTransform` del contenedor; desenfoque solo si > 0 | bajo: números con tope | `VisualizerLyricsSlot` en `Visualizer.cs`, `ApplyTextStyle`, modelo, menú |
| **F5** | **Tamaño y caja sin límites estrictos**: escala hasta ~4×, interlineado desde 0,6, caja que puede salirse de la ventana (X/Y −0,3…1,3, ancho/alto hasta 150 %) y "sin margen interno" | 1, 3 | S | bajo (texto grande = más píxeles, mismo nº de elementos) | bajo: cambiar topes + prueba | `DesignService.Normalize`, `LayoutVisualizer`, `PlaceLyricsBox` |
| **F6** | **Trazo y relleno del texto**: contorno (grosor/color), texto solo contorno, relleno degradado | estilo (no imprescindible para las 3) | M | medio: `Glyphs`/`FormattedText.BuildGeometry` cuesta al cambiar de verso; desactivado = 0 | bajo | `WordHighlightLine.cs`, `LyricRender.cs` |
| **F7** | **Fondo degradado + grano**: degradado lineal/radial de 2–3 colores y grano/ruido estático (textura generada una vez, sin animación por defecto) | 2 | S–M | bajo si el grano es estático (un bitmap en caché); animado = opcional y tope de FPS | bajo | `VisualizerBackgroundKind`, `Visualizer.cs`/`VisualizerFrame.cs`, menú Fondo |
| **F8** | **Reacción al sonido en la letra**: reutilizar `SceneReaction` (bajos → escala, beat → brillo de la palabra activa) | estilo | M | medio; apagado = 0 | bajo: ya existe `SceneReaction.Normalize` | `Scene.cs` (lista en `DesignVisualizer`), motor de reacciones de `Scene.cs`, inspector |
| **F9** | **Plantillas de inicio** "Brat", "Lyric video", "Página marcada" (en la biblioteca) + inspector de la letra dentro del dock (al seleccionar "Lyrics" abre sus opciones ahí en vez de "elige una capa") | descubribilidad | S–M | nulo | nulo (vienen con la app) | `QuickDesigns.cs`/`VisualizerLibrary.cs`, `Builder.cs` |
| F10 | Constructor: rehacer, guías de alineación/ajuste, copiar/pegar estilo | comodidad | M | nulo | nulo | `SceneEdit.cs` |

---

## 4. Orden recomendado

1. **F1 Perfil de líneas** (S) — arregla de golpe "las líneas se aclaran" en las tres referencias.
2. **F5 Tamaño y caja** (S) — texto enorme y cortado por el borde (ref 1 y 3).
3. **F4 Espejo/tracking/condensar/desenfoque** (S–M) — completa la ref 1.
4. **F2 Modo página** (M) — completa ref 1 y ref 2.
5. **F3 Marcador** (M–L) — completa la ref 3.
6. **F7 Degradado + grano** (S–M) — completa la ref 2 sin imagen externa.
7. **F9 Plantillas** con las tres referencias guardadas como `.glow` de ejemplo.
8. Después, si se quiere: F6, F8, F10.

Comparado con la hipótesis del prompt: (a) ya está casi hecha, (e) ya existe; lo que más desbloquea por menos esfuerzo es F1 + F5, que no estaban en la lista.

Cada función: un commit en la rama `designer-studio`, pruebas en `Glowline.Core.Tests` (modelo, topes, `.glow` malicioso con valores fuera de rango / `NaN` / enums inválidos, siguiendo `GlowSecurityTests.cs`), claves en los 10 `Strings-*.json`, `--selftest` aislado, Release compilado.

---

## 5. Pruebas de aceptación (con `--snapshot`)

Método: `settings.json` aislado con `ActiveDesign.Visualizer` del diseño + `GLOWLINE_QA_VISUALIZER=<fondo>` + `GLOWLINE_QA_POS` en 2–3 instantes (40 s, 52 s de "Espresso"); comparar `visualizer.png` con la referencia. Para el marcador, añadir una captura a mitad de palabra (hook de depuración nuevo en `App.xaml.cs`, solo QA).

| Ref | Se acepta si… |
|---|---|
| 1 | Fondo `#8ACE00` ±3; texto negro puro en **todas** las líneas visibles; espejado (la "b" se ve como "d"); altura de x ≈ 1/9–1/7 del alto; bloque pegado al borde derecho; 5–7 líneas visibles sin scroll entre versos de la misma página |
| 2 | Texto blanco Impact mayúsculas centrado; solo el bloque actual visible (otras líneas 0 %); fondo degradado rosa→naranja con grano visible al 100 %; palmeras PNG por encima de la letra en las esquinas |
| 3 | Fondo claro; todas las líneas negras de igual opacidad; un rectángulo `#F2E600` redondeado **detrás** de las palabras ya cantadas del verso activo, que crece entre dos capturas a 0,3 s de distancia; texto que toca los bordes izquierdo/derecho/arriba/abajo |

Capturas antes: `out/designer-before/ref*-hoy*.png`. Después de cada función: `out/designer-after/` con los mismos nombres, mostradas lado a lado con la referencia.

---

## 6. Preguntas abiertas (para el usuario)

1. **Fuentes en `.glow`:** ya se empaquetan hoy. ¿Lo dejamos así o avisamos al exportar que la fuente puede tener licencia?
2. **Modo página:** ¿máximo de líneas por página? Propuesta: 1–8 (tope duro 12).
3. **Marcador:** ¿solo detrás de la palabra ya cantada (avanza palabra a palabra) o barrido continuo dentro de la palabra (más suave, algo más de CPU)?
4. **Grano:** ¿estático (gratis) o animado (cuesta un poco por fotograma, respeta el limitador de FPS)?
5. ¿Las opciones de la letra pasan al dock de Capas (inspector) o se quedan en el menú flotante actual?
6. ¿Qué funciones apruebas y en qué orden?
