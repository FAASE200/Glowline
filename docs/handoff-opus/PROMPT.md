# Prompt para Claude Opus — Glowline (WPF)

> Copia todo este archivo como primer mensaje a Opus, abierto en la carpeta `C:\Users\faaS\Documents\GlowlineWorkspace\Glowline`.
> Las herramientas de prueba están en `docs/handoff-opus/tools/`. Todo lo escrito aquí lo verificó el asistente anterior en esta misma máquina el 2026-12-06, salvo lo marcado como **hipótesis**.

---

## 0. Qué te pido (en orden de prioridad)

1. **Arreglar el bug de la "caja negra" sobre la letra cuando el video de fondo vuelve a empezar (loop).** Es el bloqueo principal; lo intenté varias veces y sigue ocurriendo según el usuario. Sección 4.
2. **Igualar la animación de la letra a la de Apple Music** (movimiento al cambiar de verso, transiciones suaves). Sección 5.
3. **Añadir animaciones suaves a la interfaz** (switches, sliders, segmentos, paneles, botones). Sección 6.
4. **Optimizar toda la aplicación** (CPU/GPU/memoria/arranque). Sección 7.

Responde al usuario **en español, breve**. El usuario es `fSS` (Alonso), desarrolla solo, no es experto en WPF y quiere resultados visibles; no le expliques de más.

### Reglas del proyecto (obligatorias)

- **No hagas `git push` ni abras PR.** Solo commits locales hasta que el usuario diga que hay una actualización pública lista.
- Commits con: `git -c user.name="fSS" -c user.email="172622223+FAASE200@users.noreply.github.com" commit ...` y termina el mensaje con la línea `Co-Authored-By: <tu nombre de modelo> <noreply@anthropic.com>`.
- **Toda clave nueva de texto** va en los **10** archivos `Glowline/Localization/Strings-*.json` (de, en, es, fr, it, ja, ko, pt-BR, ru, zh-CN). Un JSON inválido rompe el arranque: valida cada archivo con `json.load`.
- **No toques los datos reales del usuario** (`%LOCALAPPDATA%\Glowline`). Prueba siempre con `GLOWLINE_DATA_DIR` apuntando a una carpeta aislada (sección 3).
- No escribas malware real a disco, ni siquiera para pruebas del escáner de seguridad (hay pruebas de seguridad en `SelfTest.Security.cs`; ya existen sin payload real).
- Antes de compilar, **cierra Glowline** (`taskkill /F /IM Glowline.exe`) o el .exe queda bloqueado.
- Al terminar: pruebas Core en verde, `--selftest` (solo puede fallar la consulta de red a LRCLIB, ya fallaba antes), Release publicado e instalado (sección 3) y commit local.

---

## 1. Qué es la app y dónde está en este PC

**Glowline** es una app de Windows (WPF, .NET 10) que muestra **letras sincronizadas** de la música que suena en cualquier reproductor (lee la sesión multimedia de Windows/SMTC), en una ventana principal a pantalla completa con portada, fondo animado, efectos reactivos al sonido y un **modo constructor ("visualizer builder")** donde el usuario compone una escena (texto, imágenes, formas, créditos, fondo de imagen/GIF/**video**) que se puede exportar/importar como archivos `.glow`.

| Qué | Dónde |
|---|---|
| Repositorio (git, rama `claude/visualizer-mode`, remoto `https://github.com/FAASE200/Glowline.git`) | `C:\Users\faaS\Documents\GlowlineWorkspace\Glowline` |
| Proyecto WPF (app) | `Glowline\Glowline\` (`Glowline.csproj`, v0.9.45, `net10.0-windows10.0.19041.0`, NAudio) |
| Lógica sin UI (modelos, letras, parseo, ajustes) | `Glowline\Glowline.Core\` (net10.0) |
| Pruebas del Core (runner propio, 119 pruebas) | `Glowline\Glowline.Core.Tests\` |
| Android / puente | `Glowline.Android`, `Glowline.Bridge` (no los toques para esta tarea) |
| Instalador | `Glowline\Glowline\installer\Glowline.wxs`, scripts en `Glowline\Glowline\tools\` |
| **Ejecutable instalado** (el que usa el usuario) | `%LOCALAPPDATA%\Programs\Glowline\Glowline.exe` (hay `Glowline.exe.bak` con la versión previa) |
| **Datos reales del usuario** (¡no tocar!) | `%LOCALAPPDATA%\Glowline\` → `settings.json`, `log.txt`, `cache\`, `visualizer\` (fondos importados, p. ej. `bg-*.mp4`), `visualizers\` |
| Notas de versión | `Glowline\docs\release-notes\` |

Ventana principal = `FullscreenWindow` (se crea en `App.xaml.cs` ~línea 265 como `Primary`). `MainWindow` es la ventana de ajustes/biblioteca.

### Mapa de archivos (los que importan)

`Glowline\Glowline\` — `FullscreenWindow` es una clase `partial` repartida por tema:

- `FullscreenWindow.xaml` / `.xaml.cs` — ventana, **bucle por fotograma `OnFrame`** (`CompositionTarget.Rendering`, ~línea 895): avanza el scroll de letras, resalta palabras, interludios, opacidades, SoundSense, partículas.
- `FullscreenWindow.LyricsLayout.cs` — bloques de letra (`_blocks` = `TextBlock` en el `Canvas LinesLayer`), `_tops/_heights`, `CenterTarget()`, **animación de scroll** (`StepScroll`, `ApplyGlideSpread`, `BeginGlide`), transiciones por verso (`AnimateVerseTransition`, `AnimateVisualizerVerseTransition`).
- `WordHighlightLine.cs` — relleno palabra por palabra de la línea activa (+ animaciones de palabra: Fade/Slide/Zoom/Bounce/Rise/Blur/Elastic/Pulse/Wave).
- `FullscreenWindow.Visualizer*.cs` — modo visualizer/constructor:
  - `Visualizer.cs` carga/descarga fondos (`LoadVisualizerBackground`, `UnloadVisualizerBackground`, `SyncVisualizerPlayback`), menú, edición.
  - `VisualizerVideo.cs` — **el loop del video (el bug)**.
  - `VisualizerContrast.cs` — color de texto automático según el fondo (muestrea el video en miniatura), **sombra** (`DropShadowEffect` en `VisualizerLyricsSlot`) y **velo** detrás de la letra (`VisualizerLyricsVeil`).
  - `VisualizerCredits.cs`, `VisualizerFrame.cs` (`LayoutVisualizerBackground`), `VisualizerLibrary.cs`, `VisualizerOptions.cs`.
- `FullscreenWindow.Builder*.cs`, `Scene*.cs` — dock del constructor, capas, inspector, escena.
- `FullscreenWindow.SettingsPanel.cs`, `MainWindow.xaml(.cs)` — paneles de ajustes.
- `Services\InterfaceStyleService.cs`, `ThemePaletteService.cs`, `App.xaml` — **sistema de estilos de interfaz** (Classic, Studio, Terminal, **Apple** = por defecto): recursos `Ui*` intercambiables (`UiSwitch*`, `UiTrackHeight`, `UiRadiusTrack`, `SettingsSwitchOn`, `SettingsSliderThumb`, `SettingsSegActive`...).
- `Services\MonotonicClock.cs` (reloj para animaciones), `SoundSenseService.cs` (captura de audio con NAudio → beat/BPM), `NowPlayingHub.cs`, `OverlayServer.cs` (overlay OBS), `DiscordPresence.cs`.
- `Glowline.Core\Services\LyricsService.cs` — resuelve letras (Lrcmux / LyricsPlus / LRCLIB), `GetAdjustedPosition()`, `GetLineIndex()`.
- `SelfTest*.cs`, `SceneDebug.cs`, `Diagnostics.cs` — ganchos de QA/autoprueba.

---

## 2. Cómo funciona el flujo de letras (lo necesario)

1. `MediaSessionService` lee la sesión de reproducción (SMTC) → `LyricsService` busca la letra sincronizada y extrapola la posición.
2. `OnFrame` (cada fotograma) calcula `pos = _lyrics.GetAdjustedPosition()`, decide `intro`/`interlude`, obtiene `index = GetLineIndex(pos)`; si cambia, `ApplyCurrentLine(index)` (asigna el `DropShadowEffect` `_darkGlow/_fusionGlow` al bloque activo, crea el `WordHighlightLine`, lanza la transición del verso).
3. Posición vertical: todo el `LinesLayer` se mueve con `ScrollTransform` (`TranslateTransform`); cada bloque tiene `Canvas.Top = _tops[i]`.
4. **Scroll actual (hecho por el asistente anterior):** al cambiar de verso empieza un "glide" de 0,62 s con curva coseno simétrica; las líneas de abajo salen 42 ms después una de otra (hasta 5 líneas, vía `Canvas.SetTop` por línea). Ajuste `AppSettings.TimedLyricScroll` (por defecto activo) y se omiten las animaciones de "subida" (`Slide/Roll`, `Slide/Rise`) mientras esté activo.

---

## 3. Cómo compilar, probar y publicar (comprobado)

```powershell
cd C:\Users\faaS\Documents\GlowlineWorkspace\Glowline
taskkill /F /IM Glowline.exe 2>$null
dotnet build Glowline\Glowline.csproj -c Debug
dotnet run --project Glowline.Core.Tests -c Release        # 119 pruebas
```

**Autoprueba** (con datos aislados): `Glowline.exe --selftest` con `GLOWLINE_DATA_DIR=<carpeta vacía>`. Solo debe fallar `LRCLIB synced fetch + parse` (red).

**Release e instalación:**

```powershell
dotnet publish Glowline\Glowline.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -o <carpeta-temporal>
Copy-Item <carpeta-temporal>\Glowline.exe $env:LOCALAPPDATA\Programs\Glowline\Glowline.exe -Force
```

**Entorno de prueba aislado** (así probó el asistente anterior):

1. Crea una carpeta, p. ej. `C:\Users\faaS\glowline-test`, y define `GLOWLINE_DATA_DIR` a esa carpeta antes de lanzar `Glowline.exe` (Debug: `Glowline\Glowline\bin\Debug\net10.0-windows10.0.19041.0\Glowline.exe`).
2. Copia desde `%LOCALAPPDATA%\Glowline\` a esa carpeta: `settings.json` y la subcarpeta `visualizer\` con los `bg-*.mp4` (copias, no originales).
3. Edita el fondo con `python docs\handoff-opus\tools\variant.py BackgroundFile='"bg-f949737a78a3f6a93e70ff79.mp4"' BackgroundSpeed=1` (lee `GLOWLINE_DATA_DIR`). Claves en `settings.json` → `ActiveDesign.Visualizer`.
4. Para que haya letras reales, tiene que sonar música en un reproductor con SMTC (el usuario usa **Brave** reproduciendo YouTube Music/Spotify web). La app abre la ventana principal sola; con el visualizer activo en los ajustes carga el video al arrancar. El log queda en `<GLOWLINE_DATA_DIR>\log.txt` (busca `visualizer video:`).
5. Varios QA internos por variable de entorno con `--snapshot <carpeta>`: `GLOWLINE_QA_SCENE=1`, `GLOWLINE_QA_STYLES=1`, `GLOWLINE_QA_VISUALIZER=<archivo>`, `GLOWLINE_QA_TRACK=titulo|artista|album|duracion`, `GLOWLINE_QA_POS=<segundos>` (ver `App.xaml.cs` ~líneas 530–1000). El snapshot **pausa** la reproducción.

**Herramientas de captura** en `docs\handoff-opus\tools\` (PowerShell, usar `-ExecutionPolicy Bypass`; la salida va a `docs\handoff-opus\out\`, ignorado por git):

- `front.ps1` — pone Glowline al frente para que las capturas de pantalla lo vean.
- `watch4.ps1 -Seconds N -Name x` — captura la pantalla completa a ~50 fps y **marca fotogramas cuya luminancia media cae por debajo del 70 % de la mediana**. ⚠️ **Limitación importante:** solo detecta oscurecimientos de *toda* la imagen. Una caja negra pequeña sobre la letra **no** lo dispara (ver sección 4.4).
- `cap3.ps1 -Seconds N` — buffer en memoria de fotogramas reducidos (480×270) que luego se guardan; útil para analizar movimiento.
- Las capturas por `CopyFromScreen` necesitan `SetProcessDPIAware` (ya incluido).

El asistente anterior **no pudo abrir Apple Music** (está bloqueado para control del equipo): la referencia de animación se basa en descripciones públicas, no en observación directa. Tú tampoco tendrás ese acceso si usas computer-use; el usuario tiene Apple Music instalado y puede grabar un video de referencia si hace falta (pídeselo).

---

## 4. TAREA 1 — Bug: caja negra sobre la letra al reiniciar el loop del video

### 4.1 Síntoma (palabras del usuario)

> "aparecen cuadrados negros en las letras, al parecer es cuando vuelve a empezar el video de fondo" … "el bug de la caja negra en la letra al reinicio del loop sigue presente"

- Ocurre en el **modo visualizer con fondo de video**, justo cuando el video llega al final y vuelve a empezar.
- Se ven **rectángulos negros sobre/detrás de las letras** (bloques de texto de la letra y créditos) durante uno o pocos fotogramas. No es (necesariamente) que todo el fondo se ponga negro.
- Tras el primer intento de arreglo (crossfade entre dos reproductores) el usuario vio además el **fondo entero parpadear negro**; se corrigió después (ver 4.3), pero **la caja negra sobre la letra sigue**.
- Vídeos del usuario para reproducir: `%LOCALAPPDATA%\Glowline\visualizer\bg-3f0007…mp4`, `bg-45a2ce…mp4`, `bg-64028c…mp4`, `bg-6553b5…mp4` y el más reciente `bg-f949737a78a3f6a93e70ff79.mp4` (18,0 s, 1920×1080, velocidad 1×). Los otros se probaron a 2×.
- Configuración del usuario relevante: estilo de interfaz **Apple**, `Visualizer.LyricsBackdrop = true` (velo detrás de la letra), sombra de la letra activa, créditos visibles, GPU normal (render por hardware; `--soft` fuerza software).

### 4.2 Cómo está montado hoy (`FullscreenWindow.VisualizerVideo.cs`)

- Dos `MediaElement` a pantalla completa apilados en `VisualizerMediaCanvas`: **A** = `VisualizerVideo` (XAML) y **B** = `_videoB` (creado en código), mismo tamaño/posición (`LayoutVisualizerBackground` espeja a B).
- A reproduce normal. B espera **pausado en el primer fotograma** (`ScrubbingEnabled=true`, `Opacity=1` pero **detrás** de A por `Panel.ZIndex`; con `Opacity=0` WPF no conserva la imagen, comprobado). Un `DispatcherTimer` de 30 ms (`VideoLoopTick`) mira `ActiveVideo.Position`; cuando faltan ≤ 12 ms (`VideoCutLeadSeconds`) o llega `MediaEnded`, `CutToNextVideo()`: B pasa al frente (`ZIndex 2`) y `Play()`, A hace `Pause()` y **450 ms después** se rebobina (`Position = 0`) quedando detrás, lista para su turno. Se alternan.
- Otras piezas: `VideoOpenedFirst` (lee `NaturalDuration`), `VideoPauseAll/ResumeAll` (minimizado/pausa), `VideoSetSpeed` (`BackgroundSpeed` 0,25–2×). Si el video dura < 1,6 s se hace el reinicio simple (`Position=0; Play()`).
- El muestreador de contraste (`VisualizerContrast.cs`) lee `ActiveVideo` para decidir texto claro/oscuro.

### 4.3 Historial de intentos (qué se probó y qué resultó)

| # | Intento | Resultado |
|---|---|---|
| 1 | Reinicio simple de un solo `MediaElement` (`Position=0; Play()`) | **Pinta un fotograma vacío**; encima de la letra/créditos se ve como bloque negro. Es el bug original. |
| 2 | Refrescar efectos de texto al `MediaEnded`; `ScrubbingEnabled`; `MediaTimeline` con repetición; desactivar sombra/velo/efecto de créditos | **Ninguno lo arregló** (probado con el detector de luminancia global). |
| 3 | Dos reproductores con **crossfade** de 0,5 s | El fondo parpadeaba negro y el usuario no quiere transición (quiere corte seco). |
| 4 | Dos reproductores, el 2.º arranca 0,22 s antes oculto (`Opacity=0`) y se corta al final | Sin negro global en pruebas, pero el 2.º reproductor ya iba ~0,2 s adelantado (se come el inicio) y `Opacity=0` no mantiene imagen. |
| 5 | **Actual**: B pausado en el 1.er fotograma, detrás de A; corte por z-order, `Play()`, rebobinado diferido de A | Con el detector global: **0 fotogramas oscuros** en 3 cortes seguidos del video de 18 s; `Position` de B = 0,000 s al cortar. Una versión intermedia (rebobinar A *inmediatamente*) sí daba 4–5 fotogramas totalmente negros, por eso el rebobinado se difiere. **El usuario sigue viendo la caja negra sobre la letra.** |

### 4.4 Por qué mis pruebas pueden no haber reproducido su bug

- `watch4.ps1` promedia la luminancia de la **pantalla completa a 192×108**. Un bloque negro del tamaño de una línea de letra (~3–6 % del área) **no baja la media un 30 %**. Es muy probable que el bug real **no lo detecte** mi herramienta.
- Solo probé a fondo con **un** video (18 s, 1×). Los de 2× solo se probaron antes de los últimos cambios.
- No se probó con minimizar/restaurar, cambio de canción, cambio de velocidad en vivo, ni con `--soft` (render por software).

### 4.5 Hipótesis (no verificadas) para investigar

1. **Efecto de sombra sobre un contenedor con video debajo.** `VisualizerLyricsSlot.Effect = DropShadowEffect { ShadowDepth = 0, RenderingBias = Performance, Color = tone }` (en `VisualizerContrast.cs`, ~línea 95). Cuando el `MediaElement` presenta un fotograma nuevo/vacío, WPF puede re-rasterizar el efecto y dibujar un fotograma con la **sombra negra sin desenfocar** (los "cuadrados" son la sombra del color `tone`, negro cuando el texto es blanco). Lo que se probó (quitar el efecto) fue con el detector global, así que **repite esa prueba con un detector local**.
2. **Efectos por bloque** `_darkGlow/_fusionGlow` en el bloque activo (`block.Effect` en `ApplyCurrentLine`) y `WordHighlightLine` con `RenderTransform` (`Group`, origen 0,5/0,5): una `TextBlock` con `Effect` se dibuja en una textura intermedia que se invalida cuando la capa de video cambia → posible fotograma de textura sin rellenar.
3. **El muestreador de contraste** (`VisualizerContrast`) copia el `ActiveVideo` a 64×36 cada ~1 s; justo en el corte puede leer un fotograma vacío → decide "fondo claro" y cambia el color del texto/velo (tinte oscuro) durante un instante, o usa `RenderTargetBitmap` que fuerza otro paso de composición. Ya existe `InvalidateVisualizerContrast()` en `MediaEnded`.
4. **Velo** `VisualizerLyricsVeil` (RadialGradientBrush con color `tone` y alfa): si el color del velo es negro y se re-evalúa al cambiar el fondo, un fotograma con alfa mal calculado se vería como caja negra.
5. **Decodificación/superficie del `MediaElement`**: al `Play()` desde pausa, WPF/MF puede recrear la superficie D3D del elemento y mostrar negro 1–3 fotogramas — pero eso, con B detrás de A, quedaría tapado por A; lo que no está tapado es lo que se dibuja **encima** del video (letra, créditos).
6. Alternativas arquitectónicas si nada de lo anterior lo resuelve: (a) renderizar el video con `MediaPlayer` + `VideoDrawing` en un `DrawingVisual`/`DrawingBrush`, (b) transcodificar al importar para que el loop sea sin cortes y usar el reinicio por `MediaTimeline.RepeatBehavior=Forever` (se probó una vez, no cambió), (c) decodificar con Media Foundation/`Windows.Media.Playback` + `MediaPlayerElement`, (d) pre-decodificar a una secuencia de texturas para videos cortos, (e) renderizar la letra en una capa que no use `Effect` (sombra "falsa" duplicando el texto con un pincel desenfocado precalculado).

### 4.6 Método sugerido (no repitas los errores del intento anterior)

1. **Primero reproduce y mide bien.** Escribe un detector **local**: captura la región de la columna de letras (y de los créditos) a resolución completa a ≥ 60 fps en memoria, y marca fotogramas donde un rectángulo de la región cae a luminancia < ~8 mientras el mismo píxel de fotogramas vecinos (±3) está > 25. Guarda los fotogramas marcados como PNG y **míralos** (hay contact sheet sencillo con Pillow). Solo cuando veas la caja en la captura tienes la reproducción.
2. Alterna **una variable cada vez** con interruptores temporales por variable de entorno (efecto de sombra del slot, velo, `_darkGlow`, créditos, muestreador de contraste, `--soft`, B detrás/delante) y repite el detector local sobre ≥ 5 cortes del video de 18 s y de los de 2×.
3. Cuando la causa esté clara, arréglala **sin transiciones visibles** (el usuario quiere un corte seco, "que el video simplemente se reinicie") y sin saltarte el inicio ni el final del video.
4. Verifica también: pausa/reanudar, minimizar/restaurar, cambiar `BackgroundSpeed`, cambiar de video, apagar el visualizer, videos < 1,6 s, y que `CutToNextVideo` no deje un reproductor huérfano reproduciendo detrás (CPU/GPU).
5. Documenta la causa raíz real en un comentario breve en `FullscreenWindow.VisualizerVideo.cs`.

---

## 5. TAREA 2 — Animación de la letra "como Apple Music"

Estado actual (ya hecho, mantenlo o mejóralo): ver sección 2, punto 4. El usuario pidió, en este orden:

1. Que la letra **realmente vaya bajando** (desplazamiento real, no una animación de abajo-arriba por cada verso).
2. Que **no sea scroll continuo**: se queda quieta y baja al siguiente verso.
3. Que **baje cuando aparece la primera palabra del verso de abajo**.
4. Aceleración y frenado **igual de suaves y duraderos**; tomando de ejemplo **Apple Music a pantalla completa**.
5. Que sea **más rápido** (de 0,95 s se pasó a 0,62 s con cascada de 42 ms por línea).
6. Ahora: "que las animaciones de las letras sean lo mismo a Apple Music, transiciones suaves".

Lo que no se ha hecho y puedes evaluar (Apple Music, iOS/macOS/Windows): curva tipo **resorte** (arranque rápido, asentamiento largo; el usuario pidió simetría antes, **pregúntale o ofrece ambas con un ajuste**), **línea activa a escala mayor** y las demás con **desenfoque y opacidad según la distancia** a la línea activa, **retardo en cascada** hacia abajo (ya está), transición suave de resaltado palabra a palabra, puntos de intro/interludio animados, y respeto a `ReduceMotion` (`App.Designs.Active.ReduceMotion`). Fuentes públicas (no oficiales): proyectos como `HuangRunHua/Apple-Music-Lyric-Animation`, `@applemusic-like-lyrics/core`, `mageshsridhar` gist (SwiftUI). No hay números oficiales de Apple.

Archivos: `FullscreenWindow.LyricsLayout.cs`, el bloque de scroll en `OnFrame` (`FullscreenWindow.xaml.cs` ~línea 965), `WordHighlightLine.cs`, `TextStyle.cs`, `LyricRender.cs`. Las animaciones de verso por diseño (`design.Animations.VerseTransition`) y del visualizer (`VisualizerVerseTransition`) siguen existiendo cuando `TimedLyricScroll` está apagado.

Cómo verificar: añade un registro temporal de posición de líneas por fotograma (como hizo el asistente anterior: `Log.Write` de `Canvas.GetTop + _scrollOffset` de la línea actual y de la 1.ª y 4.ª siguientes durante un glide) y comprueba que sale una curva suave, sin saltos, y que termina exactamente en `CenterTarget()`. Quita el registro al terminar.

---

## 6. TAREA 3 — Animaciones suaves en la interfaz

Pedido del usuario: "añadir animaciones suaves en el UI como los switches".

- Plantillas de controles: `FullscreenWindow.xaml` (`SettingsSwitch`, sliders, `SettingsSegmentBar`, radio `SettingsStyleAppleRadio`) y `MainWindow.xaml` (mismos estilos para ventana de ajustes). Los colores/medidas vienen de recursos `Ui*` que `InterfaceStyleService.Apply` intercambia por estilo (Classic/Studio/Terminal/Apple).
- Hoy los cambios de estado de switch/segmento/radio son mayormente **instantáneos** (triggers que cambian valores). Objetivo: deslizamiento del pulgar del switch con resorte/ease (≈180–240 ms), fundido del color de la pista, estiramiento ligero del pulgar al pulsar (estilo iOS), segmento activo que **se desliza** entre opciones, hover/pressed con transiciones cortas (≈120 ms), paneles que entran/salen con ease (el panel de ajustes y el dock del constructor ya tienen algo, revisa que sea coherente), y aparición/desaparición suave de menús.
- Implementación: `VisualStateManager` / `Storyboard` en las plantillas, o `ThicknessAnimation`/`DoubleAnimation` con `CubicEase`/`ExponentialEase`; **respeta `ReduceMotion`** y no uses `DispatcherTimer` para animar. Mantén el estilo Apple como referencia y que Classic/Studio/Terminal sigan funcionando (hay QA: `GLOWLINE_QA_STYLES=1` con `--snapshot` genera capturas de cada estilo y tema).
- Mantén las nuevas animaciones **baratas** (solo transformaciones/opacity, sin efectos de desenfoque en el hilo de UI).

---

## 7. TAREA 4 — Optimizar toda la aplicación

Sin números previos: **mide primero**. Sugerencias de dónde mirar:

- **`OnFrame`** (`FullscreenWindow.xaml.cs`) corre cada fotograma de render: recorre todos los bloques fijando `Visibility`/`Opacity`, llama a `ApplyTextStyle`, `UpdateScene`, `ApplySoundSense`, `ApplyCoverMotion`, partículas, `UpdateProgressAndTime`. Limitar el trabajo a bloques visibles, cachear cálculos, evitar asignaciones por fotograma (listas, strings de log, `Brush` nuevos), y bajar la frecuencia cuando está en pausa (ya hay un límite de 50 ms en pausa y 33 ms en render por software).
- **Efectos** (`DropShadowEffect` en bloque activo y en el slot de letras, desenfoques de portada/fondo): son los candidatos a mayor coste de GPU; evalúa `RenderingBias.Performance`, cachear con `BitmapCache`, y no tener efectos en elementos que cambian cada fotograma.
- **Video de fondo**: dos `MediaElement` (el de espera pausado también consume memoria de superficie); asegúrate de liberar al apagar el visualizer; pausa todo si la ventana está minimizada/oculta.
- **Muestreo de contraste**, `SoundSenseService` (captura NAudio + detección de BPM), `DispatcherTimer`s varios, `OverlayServer` (servidor local), `DiscordPresence`: revisa intervalos y que se detengan cuando no se necesitan.
- **Arranque**: el exe único autoextraíble pesa ~82 MB (`PublishSingleFile` + compresión); mide tiempo hasta la primera ventana, la carga de `settings.json`, la biblioteca de visualizers y la pantalla de carga (`SplashScreen.cs`); evalúa `ReadyToRun`/`TieredPGO` si ayuda **sin** romper el autoextraíble ni el actualizador (`UpdateService.cs`).
- **Memoria**: portadas y fondos en caché (`cache\`), GIF animados (`LoadVisualizerGifAsync`), `RenderTargetBitmap` del muestreador.
- Herramientas: Administrador de tareas / `dotnet-counters`, `Stopwatch` en secciones calientes con `Log.Write` temporal, y el Visual Studio Profiler si está disponible. Reporta **antes/después** (CPU % en reproducción con visualizer de video, CPU % en pausa, RAM, tiempo de arranque).
- No cambies comportamiento visible ni el formato de `settings.json`/`.glow` (hay pruebas de seguridad y de importación en `SelfTest*.cs` y en `Glowline.Core.Tests`).

---

## 8. Definición de terminado

- [ ] **Bug de la caja negra**: capturas locales a ≥ 60 fps de ≥ 5 reinicios del loop con **cero** cajas negras sobre letra y créditos, con al menos 3 videos del usuario (incluido el de 18 s) y en render por hardware **y** `--soft`. Adjunta la evidencia (ruta de los PNG o resumen del detector local).
- [ ] Letra: movimiento suave tipo Apple Music verificado con registro de posiciones; sin saltos al cambiar de verso, al buscar (seek) ni al empezar/terminar interludios.
- [ ] UI: switches/segmentos/radios/paneles animados en los 4 estilos; `GLOWLINE_QA_STYLES=1 --snapshot` sin regresiones visuales (mira las capturas).
- [ ] Optimización: medidas antes/después en la respuesta final; sin regresiones.
- [ ] `dotnet run --project Glowline.Core.Tests -c Release` → 119 pruebas en verde (o más si añades).
- [ ] `--selftest` solo con el fallo de LRCLIB.
- [ ] Release publicado e **instalado** sobre `%LOCALAPPDATA%\Programs\Glowline\Glowline.exe` (cierra Glowline antes; el `.bak` es el respaldo del instalado original).
- [ ] Commit(s) locales, **sin push**.
- [ ] Respuesta final al usuario: en español, breve; qué se arregló, qué evidencia hay, qué **no** pudiste verificar; y, si el usuario debe decidir algo, **una** pregunta al final.

## 9. Notas finales / trampas conocidas

- `MediaElement` con `Opacity=0` **no conserva** el fotograma; manténlo en `Opacity=1` y detrás de otro, o usa otra técnica.
- `Start-Process` sobre un `.glow` falla en el entorno de las herramientas; usa `explorer.exe <archivo>`.
- Los scripts de captura necesitan que la ventana esté **visible y al frente** (`front.ps1`), si no capturan el escritorio.
- Los videos del usuario en `%LOCALAPPDATA%\Glowline\visualizer\` y el ajuste activo (`ActiveDesign.Visualizer.BackgroundFile`) son suyos: el asistente anterior dejó el ajuste activo del usuario apuntando a una **imagen de QA** (`bg-edc1bbeb…png`) tras pruebas anteriores; si lo vas a cambiar, avísale.
- El asistente anterior importó dos `.glow` de prueba a la biblioteca real y los borró; confirma que no quedan archivos `viz-*.glow` de pruebas en `%LOCALAPPDATA%\Glowline\visualizers` (hoy la carpeta está vacía).
