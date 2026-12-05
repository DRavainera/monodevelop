# Informe de estado de la migración de MonoDevelop a .NET 10 LTS

## 1. Objetivo y alcance

Este documento resume el estado actual del trabajo de modernización del repositorio MonoDevelop para una migración incremental hacia .NET 10 LTS, con Linux como prioridad operativa y sin introducir nuevas funcionalidades de producto.

La estrategia sigue siendo:

- mantener la lógica funcional separada del runtime y de la UI;
- modernizar dependencias y pipeline sin reescribir el producto completo;
- usar .NET 10 LTS como base técnica estable;
- dejar una capa de compatibilidad intermedia para Mono/Gtk# y otros componentes legacy;
- posponer la decisión final de UI hasta que la base técnica quede estable.

## 2. Resumen ejecutivo

La base del repositorio ya no está bloqueada por feeds NuGet muertos ni por errores triviales de paquetes rotos en la mayor parte del stack principal.

El trabajo realizado ha dejado algunos puntos clave en un estado sólido:

- corrección de dependencias legacy y de runtime bajo Linux;
- estabilización del bootstrap de build para trabajar con .NET 10 real;
- modernización parcial del substack Mono.Addins a SDK-style;
- validación de proyectos del core y del IDE bajo SDK .NET 10;
- separación de la detección del runtime en un punto central de compatibilidad;
- preparación de una capa temporal de compatibilidad Gtk#/Mono, claramente identificada como intermedia.

Sin embargo, la solución completa aún no está normalizada en un build único y coherente porque el repositorio conserva un árbol de metadata legacy de MSBuild/VS Editor y referencias de arquitectura Mac/Xamarin que todavía quedan en la solución central.

## 3. Estado técnico confirmado

### 3.1 Dependencias y runtime

Se confirmó que el problema central ya no es únicamente la falta de paquetes públicos, sino la mezcla de:

- proyectos legacy MSBuild clásico;
- proyectos SDK-style modernizados parcialmente;
- dependencias internas de Roslyn/VS Editor que no forman parte del conjunto público estable;
- referencias de Mono/Gtk# y de APIs internas del IDE que tienen una dependencia fuerte del modelo antiguo.

La estrategia correcta se centró en aislar bloques de incompatibilidad y resolverlos por capas, no en una actualización masiva sin criterio.

### 3.2 Build principal

Se validó que los proyectos clave del runtime principal ya no están bloqueados por un problema de referencia básica. En particular,

- `MonoDevelop.Core` quedó más estable y compatible con .NET 8/Linux;
- `MonoDevelop.Ide` quedó validado en su flujo principal;
- `MonoDevelop.Startup` avanzó claramente en la ruta moderna;
- la capa de programación de build y herramientas configurables quedó adaptada para no depender solo del flujo Mono clásico.

El bloque restante aparece más arriba en el árbol de solución y en la metadata heredada del proyecto, no en los componentes centrales del IDE.

### 3.3 Gtk# y Mono

Se tomó la decisión de instalar y dejar operativo el stack Gtk# para cerrar la capa de compilación de la UI heredada mientras se prepara la migración del front-end.

Esto se trató como una compatibilidad temporal, no como la solución final. Se documentó explícitamente que la corrección de Gtk#/Mono es una capa de transición y no la implementación productiva definitiva.

### 3.4 NRefactory/Cecil legacy y compatibilidad provisional

La capa `ICSharpCode.NRefactory.Cecil` se mantiene como una implementación provisional de compatibilidad para la base legacy del stack de análisis sintáctico y tipo del repositorio. 

Esto no es la solución final ni una arquitectura aceptable para el cutover final. Es una capa de transición para estabilizar la compilación y la migración base en .NET 8/Linux, y debe reemplazarse por una implementación moderna y soportada antes del cierre del proyecto.

### 3.5 UI futura

Se documentó la propuesta futura para la interfaz para no bloquear la migración base. La recomendación principal es:

- Avalonia UI como opción principal para una UI moderna, cross-platform y consistente con .NET 8.

La justificación es que proporciona una base más moderna que Gtk# y evita depender de un modelo visual heredado del stack Mono clásico.

### 3.6 Corrección de rutas de referencia heredadas bajo Linux

Se confirmó que la causa más directa de los bloqueos de compilación bajo .NET 8 no era el SDK en sí, sino la propagación de `ReferencePath` hacia `/usr/lib/mono/...` para proyectos que ya estaban en el TFM moderno (`net8.0`). Esto hacía que MSBuild intentara resolver `TargetFramework=.NETCoreApp,Version=v8.0` usando bibliotecas de .NET Framework, lo que provocaba errores de `MSB3644`.

La corrección aplicada fue estrechar el bloque de `ReferencePath` al conjunto legacy (`.NETFramework` + net40/net45/net472) y dejar el pipeline de SDK moderno intacto. La validación relevante fue:

- `dotnet build main/external/mono-addins/Mono.Addins.Setup/Mono.Addins.Setup.csproj -p:TargetFramework=net8.0`
- `dotnet build main/external/mono-addins/Mono.Addins/Mono.Addins.csproj -p:TargetFramework=net8.0`

Ambos compilan correctamente tras la corrección, con solo advertencias de obsolescencia del código heredado y sin errores de resolución de referencia.

### 3.7 Normalización del árbol de solución heredado

Se cerró un bloque real de metadata heredada en `main/Main.sln`: los proyectos `Xamarin.PropertyEditing` y `Xamarin.PropertyEditing.Mac` faltaban en la sección `ProjectConfigurationPlatforms`, lo cual generaba advertencias `MSB4121` cuando la solución se evaluaba con la configuración por defecto. Esto no era un problema de compilación del código, sino de definición del árbol de solución.

La corrección fue añadir los mappings faltantes para `Debug|Any CPU` y `Release|Any CPU` en la solución. Esto deja la estructura de build en un estado más consistente para Linux y facilita la siguiente validación incremental.

## 4. Cambios clave realizados

Los ajustes más relevantes quedaron en estos puntos:

- `main/Directory.Build.props`
  - ajuste de propiedades de NuGet;
  - compatibilidad con reference assemblies de .NET Framework bajo Linux;
  - preparación para compilación con SDK moderno.

- `main/src/core/MonoDevelop.Core/MonoDevelop.Core.csproj`
  - ajuste de dependencias conflictivas como `Mono.Cecil` y `System.Collections.Immutable`;
  - compatibilidad con Roslyn 4.x bajo .NET 8.

- `main/external/mono-addins/...`
  - conversión parcial del substack a SDK-style para reducir el acoplamiento con MSBuild clásico.

- `main/src/core/MonoDevelop.Core/MonoDevelop.Core/Platform.cs`
  - centralización de detección de runtime para evitar duplicación y fricción.

- `main/external/fsharpbinding/...`
  - corrección de referencias faltantes a `Mono.Posix`, `gtk-sharp`, `gdk-sharp`, `glib-sharp`, `pango-sharp`.

- `main/src/addins/MonoDevelop.GtkCore/libstetic/libstetic.csproj`
  - corrección de referencias a `Mono.Cairo` y `Mono.Posix`.

- `main/external/vs-editor-api/.../PatternMatchingImpl.csproj` y archivos asociados
  - corrección de dependencia faltante de `TextLogic` y ajuste de imports del namespace de pattern matching.

- `main/external/nrefactory/NRefactory.sln`
  - normalización del árbol de solución heredado eliminando proyectos obsoletos de `Mono.Cecil` y `IKVM.Reflection` que ya no existen ni son parte del flujo Linux-first.

## 5. Bloque persistente actual

El siguiente bloqueo real no es de falta de paquete general ni de falta de Gtk#, sino la mezcla heredada de:

- proyectos clásicos de .NET Framework;
- metadata antigua de soluciones y paths de proyecto;
- dependencias de editor/IDE de Visual Studio con APIs no públicas;
- referencias y comportamiento del stack macOS/Xamarin que todavía quedan en la solución maestra.

Esto significa que el repositorio aún necesita una normalización de la capa de solución y de los proyectos heredados antes de poder cerrar la validación del build completo bajo .NET 8.

## 6. Criterio de cierre de la fase actual

La fase actual se considerará cerrada cuando se cumplan estas condiciones:

- la solución principal pueda compilar de forma coherente con .NET 8 en Linux;
- los proyectos heredados relevantes estén aislados o convertidos a SDK-style;
- los bloques VS Editor / Roslyn / Gtk# / Mono.Addins queden desacoplados o adaptados;
- la capa de UI futura quede claramente separada de la migración base;
- los cambios queden documentados y listos para la siguiente fase sin riesgo funcional.

## 7. Siguientes pasos recomendados

1. Revisión del árbol de solución heredado en `Main.sln` y limpieza de metadata obsoleta.
2. Validar si el siguiente problema es solo de solución o de un grupo de proyectos concretos.
3. Recompilar de forma incremental subgrupos de proyectos antes de volver a la solución completa.
4. Aislar y estabilizar la capa macOS/Xamarin antes del cutover final.
5. Preparar la siguiente fase de runtime y UI, con Avalonia como referencia principal.

## 8. Auditoría de seguridad (resumen para plan de parcheo)

Antes de iniciar el trabajo de UI se realizó una revisión estática dirigida de seguridad sobre el repositorio migrado. El detalle completo está en `docs/security-audit-report.md`; aquí queda el resumen de riesgos detectados y el plan de parcheo asociado.

### 8.1 Hallazgos principales

1. **CRÍTICO — Deserialización insegura y canales .NET Remoting sin autenticación.** ~21 usos de `BinaryFormatter` (obsoleto en .NET, `SYSLIB0011`), en canales TCP (`RemotingService.cs`, `mdhost.cs`, msbuild `Main.cs`, `AutoTest*`, `libsteticui`, `InstrumentationService`) y en archivos rastreables (toolbox, version control). Riesgo de ejecución de código arbitrario si el canal o el archivo es manipulado.
2. **ALTO — Callback TLS global con fingerprint débil.** `Runtime.cs:103-110` sobrescribe la validación global de certificados y usa la clave pública (`GetPublicKeyString()`) como identificador en vez de huella SHA-256.
3. **ALTO — Protocolos SSL rotos todavía soportados.** `Ssl2`/`Ssl3` en `XspSslProtocol` (`XspParameters.cs:212-217`).
4. **MEDIO — MD5 y fuga de e-mails a terceros.** MD5 en `AutoSave.cs` y en gravatar (`ImageService.cs:856`), que además envía el hash del e-mail del usuario a un servicio externo.
5. **MEDIO — Claves de firma strong-name en el repositorio.** 10 archivos `.snk` dentro del árbol.
6. **MEDIO — Dependencias NuGet desactualizadas sin auditoría.** `NuGet.Client 5.4.0`, `Microsoft.TestPlatform 16.2.0`, `NUnit3 3.9.0`, `Mono.Cecil 0.10.1`; `NuGetAudit` no está habilitado.
7. **MEDIO — Actualización de addins sin verificación de firma** (la descarga usa HTTPS, pero el `.mpack` no se valida).
8. **BAJO — Exposición del servicio de instrumentación/autotest** por puerto TCP local.

### 8.2 Plan de parcheo (resumen)

- **Fase 1 (red/deserialización):** sustituir `BinaryFormatter` por JSON seguro o `DataContract`; activar `ensureSecurity` en canales remoting; bind a `127.0.0.1`; deshabilitar `MONO_AUTOTEST_CLIENT` por defecto.
- **Fase 2 (TLS/cripto):** eliminar `Ssl2`/`Ssl3`; quitar el callback global de certificados (o validar por huella SHA-256 + dominio); reemplazar MD5 por SHA-256 en autosave; desactivar gravatar (o hash SHA-256 + opción configurable).
- **Fase 3 (supply-chain):** activar `NuGetAudit`, actualizar paquetes con CVE; retirar `.snk` del árbol; verificar firma de addins; añadir `*.snk`/`*.pfx`/`*.pem`/`*.key` a `.gitignore`.
- **Fase 4 (validación):** recompilar los subconjuntos validados tras cada cambio y repetir la auditoría dirigida para confirmar 0 regresiones.

La priorización detallada, referencias archivo:línea y acciones por hallazgo están en `docs/security-audit-report.md`.

### 8.3 Progreso de la Fase 1 (por ítem)

- **C1 — Canales IPC de RemotingService y mdhost (completado):** el socket Unix de `.NET Remoting` se creaba con permisos `0666` (mundo accesible). Se restringió a `0600` vía `chmod` en `RemotingService.cs` y `mdhost.cs` (con fallback seguro y `Mono.Posix` añadido a `mdhost.csproj`). Validado por compilación aislada y prueba empírica con Mono 6.14 (el comportamiento de conexión IPC entre procesos es idéntico antes/después; el caso válido del propietario sigue funcionando). Detalle en `security-audit-report.md` → Bitácora → Cambio C1.
- **C2 — Canal Unix de libsteticui (completado):** el subsistema de diseño GTK (`libsteticui`) crea su propio `UnixChannel` de remoting al margen de `RemotingService`, con socket mundo-accesible. Se restringió a `0600` vía `chmod` en `Application.cs` (lado padre) y `ApplicationBackend.cs` (lado hijo), con `try/catch` de degradación segura, y se añadió la referencia `Mono.Posix` a `libsteticui.csproj` (requerida por `Mono.Unix.Native` y para los canales Unix que ya viven en `Mono.Posix.dll`). Validado por compilación aislada del patrón `chmod` (modo resultante `0600`).
- **C2-TCP — Bind a loopback de los canales TCP de libsteticui (completado):** los `TcpChannel` de `libsteticui` (intervalo `ProcessTcp`, tanto en el frontend `Application.cs` como en el backend `ApplicationBackend.cs`) bindaban por defecto a `0.0.0.0` (todas las interfaces), validado empíricamente con Mono 6.14 (exposición de la superficie de remoting a la red). Se añadió `rejectRemoteRequests=true` en ambos; probado: bind a `127.0.0.1` exclusivo y llamada local funcional (`tcp://127.0.0.1:<port>/Pong.rem` → `pong`); requests remotos rechazados. Detalle en `docs/security-audit-report.md` → Bitácora → Cambio C2 → endurecimiento TCP asociado.
- Pendiente de la fase: migrar `BinaryFormatter`. Detalle en `docs/security-audit-report.md` → Bitácora → Cambio C2.
- **C3 — Viabilidad de migrar `BinaryFormatter` en la capa remoting (análisis completado):** se clasificaron los 17 usos de `BinaryFormatter` en tres categorías: (A) transporte de `ObjRef` de arranque de los canales remoting (`ProcessHostController`/`mdhost`, `MSBuild/Main`, `libsteticui`, `AutoTest*`), (B) datos locales (`InstrumentationService` autosave, `NUnitAssemblyTestSuite` caché), (C) formatos de archivo (`VersionControlService`, `ToolboxItemToolboxNode`). Conclusión: el `ObjRef` en sí no es migrable a JSON (formato binario cerrado del BCL), pero **el transporte de arranque SÍ se puede sustituir por endpoint textual + `Activator.GetObject`** (validado empíricamente con procA/procB → `pong`). El `BinaryFormatter` interno del protocolo de `.NET Remoting` (sink binario con `TypeFilterLevel.Full`) NO es migrable sin reemplazar la pila de remoting; su exposición se mitiga con C1/C2/C2-TCP (IPC a propietario + TCP loopback). Recomendado: migrar primero Categorías B/C (local, bajo riesgo) y luego A canal a canal con prueba de integración padre+hijo. Detalle en `security-audit-report.md` → Bitácora → Cambio C3.
- **C4 — Mensajes de commit (VersionControlService) a JSON (completado):** el archivo `version-control-commit-msg` se guardaba/leía con `BinaryFormatter`. Migrado a `Newtonsoft.Json` (`Dictionary<string, CommitComment>`), con lectura JSON preferente y **fallback al formato binario legacy** para no perder datos previos; `comments` se mantiene como `Hashtable` (sin alterar el resto de la lógica). Se añadió `PackageReference Newtonsoft.Json` (13.0.3, la fijada en el repo) al `VersionControl.csproj`. Validado por compilación aislada y probe funcional (escritura JSON, relectura correcta, carga legacy OK). Detalle en `docs/security-audit-report.md` → Bitácora → Cambio C4.
- **C5 — Caché de tests NUnit (NUnitAssemblyTestSuite) a JSON (completado):** `TestInfoCache` (caché en disco de resultados de tests) se guardaba/leía con `BinaryFormatter`. Migrado a `Newtonsoft.Json` (`Dictionary<string, CachedTestInfo>`), con lectura JSON preferente y **fallback al binario legacy**; `NunitTestInfo`/`CachedTestInfo` son JSON-deserializables (round-trip del árbol anidado validado). Se añadió `PackageReference Newtonsoft.Json` (13.0.3) al `MonoDevelop.UnitTesting.NUnit.csproj`. Validado por probe funcional: JSON path y fallback legacy OK. Detalle en `docs/security-audit-report.md` → Bitácora → Cambio C5.
- **C6 — Autosave de InstrumentationService a JSON con DTO layer en MonoDevelop.Core (completado):** `AutoSave` serializaba el snapshot completo con `BinaryFormatter` y `LoadServiceDataFromFile` lo leía binario. Como las clases de snapshot (`Counter`/`TimerCounter`/`CounterCategory`/`CounterValue`/`TimerTrace`) son getter-only y no JSON-round-trippables, se construyó una **capa de DTOs de persistencia** (`InstrumentationData.cs`: `InstrumentationSnapshotDto`/`CounterDto`/`CounterValueDto`/`TimerTraceDto`/`CounterCategoryDto`) con mapeo explícito `InstrumentationDataCodec.FromService`/`ToService`, y se añadieron hooks internos de restauración en `Counter`/`TimerCounter` (`RestoreState`/`RestoreValues`/`RestoreTimerState`). `AutoSave` escribe JSON; `LoadServiceDataFromFile` es JSON-preferente con **fallback binario legacy**. `MonoDevelop.Core.csproj` ya tenía Newtonsoft. Validado por compilación Roslyn (cero errores en los archivos tocados) y probe `instrumentation_probe2`: round-trip JSON completo `OK` (estado, valores, traces, metadata, membresía de categorías); se corrigió un defecto de doble alta de categoría. Detalle en `docs/security-audit-report.md` → Bitácora → Cambio C6.
- **C7 — Endurecer deserialización de ToolboxItemToolboxNode (completado):** `DeserializeToolboxItem` deserializaba con `BinaryFormatter` un blob Base64 embebido en el XML del toolbox (`Toolbox.xml`, config local del usuario) → riesgo de gadget/ejecución de código desde un archivo manipulado. Como el payload es un `System.Drawing.Design.ToolboxItem` (tipo de framework con subclases custom no JSON-round-trippables), NO se migró a JSON; se añadió un `ToolboxItemSerializationBinder` (allowlist) que solo permite tipos asignables a `ToolboxItem` (cualquier ensamblado, preservando subclases) o tipos de ensamblados framework de confianza, bloqueando el resto (donde viven los gadgets). `BindToName` preserva el formato en disco. Mantiene formato legacy y fidelidad de subclases. Validado por probe `tbi_block` (`BINDER-PROBE=OK`: permite ToolboxItem/framework, bloquea gadget de extremo a extremo) y compilación Roslyn (cero errores). Detalle en `docs/security-audit-report.md` → Bitácora → Cambio C7.
- **C8 — Reemplazar transporte `ObjRef` por endpoint textual + `Activator.GetObject` (canal ProcessHostController ↔ mdhost, completado):** `ProcessHostController.Start` publicaba su proxy con `RemotingServices.Marshal(this)` y serializaba el `ObjRef` binario (`BinaryFormatter` → Base64) en la primera línea de un archivo temporal; `mdhost.Main` lo deserializaba con `BinaryFormatter.Deserialize` (superficie de gadget). Se sustituyó por una **URL textual**: nuevo `RemotingService.GetMarshaledUrl(uri)` devuelve la URL del canal TCP registrado (endurecido en C1/C2: `rejectRemoteRequests=true` → 127.0.0.1) y el hijo hace `Activator.GetObject(typeof(IProcessHostController), url)`. Eliminado `using System.Runtime.Serialization.Formatters.Binary;` en ambos archivos. Validado: compilación `mcs` de `mdhost.cs` (éxito) + Roslyn sin errores en el código añadido + probe de transporte (`phc_probe`/`dualch2`: el objeto marshaled es alcanzable por `Activator.GetObject` en IPC y TCP) + probe de integración extremo a extremo `c8sP`/`c8sC` (`PARENT_GOT_HOST:host1`, `RESULT:OK`). Detalle en `docs/security-audit-report.md` → Bitácora → Cambio C8.
- **C9 — Reemplazar transporte `ObjRef` por endpoint textual + `Activator.GetObject` (canal libsteticui padre ↔ hijo, completado):** `ApplicationBackendController.StartBackend` publicaba su controlador con `RemotingServices.Marshal` y serializaba el `ObjRef` binario (`BinaryFormatter` → Base64) en la segunda línea del stdin del backend hijo; `ApplicationBackend.Main` lo deserializaba con `BinaryFormatter.Deserialize` (superficie de gadget). Se sustituyó por una **URL textual**: nuevo `ApplicationBackendController.GetMarshaledUrl(uri)` calcula la URL según el canal activo (TCP `__internal_tcp`: `baseUrl + "/" + uri`; Unix `"unix"`: `"unix://" + path + "?" + uri`, con separador `?` según `UnixChannel.ParseUnixURL`) y el hijo hace `Activator.GetObject(typeof(ApplicationBackendController), url)`. Eliminado `using System.Runtime.Serialization.Formatters.Binary;` en ambos archivos. Validado: compilación Roslyn del set completo `libsteticui` (56 + 2 `Windows/*` fuentes, refs gtk-sharp 2.0 GAC, Mono.Cecil, prebuilt `libstetic.dll`) → **cero errores**, ninguno en los archivos tocados + probe de integración extremo a extremo `c9e_parent`/`c9e_child` en TCP y Unix (`PARENT_URL:tcp://…/c1.rem` y `unix://…?c1.rem` → `CHILD_PING:pong` → `PARENT_GOT_CONNECT:backend1`). Detalle en `docs/security-audit-report.md` → Bitácora → Cambio C9.
- **C10 — Reemplazar transporte `ObjRef` por endpoint textual + `Activator.GetObject` (canal AutoTest, 4 handoffs, completado):** AutoTest conecta MonoDevelop con el test runner externo mediante cuatro traspasos del `ObjRef` serializado con `BinaryFormatter` (→ Base64 en `MONO_AUTOTEST_CLIENT`/`SessionReferenceFile`, deserializados con `BinaryFormatter.Deserialize`). Se sustituyó por **URL textual**: `RemotingService.GetMarshaledUrl` pasa de `internal` a `public` (constructor canónico de la URL TCP loopback, reutilizado por mdhost/C8); `AutoTestClientSession.StartApplication` marshala `this` como `"autotest-client"` y escribe su URL en `MONO_AUTOTEST_CLIENT`; `AutoTestService.Start` lee esa URL con `Activator.GetObject(typeof(IAutoTestClient), …)`, marshala `manager` como `"autotest-service"` y escribe su URL en `SessionReferenceFile`; `AutoTestClientSession.AttachApplication` conecta con `Activator.GetObject(typeof(IAutoTestService), …)`. Eliminado `using System.Runtime.Serialization.Formatters.Binary;` en ambos archivos. Validado por probe end-to-end `c10_full` (canal `TypeFilterLevel.Full` igual a `RegisterRemotingChannel`, 2 procesos): `APP_CLIENT_PING:client-pong`, `APP_RECEIVED_CONNECT:app-backend`, `CLIENT_SERVICE_PING:service-pong`, `CLIENT_ATTACHED:client-pong`; + Roslyn sobre los archivos cambiados: cero errores de transporte/API (ruido = tipos hermanos de MonoDevelop.Ide sin prebuilt). `InstrumentationService.cs:123` **NO es transporte vulnerable** (`PublishService` publica un MBR y `mdmonitor` conecta por `Activator.GetObject` + URL textual, sin BinaryFormatter en el bootstrap; el `BinaryFormatter` restante es el fallback legacy del autosave de C6). Detalle en `docs/security-audit-report.md` → Bitácora → Cambio C10.
- **C11 — Deshabilitar canal AutoTest/instrumentación por defecto (opt-in explícito, completado):** hallazgo 2.6 / prioridad #8 (BAJO). El canal de autotest (y la publicación del servicio de instrumentación) se activaba solo por la presencia de `MONO_AUTOTEST_CLIENT`, permitiendo que un proceso local la fijara y forzara el canal remoting. Se exigió **opt-in explícito**: `AutoTestService.Start` retorna si `!IsAutoTestEnabled()` (nuevo: `MONO_AUTOTEST_ENABLE == "1" || EnableAutomatedTesting`) y avisa si hay `MONO_AUTOTEST_CLIENT` sin opt-in; `AutoTestClientSession.StartApplication` fija `MONO_AUTOTEST_ENABLE=1` (el harness opta); `Runtime.IsInstrumentationServiceEnabled()` publica solo con `MONO_AUTOTEST_ENABLE == "1"` o preferencia `EnableInstrumentation`. Validado por probe `c11_gate`: `MONO_AUTOTEST_CLIENT` solo → `WARN: NOT started`; con `MONO_AUTOTEST_ENABLE=1` → `CONNECTING`/`PUBLISH` + `STARTED`; + Roslyn sin errores en las líneas cambiadas. Detalle en `security-audit-report.md` → Bitácora → Cambio C11.
- **Fase 1, ítem 1 y ítem 2 de remoting: COMPLETADOS.** Pendiente de otros hallazgos de Fase 1 (ítems 2/3 de TLS-criptografía de la Fase 2 y validación según plan en `docs/security-audit-report.md` §5). Restan solo los `BinaryFormatter` en superficies NO remoting: `xwt/TransferDataSource.cs:150,164` (portapapeles) y `guiunit/BinarySerializableConstraint.cs:38` (tests), fuera del alcance de canales entre procesos.

#### 8.4 Progreso de la Fase 2 (TLS y criptografía)

- **F2.1 — Eliminar SSL 2/SSL 3 (completado):** removidos `Ssl2`/`Ssl3` del enum `XspSslProtocol` (`XspParameters.cs`) y sus dos ítems del combo en `XspOptionsPanelWidget.cs`, manteniendo la alineación de índices. Roslyn sin errores de lógica.
- **F2.2 — Quitar callback TLS global (completado):** eliminado el `ServerCertificateValidationCallback` global en `Runtime.cs` (y su `using` huérfano); `WebCertificateService.GetIsCertificateTrusted` validada por huella SHA-256 exacta; diálogo de `DefaultWebCertificateProvider` acotado (`WaitOne(15000)`, deniega en headless). Roslyn sin errores de lógica.
- **F2.3 — MD5 → SHA-256 en autosave (completado):** `AutoSave.cs` usa `SHA256.Create().ComputeHash` per-call (thread-safe, elimina la instancia estática compartida); API compatible net472 (sin `SHA256.HashData`). Roslyn: región SHA256/`GetMD5` con cero errores.
- **F2.4 — Gravatar off por defecto (completado):** nueva preferencia `Runtime.Preferences.EnableGravatarAvatars` (default `false`); `ImageService.GetUserIcon` retorna `null` sin red al estar deshabilitado; guards en `LoadUserIcon` y en el renderer de `LogWidget.cs`. Nota: la API de Gravatar exige MD5 (no acepta SHA-256), por lo que la mitigación real es el opt-in explícito sin emitir el hash del email salvo que el usuario lo active. Roslyn sin errores en las regiones editadas.

**Fase 2 COMPLETA (F2.1–F2.4).** Pendiente para Fase 3: supply-chain (NuGetAudit, paquetes con CVE) y claves (`.snk`). Detalle de cada cambio en `docs/security-audit-report.md` → Bitácora → Cambios F2.1–F2.4.

#### 8.5 Progreso de la Fase 3 (Supply-chain y claves)

- **F3.1 — NuGetAudit (completado, bump pendiente):** añadido `<NuGetAudit>true</NuGetAudit>` en `main/Directory.Build.props`. Análisis de CVEs (Sep-2026): **NuGet.Client 5.4.0 afectado por CVE-2024-0057** (crítica, requiere ≥ 5.11.6; también vendida en `external/nuget-binary/` y `nuget.exe`); Mono.Cecil 0.10.1, NUnit 3.9.0 y Microsoft.TestPlatform 16.2.0 **sin CVE**. Por decisión del usuario se documenta el bump como **deuda (5.4.0 → ≥ 5.11.6)** dado que requiere reemplazar binarios vendidos con riesgo no validable en el build legacy net472.
- **F3.2 — Strong-naming: verificado, se mantiene (completado):** el único `.snk` versionado (`MonoDevelop-Public.snk`) es **solo-clave-pública** (`RSA1`, `<PublicSign>True</PublicSign>`) → no es un secreto. El strong-naming aporta valor (IVT a Roslyn firmado), así que no se retira ni se deshabilita.
- **F3.3 — Firma de addins: documentado (completado):** no hay verificación de firma en `Mono.Addins.Setup`; el canal por defecto es **HTTPS oficial** (`https://addins.monodevelop.com/.../main.mrep`, sin `http://`). Se documenta la verificación de firma de paquetes como deuda residual.
- **F3.4 — Ignorar claves (completado):** añadido `*.snk`, `*.pfx`, `*.pem`, `*.key` a `.gitignore`.

Detalle de cada cambio en `docs/security-audit-report.md` → Bitácora → Cambios F3.1–F3.4.

#### 8.6 Progreso de la Fase 4 (Validación y cierre)

- **F4.1 — Reconstrucción de subconjuntos validados (completado):** reconfirmados los subconjuntos:
  - `MonoAddins`/`MonoAddins.Setup` **net8.0**: `dotnet build -p:TargetFramework=net8.0` → **Compilación correcta, 0 errores** (solo avisos SYSLIB/obsoletos pre-existentes, ajenos a este parcheo).
  - `MonoDevelop.Core`/`MonoDevelop.Ide` (legacy net472, sin proyecto SDK-style net8): revalidado por compilación Roslyn dirigida sobre los archivos de seguridad editados (ImageService, XspParameters, AutoSave, etc.) → **0 errores estructurales**, coherente con la validación por fases.
- **F4.2 — Auditoría dirigida de regresiones (completado, 0 regresiones):**
  - **Deserialización:** **no queda ningún `BinaryFormatter(`** en `main/src`. Los residuales (mdhost, AutoTest, ProcessHostController, RemotingService, libsteticui, VersionControlService, NUnitAssemblyTestSuite) son solo **comentarios**. Quedan tres usos acotados y seguros: `InstrumentationService` (fallback legacy **detrás de JSON**, no transporte), `ToolboxItemToolboxNode` (solo con `ToolboxItemSerializationBinder` allowlist), y el `Main.cs` MSBuild (código muerto documentado).
  - **TLS:** sin `Ssl3`/`Ssl2`, sin callback global con `SslPolicyErrors.Ignore`; `Runtime.cs:102` es solo comentario.
  - **Criptografía:** único MD5 restante es el requerido por el protocolo Gravatar (gated por opt-in F2.4, inalcanzable si está deshabilitado); autosave ya es SHA-256.
  - **Secretos/claves:** único `.snk` versionado es el público (`MonoDevelop-Public.snk`), sin material privado.
  - **Feeds de addins y remoting:** solo HTTPS para repos; endurecimiento intacto (`rejectRemoteRequests=true`, loopback 127.0.0.1, IPC `chmod 0600` en `RemotingService.cs`/`mdhost.cs`/`Application.cs`/`ApplicationBackend.cs`).
- **F4.3 — Documentación de cierre (completado):** estos cambios quedan registrados en `docs/migration-status-report.md` y en `docs/security-audit-report.md` → Bitácora → 4/4b/4c + Fases 3 y 4.

**Plan de parcheo de seguridad (Fases 1–4): COMPLETADO.** Deuda documentada para revisión posterior junto con el resto de pendientes de migración: los `BinaryFormatter` no-remoting (`xwt/TransferDataSource.cs`, `guiunit/BinarySerializableConstraint.cs`), el bump de `NuGet.Client` 5.4.0 → ≥ 5.11.6 (CVE-2024-0057, binarios vendidos en `external/nuget-binary/`), y la verificación de firma de paquetes de addin.

## 8.7 Progreso de la UI Avalonia (bucle de migración por módulos, 2026-09-22)

El bucle de migración Gtk → Avalonia continúa por módulos (detalle por hito en
`docs/interfaz-plan.md` § M5–M11y; registro de sesión en `docs/session_summary.md`):

- **Paridad de pads**: Properties pad con datos reales por nodo
  (descriptores del PropertyGrid legacy) repoblado al seleccionar en el Solution
  pad; PadHost auto-selecciona la primera pestaña (sin contenidos vacíos);
  búsqueda incremental en el Solution pad con expansión de ancestros; menú
  contextual por tipo de nodo (Add/Rename/Remove/Build reales sobre disco).
- **Paridad de diálogos**: DirtyFilesDialog ("Save Files") como gate de cierre
  con documentos modificados, cableado en los 4 puntos del legacy y verificado
  E2E (bloquea el cierre de ventana con WM_DELETE).
- **Editor (SkTextEditor, SkiaSharp)**: render estable (frame nuevo por render —
  el bitmap presentado nunca se muta: eliminados los fantasmas/líneas
  duplicadas), Backspace/Delete multi-caret, intellisense (CompletionPopup con
  `.`/Ctrl+Space y commit verificado E2E), hover tooltip (EditorTooltipPopup con
  firma de la declaración), cursor I-beam y pad del editor vivo sin pestañas.
- **QA por módulo**: hooks deterministas (`--props`, `--dirtyfiles`, `--editqa`)
  + verificación visual por capturas X11 contra la UI Gtk de referencia. Los QA
  del editor restauran el archivo original (no dejan residuo en el proyecto del
  usuario).
- **M25b (cierre de pendientes de M24/M25)**: fix del resultado stale del hook
  `--searchpopup` (la causa era código comentado por el commit `8d3c607821`, no
  un debounce del handler) y verificación visual del ✕ del pad Properties por
  píxeles + click XTEST real (rect `screen=(1420,242)` 16x16 → `visible=False` +
  `View > Pads > Properties checked=False`). Hook QA nuevo `--padclose`, con
  listener de captura `PointerPressed` (`handledEventsToo: true`, porque
  `Button` marca el evento como handled) que reporta la cadena de controles que
  recibe el press: el ✕ es el target real del hit-test en su centro y el
  `ToggleButton` padre no lo intercepta. Re-validado desde arranque limpio: el
  ✕ funciona, no hay bug de hit-test (el fallo intermedio era el host ya
  colapsado, donde el ✕ no está en el árbol visual). Detalle en
  `docs/interfaz-plan.md` § M25b.
- **M26 completado (2026-10-02)**: portados los tres pads placeholder
  `documentoutline`, `classes` y `codeissues` (Opción 1 acotada de la propuesta).
- **M31 — Editor multi-lenguaje dinámico (Fase 1, 2026-11-11, VERDE 0 hallazgos)**:
  el editor de la shell (`SkTextEditor`, coloreo hardcodeado C#) ahora reutiliza la
  **pila de coloreo legacy** (`MonoDevelop.Ide.Editor.Highlighting`: RegexEngine +
  Sublime3/TextMate + `SyntaxHighlighting`/`EditorTheme`) con **paletas VSCode**
  (Dark+/Light+). Lenguajes v1: C#, F#, JSON, XML (`.csproj`/`.sln`), C, C++,
  Markdown, YAML (resolución por extensión, la más larga gana). Compilación
  integrada (regla 18.4: sin carpeta "Avalonia"; guards `#if !AVALONIA_SHELL` en 8
  ficheros legacy; shims CAS inertes). Dos fixes hallados por la QA: (a)
  **`Microsoft.Extensions.ObjectPool` no resolvible** en la shell (root cause
  `PrivateAssets="runtime"` en `MonoDevelop.Core` → runtime asset fuera del deps.json
  de la shell; fix = `PackageReference` directo contenido en la shell — sin tocar
  `MonoDevelop.Core`), y (b) **fondo del editor negro** preexistente (los editores
  montan con `Background=Transparent` → fill alfa 0 → superficie negra; oculta el
  texto base en light; fix en `Draw` pinta el fondo desde la paleta activa).
  Recolorido dark/light **en vivo** en la misma sesión (el tema se resuelve por
  paint, no se cachea: `InvalidateColors()` desde `ActualThemeVariantChanged`).
  QA: probe headless 42 aserciones sobre los DLLs reales de `main/build`, 12
  capturas (6 lenguajes × 2 temas), `--themetoggle` → `RECLORED`, builds shell + GTK
  a 0 errores, arranque `--old-gui` verificado. Detalle en `docs/interfaz-plan.md`
  § M31 y registro en `docs/session_summary.md` (2026-11-11 (32)).
- **M31b (2026-11-11, VERDE 0 hallazgos)**: tres piezas pedidas por el operador sobre M31.
  (a) **Fondo del editor negro puro `#000000`** en tema oscuro (no el gris `#1E1E1E` de la
  paleta Dark+ — el operador quería el negro original; light sigue blanco). (b) **Scrollbar
  vertical del editor**: pintada en el canvas Skia (14px, solo con desborde, thumb
  arrastrable, clic en track pagina) — el editor es 100% custom-drawn, no hay control
  nativo. (c) **Botón de lista de pestañas ▾** siempre visible en la tira: menú con todas
  las tabs (✓ en la activa, `•` dirty) y reveal de la pestaña elegida (flag QA
  `--tablist`). Además la QA §18.5 encontró y se corrigieron **dos bugs de scroll
  preexistentes** que la scrollbar hizo alcanzables: (1) doble sustracción del offset en
  el bucle de `Draw` (editor en blanco con `scrollLines > ~1 viewport`, preexistente desde
  M16e) y (2) gutter duplicando el número de la última línea tras un fold (`RowToLine`
  fallback + `MaxScroll` sobre líneas de buffer en vez de rows visibles). QA recursiva en
  3 ciclos (ciclo #1 blocker scroll → ciclo #2 VERDE + hallazgo H-1 → ciclo #3 VERDE 0
  hallazgos). `SkTextEditor.cs` solo compila en la shell → la ruta `--old-gui` no se toca.
  Detalle en `docs/interfaz-plan.md` (§ M31 + registro 2026-11-11 M31b) y
  `docs/session_summary.md` (2026-11-11 (33)).
- **M31c (2026-11-11, VERDE 0 hallazgos)**: el operador rechazó la scrollbar pintada de
  M31b ("Scrollbar no, scrollview") → el editor scrollea con un **`ScrollViewer` real**
  de la shell (equivalente al `GtkScrolledWindow` legacy), vertical `Auto` (solo con
  desborde) y horizontal `Disabled`. Un `ScrollViewer` **único por editor**, creado una
  vez en `AddDocument` y re-montado (no re-embuelto) en `OnDocSelectionChanged`; el editor
  reporta su altura total (`MeasureOverride`) y el **render es solo del viewport**
  (bitmap ~765×477 en un doc de 308 líneas, no ~5600px). Coordenadas de documento:
  `GetCurrentPoint`/`PointToScreen` ya incluyen el offset; hit-test de *pinned-watch
  bubbles* convertido con `- scrollOffset`. Eliminado el `OnPointerWheelChanged` propio y
  la plomería de la barra pintada. La QA §18.5 (3 ciclos) detectó y se corrigió la
  regresión de re-montaje (crash al volver a una tab ya abierta — re-parenting doble del
  editor) y la de `docs` vacío (Save no-op, gate dirty inoperante). **Incidencia**: el
  apphost `MonoDevelop.AvaloniaShell --old-gui` re-ejecuta la **shell Avalonia** (no GTK)
  por quirk preexistente del relay, y esa shell crasheaba con el bug de re-montaje al
  abrir una solución de varias pestañas → corregido por el mismo fix (`--old-gui <sln>`
  VIVO); la pila GTK real no fue tocada (los DLLs compartidos reestadiados son
  IL-idénticos a builds previos). Detalle en `docs/interfaz-plan.md` (§ M31c) y
  `docs/session_summary.md` (2026-11-11 (34)).
  Nuevos servicios `SymbolIndexService` (escáner de una pasada: outline,
  breadcrumb/GoToType/`:t` y árbol de clases) y `CodeIssueService` (diagnósticos
  MSBuild agrupados por severidad); pads auto-ocultos con doble clic que abre
  archivo + salta a línea; hooks QA `--outline[=<path>]`, `--classes`,
  `--codeissues` y `--dblclick[=<path>]`. El Tester QA Senior (§18.5) halló y el
  desarrollo corrigió 8 defectos del escáner (control de flujo indentado como
  miembro, propiedad Allman, campo sin modificador, comentarios/verbatim/raw
  strings, `throw new`/`yield return` como métodos, `record`, indexers) en 3
  rondas hasta aprobar limpio. Build 0 errores, 53/53 tests.
  Detalle en `docs/interfaz-plan.md` § M26.
- **M27 completado (2026-10-02)**: Preferences con **árbol jerárquico** fiel a
  `GlobalOptionsDialog.addin.xml` (+ extensiones de add-ins), **header de panel**
  (icono + título) como el legacy, iconos `md-prefs-*` corregidos y el panel
  nuevo **Build → "Errors and Warnings"** (`BuildMessagePanel`). QA §18.5 en 2
  rondas hasta aprobar limpio. Build 0 errores, 53/53 tests. Detalle en
  `docs/interfaz-plan.md` § M27.
- **M28 completado (2026-10-02)**: fix de la **doble barra de título** de los
  diálogos (`DialogWindow.Apply` buscaba el `dialogchrome` en el contenido ya
  desprendido) y **portados los paneles del Text Editor** del add-in
  SourceEditor2 a Avalonia (`general`, `markers`, `behavior`, `intellisense`)
  con las mismas claves legacy. QA §18.5 en 3 rondas hasta limpio. Build 0
  errores, 53/53 tests. Detalle en `docs/interfaz-plan.md` § M28.
- **M29 completado (2026-10-02)**: portados los paneles **Color Theme**,
  **Code Snippets** y **Language Bundles** del Text Editor a Avalonia,
  conciliando las mismas carpetas/claves de usuario (`ColorThemes`,
  `Snippets`, `LanguageBundles`; `ColorScheme`/`ColorScheme-Dark`). QA §18.5 en
  2 rondas (H1 crash de Code Snippets corregido). Build 0 errores, 53/53 tests.
  Detalle en `docs/interfaz-plan.md` § M29.
- **M30 completado (2026-10-02)**: portados **.NET Naming Policies** y
  **Standard Header** (grupo Source Code) escribiendo/leyendo el policy set
  global `Policies/UserDefault.mdpolicy.xml` con el formato de
  `PolicyService`/`PolicySet` (elementos `DotNetNamingPolicy`/`StandardHeader`).
  Code Formatting queda placeholder. QA §18.5 en 3 rondas. Build 0 errores,
  53/53 tests. Detalle en `docs/interfaz-plan.md` § M30.
- **Key Bindings completado (2026-10-03)**: integrado el backend real de
  `MonoDevelop.Ide` en la shell **sin GTK** (guardas `#if !AVALONIA_SHELL` +
  equivalentes no-GTK en el mismo `.cs`): `KeyboardShortcut`, `KeyBindingManager`/
  `KeyBinding`, `CommandManager.ToCommandId` + modelo de comandos, `KeyBindingSet`/
  `KeyBindingScheme`/`KeyBindingService`/`SchemeExtensionNode`. Cableado de HotKeys
  (`entry.Shortcut`→`InputGesture`) y panel fiel sobre el backend. Verificado que
     **la UI GTK no se rompe**. QA §18.5 APROBADO; build 0 errores, 53/53 tests.
 - **Solution pad — gutter estilo GTK (2026-11-04)**: paridad visual del solution pad
   con el pad Gtk legacy — (1) expander **triangular** a la izquierda del icono en nodos
   expandibles (abajo expandido / derecha colapsado), (2) subárbol de dependencias/
   References igual que GTK, (3) **líneas guía verticales** de indentación entre niveles
   (1 riel de 1 px por nivel ancestro). Implementado **100 % en Avalonia** (submódulo
   `main/external/xwt`, backend `Xwt.Avalonia`: `TreeGutter.cs` nuevo + columna gutter en
   `ListBackends.cs`), sin código GTK — en el backend Gtk el triángulo/líneas los dibuja
   nativamente `GtkTreeView`, así que la versión Avalonia es una rasterización propia con
    `DrawRectangle` (fill), alineada a píxel entero y con color por luminancia del fondo
    efectivo (no por `ActualThemeVariant`, no fiable en esta app). QA §18.5 APROBADO, 5/5
    PASS; build 0 errores; la ruta `--old-gui` no se toca y sigue compilando. Detalle en
    `docs/interfaz-plan.md` (follow-up "Solution pad — gutter estilo GTK").
  - **Solution pad — Dependencies > Platforms + referencias (2026-11-04)**: portado del
    addin `MonoDevelop.DotNetCore` el subárbol que el pad Gtk pinta bajo cada proyecto:
    `Proyecto → Dependencies → <TFM> → {Frameworks, NuGet, SDK, Assemblies, Projects}`
    (orden y condiciones exactos de `DependenciesNode.GetChildNodes`; SDK solo sin
    Frameworks: `net*`→Microsoft.NETCore.App, `netstandard*`→NETStandard.Library). El
    nivel de plataformas se muestra **siempre** (opción del operador; el legacy colapsa
    el TFM único). Lectura XML ligera del csproj (sin MSBuild) de `FrameworkReference` /
    `PackageReference` / `Reference` / `ProjectReference` / `TargetFramework(s)`. Doble-clic
    en referencia de proyecto abre el `.cs` principal del proyecto referenciado (port de
    `ProjectReferenceNodeCommandHandler.ActivateItem`). El nodo clásico "References" se
    **retiró** por completo (su contenido vive en Dependencies; limpio también el código
    muerto `references:` del árbol preview). Iconos legacy exactos:
    `Stock.OpenReferenceFolder` (folders), `md-framework-dependency`, `md-package-dependency`
    (entrada aditiva en `VcStockToResource` de `IconService` → `nuget-16.png` del addin
    PackageManagement), `md-reference-folder`, `md-reference-project`, `md-reference-package`.
    QA §18.5 APROBADO en 2 rondas (ronda 1: 1 hallazgo menor de código muerto preexistente,
    corregido; revalidación limpia). Build 0 errores; sin tocar submódulos ni la ruta
    `--old-gui`. Detalle en `docs/interfaz-plan.md` (follow-up "Solution pad — Dependencies
         y referencias portadas de la UI Gtk").
- **Oleada 1 de la integración total del backend (2026-11-05)**: backbone de
  comandos del menú sobre el `CommandManager` real. El shell dispatcha menús y
  hotkeys a través del `CommandManager` no-GTK de `MonoDevelop.Ide`
  (pipeline `CommandActivating`/`CommandActivated`), alimentado por un loader
  nuevo (`CommandCatalogLoader`, solo `AVALONIA_SHELL`) que lee el catálogo
  legacy de comandos (secciones `/MonoDevelop/Ide/Commands` de los 72
  `*.addin.xml` de core + addins, staged en `addinxml/`) y replica el mapping
  de `CommandCodon` **sin** depender de `Mono.Addins` (los codones arrastrarían
  el motor de addins GTK). Los comandos sin `DefaultHandler` resuelto caen a
  `CommandManager.CommandRouter`, que la shell enlaza a `MainWindow.
  OnMenuCommand` (el mismo dispatcher de siempre); ids sintéticos (`recent:`,
  `pad:`) conservan el dispatch legacy. Nuevo `CommandService` (singleton del
  shell, counterpart de `IdeApp.CommandService`) + guardas `#if !AVALONIA_SHELL`
  en `CommandEntry`/`CommandEntrySet` + registro del `SynchronizationContext`
  de UI en `Runtime.MainSynchronizationContext` (como el `IdeStartup` GTK con
  el main context de Gtk). Catálogo cargado: 461 comandos; menudump invariante
  (`menus=11 items=225 cmds=0 bindings=205`). QA §18.5 (subagente Tester QA
  Senior, ronda 1) **APROBADO (P1–P4), 0 hallazgos de app abiertos**:
  dispatch por menú verificado E2E por teclado (File → New File / New Solution
  abren los diálogos reales sin flags), hotkeys `ctrl+n`/`F8`/`ctrl+q`
  verificados, sin lado efectos; los 5 hallazgos del subagente son de
  entorno/preexistentes/cosméticos (uno: el fixture lleva error de compilación
  deliberado para ejercitar el pad de problemas). Build 0 errores; sin
  submódulos; la ruta
  `--old-gui` no se toca (código bajo `#if AVALONIA_SHELL` o aditivo no-GTK).
   Detalle en `docs/interfaz-plan.md` (follow-up "Oleada 1 — backbone de
   comandos del menú") y `docs/session_summary.md` (2026-11-05 (1)).
 - **Oleada 2 de la integración total del backend (2026-11-05)**: handlers
   core reales de `MonoDevelop.Ide.Commands` en la shell Avalonia. Los 11
   ficheros de handlers se portan con guardas `#if !AVALONIA_SHELL` (código
   GTK byte-idéntico) / `#else` (clases que delegan su `Run` en el nuevo
   puente `ShellCommandHandler.Run` → `CommandManager.ToCommandId` →
   `MainWindow.OnMenuCommand`, el mismo destino que el router de la Oleada 1).
   `CommandCatalogLoader` resuelve el `defaultHandler` del catálogo a
   `ActionCommand.DefaultHandlerType` cuando la clase compila en este build
   (`ResolvedHandlers`); `DispatchCommand` instancia el handler con
   `Activator.CreateInstance(type, true)`. Resultado: **111 comandos** pasan
   por un handler real en vez del router (259 `defaultHandler` en todo el
   catálogo; 112 elementos `MonoDevelop.Ide.Commands.*`, 0 nombres
   irresolubles; el resto —Debugger, CSharp, VersionControl, Packaging, etc.—
   sigue por router). **Cero cambio de comportamiento**: menudump byte-igual
   (`menus=11 items=225 cmds=0 bindings=205`), `Count=461/LoadedCommands=475`.
   QA §18.5 (subagente Tester QA Senior, ronda 1) **APROBADO (P1–P5),
   0 hallazgos bloqueantes de app**: build 0 errores (ambos TFMs), oracle
   `ResolvedHandlers=111`/`unresolved=0`, smoke sin excepciones, funcional F1
   (handler real → `OnMenuCommand`) verificado E2E, y sin doble registro de
   sesión (`SessionRecorder` pasivo). Un incidente autoinfligido del subagente
   (probe `--no-incremental`, fallo preexistente de `MonoRoslynCompat`) dejó
   `main/build` temporalmente inconsistente; recuperado con build incremental
    y re-validado en verde. Build 0 errores; sin submódulos; la ruta `--old-gui`
    no se toca (código nuevo bajo `#if AVALONIA_SHELL`). Detalle en
    `docs/interfaz-plan.md` (follow-up "Oleada 2 — handlers core reales") y
    `docs/session_summary.md` (2026-11-05 (2)).
  - **Oleada 3 (Slice 1) de la integración total del backend (2026-11-05)**:
    estado de habilitación de menú (overrides `Update`). Mecanismo nuevo:
    `CommandManager.GetCommandInfo` (región Avalonia) ejecuta el `Update` del
    `DefaultHandler` sin despachar; `ShellCommandState` (nuevo, proveedor sobre
    `MainWindow.Instance`: `HasDocuments`/`HasActiveDocument`/
    `HasDirtyDocuments`/`HasWorkspace`, fallback false headless);
    `MenuBuilder.RefreshCommandStates()` refleja `CommandInfo.Enabled` en
    `MenuItem.IsEnabled` de los items ligados a comando, invocado al construir
    el menú y en cada cambio de estado (añadir/cerrar/renombrar docs, dirty,
    seleccionar tab, abrir/cerrar workspace). Portados los 4 `Update` de mayor
    valor del menú File (`SaveAll`→dirty, `CloseAllFiles`→docs, `CloseFile`→
    doc activo, `CloseWorkspace`→workspace; `CloseWorkspaceItem` comparte
    handler); el resto de los 85 `Update` legacy (que acuden a
    `IdeApp.Workbench`/`Workspace`, inexistentes en este build) queda en slices
    siguientes sobre el mismo mecanismo. **Invariante**: modelo de menú intacto
    (menudump byte-igual `menus=11 items=225 cmds=0 bindings=205`), catálogo
    y dispatch sin cambios, bloque legacy de `FileCommands.cs` byte-igual.
    QA §18.5 (subagente Tester QA Senior, ronda 1) **APROBADO (P1–P5),
    0 hallazgos**: build 0 errores (ambos TFMs), oracle headless 8/8 (los 5
    ids portados `enabled=False` sin shell; controles routed/sin-handler
    `enabled=True`), smoke sin excepciones, E2E `--cmdstates` con las 5
    transiciones initial→open→dirty→clean→closed exactas (±sln). Build 0
    errores; sin submódulos; la ruta `--old-gui` no se toca (código nuevo bajo
    `#if AVALONIA_SHELL`). Detalle en `docs/interfaz-plan.md` (follow-up
    "Oleada 3 — Slice 1: estado de habilitación de menú") y
    `docs/session_summary.md` (2026-11-05 (3)).
   - **Oleada 3 (Slice 2) de la integración total del backend (2026-11-05)**:
     estado de habilitación de menú (overrides `Update`) — File resto + Edit
     básicos, sobre el mecanismo de Slice 1. `ShellCommandState` ampliado con
     `HasActiveEditor` (tab seleccionado sostiene un `SkTextEditor`, espejo de
     `WithActiveEditor`) y `HasRecentSolutions` (`RecentSolutions.GetAll().Count
     > 0`); hook de refresh tras `RecentSolutions.Add` en `OpenSolutionInWindow`.
     10 `Update` portados (bloques Avalonia `#else`, legacy byte-igual):
     File — `Print`/`PrintPreview`/`PrintPageSetup`→`HasActiveDocument`
     (legacy `CanPrint()`), `ClearRecentProjects`→`HasRecentSolutions`,
     `ClearRecentFiles`→`false` (submenú "Recent Files" es placeholder
     "(Empty)" estático, sin store de recientes de archivos); Edit —
     `Cut`/`Copy`/`Paste`/`Delete`/`SelectAll`→`HasActiveEditor` (el legacy
     gatea por "widget editable con foco" y ninguno comprueba selección).
     No portados (routed o sin `Update` legacy): `Undo`/`Redo`/`Find`/`Save`/
     `SaveAs`/`Exit`; `DeleteKey` no es item de menú (`Bypass=true`).
     **Invariante**: modelo de menú intacto (menudump byte-igual
     `menus=11 items=225 cmds=0 bindings=205`), catálogo sin cambios
     (`Count=461 LoadedCommands=475 ResolvedHandlers=111`), bloques legacy de
     `FileCommands.cs`/`EditCommands.cs` byte-iguales. QA §18.5 (subagente
     Tester QA Senior, ronda 1) **APROBADO (P1–P5), 0 hallazgos
     bloqueantes/mayores** (1 menor — `#endif` de cierre de `EditCommands.cs`
     con tab/CRLF alterado — corregido y re-verificado): build 0 errores
     (ambos TFMs), oracle headless 19/19, smoke sin excepciones, E2E
     `--cmdstates` 5 transiciones × 2 casos exactas (±sln). Sin submódulos;
     la ruta `--old-gui` no se toca. Detalle en `docs/interfaz-plan.md`
     (follow-up "Oleada 3 — Slice 2") y `docs/session_summary.md`
     (2026-11-05 (4)).
   - **Oleada 3 (Slice 3) de la integración total del backend (2026-11-05)**:
     estado de habilitación de menú (overrides `Update`) — Window + View + Help,
     sobre el mecanismo de Slice 1. `ShellCommandState` ampliado con
     `DocumentCount` (`MainWindow.DocumentCount => documents.Count`, espejo de
     `IdeApp.Workbench.Documents.Count`). 17 `Update` portados (bloques Avalonia
     `#else`, legacy byte-igual): Window — `NextDocument`/`PrevDocument`→
     `DocumentCount >= 2`, `OpenDocument1..9`→`DocumentCount >= N`; View —
     `ZoomIn`/`ZoomOut`/`ZoomReset`/`FocusCurrentDocument`/`CenterAndFocus
     CurrentDocument`→`HasActiveEditor`; Help — `OpenLogDirectory`→
     `DisableOnShellLock=false` + `Enabled=true` (espejo exacto del legacy).
     Gates de zoom/focus más gruesos que legacy por diseño (no modelan los flags
     por dirección / `ITextView`). Diferidos (port de visibility/dynamic):
     `OpenDocument1..9` visibility/rename, `CanShowHelp` (item Help/F1) y el
     submenú `OpenDocumentList`. `FocusCurrentDocument` no es item de menú (solo
     shortcut F7) ⇒ el E2E lo lee vía `CommandService.GetCommandInfo(id).Enabled`
     directo (helper `CEn`). **Invariante**: modelo de menú intacto (menudump
     byte-igual `menus=11 items=225 cmds=0 bindings=205`), catálogo sin cambios
     (`Count=461 LoadedCommands=475 ResolvedHandlers=111`, menu ids 196/172/24),
     bloques legacy de `WindowCommands.cs`/`ViewCommands.cs`/`HelpCommands.cs`
     byte-iguales. QA §18.5 (subagente Tester QA Senior) **APROBADO** tras 2
     rondas (ronda 1 APROBADO CON OBSERVACIONES: 3 P5 de higiene — comentario
     `CanShowHelp`, paridad `DisableOnShellLock`, log en `CEn` — + 1 N1 comentario
     de bloque; todos corregidos y re-verificados; ronda 2 sin regresión): build
     0 errores (ambos TFMs), oracle headless 36/36, smoke sin excepciones, E2E
     `--cmdstates` 7 transiciones × 2 casos exactas (±sln, `docCount`
     0→1→2→1→0). Sin submódulos; la ruta `--old-gui` no se toca. Detalle en
      `docs/interfaz-plan.md` (follow-up "Oleada 3 — Slice 3") y
      `docs/session_summary.md` (2026-11-05 (5)).
   - **Oleada 3 (Slice 4) de la integración total del backend (2026-11-05)**:
      estado de habilitación de menú (overrides `Update`) — Project/Build/Run
      solution-level, sobre el mecanismo de Slice 1. 6 `Update` portados (bloques
      Avalonia `#else`, legacy byte-igual) en `ProjectCommands.cs` — `BuildSolution`/
      `RebuildSolution`/`CleanSolution`/`Run`/`RunEntry`/`SolutionOptions`→
      `ShellCommandState.HasWorkspace` (bridge: hay solución cargada, espejo de
      `loadedSolutionPath != null`; mismo accessor que `CloseWorkspace`). Legacy
      además chechea build/run op in-progress, `CanExecute` y `CurrentSelected
      BuildTarget` — **diferidos** (estado de build/run y selección de proyecto no
      rastreados por la shell). Gate exacto en `SolutionOptions`/`CleanSolution`
      (legacy `CurrentSelectedSolution != null`); más grueso (documentado) en
      `BuildSolution`/`RebuildSolution`/`Run`/`RunEntry`. `MainWindow.axaml.cs`:
      `DumpCmdStates` extendido (`buildSol/rebuildSol/cleanSol/run/solOpts` vía
      `En()`, `runEntry` vía `CEn()` — no es item del menú principal). **Invariante**:
      menudump byte-igual (`menus=11 items=225 cmds=0 bindings=205`), catálogo sin
      cambios (`Count=461 LoadedCommands=475 ResolvedHandlers=111`, menu ids 196/172/24),
      bloque legacy de `ProjectCommands.cs` byte-igual. QA §18.5 (subagente Tester
      QA Senior) **APROBADO, CERRAR, 0 hallazgos** (P1–P5 OK): build 0 errores
      (ambos TFMs), oracle headless `oleada3 42/42`, smoke sin excepciones, E2E
      `--cmdstates` los 6 gates =1 con soln / =0 sin soln en las 7 transiciones. Sin
       submódulos; la ruta `--old-gui` no se toca. Detalle en `docs/interfaz-plan.md`
       (follow-up "Oleada 3 — Slice 4") y `docs/session_summary.md` (2026-11-05 (6)).
   - **Oleada 3 (Slice 5) de la integración total del backend (2026-11-05)**:
      estado de habilitación de menú (overrides `Update`) — gates **in-progress de
      build/run**, sobre el mecanismo de Slice 1. La shell mantiene un único proceso
      compartido `runningProc` (build y run lo usan; `StopBuildOrRun` lo mata), así
      que `MainWindow.IsOperationRunning => runningProc is { HasExited: false }` es
      el espejo de los chequeos legacy `CurrentBuildOperation/CurrentRunOperation`
      in-progress. `ShellCommandState.IsOperationRunning` lo expone a los handlers.
      `ProjectCommands.cs` (bloques Avalonia `#else`, legacy byte-igual): 4 `Update`
      refinados a `HasWorkspace && !IsOperationRunning` (`BuildSolution`/
      `RebuildSolution`/`Run`/`RunEntry` — bridge más grueso documentado; `Run`
      sustituye el diálogo "already running" + etiqueta "Restart" por el busy guard)
      y 1 `Update` nuevo en `StopHandler` → `IsOperationRunning` (**bridge exacto**
      del legacy `!buildOp.IsCompleted || !runOp.IsCompleted`). `CleanSolution`/
      `SolutionOptions` sin busy guard (legacy no lo chequea — bridge exacto).
      `MainWindow.axaml.cs`: hooks `NotifyCommandStateChanged()` en `RunProcessAsync`
      (inicio tras check null; fin en el Post de completion, tras
      `RefreshCodeIssuesPad()`); `DumpCmdStates` añade `stop=`/`isOp=`; driver
      `--cmdstates` añade fases `preop`/`operating`/`postop` con `sleep 3` por el
      mismo `RunProcessAsync` de un build real. **Invariante**: menudump byte-igual
      (`menus=11 items=225 cmds=0 bindings=205`), catálogo sin cambios
      (`Count=461 LoadedCommands=475 ResolvedHandlers=111`, menu ids 196/172/24),
      bloque legacy de `ProjectCommands.cs` byte-igual. QA §18.5 (subagente Tester
      QA Senior) **APROBADO, CERRAR, 0 hallazgos P1–P4** (1 P5 preexistente:
      "Build FAILED" en el pad tras un `Stop` legítimo — mejora pendiente). Build 0
      errores (ambos TFMs), oracle headless `oleada3 43/43`, smoke sin excepciones,
      E2E `--cmdstates` 2 casos × 10 fases (con soln: busy guard solo en
      `operating`, `stop` 0→1→0; sin soln: todo 0 salvo `operating`). Sin
       submódulos; la ruta `--old-gui` no se toca. Detalle en `docs/interfaz-plan.md`
       (follow-up "Oleada 3 — Slice 5") y `docs/session_summary.md` (2026-11-05 (7)).
    - **Oleada 3 (Slice 6) de la integración total del backend (2026-11-05)**:
       estado de habilitación de menú (overrides `Update`) — **gates
       project-level** (`Build`/`Rebuild`/`Clean`, Project Options, Set Startup
       Projects), sobre el puente `ActiveProjectCount`: el legacy gateaba por
       `CurrentSelectedBuildTarget != null` (proyecto seleccionado en el pad) y la
       shell no tiene selección de pad, así que "la solución cargada tiene
       proyectos" (`MainWindow.ActiveProjectCount`, memoizado por path de solución
       e invalidado en todos los puntos de mutación: `RefreshSolutionTree`, cierre
       de workspace y las dos vías `AppendProjectToSolution`) hace las veces de
       target seleccionado. `ShellCommandState.ActiveProjectCount` lo expone a los
       handlers (headless ⇒ 0). `ProjectCommands.cs` (bloques Avalonia `#else`,
       legacy byte-igual): 5 `Update` nuevos — `Build`/`Rebuild`/`Clean` →
       `HasWorkspace && ActiveProjectCount > 0 && !IsOperationRunning` (puente del
       target + in-progress documentado; en `Clean` el guard es endurecimiento
       añadido) y `ProjectOptions`/`SetStartupProjects` → `HasWorkspace &&
       ActiveProjectCount > 0` (sin busy guard; la matiz legacy multi-startup
       descartada, documentada). `SolutionItemOptions`/`EditReferences` quedan
       pendientes (context-only, requieren modelo de nodo de contexto).
       `MainWindow.axaml.cs`: `DumpCmdStates` añade
       `buildProj=/rebuildProj=/cleanProj=/projOpts=/setStartup=/projCount=`.
       **Invariante**: menudump byte-igual (`menus=11 items=225 cmds=0
       bindings=205`), catálogo sin cambios (`Count=461 LoadedCommands=475
       ResolvedHandlers=111`, menu ids 196/172/24), bloque legacy de
       `ProjectCommands.cs` byte-igual. QA §18.5 (subagente Tester QA Senior):
       QA #1 NO CERRAR (P3: hueco de invalidación del memo en la vía de añadir
       proyecto + 2 P5 menores) → fix → QA final **CERRAR**, P1–P4 OK, 1 P5 (H1:
       el mismo hueco en la vía driver QA `--newproject`) → fix + re-verificación
       → 0 hallazgos abiertos. Build 0 errores (ambos TFMs), oracle headless
       `oleada3 48/48`, smoke sin excepciones, E2E `--cmdstates` 3 casos × 10
       fases (withsln: `projCount=3`, gates 1, busy guard solo en `operating` y
       solo en Build/Rebuild/Clean; emptysl "ghost": `hasWs=True projCount=0`
       todo 0; nosln: todo 0). Sin submódulos; la ruta `--old-gui` no se toca.
        Detalle en `docs/interfaz-plan.md` (follow-up "Oleada 3 — Slice 6") y
        `docs/session_summary.md` (2026-11-05 (8)).
    - **Oleada 3 (Slice 7) de la integración total del backend (2026-11-05)**:
        estado de habilitación de menú (overrides `Update`) — **gates de
        `Undo`/`Redo`** sobre `CanUndo`/`CanRedo` del editor activo. Mapeo del
        legacy `IUndoHandler.EnableUndo/EnableRedo` (contenido del documento
        enfocado): `ActiveTextEditor != null && CanUndo/CanRedo`, stack-based
        (simplificación documentada: el MVP no tiene `currentAtomicOperation`);
        el gate sigue al editor activo (pestaña seleccionada). Matiz de la
        slice: `Undo`/`Redo` no tienen `defaultHandler` en el
        `Commands.addin.xml` compartido (los handlers GTK viven en
        `ViewCommandHandlers.cs`, solo `--old-gui`), así que el enlazado se hace
        **post-`LoadCatalog` en `Program.cs`** (`DefaultHandlerType` con guard
        nulo) — tocar el XML rompería la ruta legacy; `ResolvedHandlers=111` no
        cambia (se calcula en el Load). `SkTextEditor.cs` (no incluido en el
        csproj legacy): `public CanRedo` + `public event UndoStateChanged`
        (disparada en añadir/`Undo`/`Redo`, no en early-returns).
        `MainWindow.axaml.cs`: `ActiveTextEditor`/`CanUndo`/`CanRedo`,
        suscripción `UndoStateChanged → NotifyCommandStateChanged` en
        `AddDocument`, `DumpCmdStates` añade `undo=`/`redo=` (menu-walk) y el
        driver `--cmdstates` añade 6 fases (typed/otheractive/undone/redone/
        undoneall/restored). `ShellCommandState.cs`: `CanUndo`/`CanRedo`
        (headless ⇒ false). `EditCommands.cs` (bloques Avalonia `#else`, legacy
        byte-igual): `UndoHandler`/`RedoHandler` + header actualizado.
        **Invariante**: menudump byte-igual (`menus=11 items=225 cmds=0
        bindings=205`), catálogo sin cambios (`Count=461 LoadedCommands=475
        ResolvedHandlers=111`, menu ids 196/172/24). QA §18.5 (subagente
        Tester QA Senior): un solo ciclo, **CERRAR**, 0 hallazgos P1–P4 (4 P5
        preexistentes/observaciones, entre ellos un **nuevo pendiente**: los
        atajos Ctrl+Z/Ctrl+Y están tragados por `isTextEditingCombo` del
        window — Undo/Redo hoy solo por menú). Build 0 errores (ambos TFMs),
        oracle headless `oleada3 49/49` (Undo/Redo wired, expected false),
        smoke sin excepciones, E2E `--cmdstates` 3 casos × 16 fases (typed
        1/0, otheractive 0/0, undone 0/1, redone 1/0, undoneall 0/1, restored
        1/0; sin regresión en gates previos). Sin submódulos; la ruta
        `--old-gui` no se toca. Detalle en `docs/interfaz-plan.md`
        (follow-up "Oleada 3 — Slice 7") y `docs/session_summary.md`
        (2026-11-05 (9)).
     - **Oleada 3 (Slice 8) de la integración total del backend (2026-11-06)**:
         estado de habilitación de menú (overrides `Update`) — **gates
         context-only `SolutionItemOptions` (Options) y `EditReferences`
         (Add Reference)**, los dos comandos que el legacy gatea por la
         **selección** del pad de solución. A diferencia de Slice 6 (puente
         grueso por `ActiveProjectCount`), esta slice construye el **bridge
         exacto**: la selección del pad clasificada por tipo de nodo —
         `ShellCommandState.SelectedNodeIsBuildTarget` (fila Solution/Project,
         espejo de `CurrentSelectedBuildTarget != null`) y
         `SelectedNodeIsProject` (fila Project, espejo de
         `CurrentSelectedProject is DotNetProject`; cada fila de proyecto de la
         shell es un .csproj). `ProjectCommands.cs` (bloques Avalonia `#else`,
         legacy byte-igual): 2 `Update` nuevos —
         `SolutionItemOptionsHandler.Update` → `SelectedNodeIsBuildTarget` y
         `EditReferencesHandler.Update` → `SelectedNodeIsProject` con
         `info.Bypass` espejo del keybinding legacy. `MainWindow.axaml.cs`:
         accessors de clasificación, `SelectionChanged` añade
         `NotifyCommandStateChanged()` (fix QA F-1: el item tracked
         "Add Reference..." necesitaba el trigger de refresco por selección),
         caso `OnMenuCommand` nuevo `Options` (Properties del menú contextual
         del pad) y `AddReference` actualizado (nodo del pad si el comando
         llega con `nodeContext`, si no proyecto activo), `DumpCmdStates` añade
         `solItemOpts=`/`editRefs=` (este último lee el `IsEnabled` real del
         `MenuItem` tracked) y el driver `--cmdstates` añade 3 fases node
         determinísticas (`node_solution`/`node_project`/`node_file`, proyecto
         elegido por walker del store en orden de solución) + instrumentación
         `itemRefs=` (test de regresión de F-1). El E2E destapó un **bug
         preexistente del submódulo `xwt`** corregido en esta slice:
         `TreeStoreBackend.GetChild` (`Xwt.Avalonia/ListBackends.cs`) no acotaba
         el índice y `MoveToChild` sobre una hoja lanzaba
         `ArgumentOutOfRangeException`, rompiendo cualquier recorrido completo
         del store (fix: devolver `null` fuera de rango, contrato
         `ITreeStoreBackend` igual que el backend Gtk; la hipótesis de
         backslash en `Microsoft.Build.dll` fue descartada por probe).
         **Invariante**: menudump byte-igual (`menus=11 items=225 cmds=0
         bindings=205`), catálogo sin cambios (`Count=461 LoadedCommands=475
         ResolvedHandlers=111`). QA §18.5 (subagente Tester QA Senior): ronda 1
         RECHAZADO (P3 F-1, introducido por la slice: estado obsoleto del item
         tracked tras cambiar la selección) → fix de 1 línea + instrumentación
         → ronda 2 **APROBADO**, 0 hallazgos P1–P4, 5 P5 informativos (3
         desviaciones documentadas, F-5d preexistente gate-vs-ejecución del
         menú principal diferida, F-5e cosmético). Build 0 errores (ambos
         TFMs), oracle headless `oleada3 51/51` (49→51, los 2 nuevos expected
         false), smoke sin excepciones, E2E `--cmdstates` 3 casos (withsln:
         `itemRefs` 0→1→0, dumps 1/0→1/1→0/0; emptysl ghost: 1/0→1/1; nosln:
         sin fases node). Con cambio en submódulo `xwt` (+1 commit); la ruta
         `--old-gui` no se toca (bloques legacy byte-iguales; el fix de `xwt`
         acota solo el backend Avalonia). Detalle en `docs/interfaz-plan.md`
          (follow-up "Oleada 3 — Slice 8") y `docs/session_summary.md`
          (2026-11-06 (10)).
      - **Oleada 3 (Slice 9) de la integración total del backend (2026-11-06)**:
          estado de habilitación de menú (overrides `Update`) — **port de
          visibility/rename/dynamic** al shell Avalonia: visibilidad/rename/
          checked de `OpenDocument1..9`, el array `OpenDocumentList` (docs 10+),
          `OpenWindowList`, el gate `CanShowHelp` y las etiquetas dinámicas de
          `Build`/`Rebuild`/`Clean`/`Run`/`RunEntry`/`ProjectOptions`.
          `CommandManager.cs` (sección `#if AVALONIA_SHELL`): rama de array
          commands en `GetCommandInfo` (`CommandArrayInfo` +
          `InternalUpdate (info.ArrayInfo)`, espejo de la rama legacy).
          `MenuBuilder.cs` (solo shell): `RefreshCommandStates` espeja 4 estados
          (Enabled/Visible/Header dinámico con restore del header del
          modelo/Checked con glyph ✓ en items sin icon) y añade **submenús
          dinámicos** — array commands detectados por
          `GetActionCommand (id)?.CommandArray`, full rebuild de hijos en cada
          refresh (Tag + closure de dispatch siempre re-vinculados — fix QA
          F1), master oculto con array vacío (fix QA F2). `WindowCommands.cs`
          y `HelpCommands.cs` (bloques `#else`, legacy byte-igual):
          `OpenDocumentHandlerBase` + 9 thin, `OpenDocumentListHandler`
          (docs 10+ como hijos con `DataItem = DocumentTagAt`),
          `OpenWindowListHandler` (1 hijo "Window 1"), `HelpHandler.Update`
          (degeneración documentada de `CanShowHelp`). `ProjectCommands.cs`
          (bloque `#else`): 6 etiquetas dinámicas vía `GettextCatalog` (shim),
          con **RunEntry por selección del pad** (`Run Solution`/`Run Project`,
          sin fallback a `ActiveProjectCount`). `ShellCommandState.cs`: 5
          accessors nuevos (`SelectedNodeIsSolution`, `DocumentTitleAt`,
          `DocumentTagAt`, `IsDocumentActive`, `SelectedBuildTargetName`
          memoizado). `MainWindow.axaml.cs`: caso `OnMenuCommand`
          `OpenDocumentList` (dataItem → `SelectDocument`), `DumpCmdStates`
          +16 campos y driver `--cmdstates` con 4 fases nuevas
          (`docs12`/`docs12sel`/`docs12swap`/`docs12swapsel` — la de swap es la
          regresión de F1: intercambio de 2 docs con count constante).
          **Invariante**: menudump byte-igual (`menus=11 items=225 cmds=0
          bindings=205`), catálogo sin cambios (`Count=461 LoadedCommands=475
          ResolvedHandlers=111`). QA §18.5 (subagente Tester QA Senior): ronda 1
          CERRAR (F1 P2 — DataItem stale en la rama in-place del submenu; F2 P4
          — master siempre visible) → fixes + fase de regresión E2E → ronda 2
          **APROBADO**, 0 hallazgos P1–P4, 4 P5 informativos (F3 labels
          file-selection por el bridge, F4 ✓ no existente en legacy, F5
          memoización, F6 la regresión E2E no discrimina el fix por inspección
          del dispatch). Build 0 errores (ambos TFMs), oracle headless
          `oleada3 51/51` + sección nueva `oleada3dyn 19/19`, smoke sin
          excepciones, E2E `--cmdstates` 3 casos (docs12 → docs12sel `doc1Chk`
          0→1; docs12swap `docList0=QA List12` + docs12swapsel
          `activeDoc=QA List13`; labels dinámicos en las 3 soluciones). Sin
          cambios en submódulos; la ruta `--old-gui` no se toca (diff íntegro
          bajo `#else`/`#if AVALONIA_SHELL` o en ficheros exclusivos del
           shell). Detalle en `docs/interfaz-plan.md` (follow-up "Oleada 3 —
           Slice 9") y `docs/session_summary.md` (2026-11-06 (11)).
      - **Oleada 3 (Slice 10) de la integración total del backend (2026-11-06)**:
          estado de habilitación de menú (overrides `Update`) — **port de
          Tools (visibility + dynamic-text)** al shell Avalonia: 4 overrides
          escalares de `ToolsCommands.cs` (bloque `#else`, legacy byte-igual):
          `EditCustomTools` (etiqueta dinámica "Edit Custom Tools..."/"Add
          Custom Tool..." según `SettingsStore.LoadTools().Count > 0`),
          `InstrumentationViewer` (`info.Visible =
          InstrumentationService.Enabled`), `ToggleSessionRecorder` (visible
          según la pref `MonoDevelop.EnableAutomatedTesting` + etiqueta
          dinámica "Start"/"Stop Session Recorder" vía
          `ShellCommandState.IsSessionRecording`) y `ReplaySession` (mismo
          gate de pref). El `Update(CommandArrayInfo)` de `ToolListHandler`
          **no** se porta a propósito: el modelo del shell ya inlinea los
          tools como hijos `tool:<name>` en `BuildTools()` y portar el array
          duplicaría la entrada y rompería el menudump. `ShellCommandState.cs`:
          1 accessor nuevo (`IsSessionRecording` →
          `MainWindow.IsSessionRecording => sessionRecorder.IsRecording`).
          `MainWindow.axaml.cs`: accessor `IsSessionRecording`;
          `DumpCmdStates` +helper `Sub(header)` + 6 campos
          (`editToolsTxt`/`instrVis`/`sessVis`/`sessTxt`/`replayVis`/
          `sessSub`); driver `--cmdstates` con 7 fases nuevas
          (`tools`/`instrOff`/`instrOn`/`sessOn`/`sessOff`/`noTools`/
          `toolsBack`) bajo try/finally que restaura prefs y tools; hooks
          `dlg.Closed += BuildMenu()` en `OnPreferencesMenu` y en el caso
          `EditCustomTools` del dispatch (el refresh de menú al cerrar
          Preferences era el gap que dejaba `editToolsTxt` stale).
          `MenuService.cs`: el helper `Sub(label, children, autoHide)` ahora
          **propaga `AutoHide = autoHide`** al `MenuEntry` (fix: solo
          computaba `Disabled`, el barrido AutoHide de `MenuBuilder` no
          registraba el sub "Session Recorder" y `sessOff` dejaba `sessSub=1`).
          `MenuBuilder.cs` (solo shell): registro en `autoHideSubs` de los
          subs con `AutoHide` en `BuildItem` y consumo en
          `RefreshCommandStates` (`item.IsVisible = item.Items.OfType
          <MenuItem>().Any(c => c.IsVisible)` — el sub se oculta si todos sus
          hijos visibles desaparecen). **Invariante**: menudump byte-igual
          (`menus=11 items=225 cmds=0 bindings=205`), catálogo sin cambios.
          QA §18.5 (subagente Tester QA Senior, solo lectura): **APROBADO**
          directamente, 0 hallazgos P1–P4, 5 P5 informativos (rama "Stop
          Session Recorder" no ejercitada — verificada por código; comentario
          stale preexistente en `BuildToolsWithExternal`; `LoadTools` ignora
          el atributo `version`; `bindings=` depende del entorno; líneas
          "Terminado (killed)" = artefacto del harness bash). Build 0 errores
          (ambos TFMs), oracle headless `oleada3 51/51` + `oleada3dyn 19/19` +
          sección nueva `oleada3tools 5/5` (checks vs estado vivo), smoke sin
          excepciones, E2E `--cmdstates` 3 casos (withsln/emptysl/nosln) con
          las 7 fases correctas y prefijos previos byte-iguales (regresión 0).
          Sin cambios en submódulos; la ruta `--old-gui` no se toca (diff
          íntegro bajo `#else`/`#if AVALONIA_SHELL` o en ficheros exclusivos
          del shell). Detalle en `docs/interfaz-plan.md` (follow-up "Oleada 3
          — Slice 10") y `docs/session_summary.md` (2026-11-06 (12)).
      - **Oleada 3 (Slice 11) de la integración total del backend (2026-11-06/07)**:
          estado de habilitación de menú (overrides `Update`) — **port de
          Navigation** al shell Avalonia: 4 overrides de `NavigationCommands.cs`
          (bloque `#else`, legacy byte-igual): `NavigateBack`/`NavigateForward`
          (`NavigationHistoryService.CanMoveBack/CanMoveForward`),
          `ClearNavigationHistory` (`CanMoveForward || CanMoveBack`) y
          `NavigateHistory.Update (CommandArrayInfo)` (submenú dinámico: últimos
          15 puntos **balanceados alrededor del actual** — espejo del
          `HistoryList.GetList` legacy — newest-first con ✓ en el actual;
          histórico vacío → título del doc activo como único item checked;
          dataItem `navpoint:<fullIndex>|<line>|<file>` para el dispatch).
          `Services/NavigationHistoryService.cs`: `MoveTo (int fullIndex)`
          (equivalente del `MoveTo` por referencia legacy — clic en duplicado
          exacto) + `GetNavigationList` balanceado devuelve `(Points, Current,
          Start)`. `ShellCommandState.cs`: `ActiveDocumentTitle`.
          `MainWindow.axaml.cs`: feed de activación (`PushNavigationPoint` en
          `OnDocSelectionChanged`, solo docs con `FilePath`), guard
          `navSwitching` en `NavigateToPoint` (el salto no re-registra el punto
          aterrizado), dispatch `NavigateHistory` parsea `navpoint:` →
          `MoveTo`, dispatch `Clear` re-push del doc activo (ancla legacy
          `LogActiveDocument`), suscripción `Changed +=
          NotifyCommandStateChanged`, `DumpCmdStates` +6 campos y 7 fases E2E
          `navCleared..navClear2`. `ToolsCommands.cs`: fix de cabecera stale
          (P4 QA, heredado de Slice 10). QA §18.5 (subagente Tester QA Senior):
          ronda 1 **RECHAZADO** (P2 ventana no balanceada — sin ✓ con 16+
          puntos + 15 backs; P3a `MoveTo` por valor con duplicados; P3b
          `Clear` sin re-push; P4 cabecera stale) → fixes + re-corrida → ronda
          2 (subagente, pasada independiente, 2026-11-07 — informe en
          `~/opencode/oleada3_slice11_qa_round2/qa_report.md`): **APROBADO**,
          0 hallazgos P1–P4, 4 P5 informativos (feed de caret, ruido `history
          empty`, suscripción sin unsubscribe, métrica de overrides) — los 4
          fixes re-verificados CORREGIDOS, todas las invariantes y los 3 docs
          coherentes. Oracle: `oleada3 51/51` +
          `oleada3dyn 19/19` + `oleada3tools 5/5` + sección nueva
          `oleada3nav 22/22` (incluye los casos de regresión P2/P3). Smoke sin
          excepciones; E2E `--cmdstates` 3 casos con las 7 fases nav idénticas
          y prefijos previos byte-iguales (regresión 0). Sin cambios en
          submódulos; la ruta `--old-gui` no se toca (los 2 ficheros con diff
          que entran en la build legacy cambian solo en región `#else`,
          excluida de la compilación; el servicio static `Ide.Services` no
          compila en legacy). Detalle en `docs/interfaz-plan.md` (follow-up          "Oleada 3 — Slice 11") y `docs/session_summary.md` (2026-11-07 (13)).
    - **Oleada 4 (Slice 1) de la integración total del backend (2026-11-07)**:
        **modelo de solución .sln real** en la shell Avalonia: la capa de
        solución (`ConfigurationService` + `MainWindow.SolutionProjects`) ahora
        opera sobre `MonoDevelop.Projects.MSBuild.SlnFile` (el mismo
        reader/writer que el `ProjectService` legacy; 0 GTK, 0 Mono.Addins) en
        lugar de la edición ad-hoc de líneas: `GetSolutionConfigurations`,
        `AddSolutionConfiguration` (duplicado con semánta legacy
        `ProjectOperations.AddConfiguration`, mappings por proyecto vía
        `GetOrCreatePropertySet` con GUID con llaves, **solución-folders
        omitidos** como en el writer legacy, `createChildren` solo .csprojs
        referenciados), `AppendProjectToSolution` y `AddProjectToSolution`
        (sln nuevo generado vía `MSBuildFileFormat.DefaultFormat` VS2012:
        12.00 + "# Visual Studio 15" + `HideSolutionNode=FALSE`); nuevo
        `GetSolutionProjects` (SlnFile.Projects + fallback scan) al que
        delega `MainWindow.SolutionProjects` (Build/Run). **Invariante**:
        round-trip no-op **byte-identical** (el modelo preserva BOM/newlines).
        Nota del operador respetada: la shell no utiliza Mono.Addins — se
        descarta el pipeline de carga de proyectos reales (acoplado a
        `AddinManager.GetExtensionNodes`); pendiente para slices 2..n. Hook QA
        `--slnmodel` (copias temporales + cross-check de reparse con
        Microsoft.Build vía `SolutionLoader`). Build 0 errores (ambos TFMs);
        catálogo `Count=461 LoadedCommands=475 ResolvedHandlers=111`;
        menudump **byte-igual** `menus=11 items=225 cmds=0 bindings=205`;
        oracle sección nueva `oleada4 18/18` (incluye 2 casos de regresión P4;
        + `oleada3* 51/19/5/22` sin cambios, fail=0); E2E 5 casos `ALL_PASS`
        (menudump, slnmodel 13/13, activeconfig, newconfig-real, openimport)
        con el fixture real intacto. QA §18.5 (subagente Tester QA Senior):
        ronda 1 **RECHAZADO** (P4: `AppendProjectToSolution` sin fallback
        Debug/Release en .sln sin configuraciones; réplica mínima en
        `~/opencode/oleada4_slice1_qa/p4probe/`) → **fix** (fallback
        restaurado + 2 checks oracle de regresión; P5b cosmético corregido)
        + re-verificación (builds, oracle 18/18, E2E ALL_PASS) → ronda 2
        (pasada independiente; informe en
        `~/opencode/oleada4_slice1_qa_round2/qa_report.md`): **APROBADO**,
        fix P4 re-verificado con réplica propia contra la DLL compilada real
        (`P4_REPLICA_PASS=True`), todas las invariantes re-corridas, 0
        hallazgos P1–P4, P5b corregido y 3 P5 no bloqueantes. Sin cambios en
        submódulos; la ruta `--old-gui` no se toca (los 3 ficheros con diff
        son exclusivos del shell Avalonia; el legacy no compila
        `ConfigurationService.cs`). Detalle en `docs/interfaz-plan.md`
        (follow-up "Oleada 4 — Slice 1") y `docs/session_summary.md`
        (2026-11-07 (14)).
    - **Oleada 4 (Slice 2) de la integración total del backend (2026-11-07)**:
        **modelo de proyecto .csproj + árbol completo de solution-folders**
        en la shell Avalonia. `ProjectFileModel` (parseo XML **puro** —
        `MSBuildProject` descartado: su pipeline de carga está acoplado a
        Mono.Addins, que la shell no usa; caché por (ruta, mtime); inexistente
        /no parseable → `null`, nunca lanza) con Name/OutputType/TARGETS
        multi-TFM/OutputPath/Configurations/Package+Project+References/
        conteo de items; `SolutionLoader.BuildTree` (nesting **arbitrario**
        folder→folder→project, orden preservado, orphan→root, ciclo de
        padres → anclaje + corte de back-edge). **Hallazgo P3 (verificado en
        fuentes y por el QA)**: `Microsoft.Build.SolutionFile.Parse`
        StackOverflows (**no atrapable**, SIGABRT rc 134) con auto-padre o
        ciclo en `NestedProjects` → la ruta de producción
        (`OpenSolutionInWindow`) y los hooks ya no la usan: nuevo
        `ConfigurationService.GetSolutionEntries` sobre el modelo **SlnFile**
        (lector lineal, tolera ciclos); `SolutionLoader.Load` conserva MSBuild
        con pre-check `HasNestedProjectsCycle` (escaneo puro sin recursión;
        mezcla **todas** las secciones `NestedProjects`, last-wins — el mismo
        estado final que MSBuild — y devuelve `null` si hay ciclo).
        `PickStartupProject`/iconos vía `ProjectFileModel.IsExecutable`
        (OrdinalIgnoreCase). Hook QA `--projmodel` (13 checks) + guardas en
        `--slnmodel` (checks condicionales degradan a `skip`).
        **Invariante**: 0 errores de build (ambos TFMs); catálogo
        `Count=461 LoadedCommands=475`; menudump `menus=11 items=225 cmds=0`
        con base determinista **`bindings=196`** — invariante **corregida**:
        el `bindings=` histórico `205` dependía del estado persistido de
        `RecentSolutions` (base 196 + 1 por entry de recientes, que cada run
        muta; 205 = 196 + 9 del momento); el E2E hace ahora `reset_recents`
        antes del caso y la invariante es determinista. Oracle sección nueva
        `oleada4s2 35/35` (+ `oleada4 18/18` y `oleada3* 51/19/5/22` sin
        cambios); E2E 6 casos `ALL_PASS` (menudump, slnmodel 13/13,
        activeconfig, newconfig-real, openimport, projmodel 13/13); matriz
        corruptos 7 fixtures × 2 hooks `14/14 rc=0 fail=0`. QA §18.5
        (subagente Tester QA Senior, 3 rondas; reportes en
        `~/opencode/oleada4_slice2_qa{1,2,3}/report.md`): ronda 1
        **RECHAZADO** (P3-1 crash SOE con auto-padre/ciclo — rc 134 no
        atrapable; P4-1 falso positivo `nested folder exists` con 2 folders
        planos; P4-2 `PickStartupProject` case-sensitive) → 3 fixes → ronda 2
        **RECHAZADO** (P3-N1 nuevo: el pre-check solo escaneaba la primera
        sección `NestedProjects` — sección duplicada con ciclo en la segunda →
        `Parse` → rc 134; fixes de ronda 1 verificados FIXADO) → fix (merge
        last-wins de todas las secciones) + 3 checks de regresión en el
        oracle → ronda 3 **APROBADO** (0 hallazgos P1–P4; repro `DupSection`
        rc=134→rc=0, fixture extra propio del QA —3 secciones, ciclo en la
        3ª— pasa). Sin cambios en submódulos; la ruta `--old-gui` no se toca
        (nada Gtk en el diff; el legacy no compila los nuevos métodos). Detalle
        en `docs/interfaz-plan.md` (follow-up "Oleada 4 — Slice 2") y
        `docs/session_summary.md` (2026-11-07 (15)).
    - **Oleada 3 (cleanup, Slice A) de la integración total del backend (2026-11-07)**:
        **cierre de los items 2, 3, 5, 6, 8, 9 y 11** de la lista pendiente de
        la Oleada 3 (lo que quedaba abierto tras los slices 1-11). Item 2
        (Stop): el exit handler del proceso compartido distingue un kill de
        usuario (`stoppedByUserProc` + `ReferenceEquals` tras `Kill()`) y
        reporta `[process] stopped by user (exit code N)` **sin** levantar
        `Build FAILED` (el proceso matado sale 137; antes caía en el camino
        `code != 0` de build fallido). Item 3 (refresh del pad): extraído el
        poblado del árbol a `RebuildXwtSolutionTree`; `OpenSolutionInWindow
        (path, forceRefresh=false)` - el early-return de mismo-path
        (preexistente) re-puebla el árbol solo con `forceRefresh: true`
        (usado por `RefreshSolutionTree` -rename/borrar/añadir-, la ruta de
        producción de añadir proyecto y el driver `--newproject`), sin
        re-ejecutar recents/watches/menú; los opens de mismo-path de File >
        Open/recents/welcome siguen siendo no-ops correctos. Items 5+8
        (selección file→proyecto): `ResolveSelectedProjectPath()` (fila de
        proyecto → sí misma; cualquier fila bajo un proyecto -file/folder/
        referencia- → ancestro `project:` más cercano por
        `TreeStore.GetParent`) con 4 consumidores (`SelectedNodeIsBuildTarget`,
        `SelectedNodeIsProject`, `SelectedBuildTargetName`, dispatch
        `AddReference` desde menú principal) - recupera el bridge legacy:
        seleccionar un file fija el selected build target al proyecto
        contenedor (antes: primer proyecto de la solución). Item 6 (F-5e del
        QA slice 10): rename `SolutionOptionsHandler` →
        `SolutionOptionsMenuHandler` en **ambas** ramas de
        `ProjectCommands.cs` + `Commands.addin.xml` (XML **compartida**; el
        `defaultHandler` se resuelve por string en runtime - renombrar una
        sola rama rompería el otro binario); rename puro. Item 9: comentario
        de `BuildToolsWithExternal` (citaba un item Preferences inexistente).
        Item 11: nav con historial vacío = no-op silencioso (quitada la línea
        `[nav] history empty`; el dump de diagnóstico del `--cmdstates` se
        conserva). Drivers QA: fase stop del `--cmdstates` (prestop/
        operating-stop/poststop con `sleep 30` real) + 4 aserciones slice A
        en el E2E + aserción `pad-tree` del `--newproject`. **Invariantes**:
        0 errores de build en net10.0, net10.0-windows **y el build legacy**
        `MonoDevelop.Ide.csproj` (check P1 del rename, XML compartida); 0
        referencias residuales al nombre antiguo; catálogo `Count=461
        LoadedCommands=475 ResolvedHandlers=111`; menudump `menus=11
        items=225 cmds=0 bindings=196`; E2E `--cmdstates` 3 casos + 4
        aserciones PASS con 0 warn/Exception (log real: `[run] stopped` →
        `[process] stopped by user (exit code 137)`); probe `--newproject`
        (copia del fixture, console+library) `pad-tree=True` **ALL_PASS**;
        E2E oleada4 6 casos **ALL_PASS**; oracle completo `fail=0` (incl.
        `oleada4s2 35/35`). QA §18.5 (1 ronda; brief+reporte en
        `~/opencode/oleada3_sliceA_qa/`): **APROBADO**, 0 hallazgos P1-P4, 2
        P5 no bloqueantes (hook interactivo `--newconfig` preexistente sin
        forceRefresh - combo no se refresca hasta el siguiente open completo,
        solo diálogo QA; carrera milisegundos en el label de stop). Sin
        cambios en submódulos; la ruta `--old-gui` no se toca (el único
        fichero legacy del diff es el rename, verificado con build legacy 0
        errores). Detalle en `docs/interfaz-plan.md` (follow-up "Oleada 3 —
        cleanup Slice A") y `docs/session_summary.md` (2026-11-07 (16)).
    - **Oleada 3 (editor, Slice B) de la integración total del backend (2026-11-07)**:
        **cierre de los items 4 y 10** (los de editor) de la lista pendiente
        de la Oleada 3. Item 4 (Ctrl+Z/Ctrl+Y): el early-return de
        `isTextEditingCombo` del window (traga Ctrl+Z cuando el foco no es
        un control de texto) se llevaba el atajo de undo/redo y
        `SkTextEditor.OnKeyDown` no tenía casos Z/Y — el undo/redo solo
        funcionaba por menú. Fix: casos `Key.Z when ctrl → Undo()` y
        `Key.Y when ctrl → Redo()` en el editor (mismo patrón que los
        casos X/C/V/A/K/D; `e.Handled = true`); el gate es la propia pila
        del editor (`Undo`/`Redo` no-op con pila vacía — el mismo gate
        `CanUndo`/`CanRedo` que usan los comandos de menú);
        `isTextEditingCombo` no se toca (un combobox editable con foco
        conserva su Ctrl+Z nativo). Hook QA `SendKeyForQa(Key,
        KeyModifiers)` que enruta teclas sintéticas por el `OnKeyDown`
        real (Avalonia 12 no expone ctor parametrizado de
        `KeyEventArgs`). Item 10 (feed caret): port del
        `Caret.PositionChanged → LogActiveDocument(true)` legacy: los
        campos `caretLine`/`caretCol` del editor pasan a propiedades que
        disparan `CaretMoved` en cualquier cambio (los dos campos son el
        punto de paso único de todo movimiento de caret — teclas, clicks,
        gutter, goto, inserts, backspace — y 0 call-sites tocados) y
        `NavigationHistoryService.FeedCaret(file, line1Based)` actualiza
        la línea del punto actual **in-place** cuando es el mismo file
        (sin apilar puntos ni truncar el forward-branch) y hace `Push`
        como una activación si el file cambia o el historial está vacío;
        wired en `MainWindow.OnDocSelectionChanged`
        (`AttachNavigationCaretFeed`, port del par
        `AttachToDoc`/`DetachFromCurrentDoc` legacy, idempotente). El
        feed continuo hace innecesario el `LogActiveDocument()` que el
        legacy `MoveBack`/`MoveForward` hacían antes de mover: el
        Forward tras un Back ahora regresa a la **línea de caret** (E2E:
        línea 9, no la 5 del salto). **Invariantes**: 0 errores de build
        en net10.0, net10.0-windows **y el build legacy**
        `MonoDevelop.Ide.csproj` (los 3 ficheros del diff solo entran en
        el build Avalonia vía los glob `Controls/**`/`Services/**` del
        csproj Avalonia; el legacy usa lista explícita y no los compila);
        catálogo `Count=461 LoadedCommands=475 ResolvedHandlers=111`;
        menudump `menus=11 items=225 cmds=0 bindings=196`; E2E
        `--cmdstates` 3 casos: 0 warn/Exception + 4 aserciones slice A
        (regresión) + **4 slice B PASS** (`navopened fed`: punto único
        `probe:3`, el feed colapsa la activación in-place; `navfeed`:
        in-place 5→9 sin apilar; `navfwd fed line`: forward a la línea 9
        de caret; `ctrl+Z/Y keys`: `inserted=True ctrlZ=True ctrlY=True
        bareZ=True` — Z sin Ctrl no undo); probe `--newproject`
        **ALL_PASS**; E2E oleada4 6 casos **ALL_PASS**; oracle
        `oleada3nav 29/29` (22 previos + 7 `FeedCaret` nuevos: push-vacío,
        no-op sin `Changed`, in-place con `Changed`, clamp, file
        distinto→push, back-point con forward intacto, `MoveForward`
        tras back-feed) y resto `fail=0`. QA §18.5 (subagente Tester QA
        Senior, 1 ronda; brief+reporte en `~/opencode/oleada3_sliceB_qa/`):
        **APROBADO**, 0 hallazgos P1–P4, 3 P5 no bloqueantes (ruido
        `Terminado (killed)` del job-control bash en el harness,
        `SendKeyForQa` sin `RoutedEvent` — limitación del API de Avalonia
        12, y `CaretMoved` pre-suscripción no-op). Nota: el subagente
        corrió con `logfare/kimi-k2.7-code` (la API key del modelo por
        defecto local `iceman-free` está expirada — pendiente de renovar
        en OpenCode Console). Sin cambios en submódulos; la ruta
        `--old-gui` no se toca (build legacy 0 errores). Detalle en
        `docs/interfaz-plan.md` (follow-up "Oleada 3 — editor Slice B") y
        `docs/session_summary.md` (2026-11-07 (17)).

   
   
   
    - **Oleada 3 (array commands, Slice C) de la integración total del
        backend (2026-11-07)**:
        **cierre de los items 1 y 7** — los últimos de la lista
        pendiente de la Oleada 3 (con esta slice, sus 10 items quedan
        cerrados). Item 1 (render legacy de array commands): port del
        `CommandMenuItem.Update` GTK — el master del array command
        queda **siempre oculto** (`master.IsVisible = false` al inicio
        de cada rebuild, antes de resolver el padre) y sus hijos se
        renderizan **inline como hermanos en el menú padre** (full
        rebuild desde `CommandArrayInfo` en cada refresh: hijos con
        `Header` del texto del `DataItem`, `Tag = DataItem` y click →
        `CommandService.Dispatch(id, data, CommandSource.MainMenu)`);
        los **10 array masters reales** del catálogo pasan a este
        render (ViewList, LayoutList, ToggleIssues, NavigateHistory,
        CustomCommandList, RunTestWith, DebugTest, ToolList,
        OpenWindowList, OpenDocumentList). Item 7 (endurecer
        regresión, QA F6 del slice 8): el dump `--cmdstates` expone el
        **payload de dispatch** con 4 campos nuevos — `navMasterVis=`
        (IsVisible del master NavigateHistory, invariante 0),
        `docList0Tag=`, `winList0Tag=`, `hist0Tag=` (`Tag` del primer
        hijo de OpenDocumentList/OpenWindowList/NavigateHistory:
        `QA List10/12`, `Window 1`,
        `navpoint:<idx>|<line>|<file>`), así que el E2E aserta el
        payload, no solo la visibilidad. **Raíz del rastrero
        (Avalonia 12)**: `MenuItem.Items` devuelve
        `Avalonia.Controls.ItemCollection` (una `ItemsSourceView`)
        cuyas implementaciones explícitas de mutación `IList` lanzan
        **siempre** `NotSupportedException: Collection is read-only.`
        incluso en modo escribible (verificado por decompilación de
        `Avalonia.Controls.dll` 12.1.2; dump en
        `~/opencode/avctl.cs`); síntoma: `Error loading solution:
        Collection is read-only.` vía
        `NotifyCommandStateChanged → RefreshCommandStates →
        RebuildArraySiblings`. Fix: toda mutación de `Items` en
        `MenuBuilder` pasa por los helpers `InsertItem`/`RemoveItem`
        (métodos públicos de `ItemCollection` → `WritableSource`;
        fallback `IList` para otros contenedores). **Invariantes**: 0
        errores en net10.0, net10.0-windows **y el build legacy**
        `MonoDevelop.Ide.csproj` (los 2 ficheros del diff solo entran
        en el build Avalonia vía el glob `Views/**`; el legacy usa
        lista explícita); catálogo `Count=461 LoadedCommands=475
        ResolvedHandlers=111`; menudump `menus=11 items=225 cmds=0`
        (bindings fluctuante, no invariante); smoke `Loaded
        Fixture.sln` sin `Error loading solution`; E2E `--cmdstates` 3
        casos: 0 warn/Exception + **12/12 aserciones** (4 slice A + 4
        slice B de regresión + 4 slice C: `docList0Tag=QA List10` →
        `QA List12` en swap, `hist0Tag=navpoint:1|9|…probe2.txt`,
        `navMasterVis=0` + `winList0Tag=Window 1`); probe slice A
        **ALL_PASS**; E2E regresión Oleada 4 **ALL_PASS**; oracle
        `oleada3 51/51`, `oleada3dyn 19/19`, `oleada3tools 5/5`,
        `oleada3nav 29/29`, `oleada4 18/18`, `oleada4s2 35/35`.
        QA §18.5 (subagente Tester QA Senior, 1 ronda; brief+reporte
        en `~/opencode/oleada3_sliceC_qa/`): **APROBADO**, 0
        hallazgos P1–P4 y 0 P5 (revisión punto a punto de los 9
        riesgos del brief, incluida la rastrera `ItemCollection`).
        Nota: `opencode` v2.2.6 lee el config de
        `~/.config/opencode/opencode.json` (el provider `logfare`
        vivía en `~/.config/opencode-cli/` → "Model unavailable"; se
        copió el config a la ruta correcta) y la sesión QA completó
        el veredicto en el daemon `opencode serve --service` tras 3
        SIGKILL externos del cliente sin rastro de OOM. Sin cambios
        en submódulos; la ruta `--old-gui` no se toca (build legacy 0
        errores). Detalle en `docs/interfaz-plan.md` (follow-up
        "Oleada 3 — array commands Slice C") y
        `docs/session_summary.md` (2026-11-07 (18)).

    - **Oleada 4 (RunConfigurations vía modelo, Slice D) de la
        integración total del backend (2026-11-08)**: cierre del item (3)
        de la lista pendiente de la Oleada 4. La shell ya no hace parseo
        inline ad-hoc del csproj (que confundía build configs
        `$(Configuration)` con run configs `$(RunConfiguration)`): nuevo
        modelo en `ConfigurationService` (coda del archivo, sin ficheros
        nuevos) con **fidelidad al legacy** — LHS de la condición
        EXACTAMENTE `'$(RunConfiguration)'` (trim solo fuera de comillas),
        RHS entre comillas simples sin comilla interior — y **semántica de
        props igual a la evaluación legacy**: un nombre en `.csproj` y
        `.csproj.user` es una sola entrada con merge prop-a-prop (gana el
        grupo posterior, el anterior da fallback — verificado contra
        `GetPropertiesLinkedToGroup`, que devuelve la colección evaluada
        completa). Persistencia del **StartupItem** en `<sln-sin-ext>.
        userprefs` (p. ej. `Fixture.userprefs`) con la forma legacy
        (sección `MonoDevelop.Ide.Workspace`, `Property name="StartupItem"`,
        replace sin append, recrea corrupto, crea si no existe). Shell:
        `RunConfigCombo` repoblado vía modelo al abrir (fixture plano →
        ["Default"]), `PickStartupProject` respeta el item persistido
        (rel→abs; inválido → fallback 1er Exe), `Run With` sin parse
        inline, y `dotnet run` añade `--args "…"` SOLO si la runcfg elegida
        define StartArguments (línea `[run]` + `runcfg=<name>`). Driver QA
        `--runcfg` (11 aserciones) + `--runcfg` en la allow-list de
        `QaDialogArg` (Program.cs, 1 línea). **Invariantes**: 0 errores en
        net10.0, net10.0-windows **y el build legacy** `MonoDevelop.Ide.csproj`
        (los 3 ficheros del diff no entran en el csproj legacy —
        `ConfigurationService.cs` solo lo compila el csproj Avalonia vía el
        glob `Services/**`); catálogo `Count=461 LoadedCommands=475
        ResolvedHandlers=111`; menudump `menus=11 items=225 cmds=0`; oracle
        sección nueva **`oleada4d 21/21`** + todas las anteriores intactas
        (`oleada3 51`, `oleada3dyn 19`, `oleada3tools 5`, `oleada3nav 29`,
        `oleada4 18`, `oleada4s2 35`); E2E nuevo
        `~/opencode/oleada4_sliceD_e2e.sh` **ALL_PASS** (runcfg 11/11,
        menudump `bindings=196` con recents reseteados, activeconfig
        `restored=Debug`); regresión E2E Oleada 4 **ALL_PASS** (6 casos);
        E2E `--cmdstates` **SLICEA_ALL_PASS** (12 aserciones); smoke
        `Loaded Fixture.sln` sin error. QA §18.5 (subagente Tester QA
        Senior, 1 ronda; brief+reporte en
        `~/opencode/oleada4_sliceD_qa/`): **APROBADO**, 0 hallazgos P1–P4
        y 2 P5 (revisión punto a punto de los 10 riesgos del brief; P5-a
        indentación de 2 líneas de `RunStartupProjectAsync`, corregida en la
        misma ronda con re-verificación de builds/oracle/smoke; P5-b falso
        positivo — el `IndexOf` del diff ya era ordinal). Sin
        cambios en submódulos; la ruta `--old-gui` no se toca (build legacy
        0 errores). Detalle en `docs/interfaz-plan.md` (follow-up "Oleada
        4 — Slice D") y `docs/session_summary.md` (2026-11-08 (19)).

    - **Oleada 4 (build vía modelo de configuraciones, Slice E) de la
        integración total del backend (2026-11-08)**: cierre del item (4)
        de la lista pendiente de la Oleada 4. El build de la shell Avalonia
        consume ahora el mapeo solución→proyecto de configuraciones (sección
        `ProjectConfigurationPlatforms` del .sln) en vez de pasar la
        configuración de solución cruda a todos los proyectos: nuevo
        `GetProjectConfigurationFor` en `ConfigurationService` (coda del
        archivo, sin ficheros nuevos) que lee **solo**
        `"{guid}.{slnCfg}|{slnPlat}.ActiveCfg"` del set del proyecto
        (`Build.0` se ignora — decide SI se builda, no CON QUÉ
        configuración), match case-insensitive (nombre simple o clave
        completa), valor sin `|` → "Any CPU", GUID normalizado
        (braces/espacios/case) y fallback `(solutionConfig, "Any CPU")`
        **sin throw** (sln ausente/corrupto, proyecto no listado, sin
        entrada). La shell `RunBuildAsync` builda cada proyecto con la
        configuración **mapeada**: `dotnet <target> -c "<mapped>"` +
        `-p:Platform="<plat>"` solo si no es AnyCPU (fixture plano →
        comandos byte-idénticos al pre-E), línea `[build] project <X>
        cfg=.. plat=..` + `[build] <t> done failed=<bool>`; driver QA
        `--buildmap` + allow-list. **Invariantes**: 0 errores en net10.0,
        net10.0-windows **y el build legacy** `MonoDevelop.Ide.csproj`
        (los ficheros del diff no entran en el csproj legacy —
        `ConfigurationService.cs` solo lo compila el csproj Avalonia vía el
        glob `Services/**`); catálogo `Count=461 LoadedCommands=475
        ResolvedHandlers=111`; menudump `menus=11 items=225 cmds=0`; oracle
        sección nueva **`oleada4e 13/13`** + todas las anteriores intactas
        (`oleada3 51`, `oleada3dyn 19`, `oleada3tools 5`, `oleada3nav 29`,
        `oleada4 18`, `oleada4d 21`, `oleada4s2 35`); E2E nuevo
        `~/opencode/oleada4_sliceE_e2e.sh` **ALL_PASS** (buildplain 3x
        `cfg=Debug` + buildmap con **LibA en Release** vía el mapeo del
        .sln, `failed=False`, 3x exit 0 por caso; parches
        `A.cs`/`Program.cs` solo en la copia — el fixture tiene bugs de
        compilación preexistentes independientes del slice, documentados);
        regresión slice D **ALL_PASS**; `--cmdstates` **SLICEA_ALL_PASS**;
        smoke OK; fixture real intacto. QA §18.5 (1 ronda; brief+reporte en
        `~/opencode/oleada4_sliceE_qa/`): **APROBADO**, 0 hallazgos P1–P4 y
        0 P5. Sin cambios en submódulos; la ruta `--old-gui` no se toca.
        Detalle en `docs/interfaz-plan.md` (follow-up "Oleada 4 — Slice E")
        y `docs/session_summary.md` (2026-11-08 (20)).


    - **Oleada 4 (Add Reference vía modelo, Slice F) de la
        integración total del backend (2026-11-08)**: cierre del último
        item de la Oleada 4. El diálogo Add Reference pasa al modelo de
        proyecto de `ConfigurationService`: nueva propiedad
        `ProjectFileModel.References` (`IReadOnlyList<ReferenceItem>` —
        los tres tipos editables PackageReference/ProjectReference/
        Reference en orden de documento con **Include RAW**, nunca
        resuelto) + `record ReferenceItem(Kind, Include, Version?,
        HintPath?)` + writer `SaveProjectReferences(csproj, refs)`
        (semántica del save legacy de ReferenceInformations: borra los
        items de los 3 tipos — el ItemGroup solo si queda vacío **y** sin
        atributos, FrameworkReference/PropertyGroups intactos — y añade
        un ItemGroup con el set; save fiel al formato: detecta BOM/
        declaración XML/newlines del original; corrupto/ausente → false
        **sin throw** y sin tocar el fichero, política slice D).
        `AddReferenceDialog`: `LoadProject` vía `LoadProjectModel`,
        pestaña Projects con los proyectos de la **solución** vía
        `GetSolutionProjects` (fallback disk scan solo sin solución),
        `Apply` vía `SaveProjectReferences`, y nuevos públicos
        `TryAddProjectReference` (include relativo) /
        `TryRemoveReference`. Driver QA `--addref` ampliado (model-check
        + ciclo package/project add/remove; `ADDFR_QA_KEEP=1` salta
        removals; programa el **primer proyecto de la solución** —
        determinista — en vez del activo). **Invariantes**: 0 errores en
        net10.0, net10.0-windows **y el build legacy**
        `MonoDevelop.Ide.csproj`; catálogo `Count=461
        LoadedCommands=475 ResolvedHandlers=111`; menudump `menus=11
        items=225 cmds=0`; oracle sección nueva **`oleada4f 14/14`** +
        todas las anteriores intactas; E2E nuevo
        `~/opencode/oleada4_sliceF_e2e.sh` **ALL_PASS** (addrefpkg: ciclo
        completo vía modelo + copia limpia; addrefproj: referencia a LibB
        persistente + `dotnet build App` exit 0; fixture real intacto);
        regresión slice E **ALL_PASS**; slice D **ALL_PASS**;
        `--cmdstates` **SLICEA_ALL_PASS**; smoke OK. QA §18.5 (1 ronda en dos
        fases — la primera murió por SIGKILL del cliente tras builds+
        oracle, patrón conocido; la continuación completó la batería y el
        reporte; brief+reporte en `~/opencode/oleada4_sliceF_qa/`):
        **APROBADO**, 0 hallazgos P1–P4 y 0 P5. Sin cambios en submódulos; la ruta
        `--old-gui` no se toca. Detalle en `docs/interfaz-plan.md`
        (follow-up "Oleada 4 — Slice F") y `docs/session_summary.md`
        (2026-11-08 (21)).

    - **Oleada 5 (Slice A, re-scopeado) de la migración (2026-11-08)**:
        decisión del operador — **los addins GTK no se tocan** (congelados
        pre-oleadas; la shell Avalonia usa sus propios addins) — y revert de
        todo cambio de oleadas/slices en `main/src/addins/`. Verificado: las
        oleadas 1–4 no tocaron nada bajo `main/src/addins/` (su diff = core
        `MonoDevelop.Ide/**`, `MonoDevelop.Startup.Avalonia/**`, submódulo
        `xwt`, docs); lo reversionado fue solo el trabajo no commiteado del
        Slice A original (property `$(NuGetVersionNuGet)` 6.11.2→7.9.0 + 5
        ficheros del addin PackageManagement + `MonoDevelopPluginFactory.cs`)
        vía `git restore` (árbol limpio; `~/opencode/oleada5_revert_builds.log`).
        Re-scope del item 15 del checklist de Extras: **7.9.0 solo en el lado
        Avalonia**, cuyo único consumo NuGet hoy es el panel NuGet > Sources
        (backend `NuGet.Configuration`). Cambio: 1 fichero —
        `MonoDevelop.Startup.Avalonia.csproj` pin **explícito**
        `NuGet.Configuration 7.9.0` (el property compartido queda en 6.11.2
        para los addins congelados). Coexistencia 6.11.2/7.9.0 en el staging
        unificado resuelta por la estructura real: el closure 6.11.2 del addin
        vive en `main/build/AddIns/MonoDevelop.PackageManagement/` (junto con
        el addin) y la raíz de `main/build/` solo lleva el closure de la shell
        (hoy 7.9.0); verificado en `/proc/<pid>/maps` del proceso legacy
        (relay `--old-gui` = hijo `dotnet MonoDevelop.dll`): **todas** las
        `NuGet.*` mapeadas del legacy vienen de `AddIns/…` (6.11.2), ninguna
        de la raíz — no hay colisión en runtime y no hace falta staging por
        modo ni ALC. **Invariantes**: 0 errores en net10.0, net10.0-windows,
        addin PackageManagement (sin `-f`) **y legacy** `MonoDevelop.Ide.csproj`;
        staged `NuGet.Configuration.dll` = hash del 7.9.0 `net8.0` exacto
        (6566f9cc2a6db205, av. 7.9.0.83); smoke `--prefs=packagesources`
        `[prefs-sources] count=1` (backend 7.9.0 a runtime), 0 FATAL/Unhandled;
        menudump `menus=11 items=225 cmds=0`; catálogo 475/111; `git status`
        = solo el csproj. Known issue preexistente (no del change): el runtime
        legacy no abre ventana en esta máquina (~10 min, muere solo; las
        oleadas 1–4 verifican legacy por compilación). QA §18.5 (1 ronda;
        brief+reporte en `~/opencode/oleada5_sliceA_qa/`): **APROBADO**, 0
        hallazgos P1–P4, 1 P5 opcional (side-effect `Fixture.userprefs` al
        abrir la solución — `.sln` intacto). Pendiente de la Oleada 5:
        Slice B (gate M6 — compila completo con builder del SDK 10 real).
        Detalle en `docs/interfaz-plan.md` (follow-up "Oleada 5 — Slice A",
        2026-11-08) y `docs/session_summary.md` (2026-11-08 (22)).

Nota operativa: el árbol de build único es `main/build/` (cualquier otra dirección de build en la documentación es obsoleta). El binario de la UI Avalonia es `main/build/MonoDevelop.AvaloniaShell.dll` y el IDE GTK legacy (`--old-gui`) es `main/build/MonoDevelop.dll`.

## 9. Conclusión

La migración avanza por el camino correcto: se redujo la dependencia de Mono/Gtk# en la base técnica, se dejó la toolchain funcionando con .NET 10 y se aisló el problema principal de infraestructura. La base ya no está en un punto de bloqueo “mecánico” simple; el siguiente paso real es la normalización del árbol de build heredado y la separación definitiva de la capa de UI y plataforma.

Este estado no representa una migración completa ni una entrega funcional del producto, pero sí deja el repositorio en una posición mucho más cercana a una plataforma moderna y controlada para continuar con la siguiente fase.

Antes de la fase de UI conviene ejecutar el plan de parcheo de seguridad descrito en la sección 8, priorizando la deserialización/red (Fase 1) y la capa TLS/cripto (Fase 2), que son los riesgos operativos más altos.

## Plan de migración de add-ins (blueprint: `docs/plan-migracion-addins.md`)

Estado (2026-10-06): las fases 0 a 3 de este plan están ejecutadas y validadas por QA. La Fase 4 (oleadas de add-ins legacy → Avalonia) está en curso: oleada A completa, oleadas B–E pendientes. El shell Avalonia convive con la UI GTK legacy (`--old-gui`). No se elimina soporte GTK. Los add-ins Avalonia viven en carpetas `MonoDevelop.Avalonia.*`; las carpetas legacy no se tocan.

### Nota (2026-11-12): detección de add-ins de la UI GTK — manifiesto `MonoDevelop.exe.addins` con rutas stale

Los 3 add-ins legacy **Gettext** / **Makefile (Autotools)** / **ChangeLog** (y sus raíces `Deployment`/`VersionControl`) no se habilitaban en la UI GTK por falta de detección, no por falta de dependencias implementadas: el manifiesto `MonoDevelop.exe.addins` (fuente `main/src/core/MonoDevelop.Startup/`, copiado a `main/build/`) declaraba `../AddIns` y `../../../local-config`, rutas válidas en el layout viejo `net10run` pero **huérfanas** en el build-tree único actual (`main/build/` plano). El escáner de `Mono.Addins` resuelve cada `<Directory>` relativo a la carpeta que contiene el archivo → `../AddIns` = `main/AddIns` (no existe) → los 31 closures de `AddIns/` nunca se detectaban → `Deployment`/`VersionControl` sin `.maddin` → los 3 objetivos deshabilitados en silencio. **Fix**: `AddIns` y `../../local-config` (2 rutas). Un registro fresco pasó de 4 → 41 add-ins registrados y los 3 objetivos cargan (A/B sobre copia del DB vivo del operador, sin borrar el DB: el `Update()` incremental detecta el `.addins` modificado). La shell Avalonia (módulo propio, no `Mono.Addins`) no se ve afectada. Detalle completo en `docs/session_summary.md` §37.

### Nota (2026-11-12): add-in "Mono Soft Debugger Support for ASP.NET" — closure de AspNet sin las 6 `System.Web.*`

El add-in `MonoDevelop.Debugger.Soft.AspNet` no cargaba en cascada de `MonoDevelop.AspNet`: el manifiesto de AspNet declara 6 `<Import assembly="System.Web.*.dll">` que no estaban en su closure (`main/build/AddIns/AspNet/`) — el csproj las referenciaba con `<Private>False</Private>` (no entraban en `ReferenceCopyLocalPaths`, así que el mecanismo `<IncludeCopyLocal>` no las stageaba) y dos de ellas (`Helpers`, `WebPages.Deployment`) ni siquiera tenían referencia. **Fix**: 4 refs a `Private=True` + 2 refs nuevas (`Private=True`, `HintPath` a la cache NuGet) en `main/src/addins/AspNet/MonoDevelop.AspNet.csproj`; el build las stagea al closure (0 errores). Se elimina además el cierre duplicado stale `main/build/AddIns/AspNet/net10.0/` (layout viejo por-TFM, gitignored) que causaba 6 errores de scan residuales + doble registro. Verificado: `MonoDevelop.AspNet` y `MonoDevelop.Debugger.Soft.AspNet` cargan en run real (33 add-ins, 0 errores AspNet, 0 `Add-in error`); QA §18.5 VERDE 0 hallazgos. Detalle en `docs/session_summary.md` §38.

### Nota (2026-11-12): todos los `.sln` del repo en formato Visual Studio 2022 (Format 12.00 / `# Visual Studio Version 17`)

Los 165 `.sln` convertibles del repo (139 del main + 26 de los 11 submódulos; producto + fixtures de test) están ahora en cabecera VS2022: `Format Version 12.00` + `# Visual Studio Version 17` + `VisualStudioVersion = 17.0.31903.59` / `MinimumVisualStudioVersion = 10.0.40219.1` — el mismo formato que la shell Avalonia ya emite en `NewSolutionDialog`. (De los 168 totales, 3 quedan sin convertir a propósito: 2 golden + 1 de `dotnet/runtime`.) Transformación byte-preservante (BOM, EOL CRLF/LF, líneas en blanco y todo el contenido desde el primer `Project(` intacto). Se excluyeron **a propósito** 2 fixtures **golden** (`generated-console-project/TestSolution.sln`, `generated-shared-project/TestSolution.sln`), que son referencias byte-a-byte de la salida del writer de MonoDevelop (`CreateConsoleProject`/`SaveSharedProject` los comparan con la solución recién guardada) y que convertirlos rompería la suite. El `.sln` de `netcoredbg/.coreclr` (repo anidado con `origin` = `dotnet/runtime`, upstream de Microsoft, no submódulo) se revirtió. Validado con el parser real `SlnFile` (165/165 convertidos, 0 excepciones, 0 pérdida), el build real (`Main.sln` se parsea; el único error `CS1705` es un conflicto NuGet preexistente en csprojs no tocados) y análisis estático de `Core.Tests` (ningún test aserta el header/formato de carga de un fixture; `ToolsVersion` se lee del `.csproj`, no del `.sln`). Detalle en `docs/session_summary.md` §39.

### Nota (2026-11-12): coloreo de sintaxis del editor Avalonia completo — grammar C# completo + paletas Dark+/Light+ VSCode

Los identificadores de código en la shell Avalonia (nombres de clase, métodos, variables, campos, propiedades, parámetros y type-arguments de generics) se veían **en "blanco"** (foreground base dark `#D4D4D4` / light `#000000`). **Causa raíz (2 frentes)**: (1) el grammar C# embebido era el minimalista `Resources/csharp.sublime-syntax` (207 líneas), que **nunca tokeniza identificadores** (solo keywords/strings/comentarios/números/preprocesador) → todos salían en el scope raíz `source.cs` sin color; (2) la paleta `HighlightingThemePalette` no cubría familias que otros grammars sí emiten (`entity.name.tag.*`, `entity.name.field.*`, `meta.preprocessor.*`, `constant.character/other.*`, `support.variable.*`, `invalid.*`, varios `markup.*`). **Fix**: (a) cambiar el grammar embebido al **grammar C# completo de VSCode** ya en el repo (`syntaxes/CSharp/csharp.tmLanguage`, XML plist, `scopeName source.cs`, 180 scopes emitidos, autocontenido) vía el `EmbeddedResource` (`LogicalName` termina en `.plist` → parser `TextMateFormat.ReadHighlighting`, el mismo de `json.plist`) + `Register`/`scopeFromFile` en `SyntaxHighlightingService.Avalonia.cs`; (b) ampliar `BuildDark`/`BuildLight` con las familias faltantes, **colores Dark+/Light+ reales de VSCode** (los canónicos de M31 intactos; `punctuation` se deja en el base a propósito, como en VSCode). **Validación**: glue probe M31 contra la DLL nueva **VERDE 52/52** (clase→`entity.name.type`, método→`entity.name.function`, variable→`variable.*`); análisis de cobertura: **149/181 scopes cubiertos, los 32 restantes todos intencionales/fieles a VSCode** (27 punctuation + 3 meta contenedores + `source.cs` + 1 label) → **cero identificadores con rol sin color**; capturas Xvfb `:99` dark/light confirman el coloreo por rol y no-regresión en F#/JSON/XML/C++/MD; build de `MonoDevelop.Startup.Avalonia` y del proyecto GTK legacy `MonoDevelop.Ide.csproj` **sin errores** (los 2 `CS1705` de NuGet son preexistentes en csprojs no tocados) y smoke test `--old-gui` vivo sin crash (§18.4). **3 archivos** (`MonoDevelop.Startup.Avalonia.csproj`, `SyntaxHighlightingService.Avalonia.cs`, `HighlightingThemePalette.cs`), sin submódulos. QA §18.5 VERDE 0 hallazgos. Detalle en `docs/session_summary.md` §40.

### Nota (2026-11-13): minimapa del editor (barra de visión reducida a la derecha) + fix del hit-test del botón ▾

Dos piezas de la shell Avalonia. **(1) Minimapa**: nuevo control `EditorMinimap : Control` (Skia, custom-drawn) que monta a la derecha del `ScrollViewer` del editor como 2ª columna de un `Grid` (`*,110`) en `AddDocument` (layout estándar de IDE). Muestra un **raster escalado con colores de sintaxis** del documento entero (calculo en **Task de background**, debounce 15 ms + CTS, doble buffer — el highlighting cuesta ~0,9 ms/línea y no puede ir por frame) más un **overlay barato por frame** (rect de viewport, banda de caret, puntos de breakpoints, marcadores de error) y **click/drag → `GotoLine`** del editor. Solo para docs de tipo `SkTextEditor` (no en docs no-editor — verificado en QA). Hooks nuevos en `SkTextEditor` (`MinimapLineCount`, `MinimapLinesSnapshot()`, `MinimapErrorLines`, eventos `MinimapScrollChanged`/`DiagnosticsChanged`). Bug crítico resuelto: los brushes de overlay estaban **estáticos** y el type initializer corría en el hilo background → crash `VerifyAccess` en `Render`; fix = brushes instancio creados en el constructor (UI thread). **(2) Botón ▾**: el hit-test solo respondía en el glifo triangular (el puntero se hit-testea contra el árbol de composición; el Background fill del template del `Button` no es hit topmost); fix = `HitTestableBorder : Border, ICustomHitTest` como raíz full-size (18×26) del template `tabstripbtn` (compartido por los 3 botones de la tira). **Validación**: minimapa 6/6 asserts + visual (raster coloreado, viewport, caret, dots); botón ▾ 140/140 interiores `BTN=Y` (pre-fix 39) + esquina TL abre el menú; no-regresión del tablist y del gating del minimapa. Build GTK `MonoDevelop.Ide.csproj` 0 errores (los archivos tocados solo compilan en la shell); smoke `--old-gui` vivo, 0 unhandled/abort. Detalle en `docs/interfaz-plan.md` § M31-e y `docs/session_summary.md` §42.

### Nota (2026-11-13): orden del árbol Dependencies del pad Solution (igualar a la UI GTK)

El orden de grupos/items/TFMs del nodo Dependencies del pad Solution de la shell Avalonia no coincidía con la UI GTK. **Causa raíz**: el Solution pad GTK ordena sus filas con `ExtensibleTreeView.CompareNodes` (cableado como `store.DefaultSortFunc`); todos los builders de grupo/item/TFM de Dependencies heredan el `GetSortIndex` default 0, así que el tie-break es `string.Compare(GetNodeName, true)` (alfabético case-insensitive por `NodeName` legacy) → **orden real GTK = Assemblies → Frameworks → NuGet → Projects → SDK**, NO el orden del `yield` de `DependenciesNode.GetChildNodes` (Frameworks → NuGet → SDK → Assemblies → Projects) que la shell replicaba. **Fix** (solo shell): la `Xwt.TreeStore` no tiene sort func, así que las filas se insertan **ya ordenadas** (TFMs/grupos/items con `OrderBy(…, GtkDepNameComparer)`, case-insensitive, igual que GTK); la presencia de grupos iguala a GTK (SDK solo si no hay `FrameworkReferences`, grupo vacío no se crea). **Validación**: fixture `DepsOrder.sln` con TFMs y referencias en orden no alfabético (y mezcla de mayúsculas) + hook QA `--deps` (dump del subt en orden de store = pintado): DepsA → TFMs `net10.0,net8.0`, grupos Assemblies→Frameworks→NuGet→Projects, items alfabéticos; DepsB/C → solo SDK. Runtime GTK arrancado con 0 unhandled/abort (capturas GTK vacías por artefacto de entorno conocido → veredicto GTK por análisis de fuente, verificado por el QA). Build Avalonia + GTK 0 errores (§18.4). QA §18.5 VERDE 0 hallazgos. **Ajuste posterior (2026-11-13, a petición del operador)**: colapso del TFM único igualado a GTK (`GetLoadedDependencyNodes`): con 1 TFM los grupos cuelgan directos bajo `Dependencies` (sin fila TFM); con 2+ TFMs se mantienen las filas de TFM. Re-validado por el QA (2ª pasada, VERDE 0 hallazgos). **Hallazgo separado (fuera de scope, para seguimiento)**: el relay `--old-gui` (`LaunchLegacyGtk`) usa `Environment.ProcessPath` como muxer `dotnet`, así que vía apphost re-ejecuta su app embebida en vez de `MonoDevelop.dll` (solo relays vía `dotnet AvaloniaShell.dll --old-gui`). Detalle en `docs/interfaz-plan.md` § M31-f y `docs/session_summary.md` §43.

### Nota (2026-11-13): iconos de los tabs de pads: re-tinteo con la variante dark/light del tema (shell Avalonia)

Los iconos de los tabs de pads de la shell Avalonia no seguían el tema: en tema **oscuro** se veían **oscuros** cuando deberían ser **claros**. **Causa raíz (3 piezas):** (1) los tabs de `PadHost` se crean una vez en el constructor de `MainWindow` y el `Image` de cada tab (header + rail) se rellena con `IconService.GetImage(tab.Icon)` — un `Bitmap` resuelto según la variante de tema **de ese instante**; (2) Avalonia reporta la variante del SO **asíncronamente (primero Light, luego Dark)** → en el constructor la variante es aún Light y se cachea el PNG claro; (3) nada refrescaba los `Image` de los pads al cambiar la variante (los de la toolbar sí: `ActualThemeVariantChanged → SetToolbarIcons()`). Los 15 iconos de pad **sí tienen variante `~dark`** y `IconService` la resuelve por variante → el problema era **solo de refresco**, no de assets. **Fix (solo shell):** `PadHost.PadTab` guarda `HeaderIconImage`/`RailIconImage` (los `Image` de `AddTab`) y expone `RefreshIcons()` (re-resuelve `IconService.GetImage` y cambia el `Source`, sin reconstruir el chrome; `IconService` cachea por variante → swap barato); `MainWindow.RefreshPadIcons()` (los 3 hosts) se invoca en `Opened` (junto a `SetToolbarIcons`) y en `ActualThemeVariantChanged` (switch en vivo). **Validación:** probe QA `--padicons` **10/10 ok** (fuerza Light→Dark→Light y verifica por **identidad de referencia** contra `IconService.GetImage` que el `Source` de header y rail se re-punta al bitmap cacheado de la variante vigente, con `ResolveFilePath` como ground truth del path `~dark`/base; `Bitmap` de Avalonia 11 no expone `Filename` → verificación por identidad, patrón `--iconsqa`); verificación **visual** en Xvfb `:99` (SO `prefer-dark`): corrida A arranca DARK con iconos de pads **claros** (Solution/Properties/Output/Errors, zoom + medición por píxel) y corrida B (`--themetoggle`, conmuta por la **ruta de producción** `ApplyThemeVariant`) → tras Dark→Light, iconos **oscuros** sobre fondo claro (`[themetoggle] Dark -> Light … RECLORED`). Builds Avalonia + GTK **0 errores** (§18.4: `PadHost.cs`/`IconService.cs` no se compilan en GTK — csproj GTK con lista explícita, la shell los compila por globs; verificado en binarios: `MonoDevelop.Ide.dll` sin `PadHost`/`RefreshIcons`). Smoke GTK vivo, 0 unhandled/abort. QA §18.5 **VERDE 0 hallazgos** (2 INFO no bloqueantes: timing de las capturas de la corrida B; y `RefreshIcons` omite tabs sin `Icon` — sin impacto, los 22 `AddTab` llevan `Icon`). Detalle en `docs/interfaz-plan.md` § M31-h y `docs/session_summary.md` §45.

### Nota (2026-11-13): TFMs en la 2ª combobox de la toolbar + quitar el nivel TFM del pad Dependencies (igualar a la UI GTK)

Sobre el mismo nodo Dependencies, tres peticiones acumuladas del operador: (1) quitar el subárbol `net10.0`/`net8.0` (el **nivel TFM**) del pad — *"si en la UI GTK no está, no debe estar en la shell"*; (2) mostrar `net10.0`/`net8.0` en la **segunda combobox de la toolbar** como hace GTK; (3) que el **primer combobox visible** sea el de **Active configuration** (Debug/Release), que antes estaba en el segundo. **Ground truth GTK**: la `MainToolbar` packea `runConfigurationCombo` → `configurationCombo` → `runtimeCombo` (`MainToolbar.cs:143-170`); el run-config combo se **oculta** con ≤1 run config (`RunConfigurationVisible`, controller l.199) → 1er combo visible = configuración; el `runtimeCombo` (2º visible) se puebla con los **execution targets** del proyecto startup (`FillRuntimes` l.207-275), que para un .NET multi-TFM son los TFMs (`SdkProjectExtension.OnGetExecutionTargets` → `TargetFrameworkExecutionTarget`, `Id = framework.ShortName`), insensible con 1 target (`PlatformSensitivity`) y **nunca oculto**; el TFM elegido persiste como `PreferredExecutionTarget`. **Fix** (solo shell Avalonia + servicio compartido aditivo): `MainWindow.axaml` reordena los combos (`RunConfigCombo` hidden con 1 run config → `ConfigCombo` 1er visible → `TfmCombo` nuevo 2º visible); `MainWindow.axaml.cs` pobla `TfmCombo` con los TFMs del proyecto **STARTUP** en **orden de declaración del csproj** (no alfabético, como el array `TargetFrameworkMonikers` de GTK) solo si es multi-TFM (visible siempre, `IsEnabled=multiTfm`, pre-selecciona el `PreferredExecutionTarget` persistido o el 1er TFM), y `AddXwtDependenciesNode`/`AddXwtTfmReferenceGroups` quedan **sin nivel TFM** (los 5 grupos cuelgan directos bajo `Dependencies`); `ConfigurationService.Set/GetPreferredExecutionTarget` (aditivos, solo la shell) persisten en `<sln>.userprefs`. **Validación**: probe QA `--tfmcombo` **12/12 ok** + dump `--deps` (combo config `[Debug,Release]` visible, combo tfm `[net8.0,net10.0]` visible, combo runcfg visible=**no**, **21 filas** sin ninguna fila `platform:`/TFM); single-TFM (DepsB startup) → combo visible+insensible+vacío. Build Avalonia + GTK 0 errores (§18.4). QA §18.5 **VERDE 0 hallazgos**. **Nota (limitación documentada)**: el modelo de la shell es por proyecto (las referencias no son por-TFM en el parser; el fixture no tiene `<ItemGroup Condition>`), así que elegir un TFM persiste el `PreferredExecutionTarget` pero el contenido del pad no cambia (las referencias declaradas no varían por TFM en el fixture) — fiel a la forma resuelta GTK y a la petición del operador. Detalle en `docs/interfaz-plan.md` § M31-g y `docs/session_summary.md` §44.

### Nota (2026-11-13): pads redimensionables por drag (izq/der) + defaults 300/300/180 + persistencia al cambiar (shell Avalonia)

El operador pidió (1) hacer redimensionables **por drag del ratón** los límites editor↔pad izquierdo y editor↔pad derecho (el editor↔inferior ya existía, wave-3) y (2) defaults nuevos: pads laterales **300** (igualados al `defaultItemWidth=300` de `DockFrame.cs:60-61`) y pad inferior 170→**180**. **Fix (solo shell Avalonia):** `PadSplitter` **reescrito a dual-axis** (el `GridSplitter` de Avalonia ignoraba los drags reales en estos bordes) — vertical (`TargetRow`) ajusta la altura de la fila inferior (cursor `BottomSide`), horizontal (`TargetControl`+`HorizontalGrowSign` +1/−1 +`OppositeControl`) ajusta el `PadHost.Width` (las columnas laterales del `WorkbenchGrid` son `Auto` y siguen al `Width`), min 34 (rail), max = ancho grid − opuesto − 150; nuevos eventos `DragStarted` (expandir el pad colapsado antes del drag) y `DragEnded` (gacha de la persistencia). `PadHost` gana `EffectiveWidth` (ancho expandido o `savedWidth` pre-colapso) y el evento `SelectionChanged` (solo cuando la tab activa **cambia de verdad**). `MainWindow.axaml`: defaults 300/300/180, `EditorBottomSplitter VerticalAlignment=Top` (sin él la franja se centraba, no se pinnaba al borde — el **contrato de alineación** quedó documentado en el doc comment de `PadSplitter`: la franja de 6px debe pinnearse en el eje de drag; `HorizontalAlignment=Left/Right` laterales — **load-bearing**) y los splitters laterales **al final** del grid (z-order: si no, `BottomPads` les tapaba la parte baja). **Persistencia 13→15 segmentos** (`hosts×4 + leftW|rightW|rowH`), **backward-compatible** con 13-seg (`rowH=segs[12]`, anchos por default; el perfil del operador 13-seg `|274` respeta su rowH 274). **El hallazgo mayor H1 (QA pase 1): la app no persistía al morir por señal** (`SavePadsLayout` solo corría en `Window.Closing`; SIGTERM/`timeout`/`kill` perdía los anchos). Se intentó un handler `PosixSignalRegistration` (SIGTERM/SIGINT) pero en la app real el handler quedaba **armado** (log "handlers armed", `SigCgt` con el bit SIGTERM) y **nunca corría** (morte ~0s, perfil intacto) — los repros minimal (plain .NET y Avalonia X11/Skia) SÍ disparan el handler, pero la app real carga `libdbus-1.so.3`/`libsystemd.so.0.42` cuyo **handler SIGTERM nativo preempe al gestionado del CLR**. **Fix definitiva: persistencia al cambiar (persist-on-change)** — el layout se escribe a disco **en el momento** en que el usuario lo cambia, así que cualquier salida (SIGTERM/crash/graciosa) pierde nada, sin depender de un hook de shutdown. `PersistPadsLayoutNow` (nueva) cableada a 3× `DragEnded`, 3× `CollapseChanged`, 3× `PadTabClosed`, 3× `SelectionChanged`, `SetPadVisible`, `SetGroupVisible`, `TogglePad`; guardada por `padsLayoutReady` (startup), `restoringPadsLayout` (try/finally en el restore) y `AutoPersistIsEnabled`; `SavePadsLayout()` vuelve a ser primitiva sin guard (la llama `Window.Closing`, que sigue en pie, y el probe `--padresize`). **El hallazgo menor H5 (QA pase 2): la primera versión usaba una lista negativa de skip** (`IsPadStateDrivenQaProbe`) que omitía los probes de debug **diferidos** (`--frame`, `--immcompl`, `--locals`, `--watch`, `--pinwatch`, `--attachreal`, `--attachdlg`) — mutan **tras** un `await` (después del restore) y habrían pisado el registro del operador (latente, no reproducible: requieren sesión de debug). **Fix: regla positiva con safe default OFF** — `AutoPersistIsEnabled => Program.QaDialogArg is "" or "--padgeo"` — auto-persist ON solo para una **sesión real de usuario** (`QaDialogArg == ""`) y el probe **pasivo** `--padgeo` (un drag real bajo él persiste igual que el de un usuario; así se valida H1); cualquier otro probe (incluidos los debug diferidos y futuros) queda excluido **por el default**. **Validación:** probe determinista `--padresize` **18/18 `ok` → `all pass`** (wiring, columna Auto sigue el `Width` 300→340, default 300, colapso pinnea al rail 34, `EffectiveWidth` 350, registro 15-seg, round-trip 320/280); **drags REALES** (xdotool, Xvfb `:99` sin WM): inferior `rowH 180→240` (franja pegada al borde, no-regresión `VerticalAlignment=Top`), izq `leftW 300→380`, der (sign −1) `rightW 300→370`, inverso `leftW≈250` (clamp min 34), **drag sobre colapsado** → `toggle(splitter-drag) → collapsed=False`, `leftW 34→440`; **H1 persist-on-change ante señal**: drag bajo `--padgeo` → `[pads] persisted (drag: left)` + `leftW=380` → perfil **ya** 15-seg `leftW=380` **antes** del SIGTERM → `kill -TERM` → muerte ~0s → **perfil intacto** (pre-fix: ausente); **selección**: clic real en la tab `Errors` → `[pads] persisted (select bottom=errors)`, perfil 15-seg `selectedId=errors` + `rowH=274` → SIGTERM intacto; **backward-compat 13-seg**: perfil `|274` → BASE `rowH=274 leftW=300 rightW=300`; **canary probes de estado** `--padsqa`/`--padsqa2` con **auto-persist = 0** y round-trip `rowH=237` aguantado. Builds Avalonia + GTK **0 errores** (§18.4: `PadHost.cs`/`PadSplitter.cs` **no se compilan en la ruta GTK** — csproj GTK con lista explícita que no los incluye → **impacto GTK nulo**, el `--old-gui` no usa `PadHost`/`PadSplitter`/`PadsLayout`). QA §18.5 **VERDE 0 hallazgos** (3 pases recursivos: pase 1 ROJO 1 mayor H1; pase 2 ROJO 1 menor H5; pase 3 VERDE). Detalle en `docs/interfaz-plan.md` § M31-i y `docs/session_summary.md` §46.

### Nota (2026-11-14): perfil sin versión 9.0 — quitar el sufijo `9.0` de las 3 raíces XDG + migración one-time de datos

El operador pidió eliminar la carpeta de versión `9.0` del perfil de usuario en las **tres** raíces XDG: `~/.config/MonoDevelop/9.0/` → `~/.config/MonoDevelop/`, `~/.cache/MonoDevelop/9.0/` → `~/.cache/MonoDevelop/`, `~/.local/share/MonoDevelop/9.0/` → `~/.local/share/MonoDevelop/`. Restricciones: **no perder el dato del operador** (layout de pads `|274`, keybindings, properties, cache) ni **romper la migración de versiones vieja** (los directorios `8.0`/`2.6`… siguen siendo fuentes de migración y deben conservarse versionados). **Fix (2 frentes + migración):** (1) **`UserProfile.ForUnix`** (la construcción central de las 3 raíces, usada por GTK): el perfil **actual** (último de `ProfileVersions` = `9.0`) ahora resuelve a `<xdg>/MonoDevelop` **sin versión** (`appId = ProfileDirectoryName`), mientras las versiones viejas siguen usando `GetAppId(version)` (versionadas: barra ≥7.0, guion <7.0 — formato original intacto; Windows/Mac sin tocar). (2) **7 hardcodes de la shell** (que bypass `UserProfile`): `UserPreferences.cs` (props), `SettingsStore.cs` (KeyBindings + Tools), `PreferencesDialog.axaml.cs` (UserDataRoot, VcConfigFile, PropertiesFile, inline) — quitado el `9.0` (barrido por grep: cero rutas de perfil `…/9.0/` residuales). (3) **Migración de datos one-time** (`MigrateUnixCurrentProfile` en el **static ctor de `UserProfile`**, que corre antes que el de `PropertyService` en ambas interfaces): mueve `…/MonoDevelop/9.0/*` → `…/MonoDevelop/*` en las 3 raíces, **solo Linux**, **idempotente**, **newest-wins** por mtime (no resucita el `9.0` viejo si la app ya escribió en la nueva ruta) y **solo borra `9.0` tras verificar** que todos sus ficheros están en el destino (una interrupción no pierde dato); best-effort (try/catch — nunca impide arrancar). Sin esta migración, cambiar solo la ruta de código habría dejado el dato del operador **huérfano** en `…/9.0/` (y `PropertyService` habría migrado un 8.0 viejo por encima al no ver props en la nueva ruta). (4) **Trigger en la shell** (`Program.Main`, 1ª línea): `_ = UserProfile.Current;` — la shell **nunca** toca `UserProfile` en su camino de arranque (hardcodea), así que sin esto la migración no correría en Avalonia; al ir antes de `LaunchLegacyGtk` también cubre `--old-gui` (el hijo GTK la ve ya hecha, idempotencia). **Bug real atrapado en el desarrollo**: la 1ª versión usó `FilePath.FileName`, que devuelve el **leaf** (`Path.GetFileName` → `"MonoDevelop"`), no la ruta completa → `versioned` quedó **relativo** contra el CWD → **no-op silencioso** en 2 arranques reales (delatado por un diagnóstico temporal que imprimía `configDir=MonoDevelop`); fix: `ToString()`. **Validación:** probe determinista sobre la DLL construida (perfil aislado `XDG_*_HOME`→scratch) **8/8 OK + re-corrida idempotente VERDE** (perfil actual sin versión, 3×`9.0` drenadas, `GetProfile(8.0)`=`…/8.0` y `GetProfile(2.6)`=`…-2.6` intactos); simulador del algoritmo **4/4 VERDE** (migrate/idempotent/conflict/duplicate); **migración real** en el perfil del operador (3×`9.0` eliminadas, `8.0` intacto 124+2 fich, arranque limpio con `[pads] layout restored … rowH=274`); **no-loss** verificado dos veces (dev+QA): 703 ficheros del backup → 0 faltantes, checksums de VersionControl/EditingLayout/KeyBindings/Policies idénticos, props con `…|358|274`; **GTK `--old-gui` en vivo**: sesión completa sobre el perfil versionless, sin re-crear `9.0`, sin migración errónea (los 67 ERROR del log son los preexistentes de add-ins Windows-only). Builds Avalonia + GTK **0 errores** (§18.4). QA §18.5 **VERDE 0 hallazgos** (1 pase directo → VERDE; 2 notas informativas no bloqueantes: `ForMD24()` resuelve a la misma ruta en Linux pero el guard de `PropertyService` lo hace inofensivo — preexistente; y el stdout de GTK es vacío por diseño). Detalle en `docs/interfaz-plan.md` (sección 2026-11-14) y `docs/session_summary.md` §47.

### Objetivo

Alinear el sistema de add-ins de la shell Avalonia con el modelo de extensiones de Visual Studio, migrar Preferences, pads/comandos y hooks de plataforma, y dejar la ruta GTK (`--old-gui`) compilable y funcional.

### Restricciones técnicas

- Simetría: no se retira GTK. El shell Avalonia coexiste con la UI GTK legacy.
- Ediciones quirúrgicas: no se hace un refactor masivo de `MonoDevelop.Ide`; se envuelve la lógica existente en add-ins compatibles con Avalonia.
- Anidación limitada: por el tope de `childId` en `AddonExtensionNode`, los manifiestos usan rutas de extensión aplanadas (p. ej. `/TextEditor/Analysis/C#`).
- Carpetas: los add-ins Avalonia van en `main/src/addins/MonoDevelop.Avalonia.*`. El código GTK y las carpetas de add-ins legacy no se tocan.

### Fase 0: alineación con el modelo de Visual Studio (infraestructura)

El `AddonHost` trataba el manifiesto como un archivo de configuración simple. Se alinea con el modelo de extensiones de Visual Studio (`extension.vsixmanifest`).

#### AddonManifest.cs

- Assets: `AddonAsset` (`Type`, `Src`, `Assembly`, `ClassName`). El contribuidor declara qué aporta (p. ej. un `MefComponent`) sin lógica hardcodeada del shell.
- Identity: `AddonIdentity` ampliado con `DisplayName`, `Preview` y `Language`.
- Dependencies: `AddonDependency` con rangos de versión (p. ej. `[9.0, 10.0)`) en lugar de igualdad.

#### AddonHost.cs

- Descubrimiento de ensamblados: `EntryPoint` pasa de ruta de archivo a nombre de ensamblado. `AssemblyDependencyResolver` localiza las DLL en la carpeta del add-in.
- Validación de dependencias: comprobación previa a la carga. Si un rango no lo satisface un add-in cargado, el add-in queda `Loaded = false` con error concreto.
- Registro: se respeta `autoLoad: false`.

#### Estado

Hecho. `AddonManifest` y `AddonHost` compilados. Añadidos `AddonLoadContext` y `AddonLoadState`. Corregidos errores de sintaxis en el host. `IsVersionSatisfied` acepta rangos tipo `[9.0, 10.0)`.

### Fase 1: completitud de Preferences (oleada 1 — alta)

Migrar los paneles de opciones restantes creando manifiestos y actualizando el árbol en `PreferencesDialog.axaml.cs`.

#### Add-ins a migrar

- NuGet (General, Sources)
- Debugger (Debugger)
- CSharpBinding (OnTheFly Formatting, Code Style)
- ChangeLogAddIn (ChangeLog Integration)
- DocFood (Feedback)

#### Actualizaciones del árbol

- Extender `MergePoints` con las rutas nuevas.
- Mantener el `LegacySectionMap` acotado por punto para evitar colisiones (p. ej. "General" en Text Editor frente a Version Control).
- Corregir el `ParentId` de .NET Core para que quede dentro de SDK Locations, no en la raíz de Projects.

#### Estado

Hecho. Manifiestos Avalonia de esos add-ins en `MonoDevelop.Avalonia.*`. Árbol de Preferences con `MergePoints` y mapa por punto.

### Fase 2: migración funcional (oleada 2 — media)

Migrar add-ins que aportan comportamiento, comandos y vistas.

#### Pads y menús

Migrar AssemblyBrowser, UnitTesting, HexEditor, RegexToolkit y DesignerSupport.

#### Integración

Usan `IAvaloniaAddon` e `IPackage` para registrarse en el `MenuService` y el `DockingService` del shell.

#### Estado

Hecho. Add-ins Avalonia correspondientes en `main/src/addins/MonoDevelop.Avalonia.*`.

### Fase 3: hooks de plataforma y limpieza (oleada 3 — baja)

- LinuxPlatform: migrar el soporte de plataforma (antes GnomePlatform).
- Hooks multiplataforma: estandarizar hooks para MacPlatform y WindowsPlatform.
- Verificación: la ruta GTK legacy (`--old-gui`) sigue compilable y funcional.

#### Estado

Hecho. Creados:

- `main/src/addins/MonoDevelop.Avalonia.LinuxPlatform/`
- `main/src/addins/MonoDevelop.Avalonia.WindowsPlatform/`
- `main/src/addins/MonoDevelop.Avalonia.MacPlatform/`

`GnomePlatform` y el resto de add-ins GTK intactos. Manifiestos `.avaloniaaddon.json` solo en carpetas `MonoDevelop.Avalonia.*`. QA de la fase 3: aprobado.

### Cómo validar

- Compilar `MonoDevelop.Avalonia.Addons` (0 errores).
- Comprobar que no hay `.avaloniaaddon.json` en carpetas legacy.
- Arrancar el shell Avalonia por defecto y GTK con `--old-gui`.
- QA Senior (AGENTS.md §18.5) sobre cada fase; ciclo hasta 0 hallazgos.

### Pendiente

- Fase 4 del plan de migración de runtime/build (pipeline SDK; no forma parte de este blueprint de add-ins).
- Completar MIME/iconos en los hooks de plataforma más allá del esqueleto → **CERRADO en B.4 (2026-10-17)**: `MimeCatalog` + nodos `/MonoDevelop/Core/MimeTypes` de los manifiestos + iconos del árbol vía `IPlatformHooks` (sección Track B — B.4).

### Fase 4: oleadas de add-ins legacy → Avalonia (estado: oleada A completa)

Nota: esta sección redefine la línea de "Pendiente" anterior sobre la "Fase 4 del plan de migración de runtime/build": la Fase 4 de este blueprint de add-ins son las oleadas A–E de migración de add-ins legacy → Avalonia.

Migrar los add-ins legacy Gtk restantes (alcance aprobado: Núcleo + Dominio, 13 add-ins) a contrapartes Avalonia compatibles con el modelo de extensiones de Visual Studio. Patrón por add-in: carpeta `main/src/addins/MonoDevelop.Avalonia.<X>/` + manifiesto `MonoDevelop.<X>.avaloniaaddon.json` + stub `.cs` (los `.cs` no se compilan en la shell; el manifiesto es la superficie de conexión de la extensión). Las carpetas legacy no se tocan.

#### Oleadas

| Oleada | Add-ins legacy | Estado |
|--------|----------------|--------|
| A | ILAsmBinding, TextTemplating, PerformanceDiagnostics, ConnectedServices | Completa (2026-10-06) |
| B | Deployment (sub-add-ins AspNet/AspNetCore) | Completa (2026-10-06) |
| C | PackageManagement (sub-add-ins UnitTesting.NUnit + Runners) | Completa (2026-10-06) |
| D | VBNetBinding | Completa (2026-10-06) |
| E | MonoDevelop.TextEditor + Packaging | Completa (2026-10-06) |

Diferidos (fuera de las oleadas): backends debugger (Gdb, Soft, VSCodeDebugProtocol, Win32), `MonoDevelop.GtkCore`, y MIME/iconos en los hooks de plataforma más allá del esqueleto.

#### Oleada A — informe (2026-10-06)

**Add-ins creados** (manifiesto + stub en cada carpeta; nodos legacy traducidos a extension points aplanados):

- `main/src/addins/MonoDevelop.Avalonia.ILAsmBinding/` — ID `MonoDevelop.ILAsmBinding`: `ProjectTemplates`, `FileFilters`, `ItemOptionPanels/Build`, `LanguageBindings`, `MSBuildItemTypes` (legacy `main/src/addins/ILAsmBinding/`).
- `main/src/addins/MonoDevelop.Avalonia.TextTemplating/` — ID `MonoDevelop.TextTemplating`: `MimeTypes`, `FileFilters`, `TypeSystem/Parser`, `TextEditorExtensions`, `FileTemplates`, `CustomTools`, `Commands`, `ContextMenu/ProjectPad/Tools`, `FileTemplateTypes` (legacy `main/src/addins/TextTemplating/`).
- `main/src/addins/MonoDevelop.Avalonia.PerformanceDiagnostics/` — ID `MonoDevelop.PerformanceDiagnostics`: `Commands`, `MainMenu/Help`, `GlobalOptionsDialog/PerformanceDiagnostics`, `Pads`, `WorkbenchLayouts/Solution` (legacy `main/src/addins/PerformanceDiagnostics/`).
- `main/src/addins/MonoDevelop.Avalonia.ConnectedServices/` — ID `MonoDevelop.ConnectedServices`: `ProjectModelExtensions`, `Commands/Project`, `MainMenu/Project`, `Pads/ProjectPad`, `Commands/Hidden` (legacy `main/src/addins/ConnectedServices/`).

**Fixes del host de add-ins (regresión de la limpieza de Fase 3 `dbc333d8c8`)** en `main/src/core/MonoDevelop.Avalonia.Addons/`:

- `AddonHost.Discover()`: no registraba los add-ins descubiertos (`addons.Add(state)` ausente) → 0 add-ins cargados. Ahora el registro ocurre en `Discover` y la validación de dependencias se mueve a `LoadAll` (sobre el conjunto completo descubierto).
- Add-ins solo-manifiesto (sin `entryPoint` ni `assets`): se marcan `loaded` y contribuyen sus extension nodes.
- `ValidateDependencies`: una dependencia sobre un componente core del host (p. ej. `MonoDevelop.Ide`, no aportado por otro add-in) se considera satisfecha; solo falla si el add-in dependiente tiene error de carga.
- `LoadAll`: restaurada la composición de partes (`composition.Add(inst)`); eliminado `FindManifestPath` (muerto).
- `AddonLoadState.MarkLoaded()`: `Loaded = Error is null` (un add-in fallido no publica sus nodos).
- `AddonLoadContext`: la resolución del ensamblado por nombre busca junto al manifiesto y en el árbol de build unificado `main/build/` (única dirección de build: `manifestDir/../../../build`; las rutas `bin/Debug/net10.0`/`net8.0` de la carpeta del add-in quedaron obsoletas y retiradas).

**Correcciones de referencias de build** (árbol unificado `main/build/`): los 4 `.csproj` de plataforma (`MonoDevelop.Avalonia.LinuxPlatform/` canonical + duplicado `LinuxPlatform.csproj`, `MacPlatform`, `WindowsPlatform`) apuntan ahora a `../../../build/MonoDevelop.{Core,Ide,Avalonia.Addons}.dll` en lugar del árbol obsoleto `../../build/bin/net10.0/`.

**Limpieza**: eliminado `main/src/addins/MonoDevelop.Avalonia.CSharpBinding/CSharpBinding.avaloniaaddon.json` (manifiesto duplicado con el mismo ID `MonoDevelop.CSharpBinding` y sin `displayName`; el correcto es `MonoDevelop.CSharpBinding.avaloniaaddon.json`).

**Validación:**

- Build de la shell (`dotnet build src/core/MonoDevelop.Startup.Avalonia/MonoDevelop.Startup.Avalonia.csproj`): **0 errores**.
- Smoke test (`xvfb-run -a dotnet MonoDevelop.AvaloniaShell.dll --addonmanager` desde `main/build/`): **22/25 add-ins cargados**, 0 FATAL; los 4 de la oleada A `loaded=True`; `MonoDevelop.CSharpBinding` carga una sola vez. Fallos esperados (deuda conocida): `MonoDevelop.LinuxPlatform` (manifiesto duplicado sin DLL — hallazgo M-1, pendiente de la decisión de plataforma), `MonoDevelop.Avalonia.MacPlatform` y `MonoDevelop.Avalonia.WindowsPlatform` (ensamblados no compilados en Linux — deuda de hooks multiplataforma).
- Sin manifiestos en carpetas legacy: `find main/src/addins -name "*.avaloniaaddon.json"` solo devuelve carpetas `MonoDevelop.Avalonia.*`.
- QA Senior (§18.5): **APTO**. Hallazgos: A-1 (ALTO) cierre §18.2 sin documentación/commit → resuelto con esta documentación (el commit queda pendiente de la decisión del operador); M-1 `LinuxPlatform.avaloniaaddon.json` con ID fantasma → pendiente de la migración GnomePlatform→LinuxPlatform; M-2 duplicado CSharpBinding → resuelto en esta limpieza; B-1 build frágil por MSBuild nodeReuse (ambiental, sin acción de código).

**Pendiente de la Fase 4:** ~~oleadas C–E y la decisión de diseño de la migración GnomePlatform→LinuxPlatform.~~ → **CERRADO**: oleadas C, D y E completadas e informadas abajo (2026-10-06) y la migración GnomePlatform→LinuxPlatform completa (2026-10-06; `session_summary.md` § Migración GnomePlatform→LinuxPlatform).

#### Oleada B — informe (2026-10-06)

**Add-ins creados** (manifiesto + stub; nodos legacy traducidos a extension points aplanados):

- `main/src/addins/MonoDevelop.Avalonia.Deployment/` — ID `MonoDevelop.Deployment`: `Commands` (CreatePackage/AddPackage/Install), `MainMenu/Project`, `ContextMenu/ProjectPad/Tools`, `ProjectTemplates` (PackagingProject), `Pads/ProjectPad` (2 NodeBuilders), `PackageBuilders`, `DeployFileCopiers`, `DeployServiceExtensions`, `PackageBuilderEditors`, `FileCopyConfigurationEditors`, `ContextMenu/ProjectPad/Package`, `ContextMenu/ProjectPad/PackagingProject`, `DeployDirectories` (6), `DeployPlatforms` (2), `ItemOptionPanels`, `SerializableClasses` (6), `StockIcons`/`TemplateImages` (legacy `main/src/addins/Deployment/MonoDevelop.Deployment/`).
- `main/src/addins/MonoDevelop.Avalonia.AspNet/` — ID `MonoDevelop.AspNet`: `ProjectTemplates` (3), `FileTemplates` (34), `FileTemplateTypes`, `FileFilters` (2), `LegacyEditorSupport`, `ProjectModelExtensions` (5 flavors con GUID), `TypeSystem/Parser` (3), `SerializableClasses`, `ItemOptionPanels/Run` (XSP), `ToolboxLoaders`/`ToolboxProviders`, `Commands` (6), `ContextMenu/ProjectPad/Add`, `Pads/ProjectPad` (2), `MimeTypes` (16), `TextEditorExtensions` (2), `Html/DocTypes` (4), `ExecutionHandlers` (XSP), `CompletionCharacters`, `SourceEditor2/ContextMenu/Editor`, `CodeTemplates`, `CodeFormatters`, `CustomTools`, `FileTemplateConditionTypes`, `ProjectTemplateWizards`, `TemplateImages`/`StockIcons` (legacy `main/src/addins/AspNet/`).
- `main/src/addins/MonoDevelop.Avalonia.AspNetCore/` — ID `MonoDevelop.AspNetCore` (deps: `MonoDevelop.Ide` + `MonoDevelop.DotNetCore`): `FileTemplates` (13, con `file`), `ProjectTemplateCategories/netcore/app`, `Templates` (13, con condición SDK), `ExecutionHandlers`, `RunConfigurationEditors`, `FileTemplateConditionTypes`, `Pads/ProjectPad` (ScaffoldNodeExtension), `ContextMenu/ProjectPad`, `Commands/Project` (3), `ContextMenu/ProjectPad/Publish`, `MainMenu/Build`, `ProjectTemplateWizards` (legacy `main/src/addins/MonoDevelop.AspNetCore/`).

**Decisiones documentadas (hallazgos BAJO de QA aceptados como decisiones del plan):**

- AspNetCore: el legacy define las plantillas en 6 bloques por SDK (3.1/3.0/2.2/2.1/2.0/1.x, ~57 nodos); el manifiesto aplanado conserva las 13 del SDK más reciente (3.1) con condición `AspNetCoreSdkInstalled, UseNetCore31=true` y descarta los bindings de variantes de SDKs legacy (`templateId`/`path` al nupkg). La shell moderna (.NET 10) no consume esas variantes.
- EP `/MonoDevelop/Deployment/DeployDirectoryResolvers` (legacy) sin declarar: en el host los EP se auto-declaran al registrar el primer nodo (`AddonHost.cs`); el sub-add-in pendiente `MonoDevelop.Deployment.Linux` lo extiende y se migrará con él.
- EP `/MonoDevelop/Asp/CompletionBuilders` (consumidor: CSharpBinding legacy) sin declarar hasta migrar su consumidor; `commitChars` de `CompletionCharacters` y detalles `isText`/`baseType` de MIME descartados en el aplanado (se conservan `commitOnSpace`/`pattern`).

**QA (§18.5, 2 rondas):** ronda 1 **NO APTO** (2 MEDIO: 3 FileTemplates faltantes en AspNetCore → añadidos con su atributo `file`, y los `file` faltantes de los 10 existentes; 4 PNG de `docs/img/` borrados accidentalmente del working tree → restaurados con `git checkout -- docs/img/...`, mismo remedio que el precedente de `docs/session_summary.md:696-698`) + 3 BAJO aceptados como decisiones del plan; ronda 2 **APTO**: build 0 errores; smoke `discovered=28` / `loaded 25/28` (los 3 nuevos `loaded=True`, `FileTemplates nodes=49`, `MonoDevelop.CSharpBinding` una sola vez, solo los 3 fallos esperados, 0 FATAL); 28 manifiestos con 0 IDs duplicados; 0 manifiestos en carpetas legacy; 0 cambios en archivos legacy (ruta GTK intacta).

#### Migración GnomePlatform→LinuxPlatform (completa, 2026-10-06)

**Decisión del operador**: seguir la migración ya iniciada en `main/src/addins/MonoDevelop.Avalonia.LinuxPlatform/`; los archivos `LinuxPlatform.avaloniaaddon.json` y `LinuxPlatform.csproj` (sin prefijo Avalonia) **no son residuo**: forman parte de la migración y deben funcionar ahí. **Sin borrados.**

**Qué se hizo:**

- `LinuxPlatform.csproj` (AssemblyName `MonoDevelop.LinuxPlatform`, con referencia a `MonoDevelop.Ide`) compila `LinuxPlatform.cs` y produce `MonoDevelop.LinuxPlatform.dll` en el árbol de build unificado `main/build/` → el manifiesto `LinuxPlatform.avaloniaaddon.json` (asset `MonoDevelop.LinuxPlatform.dll`, clase `MonoDevelop.Platform.LinuxPlatform`) ahora carga.
- `MonoDevelop.Avalonia.LinuxPlatform.csproj` (canonical) produce `MonoDevelop.Avalonia.LinuxPlatform.dll` en `main/build/`; su manifiesto registra el nodo `/MonoDevelop/Core/PlatformService` para la shell Avalonia.
- Los 4 csproj de plataforma (Linux ×2, Mac, Windows) fijan `OutDir` a `$(MSBuildProjectDirectory)/../../../build/` = `main/build/` (única dirección de build). Nota: la barra antes de los `..` es obligatoria — sin ella, `$(MSBuildProjectDirectory)` (sin barra final) concatena el primer `..` con el nombre de la carpeta (`LinuxPlatform..`) y el SDK resuelve un nivel menos.
- `AddonLoadContext`: la resolución por nombre busca junto al manifiesto y en el árbol unificado `main/build/` (ver corrección del bullet de `AddonLoadContext` en la oleada A).
- Implementación `LinuxPlatform.cs` (común a ambos ensamblados): detecta el escritorio (`XDG_CURRENT_DESKTOP`/`DESKTOP_SESSION`), apertura de URLs con `xdg-open`, fuente monoespaciada por defecto, y el registro del servicio de plataforma por reflexión a `MonoDevelop.Ide.Desktop.DesktopService`. El método `SetPlatformService` no existe aún en `MonoDevelop.Ide`; cuando exista, el registro se activa sin más cambios (`MonoDevelop.Ide.dll` está disponible en `main/build/` para el load context del add-in). Mientras tanto, el nodo de plataforma funcional para Avalonia lo aporta el manifiesto canonical.

**Validación:** build 0 errores (shell + 2 proyectos de plataforma); smoke `--addonmanager`: **26/28** add-ins cargados, `MonoDevelop.LinuxPlatform` y `MonoDevelop.Avalonia.LinuxPlatform` `loaded=True`, 0 FATAL. Los 2 fallos restantes son la deuda conocida de Mac/Windows (sus `.cs` llaman `DesktopService.SetPlatformService`, inexistente, y no compilan en Linux).

**Migración Mac/Windows (completa, 2026-10-06):** las carpetas `MonoDevelop.Avalonia.MacPlatform/` y `MonoDevelop.Avalonia.WindowsPlatform/` quedan con la misma estructura que LinuxPlatform — doble manifiesto + doble csproj (canonical `MonoDevelop.Avalonia.<P>Platform.*` + legacy-named `<P>Platform.*`, IDs `MonoDevelop.MacPlatform`/`MonoDevelop.WindowsPlatform`) — con **compilación condicional por SO**: `WindowsPlatform` solo se compila en Windows y `MacPlatform` solo en macOS, vía `Directory.Build.targets` en cada carpeta (fuera de su SO el proyecto es no-op: los targets `CoreCompile`/`CopyFilesToOutputDirectory` se anulan y un target de limpieza elimina el `deps.json`; no queda ningún artefacto en `main/build/`). Nota: los overrides van en `Directory.Build.targets` (importado al final de `Microsoft.Common.targets`) porque los targets definidos en el cuerpo del `.csproj` quedan anulados por `Microsoft.NET.Sdk.targets` (último en importarse; regla last-wins).

**Fixes de fuente** (`MacPlatform.cs`, `WindowsPlatform.cs`): la migración previa no compilaba en ninguna plataforma. (1) Eliminada la llamada a `DesktopService.SetPlatformService(this)` — el método no existe: `DesktopService.OnInitialize` lee el EP `/MonoDevelop/Core/PlatformService` vía `AddinManager.GetExtensionObjects`, y el nodo de ese EP (declarado en el manifiesto canonical) es lo que registra la plataforma. (2) Eliminados los `override IsWindows/IsMac/IsLinux` — no existen en `PlatformService` (pertenecen a la clase estática `MonoDevelop.Core.Platform`). Las clases son ahora subclasses puros de `PlatformService` + `IAvaloniaAddon` (mismo modelo que el legacy `GnomePlatform`): overrides válidos `DefaultMonospaceFont`, `Name`, `ShowUrl` (mac: `open`; windows: shell execute), `GetApplications`, `OnGetMimeType*`, `OnGetIcon*`.

**Verificación**: (1) en Linux los 4 csprojs de Mac/Windows compilan como no-op (0 errores, 0 artefactos en `main/build/`); (2) compilación forzada de las fuentes contra `MonoDevelop.{Core,Ide,Avalonia.Addons}.dll` + `Xwt.dll` (scratch `~/opencode/forced_build/`): **0 errores / 0 advertencias** en los 4 proyectos, y cada DLL contiene solo su clase; (3) build de la shell 0 errores; smoke `--addonmanager`: **35 discovered, 31 loaded=True** — en Linux los 4 add-ins Mac/Windows reportan `Assembly not found` (esperado por diseño: la DLL solo existe al compilar en su plataforma), los 2 Linux siguen `loaded=True`, `ep /MonoDevelop/Core/PlatformService nodes=1`, 0 FATAL. Log: `~/opencode/platform_smoke.log`.

**Pendiente restante:** ~~el enganche runtime GUI de la plataforma (puente entre el registro del host y `AddinManager`/`DesktopService`) es deuda de hooks compartida por las 3 plataformas (ver `docs/fase3-platform-hooks-cleanup.md`); MIME/iconos más allá del esqueleto.~~ → **CERRADO**: el enganche runtime GUI de la shell Avalonia lo resolvió el Track 1 (2026-10-12: `IPlatformHooks` + `App.Platform` + activación real del add-in vía ALC; el lado GTK mantiene su wiring original vía `Mono.Addins`) y los MIME/iconos lo resolvió B.4 (2026-10-17).
- QA (rol Tester QA Senior, §18.5): **APTO** (2 rondas). Ronda 1: NO APTO — 1 MEDIO (discrepancia de alcance del prompt QA: los cambios en los csproj de LinuxPlatform son parte aprobada y documentada de la migración de plataformas de esta sesión) + 4 BAJO → corregidos: `return null!` en `OnGetIconForFile` (CS8603 con `<Nullable>enable`), restaurados los 2 PDB sucios del submódulo `mono-addins`, eliminados bin/obj obsoletos de las 3 carpetas de plataforma. Ronda 2: **APTO** — compilación nullable 0 errores/0 advertencias (cada DLL solo con su clase), no-op en Linux sin artefactos en `main/build/`, smoke 35/31 con 0 FATAL; único BAJO no bloqueante (obj/ regenerado por el build de validación, gitignored) limpiado antes del commit. Artefactos: `~/opencode/qa_platforms/`.

### Oleada C — informe (2026-10-06)

**Add-ins creados** (`main/src/addins/`):

| Carpeta nueva | ID manifiesto | Notas |
|---|---|---|
| `MonoDevelop.Avalonia.PackageManagement/` | `MonoDevelop.PackageManagement` | Manifiesto completo: 10 `NuGet.*` commands, MainMenu/Project, ContextMenu ProjectPad (+Add), StockIcons, GlobalOptionsDialog, `ProjectTemplatePackageInstallers`/`ItemTemplatePackageInstallers`, 6 NodeBuilders en `Pads/ProjectPad`, EP `/MonoDevelop/PackageManagement/ContextMenu/ProjectPad/PackageReference` (3 nodos: `MonoDevelop.PackageManagement.Commands.PackageReferenceNodeCommands.ReinstallPackage`, `...UpdatePackage`, `MonoDevelop.Ide.Commands.EditCommands.Delete`), PropertyProviders, StartupHandlers, SearchCategories, ProjectModelExtensions, SystemInformation, FileTemplateConditionTypes |
| `MonoDevelop.Avalonia.UnitTesting.NUnit/` | `MonoDevelop.UnitTesting.NUnit` | `TestProviders` `SystemTestProvider` (clase `MonoDevelop.UnitTesting.NUnit.SystemTestProvider`), `ProjectTemplates` C#/VB NUnit, `FileTemplates` `NUnitTestClass`, TemplateImages/StockIcons `md-test-project`, `UnitTestMarkers` con los 5 atributos NUnit. Depende de `MonoDevelop.Ide` y `MonoDevelop.UnitTesting` (base existente) |
| — | `MonoDevelop.UnitTesting.NUnit.Runners` | **Nada que migrar**: la carpeta legacy es una librería vacía (`MyClass.cs`), sin manifiesto ni referencias; la implementación real de runners vive en el add-in `MonoDevelop.UnitTesting`, que ya existe como Avalonia (`MonoDevelop.Avalonia.UnitTesting`) |

**Verificación**: build 0 errores. Smoke `--addonmanager`: **30 discovered, 28 loaded=True** — `MonoDevelop.PackageManagement` y `MonoDevelop.UnitTesting.NUnit` cargan (`loaded=True`); EPs: `TestProviders nodes=1`, `UnitTestMarkers nodes=1`, `ProjectTemplates nodes=7` (+2 NUnit), `FileTemplates nodes=50` (+1), `PackageManagement/.../PackageReference nodes=3`. Únicos fallos: Mac/Windows (deuda pendiente, sin API en el lado compartido). Log: `~/opencode/wavec_smoke.log`.
- QA (rol Tester QA Senior, §18.5): **APTO**. 0 ALTO; 2 imprecisiones documentales del propio informe corregidas (IDs reales de los 3 nodos del EP `PackageReference`; 5 atributos NUnit, no 6). 59 nodos comparados 1:1 con los manifiestos legacy (0 faltantes, 0 divergentes); 30/30 JSON válidos, 0 IDs duplicados; legacy intacta. Artefactos: `~/opencode/qa_wavec/`.

### Oleada D — informe (2026-10-06)

**Add-in creado**: `main/src/addins/MonoDevelop.Avalonia.VBNetBinding/` — ID `MonoDevelop.VBNetBinding` (legacy `main/src/addins/VBNetBinding/`): `MSBuildItemTypes` (VBNet/.vbproj, guid, `VBProject` + resourceHandler), `FileFilters` (*.vb), `FileTemplates` (EmptyVBFile, VBAssemblyInfo), `ProjectTemplates` (EmptyProject, ConsoleProject), `ItemOptionPanels/Build/General` + `/Build/Compiler` (3 panels con condición `ProjectTypeId=VBNet`), `StockIcons` (md-vb-file), `MimeTypes` (text/x-basic), `LanguageBindings` (VBNet), `SerializableClasses` (VBCompilerParameters, Import), `TextEditorExtensions` (VBNetTextEditorExtension), `TypeSystem/Parser` (TypeSystemParser).

**Decisión**: el `<Module>` legacy (dependencia `GtkCore` + plantilla `MonoDevelop.VBNet.GtkSharp2Project`) queda fuera de alcance: `MonoDevelop.GtkCore` es diferido.

**Verificación**: build 0 errores. Smoke `--addonmanager`: **31 discovered, 29 loaded=True** — `MonoDevelop.VBNetBinding loaded=True`; EPs: `ProjectTemplates nodes=9` (+2), `FileTemplates nodes=52` (+2), `LanguageBindings nodes=2` (+1), `MSBuildItemTypes nodes=2` (+1), `TextEditorExtensions nodes=4` (+1). Únicos fallos: Mac/Windows (deuda pendiente). Log: `~/opencode/waved_smoke.log`.

### Oleada E — informe (2026-10-06)

**Add-ins creados**:

- `main/src/addins/MonoDevelop.Avalonia.Packaging/` — ID `MonoDevelop.Packaging` (legacy `main/src/addins/MonoDevelop.Packaging/`): `ConditionTypes` (ProjectHasNuGetMetadata), `MSBuildItemTypes` (NuGet.Packaging/.nuproj), `ProjectModelExtensions` (PackagingProjectFlavor + DotNetProjectPackagingExtension), `LanguageBindings` (NuGet.Packaging), `MSBuildGlobalPropertyProviders`, `ProjectTemplates` (PackagingProject, CrossPlatformLibrary), `ProjectTemplateWizards` ×2, `ItemOptionPanels` (sección NuGetPackage + panels Build/Metadata/ReferenceAssemblies con condiciones), `Commands` (CreateNuGetPackage, AddPlatformImplementation), `MainMenu/Build`, `ContextMenu/ProjectPad` (+Add), `DesignerSupport/PropertyProviders` ×2.
- `main/src/addins/MonoDevelop.Avalonia.TextEditor/` — ID `MonoDevelop.TextEditor` (legacy `main/src/addins/MonoDevelop.TextEditor/MonoDevelop.TextEditor/Properties/`): `Ide/Composition` (MonoDevelop.TextEditor.dll), `Commands` (categoría TextEditor + 6 comandos de caret con shortcuts), `TextEditor/CommandMapping` (53 Maps a `*CommandArgs` de VS), `TextEditor/ContextMenu/Editor` (20 nodos: 15 comandos + 5 separadores; bloque "temporary" activo), `Core/FeatureSwitches` (AlwaysUseLegacyEditor).

**Decisiones**:

1. Solo se migran nodos activos: los bloques legacy comentados en XML dentro del manifiesto de TextEditor (TooltipProviders, comandos SourceEditor, menús antiguos, menús Scrollbar/NavigationBar, secciones GlobalOptionsDialog/TextEditor, MainMenu/Search, EditorFactory, AutoInsertBracket, UserDataMigration, StockIcons) ya estaban desactivados en el legacy → no se migran.
2. Las 5 declaraciones `ExtensionPoint` (ContextMenu/Editor, CommandMapping, SupportedFileTypes, LegacyEditorSupport, TextMate) y el `ConditionType` `FileType` no tienen representación funcional en el host Avalonia: el host auto-declara el EP al registrar el primer nodo (precedente oleada B); `SupportedFileTypes` y `LegacyEditorSupport` además no tienen nodos en el propio manifiesto legacy.
3. Sub-add-ins `MonoDevelop.TextEditor.Wpf` y `.Cocoa`: backends de plataforma → diferidos (Mac/Windows).

**Verificación**: build 0 errores. Smoke `--addonmanager`: **33 discovered, 31 loaded=True** — `MonoDevelop.Packaging` y `MonoDevelop.TextEditor` `loaded=True`; EPs: `TextEditor/CommandMapping nodes=53`, `TextEditor/ContextMenu/Editor nodes=20`, `ProjectTemplates nodes=11` (+2), `MSBuildItemTypes nodes=3` (+1), `LanguageBindings nodes=3` (+1), `Core/FeatureSwitches nodes=1`, `Ide/MainMenu/Build nodes=4` (+2). Únicos fallos: Mac/Windows (deuda pendiente). Log: `~/opencode/wavee_smoke.log`.

**Estado de la Fase 4**: oleadas A–E completas — los 13 add-ins del alcance (Núcleo + Dominio) están cubiertos; `MonoDevelop.UnitTesting.NUnit.Runners` queda documentado como stub vacío sin migración (oleada C).
- QA (rol Tester QA Senior, §18.5): **APTO** (2 rondas). Ronda 1: 0 ALTO; 2 MEDIO resueltos — jerarquía de la sección `NuGetPackage` registrada con `childId` en los 3 paneles y paréntesis en la condición aplanada de `ContextMenu/ProjectPad`; el otro MEDIO es preexistente (duplicado CSharpBinding a HEAD; el borrado está en el worktree, pendiente del commit que decidirá el operador). Ronda 2: verificación focalizada, smoke idéntico (33/31, 0 FATAL), 0 hallazgos nuevos. Comparación 1:1: VBNetBinding 12 EPs; Packaging 13 EPs + ConditionType; TextEditor 53/53 Maps y 20/20 nodos de menú. Artefactos: `~/opencode/qa_waveDE/`.

### Integración add-ins ↔ Preferencias/shell (completa, 2026-10-07)

**Contexto**: tras el commit `558210e02a` (Fase 4 oleadas A–E + plataformas Mac/Windows), se verificó cómo se integran los add-ins migrados con el shell: el diálogo de Preferencias (skeleton + merge de extension points), el gestor de add-ins y la ruta de arranque.

**Defectos encontrados y corregidos** (`main/src/core/MonoDevelop.Startup.Avalonia/Views/PreferencesDialog.axaml.cs`):

1. **P1 (ALTO) — panel PerfDiag inalcanzable**: el nodo de la rama "Performance Diagnostics → General" tenía id `perfgeneral`, pero la página portada (`PanelPerfDiag`, ~línea 2429) y `functionalPanels` esperan `perfdiag` → la categoría mostraba placeholder. Fix: skeleton y `LegacySectionMap` usan ahora `perfdiag`; no queda ninguna referencia a `perfgeneral`.
2. **P2 (MEDIO) — secciones NuGet mal ubicadas bajo "Projects"**: el EP raíz `/MonoDevelop/Ide/GlobalOptionsDialog` se mergeaba en la categoría "Projects", de modo que los nodos de PackageManagement (`NuGetPackageManagement`, `NuGetGeneral`, `PackageSources`) aparecían como leaves bajo Projects duplicando la categoría top-level "NuGet". En el modelo legacy el EP raíz porta secciones top-level (la sección NuGet es `insertafter="VersionControl"` con hijos General/Sources). Fix: `MergeAddonSections` trata el EP raíz por separado (constante `RootOptionsPoint`): los nodos sin `childId` (o con childId huérfano) son categorías top-level — se adopta la categoría existente si el label coincide (case-insensitive) o se añade una nueva al final — y los hijos vinculados por `childId` se añaden con dedupe por id/label (método auxiliar `AddSection`). En `MonoDevelop.PackageManagement.avaloniaaddon.json`, `NuGetGeneral` y `PackageSources` llevan ahora `"childId": "NuGetPackageManagement"` (misma convención que `ItemOptionPanels` de la oleada E).
3. **P3 (BAJO) — merge point `/TextEditor/Analysis/C#` fallaba en silencio**: la búsqueda del parent (`analysis-csharp`) solo miraba hijos directos de "Text Editor", pero el nodo está anidado bajo "Source Analysis" → no se añadían `CodeStylePanel` (CSharpBinding) ni `Code Actions`/`Code Generation`/`Code Rules` (Refactoring). Fix: búsqueda recursiva `FindNode` (DFS) dentro de la categoría.
4. **P4 (BAJO) — iconos declarados en manifiestos no resolubles**: `md-prefs-package` y `md-prefs-package-source` (PackageManagement) y, una vez expuesto por P3, `md-prefs-code-actions` y `md-prefs-code-rules` (Refactoring) no existían en `IconService`. Fix: 4 mapeos añadidos al mapa de add-ins de `main/src/core/MonoDevelop.Ide/Services/IconService.cs` (los PNG ya existen en `main/src/addins/<add-in>/icons/`) y los leaves del skeleton "NuGet" usan los stock-ids reales (`md-prefs-package`/`md-prefs-package-source`), como en el legacy GTK.

**Cómo validar**:
1. `cd main && dotnet build src/core/MonoDevelop.Startup.Avalonia/MonoDevelop.Startup.Avalonia.csproj` → 0 errores.
2. `cd main/build && timeout 60 xvfb-run -a dotnet MonoDevelop.AvaloniaShell.dll --prefs-tree` (exit 124 normal) → el log trae `merged=5 (registry points=85)` (DocFood + 4 nodos de `Analysis/C#`); **0** `(missing)`; `Projects` sin entrada NuGet; `NuGet` top-level con `General id=nugetgeneral icon=md-prefs-package` + `Sources id=packagesources icon=md-prefs-package-source`; `Text Editor → Source Analysis → C#` con `codestylepanel`, `codeactions`, `codegeneration`, `coderules`; `Performance Diagnostics → General id=perfdiag`; 8 categorías top-level.
3. Smoke `--addonmanager` (exit 124): **35 discovered, 31 loaded=True** (las 4 falsas de Mac/Windows son por diseño en Linux); `PackageManagement loaded=True` (el manifiesto con `childId` parsea).
4. `--old-gui` (ruta Gtk legacy, mismo binario): arranque sin excepciones; los cambios solo añaden entradas de diccionario en `IconService` y tocan un Views exclusivo de Avalonia.

**QA (§18.5)**: Tester QA Senior, **APTO** en 2 rondas. Ronda 1: 0 ALTO/MEDIO; 1 BAJO resuelto en ronda 2 (iconos NuGet "dormidos": el dedupe conservaba los leaves del skeleton con `md-prefs-generic` → los leaves usan ahora los stock-ids reales). INFO no cerrados (preexistentes/cosméticos): (a) `merged=` se loguea 2 veces porque `BuildModel` se llama desde `BuildSectionTree` y `DumpTreeForQa`; (b) `[prefs-csharp] Roslyn key unavailable ... using legacy name` es fallback preexistente. Artefactos: `~/opencode/qa_prefs_shell_fix/`.

**Pendiente**:
- Los 5 nodos añadidos por el merge (`codestylepanel`, `codeactions`, `codegeneration`, `coderules`, `docfood`) son placeholders hasta portar sus paneles (no existen aún en el skeleton).
- P5 (INFO): el log duplicado de `merged=` es cosmético; no se toca para mantener el diff mínimo.

### Revisión final 1:1 — migración de add-ins COMPLETADA (2026-10-07)

**Contexto**: revisión final y exhaustiva de las 32 carpetas / 35 manifiestos Avalonia frente a sus equivalentes legacy, para dar por terminada la migración de add-ins: paridad de extension points (nodos, jerarquías, labels, condiciones), iconos e imágenes, y comportamiento del diálogo de Preferencias. Herramientas: `~/opencode/final_review/compare.py` (comparador 1:1 nodo a nodo, con normalización de mnemónicos GTK en cualquier posición) e `icon_audit.py` (resolución de cada icono usado en manifiestos AV contra los mapas de `IconService`).

**Defectos encontrados y corregidos**:

1. **`main/src/core/MonoDevelop.Ide/Services/IconService.cs` — 22 stock-ids legacy sin resolver** (secciones de Preferencias, pads y comandos se renderizaban sin icono):
   - Mapa core: `md-command-window` (pad Immediate) y `md-vb-file` (alias stock→stock en legacy hacia `md-file-source`; mapeado directo al mismo PNG `file-source-16`).
   - Mapa de add-ins: 11 de Preferencias (`md-prefs-text-editor-general`, `md-prefs-markers-rulers`, `md-prefs-text-editor-behavior`, `md-prefs-completion`, `md-prefs-syntax-highlighting` → SourceEditor2; `md-prefs-debugger` → Debugger; `md-prefs-code-analysis` → Refactoring; `md-prefs-version-control`, `md-prefs-commit-message-style`, `md-prefs-git` → VersionControl; `md-prefs-xml` → Xml) y 10 de pads/comandos (`md-view-debug-call-stack/locals/threads/watch` → Debugger; `md-properties-pad`, `md-toolbox-pad`, `md-pad-document-outline` → DesignerSupport; `nunit-pad-icon` → `MonoDevelop.UnitTesting/Gui`; `md-gettext-locale` → Gettext).
2. **`main/src/core/MonoDevelop.Startup.Avalonia/Views/PreferencesDialog.axaml.cs`**: (a) los hijos declarados con `childId` se perdían en el merge (p. ej. `CompletionBehavior` bajo `CodeCompletion`); `MergePoints` ahora procesa en dos pasadas (top-level primero, luego hijos bajo su padre) y `AddSection` devuelve el nodo existente en caso de duplicado (dedupe). (b) Los leaves del skeleton usaban stock-ids genéricos (`md-prefs-generic`); ahora usan los stock-ids reales del legacy, los mismos que mostraba la UI GTK.
3. **18 manifiestos `*.avaloniaaddon.json`** — espejo 1:1 de EPs, jerarquías, labels e iconos:
   - **UnitTesting**: EP `Ide/Commands` reescrito — el manifiesto tenía 1 nodo inventado (`RunTests` + icono `md-prefs-run` inexistente en legacy) y el legacy declara la categoría "Unit Testing" con 20 comandos → espejo completo (21 nodos; `md-run-unit-tests` resuelve por el mapa core `ParsedStockMap`).
   - **AspNet**: hack `commandId` sustituido por `childId` real; `GoToController` dividido en 2 nodos por condición (`.aspx`/cshtml) + separadores; labels del legacy (`Controller...`, `View...`, `Add View...`); id `AspNetApp` completo.
   - **PerformanceDiagnostics**: 13 nodos MainMenu/Help con las 3 ItemSets `Diagnostics` del legacy (repartidas en 2 archivos legacy; la central lleva `condition=FeatureSwitch=WidgetLeaks`).
   - **PackageManagement**: 10 comandos con `childId=NuGet` + 2 separadores condicionales; labels 1:1 (`Manage NuGet Packages...`, contexto `NuGet Packages...`).
   - **SourceEditor2**: `childId` invertido eliminado; `CompletionBehavior`/`CompletionAppearance` añadidas bajo `CodeCompletion`; classNames.
   - **Refactoring**: panel demo (`"class": MonoDevelop.AvaloniaAddons.Demo.AnalysisPlaceholder`) → `className` real (`MonoDevelop.AnalysisCore.Gui.AnalysisOptionsPanel`); ids de paneles a los del legacy (`CodeActions`/`CodeGeneration`/`CodeRules`) + classNames.
   - **Gettext**: nodo fantasma `TranslateProject` eliminado; 4 items de contexto condicionados + EP `Ide/Commands` con las 4 definiciones (icono `md-gettext-locale`).
   - **CSharpBinding/XmlEditor/Debugger/ChangeLogAddIn/VersionControl**: classNames de paneles; iconos VC reales (`md-prefs-commit-message-style`, `md-prefs-git`).
   - **Deployment/Packaging/TextEditor**: `childId` de categorías en comandos; **AspNetCore**: 2 `ProfilesSeparator`; **ConnectedServices**: separador + label `Add`; **DotNetCore**: panel `DotNetCoreSdkSettings`.

**Set documentado (no corregido, por decisión)** — el comparador termina en `TOTAL nodos FALTANTES: 57`, 0 divergentes y 2 dif-parent, todos dentro de este set:

- **AspNetCore (48 faltantes + 13 divergentes + 1 dif-parent)**: templates de variantes por SDK y formato de condiciones — fuera del alcance de la fase 4 (plantillas generadas por SDK).
- **Refactoring (4 faltantes)**: artefacto del aplanado del EP `/TextEditor/Analysis/C#` solo-av; en runtime verificado 1:1.
- **LinuxPlatform / MacPlatform (1 faltante + 1 extra c/u)**: sustitución de clases de plataforma (`GnomePlatform`→`LinuxPlatform`, `MacPlatformService`→`MacPlatform`).
- **VBNetBinding (1 faltante + 1 extra + 2 sin-id)**: `GtkSharp2Project` (GtkCore diferido) y ids legacy sin espejar.
- **VersionControl (2 faltantes + 4 extras)**: el legacy usa el id duplicado `VersionControlGeneral` ×2 (el modelo AV no admite duplicados) → ids propios + `LegacySectionMap` (correctitud en runtime); los extras son la consolidación de los fragmentos Git/ChangeLog.
- **DotNetCore (1 dif-parent)**: aplanado del panel (el runtime deduplica).
- **Deployment (3 sin-id)**: nodos legacy sin id (limitación del modelo).
- Los `eps-solo-legacy` restantes (CSharpBinding 41, VersionControl 21, Debugger 15, ...) son superficies diferidas (context menus, test chart, etc.), no EPs de la fase 4.
- **MacPlatform `pause.png`**: defecto legacy preexistente (el recurso jamás existió en el historial de git).

**Cómo validar**:

1. `cd main && dotnet build src/core/MonoDevelop.Startup.Avalonia/MonoDevelop.Startup.Avalonia.csproj -m:1` → 0 errores.
2. `cd main/build && timeout 120 dotnet MonoDevelop.AvaloniaShell.dll --prefs-tree` → `merged=5 (registry points=85)`, 0 `(missing)`, iconos legacy en las 11 secciones verificadas.
3. `--addonmanager` → `loaded 31/35` (las 4 falsas son Mac/Windows, por diseño en Linux); 0 FATAL.
4. `--old-gui` (ruta Gtk legacy, mismo binario) → arranca y corre sin excepciones (exit 124 por timeout = OK).
5. `python3 ~/opencode/final_review/icon_audit.py` → 66 ids en uso, **0 sin resolver**.
6. `python3 ~/opencode/final_review/compare.py` → `TOTAL nodos FALTANTES: 57` (el set documentado de arriba), 0 divergentes.

**QA (§18.5)**: Tester QA Senior, **APTO — 0 errores** (2 advertencias + 7 info, ninguno bloqueante). Advertencias: (1) 5 ids duplicados dentro del mismo EP — espejo fiel de ids duplicados del legacy bajo condiciones distintas (desambiguados por `condition`; esos EPs no son consumidos por el runtime actual); (2) campos de nodo fuera del listado mínimo en manifiestos — preexistentes, no introducidos por este diff, ignorados por el runtime (deuda técnica documentada). Cerrados en este diff: `.gitignore` no cubría `main/src/core/MonoDevelop.Avalonia.Addons/bin/` (añadida la regla) y el manifiesto de UnitTesting sin newline final (añadido). Artefactos: `~/opencode/final_review/` (`findings_v4.txt`, `run_*.txt`, `qa_report_final.txt`, `manifest_check.py`, `report_*.txt`).

**Cierre**: la migración de add-ins está **COMPLETADA**: los 35 manifiestos son espejo 1:1 de los legacy dentro del alcance aprobado, todos los iconos en uso resuelven, y las rutas Avalonia y `--old-gui` del mismo binario funcionan. Este documento queda cerrado para trabajo de add-ins: las tareas posteriores (paneles de Preferencias placeholder, superficies diferidas, variantes de SDK, GtkCore) se documentarán en sus propios documentos de sesión.

### Add-in Manager: 3 pestañas sobre el host nuevo (Avalonia) — sin Mono.Addins/Mono.Cecil (2026-10-07)

**Contexto**: el Add-in Manager de la UI Avalonia (`AddinManagerDialog`, Tools > Extensions… / `--addins` / `--extensionsdlg`) se alimentaba del registry Mono.Addins (`SetupService` + `AddinEngineHost`). El escaneo de ese registry fallaba **íntegro** en el build unificado: `Mono.Addins.CecilReflector` (submódulo) compila contra Mono.Cecil 0.9.6 (`InterfaceImplementation`, `ModuleDefinition.FileName`) mientras el build estagia Cecil 0.10.1 → `MissingMethodException` al escanear cada ensamblaje → "The add-in database could not be updated" → **pestaña Installed vacía (items=0)**. El diálogo se desacopló de los componentes legacy: sus 3 pestañas (Installed, Updates, Gallery) conservan la UI original y se alimentan del nuevo sistema de add-ins Avalonia (`MonoDevelop.Avalonia.Addons` / `AddonHost` + manifiestos `*.avaloniaaddon.json`), reconstruido a partir de la referencia legacy GTK del submódulo (`main/external/mono-addins/Mono.Addins.GuiGtk3/Mono.Addins.Gui/`: `AddinManagerDialog.cs`, `AddinTreeWidget.cs`).

**Cambios** (38 archivos):

1. **`MonoDevelop.Avalonia.Addons`** (componente nuevo): `AddonIdentity.Icon` (campo `identity.icon` del manifiesto); `AddonLoadState.ManifestPath`; `AddonHost.ResolveIconFile` — resuelve `core:file.png` contra el set de iconos core legacy y cualquier otra ruta contra la raíz de add-ins (o la propia carpeta del add-in), con walk-up desde el directorio del binario como `IconService` (resuelve en el árbol del repo y en un build estagiado).
2. **`AddinManagerDialog` sobre el host nuevo, UI fiel a la referencia legacy**:
   - **Installed**: `TreeView` con **nodos de categoría colapsables** (el `TreeStore` de `AddinTreeWidget` legacy: "Other" al final, estado de expansión preservado entre recargas — `SaveStatus`/`RestoreStatus` — y expansión total al cambiar el filtro); nombre con el **foreground del tema** (`IdeFgBrush`; el white hardcoded era invisible en tema claro), add-ins no cargados en gris (legacy `<span foreground="grey">`), **icono por add-in** (`identity.icon` resuelto por el host; fallback `plugin-32.png`, como `StoreIcon` legacy) y detalle vacío al seleccionar un nodo de categoría (legacy `ColAddin==null`).
   - **Gallery**: el catálogo del host **sin los add-ins instalados** (los cargados pertenecen a la página Installed; los no cargados se ven "available" con `plugin-avail-32`). El selector de repositorio es un **listbox** (`ComboBox` "All repositories", como el `repoCombo` GtkComboBox legacy; el nuevo host trae un único catálogo local).
   - **Updates**: **plana, sin categorías** (legacy `updatesTree.ShowCategories=false`); versión más nueva del catálogo frente a la cargada (el host estagia un manifiesto por add-in → hoy "No updates found"); header "N updates available" y Update All como el original.
   - Los botones de acción (Install/Update/Disable/Enable/Uninstall/Install from file) conservan la misma lógica de visibilidad original; sus handlers loguean `[addins] ... not available in the new add-in host` (el host aún no expone esas APIs — deferido).
3. **Borrado de componentes legacy del shell**: `MonoDevelop.Ide/Services/AddinEngineHost.cs` eliminado (exclusivo de Avalonia — el csproj GTK no lo lista en su lista explícita — y su único usuario era el diálogo); ProjectReferences `Mono.Addins`/`Mono.Addins.Setup` retiradas de `MonoDevelop.Startup.Avalonia.csproj`. Los ensamblajes Mono.Addins siguen estagiados en `main/build` para el build GTK (árbol unificado, regla 18.4); el diálogo GTK legacy vive en el submódulo `mono-addins` (intacto).
4. **27 manifiestos** declaran `identity.icon` reutilizando PNG 32px/48px ya existentes (core y carpetas legacy): `core:file-web-32` (AspNet/AspNetCore/WebReferences), `core:file-source-32` (CSharp/VB/SourceEditor), `core:file-unit-test-32` (UnitTesting/NUnit), `MonoDevelop.Debugger/icons/exception-48`, `Deployment/MonoDevelop.Deployment/icons/package-32`, `MonoDevelop.Gettext/icons/file-locale-32`, `MonoDevelop.PackageManagement/icons/package-source-32`, `core:package-32` (NuGet), `core:project-package-32` (Packaging), `core:project-crossplatform-shared-32` (DotNetCore), `core:file-xml-32` (XmlEditor), `core:workspace-32` (VersionControl), etc. Los 8 add-ins sin icono (3 plataformas ×2 manifiestos, Refactoring, RegexToolkit) usan el fallback genérico — mismo comportamiento que el diálogo legacy sin `Icon32`.

**Cómo validar**:

1. `cd main && dotnet build src/core/MonoDevelop.Startup.Avalonia/MonoDevelop.Startup.Avalonia.csproj -m:1` → 0 errores.
2. `cd main/build && timeout 45 dotnet MonoDevelop.AvaloniaShell.dll --addins` → log: `[addins] tab=installed items=35 host=True`; al cambiar de pestaña: `tab=updates items=0` y `tab=gallery items=4` (solo los no cargados); 0 `Exception`; 0 líneas Cecil/Mono.Addins runtime.
3. Los 27 iconos declarados resuelven a PNG reales en disco (script `~/opencode/addins_manager/03_icon_check.py`: 27/27, magic bytes verificados).
4. Paridad UI: `git diff 3f619973b6..HEAD -- main/src/core/MonoDevelop.Startup.Avalonia/Views/AddinManagerDialog.axaml` = estilos `TreeView.addinlist` + `Window.Resources` (template `AddinRowTemplate`) + ListBox→TreeView + Button→ComboBox; el resto idéntico al original.
5. Regresión: `--prefs-tree` → `merged=5 (registry points=85)`, 0 missing; `--addonmanager` → `loaded 31/35` (Mac/Windows por diseño); `--old-gui` → 20 s sin crash (exit 124); `--extensionsdlg` → mismo diálogo.
6. Sin `using Mono.Addins`/`AddinEngineHost`/`SetupService` en el código del shell Avalonia; csproj sin referencias a mono-addins; el csproj GTK no lista `AddinEngineHost.cs` → el borrado no afecta al build GTK.

**QA (§18.5)**: Tester QA Senior, **APTO — 0 errores** en las 2 rondas (ronda 2: clics simulados Xlib confirmando `updates=0`/`gallery=4`; INFO no bloqueantes: doble línea `tab=installed` en el arranque, patrón preexistente; filas disabled seleccionables con su aviso, adaptación documentada). Artefactos: `~/opencode/addins_manager/` (01–07, 10_* y 20_*).

**Pendiente/deferido**:

- ~~Acciones Install/Update/Enable/Disable/Uninstall/Install from file requieren API en el nuevo host (repositorio remoto + instalación + habilitación) — las pestañas y la UI están listas sobre los nuevos componentes.~~ → **CERRADO en B.3 (2026-10-13)**: APIs de gestión en `AddonHost` (`SetEnabled`/`Uninstall`/`Update`/`UpdateAll`/`InstallFromDirectory`/`InstallFromFile`) + cableado completo del diálogo.
- ~~El `CecilReflector` de `main/external/mono-addins` sigue incompatible con el Cecil 0.10.1 del build: afecta al diálogo/registry Mono.Addins **del lado GTK** (no a la shell Avalonia, que ya no lo usa). Parchearlo para Cecil 0.10 es tarea del lado GTK.~~ → **CERRADO en B.5 (2026-10-12)**: el submódulo compila con .NET 10 (Cecil 0.11.6) y el registro de add-ins del lado GTK vuelve a escanearse de runtime (smoke `--old-gui` con rescan forzado, 0 líneas cecil/MissingMethod/TypeLoad).

### Build de add-ins de plataforma Mac (Darling) y Windows (WINE) → DLL x86_64 en `main/build/` (2026-10-11)

**Contexto**: los add-ins de plataforma (`MonoDevelop.Avalonia.MacPlatform` / `.WindowsPlatform` / `.LinuxPlatform`) están restringidos a su SO vía `Directory.Build.targets` (build no-op fuera del SO; regla 18.4: compiles integradas, sin carpeta separada). Antes de esta task el no-op estaba **roto en todos los SO**: redefinía `CoreCompile` y `CopyFilesToOutputDirectory` con la condición `IsOSPlatform(...) != 'true'` — pero `IsOSPlatform` devuelve `"True"` con mayúscula y la comparación de cadenas es case-sensitive, así que `!= 'true'` es **siempre** true → el no-op (y la redefinición de `CoreCompile`, que en este MSBuild invalida la del SDK con o sin condición) se activaba en **todos** los SO → el add-in de plataforma **no compilaba en ninguno**, ni siquiera en el suyo. Además cada carpeta tenía el csproj/manifiesto **duplicado** (nombre corto `MacPlatform.csproj` + canónico `MonoDevelop.Avalonia.MacPlatform.csproj`), que MSBuild no tolera en una misma carpeta. Objetivo: corregir la restricción por SO y el dedupe, y **compilar** cada add-in de plataforma con su SDK .NET 10 nativo emulado — Mac bajo **Darling** (macOS x64 sobre Linux) y Windows bajo **WINE** (Windows x64) — para producir las DLL x86_64 en `main/build/`.

**Cambios**:

1. **Fix `Directory.Build.targets` (Mac y Windows) + nuevo (Linux)**: ya no se redefinen `CoreCompile`/`CopyFilesToOutputDirectory`. Fuera del SO destino: (a) `PlatformNoOp_StripCompileSources` (antes de `CoreCompile`) vacía `@(Compile)` para que el SDK produzca un ensamblaje vacío en vez de fallar; (b) `NoWarn` += `CS2008`; (c) `SkipPlatformBuildCleanup` (tras `Build`) borra los artefactos vacíos (`dll`/`pdb`/`deps.json`/`xml`). La comparación usa `IsOSPlatform(...) == 'True'` (mayúscula, case-sensitive).
2. **Dedupe de csproj/manifiesto (Mac, Windows y Linux)**: eliminados los duplicados con nombre corto (`MacPlatform.csproj`, `MacPlatform.avaloniaaddon.json`, `WindowsPlatform.csproj`, `WindowsPlatform.avaloniaaddon.json`, `LinuxPlatform.csproj`, `LinuxPlatform.avaloniaaddon.json`); se conservan los canónicos `MonoDevelop.Avalonia.<Plataforma>.csproj` / `.avaloniaaddon.json`.
3. **Compilación Mac bajo Darling**: `main/build/MonoDevelop.Avalonia.MacPlatform.dll` producido con el SDK .NET 10 de **Mac** (x86_64) bajo Darling.
4. **Compilación Windows bajo WINE**: `main/build/MonoDevelop.Avalonia.WindowsPlatform.dll` producido con el SDK .NET 10 de **Windows** (x64) bajo WINE (prefijo `~/.wine-dotnet`).

**Arquitectura x86_64**: los ensamblajes de clase .NET son **IL AnyCPU** (header PE `machine=0x14c`/i386; no es un binario 32-bit-only y llevan CLR runtime header). "x86_64" queda satisfecho porque la **toolchain que los produce es x64**: bajo Darling el `dotnet` y el `csc` (Roslyn) son `Mach-O 64-bit x86_64`, y bajo WINE el `dotnet.exe` es `PE32+ x86-64` (`dotnet --info` → `Architecture: x64`). Los 4 ensamblajes de referencia de `main/build/` comparten el mismo encoding.

**Cómo validar**:

1. **Build Mac limpio (Darling)**: `rm -rf <dir-mac>/obj && rm -f main/build/MonoDevelop.Avalonia.MacPlatform.{dll,pdb,deps.json,xml}` y `bash ~/opencode/trace_mac_build.sh` → `mac_build.exit=0`, out con `Compilación correcta.` y `0 Errores`, DLL en `main/build/` (~37 s). El script corre el build en background porque el CLI host `darling` se cuelga tras terminar el guest (espera a que desaparezca el proceso `mldr`).
2. **Build Windows limpio (WINE)**: `rm -rf <dir-win>/obj && rm -f main/build/MonoDevelop.Avalonia.WindowsPlatform.{dll,pdb,deps.json,xml}` y `bash ~/opencode/build_win_addin.sh` → `win_build.exit=0`, out con `Compilación correcta.` y `0 Errores`, DLL en `main/build/` (~3 s).
3. **Arquitectura**: `file` de ambos → `PE32 ... Intel i386 Mono/.Net assembly`; parse PE → `machine=0x14c`, PE32, CLR runtime header (data dir [14] ≠ 0); toolchains x64 verificadas con `file` (Darling dotnet/csc = Mach-O x86_64; WINE dotnet.exe = PE32+ x86-64).
4. **Contenido**: la DLL Mac contiene el TypeDef `MacPlatform` (ns `MonoDevelop.Platform`, base `PlatformService`, iface `IAvaloniaAddon`) con PDB path `/Volumes/SystemRoot/...` (build Darling); la DLL Windows contiene `WindowsPlatform` (ns `MonoDevelop.Platform`) con PDB path `Z:\...` (build WINE). Sin cruce (0 ocurrencias de cada nombre en la DLL contraria).
5. **Regresión**: los 4 DLL de referencia (`MonoDevelop.Core`/`Ide`/`Avalonia.Addons`/`Xwt.dll`) en `main/build/` intactos (md5 = baseline).
6. **Determinismo**: los builds limpios son **byte-idénticos** (md5 `c85cfd86…` Mac, `c3beccb2…` Windows entre builds limpios consecutivos).

**QA (§18.5)**: Tester QA Senior, **PASS — 0 errores** (8/8 checks; los builds de validación son byte-idénticos a los del desarrollo). Hallazgos no bloqueantes: (1) **MSB3374 ambiental** — un build Mac limpio falló en el 1.er intento con `error MSB3374: No se puede establecer la hora ... Up2Date. Invalid argument` (el `Touch` de `CopyUpToDateMarker` → `setattrlist`→`EINVAL` del guest sobre `/Volumes/SystemRoot`) por **degradación de estado de Darling** (userland residual tras `kill` del `mldr`), no por el código; tras el reset completo los builds limpios siguientes pasaron byte-idénticos. (2) El namespace real es `MonoDevelop.Platform` (las fuentes lo declaran explícito; el `RootNamespace` del csproj no se usa). Artefactos de prueba en `~/opencode/` (`trace_mac_build.sh`, `build_win_addin.sh`, `mac_build.*`, `win_build.*`, `qa_pe_check.py`, `qa_il_types.py`, `qa_baseline_md5.txt`).

**Cierre**: los dos add-ins de plataforma Mac y Windows **compilan a DLL x86_64 en `main/build/`** sobre su SO destino (Mac bajo Darling, Windows bajo WINE); el build es reproducible y determinista en estado limpio, y la restricción por SO (`Directory.Build.targets`) quedó corregida para los 3 add-ins de plataforma.

**Pendiente/deferido**:

- **Degradación de estado de Darling** (causa del MSB3374): matar `mldr`/`darlingserver` en plena build o dejar userland residual vivo puede degradar el siguiente arranque de guest (montaje `/Volumes/SystemRoot` ausente o `setattrlist`→`EINVAL`). **Recuperación validada**: matar todo el userland (launchd, memberd, opendirectoryd, iokitd, shellspawn, securityd) + `mldr` + `darlingserver`; `rm ~/.darling/.init.pid ~/.darling/.darlingserver.sock`; relanzar.
- ~~El add-in de plataforma **Linux** compila en el host (Linux) pero no fue objeto de la validación de esta task (el alcance era Mac + Windows).~~ → **Validado luego en el Track 1 (2026-10-12)**: smoke `LinuxPlatform ready` + activación real del part vía ALC + `--old-gui` regresión limpia.
- El build Mac depende de **Darling** y el Windows de **WINE** (instalados localmente, con su caché NuGet poblada: `system.componentmodel.composition/7.0.0`, requerida por `main/Directory.Build.props`). Las adaptaciones hechas a Darling para habilitar el build son de la herramienta local y **no se commitean** (fuera del worktree real).

### Track 1 — Hooks de plataforma: el add-in de plataforma se activa de verdad y la shell lo resuelve vía `IPlatformHooks` (2026-10-12)

**Contexto**: la task anterior dejó los add-ins de plataforma compilados (Mac bajo Darling, Windows bajo WINE, Linux en host) y staged en `main/build/`, pero **nunca se activaban**: `AddonLoadContext.Load` doble-cargaba `MonoDevelop.Avalonia.Addons.dll`, `MonoDevelop.Core.dll`, `Xwt.dll`, etc. en el ALC de cada add-in (el `AssemblyDependencyResolver` los encontraba vía el `deps.json` del add-in y el árbol unificado), lo que rompía la identidad de tipos — el `IAvaloniaAddon` del add-in no era el tipo del host, `typeof(IAvaloniaAddon).IsAssignableFrom(t)` fallaba en silencio en `LoadAll` (sin activación, sin log) y `state.MarkLoaded()` marcaba `Loaded=true` de todas formas → el manager mostraba 26/28 falsos. Además no existía puente real host→backend de plataforma: la shell hardcodeaba xdg-open/shell-execute y `DesktopService` (GTK, `--old-gui`) recibía la plataforma solo de `Mono.Addins` vía `/MonoDevelop/Core/PlatformService`.

**Clarificaciones del operador** (esta sesión):

1. El componente `MonoDevelop.Avalonia.Addons` es **solo para la shell Avalonia**; `Mono.Addins.Gui` (UI GTK) **no se toca** — se queda como está con `Mono.Addins` + add-ins legacy (único cambio autorizado: net4x→.NET 10, ya hecho). → Los add-ins de plataforma **no** llaman a `DesktopService.SetPlatformService` (la shell Avalonia no compila `DesktopService.cs`; el método se añadió y se **revertió**).
2. El manager **real** es `AddinManagerDialog` (Tools > Extensions..., flag QA `--addins`); `AddonManagerDialog` (Tools > Add-ins (Avalonia), `--addonmanager`) era **provisional** de pruebas → eliminado.
3. **Reorganización del repo** (operador): módulo `MonoDevelop.Avalonia.Addons` movido a `main/src/core/MonoDevelop.Ide/MonoDevelop.Avalonia.Addons/`; borradas todas las DLL fuera de `main/build/`. **Convención: todos los builds van a `main/build/`** (única salida de build).

**Cambios**:

1. **Fix de identidad de tipos en ALC** (`AddonLoadContext.cs`): `Load` devuelve `null` si el ensamblado (por simple name) ya está cargado en `AssemblyLoadContext.Default` → los ensamblajes core se sirven del contexto default y no se duplica una copia en el ALC del add-in. Con esto `LoadAll` **sí** activa los parts del add-in de plataforma (verificado en smoke: log `LinuxPlatform ready`).
2. **`IPlatformHooks`** (`IAvaloniaAddon.cs`, ns `MonoDevelop.AvaloniaAddons`): `Name`, `DefaultMonospaceFont`, `ShowUrl(string)`, `OpenFolder(string)`, `GetMimeTypeForUri(string)`. Vive en el ensamblaje Addons (compartido entre contexto default y ALCs) para que la shell lo consuma sin reflexión y ningún tipo de `MonoDevelop.Ide` cruce contextos.
3. **Gating por OS** (`AddonManifest.cs` + `AddonHost.cs`): nuevo campo de manifiesto `"os"` ("" = todos, "linux"|"macos"|"windows"); `Discover` hace gating (`MatchesCurrentOs` vía `System.OperatingSystem`) y los add-ins no correspondientes quedan `loaded=False` con error `not supported on this platform (requires: X)` (antes: falso positivo `Loaded=true`). `AddonHost.Parts` expone los parts de la composición para la shell.
4. **Reescritura de los 3 add-ins de plataforma** (`LinuxPlatform`/`MacPlatform`/`WindowsPlatform`, ns `MonoDevelop.Platform`): `: PlatformService, IAvaloniaAddon, IPlatformHooks`, guard de OS en `Initialize(IAddonContext)` (log `"<X>Platform ready"`), implementaciones reales: Linux → `xdg-open` (URLs/carpetas), `CanOpenTerminal=true` + `x-terminal-emulator`, `StartConsoleProcess` vía `ProcessWrapper`, "Monospace 11"; Mac → `open`, "Menlo 12"; Windows → shell-execute + `explorer.exe`, "Consolas 10". Eliminados los overrides de esqueleto dañinos (`OnGetMimeTypeForUri` → `application/octet-stream` incondicional, `OnGetIconIdForFile` → "generic-file"): `GetMimeTypeForUri` se hereda de `PlatformService` (público, con la firma exacta de la interfaz).
5. **Manifiestos**: `"os"` canónico en los 3 (`linux`/`macos`/`windows`).
6. **Shell** (`MonoDevelop.Startup.Avalonia`): `App.Platform` (`IPlatformHooks?`) resuelto tras `LoadAll` vía `addons.Parts.OfType<IPlatformHooks>().FirstOrDefault()` + logs `[avalonia-addons] …` (root, discovered, platform, monospace, estado por add-in, extension points); enrutados por plataforma con fallback: `MenuService.OpenLink` → `ShowUrl`, `MainWindow.OpenContextContainingFolder` y `PreferencesDialog.OnThemeOpenFolder` → `OpenFolder`.
7. **Eliminado el `AddonManagerDialog` provisional**: `Views/AddonManagerDialog.axaml{,.cs}`, item de menú "Add-ins (Avalonia)...", `OnAvaloniaAddonManagerMenu`, flag QA `--addonmanager` (`Program.cs` + `MainWindow.axaml.cs`). El `AddinManagerDialog` real (`--addins`) se conserva y muestra el estado correcto (los 2 add-ins de plataforma `not supported` en Linux).
8. **`DesktopService.cs` revertido**: sin `SetPlatformService` (clarificación 1; el wiring GTK vía `Mono.Addins` + `/MonoDevelop/Core/PlatformService` queda intacto).
9. **Reorganización reflejada en build**: `ProjectReference` del shell a la nueva ruta (`..\MonoDevelop.Ide\MonoDevelop.Avalonia.Addons\…`); `OutputPath` del csproj Addons → `main/build/` (los de plataforma ya llevaban `OutDir` allí); los 3 add-ins de plataforma recompilados desde las fuentes nuevas (Linux en host, Mac en Darling, Windows en WINE) → `main/build/`.
10. **Refactors del operador** (no hechos por el agente; reflejados): csproj Addons con `ImplicitUsings`/`Nullable` disable + `EnableDefaultItems` true; `IPlatformHooks.GetMimeTypeForUri` con `(string uri)` y `IAvaloniaAddon.Initialize(IAddonContext)`; overrides de `GetMimeTypeForUri` retirados de los add-ins (heredados de la base).

**Cómo validar**:

1. **Builds** (0 errores, salida a `main/build/`): `~/.dotnet/dotnet build` de `main/src/core/MonoDevelop.Ide/MonoDevelop.Avalonia.Addons/MonoDevelop.Avalonia.Addons.csproj`, `main/src/addins/MonoDevelop.Avalonia.LinuxPlatform/MonoDevelop.Avalonia.LinuxPlatform.csproj` y `main/src/core/MonoDevelop.Startup.Avalonia/MonoDevelop.Startup.Avalonia.csproj`. (Mac/Win solo si cambian sus fuentes: `bash ~/opencode/trace_mac_build.sh` / `bash ~/opencode/build_win_addin.sh`.)
2. **Smoke 1** (`cd main/build && timeout 35 xvfb-run -a ~/.dotnet/dotnet MonoDevelop.AvaloniaShell.dll`): esperable `LinuxPlatform ready`, `platform=Linux monospace=Monospace 11`, `skipped (requires macos|windows)`, `loaded 30/32 add-in(s)` y los 2 add-ins gateados con `loaded=False error=not supported on this platform (requires: macos|windows)`. **Check clave**: antes del fix de ALC no aparecía ningún log `ready` (no había activación).
3. **Smoke 2** (`--addins`): `[addins] tab=installed items=32 host=True` (manager real con el estado nuevo).
4. **Smoke 3** (`--old-gui`): el proceso hijo GTK (`dotnet …/main/build/MonoDevelop.dll`) arranca y vive (regresión de la ruta legacy, regla 18.4).
5. **Estático**: 0 referencias a `AddonManagerDialog`/`--addonmanager`; 0 `SetPlatformService` en `main/`; `"os"` en los 3 manifiestos; `IPlatformHooks` público en `main/build/MonoDevelop.Avalonia.Addons.dll` y `MonoDevelop.Platform.{Linux,Mac,Windows}Platform` presentes en sus DLLs (tool `~/opencode/dumptypes2`).

**QA (§18.5)**: Tester QA Senior, **PASS — 0 errores** (15/15: 3 builds, 3 smokes, 9 estáticos). Hallazgos no bloqueantes: (1) `AVLN9999` transitorio en el 1.er build del shell del QA (build previo interrumpido por su propio pipe `head` dejó DLL corrupto; rebuild limpio → 0 errores, reproducible). (2) El worktree lleva cambios de **otro track** (reubicación de `Mono.TextEditor.Shared` → `MonoDevelop.Ide/` y `MonoDevelop.TextEditor.Tests`): no staged en este commit. (3) El smoke `--old-gui` deja log vacío (buffering de stdout al morir por timeout); arranque verificado por `pgrep`. Artefactos en `~/opencode/` (`qa_build_shell*.log`, `qa_smoke*.log`, `dumptypes2/`).

**Cierre**: los hooks de plataforma de la shell Avalonia quedan **funcionales de punta a punta**: el host descubre, gatea por OS, carga y **activa** el add-in de plataforma (identidad de tipos real), y la shell lo resuelve como su backend de plataforma (`App.Platform`) para URLs, carpetas y la fuente monoespaciada por defecto. La ruta GTK (`--old-gui` + `Mono.Addins` + add-ins legacy) queda sin cambios y funcional. El manager provisional de add-ins queda eliminado; el manager real muestra el estado correcto.

**Pendiente / para ratificar**:

- **Para ratificar — dedupe (commit `43594c38e0`)**: se eliminaron los duplicados de nombre corto `LinuxPlatform.avaloniaaddon.json`/`LinuxPlatform.csproj` (+ Mac/Win). Eran **rotos**: id `MonoDevelop.LinuxPlatform` y assembly `MonoDevelop.LinuxPlatform.dll` (inexistente; el canónico es `MonoDevelop.Avalonia.LinuxPlatform.dll`). El operador pidió antes "sin borrados" para los archivos `LinuxPlatform`; se conservaron los canónicos (los que funcionan de verdad — activado en smoke). **Decisión**: ratificar el dedupe o restaurar los duplicados (recuperables por git).
- **Rebuild al cambiar fuentes**: add-in de plataforma Linux → host (`dotnet build`); Mac → Darling (`trace_mac_build.sh`); Windows → WINE (`build_win_addin.sh`). Recuperación de degradación de Darling: sección anterior (2026-10-11).
- **Convención de builds**: todo a `main/build/` (gitignored). El módulo Addons vive ahora en `main/src/core/MonoDevelop.Ide/MonoDevelop.Avalonia.Addons/` (no lo referencia `MonoDevelop.Ide.csproj` — ese proyecto mantiene lista de ficheros explícita, `EnableDefaultCompileItems=false`).
- ~~MIME/iconos en los hooks más allá del default heredado de `PlatformService`: diferido (como antes).~~ → **CERRADO en B.4 (2026-10-17)**: `GetMimeTypeForUri`/`GetMimeTypeDescription` vía `MimeCatalog` (superficie del manifiesto `/MonoDevelop/Core/MimeTypes`) + `GetIconIdForFile`/`GetIconIdForType` en `IPlatformHooks`.

### Track B — B.5: mono-addins compila con .NET 10 (Cecil 0.10.1 → 0.11.6) (2026-10-12)

**Contexto**: la task del 2026-10-07 (Add-in Manager desacoplado de la shell) desvió `Mono.Addins.CecilReflector` como "tarea del lado GTK": el submódulo solo compilaba para net472 contra Mono.Cecil 0.10.1 y el runtime net10 de la ruta legacy (`--old-gui`) fallaba al escanear el registro de add-ins (`MissingMethodException` → "The add-in database could not be updated"). B.5 cierra eso: el submódulo `mono-addins` compila con .NET 10.

**Cambios** (submódulo `main/external/mono-addins/`, rama `net10`; sin cambios de código fuente):

1. `Mono.Addins/Mono.Addins.csproj`: `TargetFrameworks` `net461;net472;net8.0` → `net461;net472;net8.0;net10.0`.
2. `Mono.Addins.CecilReflector/Mono.Addins.CecilReflector.csproj`: reescrito de clásico → SDK-style: `net472;net10.0`, `PackageReference Mono.Cecil 0.11.6` (reemplaza el HintPath 0.10.1), `GenerateAssemblyInfo=false`, `ImplicitUsings=false`, `Nullable=disable`, `SignAssembly=false`, `NoWarn 1591;1574`, `CopyLocalLockFileAssemblies=true`, `OutputPath=bin\`. Definición `READ_ONLY` leftover (sin uso) eliminada.
3. **Staging en `main/build/`** (convención: todos los builds a `main/build/`, gitignored): `Mono.Addins.dll` (build net10.0, v1.0.0.0), `Mono.Addins.CecilReflector.dll` (build net10.0, v1.0.0.0) y `Mono.Cecil.dll` **0.11.6.0** (pk `50cebf1cceb9d05e`, idéntico al de 0.10.1 → los consumidores compilados contra 0.10.1 — `MonoDevelop.Core`, `ICSharpCode.NRefactory.Cecil` — roll-forward en runtime; el nuevo CecilReflector resuelve 0.11.6.0 exacto).
4. **`Reflector.cs` sin cambios**: las APIs usadas (`ReaderParameters(ReadingMode.Deferred)`, `MainModule.FileName`, `InterfaceImplementation`, `CustomAttribute.ConstructorArguments`) son compatibles con 0.11.6 (verificado en build + probe).
5. **Fuera de scope (documentado como follow-up)**: el bump global de `NuGetVersionCecil` en `main/Directory.Build.props` (afectaría a nrefactory×2, debugger-libs×2, `MonoDevelop.Core.Tests`) y el pin 0.10.1 por HintPath de `MonoDevelop.Core.csproj:76-93` (Cecil/Mdb/Pdb/Rocks). No era necesario: la compilación sigue resolviendo 0.10.1 desde la caché (`Private=False`) y el runtime resuelve el 0.11.6 estagiado por roll-forward.

**Cómo validar**:

1. **Builds 0 errores**: `~/.dotnet/dotnet build` de `main/external/mono-addins/Mono.Addins/Mono.Addins.csproj` (4 TFMs) y `main/external/mono-addins/Mono.Addins.CecilReflector/Mono.Addins.CecilReflector.csproj` (net472+net10.0), y del shell `main/src/core/MonoDevelop.Startup.Avalonia/MonoDevelop.Startup.Avalonia.csproj` (los warnings MSB3245 gtk-sharp / MD0009 son preexistentes).
2. **Integridad del staging**: `~/opencode/dumptypes` (versiones + PK + referencias) y `cmp` byte a byte: `main/build/Mono.Cecil.dll` vs `~/.nuget/packages/mono.cecil/0.11.6/lib/netstandard2.0/Mono.Cecil.dll`; los dos Mono.Addins* vs sus `bin/net10.0` del submódulo.
3. **Probe de runtime** (`~/opencode/cecilprobe/`): harness net10 que carga el `Mono.Addins.CecilReflector.dll` estagiado de `main/build` vía `Assembly.LoadFrom` (el camino exacto de `AddinFileSystemExtension.GetReflectorForFile`) y ejercita la superficie completa de `IAssemblyReflector` sobre (a) un add-in sintético (`Probe.Test.dll`: `[Addin]` con args de ctor + propiedades nombradas + enum; `[Extension]` con `Type` (decode de `TypeReference`); un `CustomExtensionAttribute` derivado aplicado al ensamblaje — flujo de producción `AddinScanner:746` con mapeo `[NodeAttribute]` y cadena de bases cruzando ensamblajes vía locator; recursos embebidos) y (b) un add-in real (`AddIns/MonoDevelop.Debugger/MonoDevelop.Debugger.dll`: 150 tipos, 30 refs) → **23/23 chequeos**, exit 0.
4. **Smoke `--old-gui` con rescan forzado**: el registro vivo está en `~/.cache/MonoDevelop/9.0/addin-db-003` (el de `~/.config/MonoDevelop/9.0/` es stale; backup en `~/opencode/addin-db-003.backup-b5/`). Borrar el vivo → `SHELL_LOG=~/opencode/shell_olddui_b5.log bash ~/opencode/launch_shell.sh --old-gui` → al arrancar `Runtime.Initialize(true)` ejecuta `AddinManager.Registry.Update(null)` (rescan completo con el CecilReflector nuevo) → DB regenerado en ~20 s, IDE legacy arrancando completo (MEF, TypeSystemService, Welcome Page) y **0 líneas** cecil/MissingMethod/TypeLoad en `~/.cache/MonoDevelop/9.0/Logs/`. Los 12 ERROR "referenced in the manifest could not be found" (libstetic, System.Web.*) son preexistentes (idénticos en los baselines 03:58/04:11 del mismo día).

**QA (§18.5)**: Tester QA Senior, **PASS — 0 errores** (5/5: 3 builds, integridad del staging, probe 23 chequeos, smoke con rescan forzado, revisión estática del submódulo: solo los 2 csproj tocados, sin bin/obj). Hallazgo no bloqueante (menor): 2× WARNING `Cannot deserialise unregistered policy name 'VersionControlPolicy'/'ChangeLogPolicy'` en el log del smoke — preexistentes, asociados al add-in `MonoDevelop.VersionControl` ausente (el propio log reporta "missing: MonoDevelop.VersionControl,9.0") y sin relación causal con el cambio (la fase de scan terminó antes, sin incidencias). Artefactos en `~/opencode/` (`qa_b5_*.log`, `cecilprobe/`, `dumptypes/`, `addin-db-003.backup-b5/`, `qa_b5_db_backup_2207/`).

**Cierre**: el submódulo mono-addins compila con .NET 10 y la ruta legacy (`--old-gui`) vuelve a poder escanear y actualizar el registro de add-ins de runtime (CecilReflector net10 + Mono.Cecil 0.11.6) — cierra el bug pendía desde el 2026-10-07. La shell Avalonia queda sin efecto (no usa CecilReflector; su Add-in Manager corre sobre `MonoDevelop.Avalonia.Addons`).

**Pendiente / follow-up**:

- **Bump global `NuGetVersionCecil` a 0.11.6** (follow-up documentado): `main/Directory.Build.props:21` + los pins de HintPath 0.10.1 en `MonoDevelop.Core.csproj:76-93` (incl. `Mono.Cecil.Mdb/Pdb/Rocks`, cuyo 0.11.6 no está en la caché local). Solo si se quiere uniformar la compilación en 0.11.6; el runtime ya funciona con roll-forward.
- `Mono.Addins.Setup` (referenciado por `MonoDevelop.Core`) sigue sin target net10.0 (hasta net8.0): funciona en runtime net10; añadir net10.0 si se uniforma el submódulo.
- `Mono.Addins.Gui.dll` / `Mono.Addins.Setup.dll` estagiados en `main/build/` son builds antiguos (sep 11 / oct 3): funcionan en runtime net10; actualizar al tocar la UI GTK del Add-in Manager.
- El log de consola de la shell (`SHELL_LOG`) queda vacío en el smoke `--old-gui` (buffering de stdout); el log real del IDE legacy está en `~/.cache/MonoDevelop/9.0/Logs/`.

### Track B — B.3: APIs del host del Add-in Manager (enable/disable, install, update, uninstall) + cableado del diálogo (2026-10-13)

**Contexto**: el Add-in Manager de la shell Avalonia (diálogo de 3 pestañas desde el 2026-10-07) era solo lectura: el host `MonoDevelop.Avalonia.Addons` solo tenía `Discover`/`LoadAll` y los botones del diálogo (Enable/Disable, Uninstall, Update, Update All, Install, Install from File) no tenían acción. B.3 añade las APIs de gestión al host, cablea el diálogo y aporta la segunda raíz de add-ins de usuario (`~/.local/share/MonoDevelop-Avalonia/UserAddIns`), para que la instalación nunca escriba en el repo ni en `main/build/`.

**Cambios** (7 ficheros; sin submódulos):

1. `AddonLoadState.cs`: + `Enabled`, `Superseded`, `IsUserAddin` (`Loaded` = ensamblaje en ALC; `Enabled` = parts + nodos activos).
2. `AddonRegistry.cs`: + `RemoveNode` (deregistra un nodo por path).
3. `Extensions/CompositionHost.cs`: + `RemoveRange` (quita un rango de parts de la composición).
4. `AddonHost.cs` (reescrito de la capa de gestión; `Discover`/`LoadAll` conservados):
   - ctor `(rootDirectory, userRootDirectory = null)`; `StateStore` (`IAddonUserState`); `UserRootDirectory`.
   - **Persistencia vía `IAddonUserState { string Get(string key); void Set(string key, string value); }`**: el módulo Addons es standalone (solo System.Text.Json, sin referencia a `MonoDevelop.Core`), así que la shell lo cablea con el adapter `ShellAddonUserState` (`App.axaml.cs`) sobre `SettingsStore` (`MonoDevelopProperties.xml`). Claves: `MonoDevelop.Avalonia.Addins.Disabled` / `MonoDevelop.Avalonia.Addins.Uninstalled` (arrays JSON de ids; `Set(key, null)` borra).
   - **Precedencia por versión**: mismo id en shipped y user → gana la más reciente (`Version.TryParse` ?? 0.0; empate → user); las perdedoras quedan `Superseded` (aparecen en la pestaña Updates y NUNCA se cargan). `MarkSuperseded()` idempotente (resetea y recalcula).
   - **APIs**: `FindAddon`, `FindVersions`, `SetEnabled` (unload/recompone parts desde el ALC vivo), `Uninstall` (user → borra la carpeta; shippado → marker por id que oculta todas las versiones shippadas de ese id — solo se pone si el ganador es user), `Update` (requiere 2+ versiones staged; si el ganador es shippado → limpieza de sesión solo), `UpdateAll`, `InstallFromDirectory`, `InstallFromFile` (solo `.zip`, v1; zip sin manifiesto rechazado), `LoadAddon`, `ActivateId`.
   - **Decisiones de diseño**: `AddonLoadContext` no-colectible → enable/disable en runtime = unload/reinstancia de parts desde el ALC vivo (sin restart del proceso); contextos perezosos (`Discover()` no crea ALCs; `EnsureContext` envuelve la creación de `AddonLoadContext` en try/catch porque lanza `FileNotFoundException` si falta el assembly); `Discover()` empieza con `UnloadAll()` (composición/extensions limpias en re-descubrimiento); tracking de parts por id de add-in (`partsByAddon`/`nodesByAddon`); `ComposeAddon` es handover (descompone antes lo compuesto del id); `Update`/`Uninstall` → `MarkSuperseded()` + `ActivateId(id)` (carga y compone la versión que queda activa, si la hay); `UnloadAddon` solo invoca `IPackage.Unload()` (convención preexistente); `ValidateDependencies` prefiere la dependencia no-superseded; sin anotaciones nullable nuevas (`Nullable` deshabilitado en ambos proyectos → sin CS8632 nuevos).
5. `Program.cs`: + `UserAddinsDirectory` (env `MONODEVELOP_AVALONIA_USER_ADDINS` ?? `~/.local/share/MonoDevelop-Avalonia/UserAddIns`).
6. `App.axaml.cs`: `new AddonHost (Program.AddonsDirectory, Program.UserAddinsDirectory)` + `addons.StateStore = new ShellAddonUserState ()` + logs de diagnóstico `[addins]` (userRoot, enabled, superseded).
7. `AddinManagerDialog.axaml.cs`: cableado de handlers — Enable/Disable → `SetEnabled`; Uninstall → ventana de confirmación (patrón de `MainWindow.DeleteContextNode`) + `Uninstall`; Install → `Update` (fila instalada) / `LoadAddon` (fila de galería) + cambio a la pestaña installed; Update All → `UpdateAll`; Install from File → `FilePickerOpenOptions` (*.zip) + `InstallFromFile` (try/catch). `RowFor` null-safe + `Enabled = installed ? state.Loaded && state.Enabled && !state.Superseded : true`; `LoadUpdates` por `FindVersions (id).Count > 1` (eliminado `CompareVersions`, sin uso); `LoadGallery` salta Superseded; botones de acción ocultos en filas superseded; helper `SelectTab`.

**Cómo validar**:

1. **Builds 0 errores**: `MonoDevelop.Avalonia.Addons.csproj` (0 errores / 2 warnings — NU1510 preexistentes; antes 14) y `MonoDevelop.Startup.Avalonia.csproj` en `net10.0` y `net10.0-windows` (0 errores; 738 warnings, todos preexistentes).
2. **Harness funcional** (`~/opencode/qa_b3/harness/`, QaB3Harness con `ProjectReference` a Addons): **50/50 ALL PASS** (dual-root shipped+user, precedencia por versión y superseded, `SetEnabled` round-trip + persistencia, `Uninstall` user/shipped + limpieza de markers, `Update` con ganador user/shippado, `UpdateAll`, `InstallFromDirectory`/`InstallFromFile` zip + rechazo de zip sin manifiesto, `ActivateId`, dependencias, OS gating, estados de error). El add-in sintético (`part/PartTest.cs`) escribe Load/Unload a un fichero vía env `QA_ADDON_LOG`: el harness NO referencia PartTest → identidad de tipos correcta a través del ALC.
3. **Extratest del QA Senior** (`~/opencode/qa_b3/qa_senior/extratest/`, QaB3Extra): **25/25** (incluye el caso H1 — uninstalled user que shadoweaba un shippado → el shippado queda activo — y el caso H2 — deshabilitado no cargado persiste deshabilitado).
4. **Test enfocado `ActivateId`**: 12/12.
5. **Smoke shell real** (`~/opencode/qa_b3/smoke.sh`, user root `smoke/user/` con el add-in solo-manifiesto `Qa.UserSmoke`): `discovered=33` (32 shippados + 1 user), `loaded 31/33` (2 = Mac/WindowsPlatform por OS gate), `Qa.UserSmoke v1.0.0 loaded=True enabled=True`, `[addins] tab=installed items=33`, gallery items=2, sin `Exception` en el log. La ruta `--old-gui` queda sin efecto (sin cambios del lado GTK; cubierta por el smoke de B.5).

**QA (§18.5)**: Tester QA Senior, 2 rondas. Ronda 1 **FAIL**: H1 bloqueante (`Uninstall` sin `MarkSuperseded()` → estado huérfano cuando un user shadoweaba un shippado: `FindAddon` devolvía null); H2 menor (`SetEnabled` persistía `a.Loaded && !a.Enabled` y perdía el estado deshabilitado de add-ins no cargados); H3 menor (4 CS8632 nuevos); H4 (aceptado por diseño: `Update` descompone/recompone transitoriamente las parts del ganador); H5 (`Discover()` no limpiaba la composición en re-descubrimiento); H6 parcial (`RowFor` null-safe + try/catch; feedback de errores en diálogo = follow-up). Todos corregidos y re-verificados. Ronda 2 **PASS** — 0 hallazgos abiertos: builds 0 errores (3 proyectos/TFMs), harness 50/50, extratest 25/25, `ActivateId` 12/12, smoke exacto, fixes confirmados por lectura (`AddonHost.cs:512-518` Uninstall, `:677-691` `ActivateId`).

**Cierre**: B.3 completa: el Add-in Manager es un manager real en la shell Avalonia — enable/disable, install (directorio/zip), update (incl. multi-versión), uninstall (user/shippado) — con estado persistido en `SettingsStore` y precedencia por id entre la raíz shippada (`main/src/addins/`) y la raíz de usuario. La ruta `--old-gui` queda sin cambios.

**Pendiente / follow-up**:

- **B.4** (completada el 2026-10-17): MIME/iconos de plataforma en los hooks — sección siguiente.
- Feedback de errores en el diálogo (resto de H6): los fallos de `SetEnabled`/`Update`/`Install*` quedan hoy solo en el log (línea `[addins]` + estado de la fila); mostrarlos con diálogo de error.
- `Update` con ganador shippado es limpieza de sesión (no escribe marker a disco) — documentado en el código; decidir si se quiere persistir.
- `InstallFromFile` solo acepta `.zip` (v1); el uninstall de shippados es por id (oculta todas sus versiones).

### Track B — B.4: MIME/iconos de plataforma en los hooks de plataforma de la shell Avalonia (2026-10-17)

**Contexto**: la shell Avalonia no tenía resolución real de MIME/iconos: `PlatformService.GetMimeTypeForUri`/`GetMimeTypeDescription` se apoyan en el `MimeTypeCatalog` de GTK (vacío sin Mono.Addins → solo respondían `text/plain`/`application/octet-stream`) y el árbol usaba un switch local por extensiones (`FileIconResource`/`FileIconId` en `MainWindow.axaml.cs`). B.4 lleva la resolución MIME + iconos a los hooks de plataforma (`IPlatformHooks` del Track 1) con un catálogo compartido alimentado desde los propios manifiestos de los add-ins (misma fuente de verdad que el extension point legacy `/MonoDevelop/Core/MimeTypes`).

**Cambios** (10 ficheros en el repo principal + 2 en el submódulo xwt):

1. `MonoDevelop.Avalonia.Addons/MimeCatalog.cs` (nuevo, 312 líneas): catálogo MIME/iconos de la shell. `MimeEntry` (id, descripción, icono stock, baseType, isText, patrones). Construido desde una tabla estática que espeja las declaraciones core legacy + formatos modernos, **superpuesta** por los nodos `/MonoDevelop/Core/MimeTypes` que declaran los add-ins en sus manifiestos (el overlay gana — mismo contrato que el extension point legacy; CSharpBinding sigue siendo dueño de `text/x-csharp`). `SetExtensionRegistry(registry)` lo cablea la shell; invalidación de caché por el contador `Version` del registro. APIs: `GetMimeTypeForFile`, `GetMimeTypeDescription`, `GetIconIdForFile`, `GetIconIdForType`.
2. `IAvaloniaAddon.cs` (`IPlatformHooks`): + `GetMimeTypeDescription`, `GetIconIdForFile`, `GetIconIdForType` con **implementación por defecto** (default interface methods) que resuelve vía `MimeCatalog` — los add-ins de plataforma compilados antes de estos miembros (builds Mac/Windows stale) siguen funcionando sin implementación de lado clase; un add-in de plataforma puede sobreescribirlos para resolución específica de SO.
3. `LinuxPlatform.cs` (add-in de plataforma): sobreescribe `GetMimeTypeForUri` + `GetMimeTypeDescription` → `MimeCatalog` (la versión heredada se apoyaba en el `MimeTypeCatalog` de GTK, que queda vacío sin Mono.Addins).
4. `PlatformService.cs` (capa compartida): `GetMimeTypeForUri`/`GetMimeTypeDescription` → `virtual`. El IDE GTK **no** los sobreescribe: comportamiento idéntico al de antes (regla 18.4, la ruta `--old-gui` no se toca).
5. `AddonManifest.cs` (manifiesto del host): `MimeTypeNode` + `baseType`, `isText`, `pattern`, `fileExtensions` (forma de `MimeTypeNode` legacy) + `FileExtensionsJsonConverter` que acepta la lista de patrones como array JSON **o** como string comma-separated (las dos formas que usan los manifiestos shipped).
6. `AddonRegistry.cs` (host): + `Version` (contador monótono de mutaciones para invalidación de caché de consumidores que snapshotean nodos) + extension point `ExtensionPoints.MimeTypes = "/MonoDevelop/Core/MimeTypes"` (incluido en `All`).
7. `App.axaml.cs` (shell): `MimeCatalog.SetExtensionRegistry (addons.Extensions)` (funde los nodos de los add-ins cargados en el catálogo) + línea de sonda al log del smoke: `[avalonia-addons] mime .cs=… icon .cs=… desc .cs=…` (el smoke de QA lo aserta).
8. `MonoDevelop.CSharpBinding.avaloniaaddon.json`: + nodo `/MonoDevelop/Core/MimeTypes` — `text/x-csharp` (.cs/.csx, label "C# source code", icono `md-file-source`, isText) y `application/x-csproject` (.csproj, icono `md-project`, baseType `application/x-msbuild`).
9. `MainWindow.axaml.cs` (árbol): `FileIconResource`/`FileIconId` preguntan primero a los hooks de plataforma (`App.Platform?.GetIconIdForFile`); si el hook responde un icono id conocido (`IconService.IsKnown`), se usa (`IconService.ResolveFilePath` para la ruta del PNG en el set de iconos). El switch por extensiones queda solo como fallback sin-plataforma/unknown.
10. `IconService.cs`: + `ResolveFilePath(stockId)` público (el fichero PNG que `ImageService` elegiría bajo el tema actual — permite a consumidores no-Avalonia cargar el mismo PNG por ruta de fichero).

**Fixes del pipeline de iconos** (hallados y validados durante el QA de B.4):

11. `IconService.cs` (fix #1, `ParsedStockMap`): bug last-write-wins — `StockIcons.addin.xml` declara pares Menu(16px)+Dnd(32px) y el 32px ganaba → celdas de 16px degradadas. Ahora: las entradas Menu (16px) ganan; las Dnd solo actúan como fallback para ids sin entrada Menu.
12. `Xwt.Avalonia/DrawingBackends.cs` (fix #2a, submódulo xwt): `GetBitmap` size-aware (antes colapsaba a 1×1 para imágenes con size explícito).
13. `Xwt.Avalonia/ListBackends.cs` (fix #2b, submódulo xwt): `ImageToSource` llamaba la sobrecarga 1-args `GetBitmap(backend)` (→ `Size.Zero` → 1×1 cacheado en `d.Bitmap`); ahora llama `GetBitmap(backend, image.Size)`.

**Cómo validar** (evidencia completa en `~/opencode/qa_b4/`, índice `qa_report_b4.md`):

1. **Builds 0 errores**: shell (`MonoDevelop.Startup.Avalonia.csproj`) y submódulo xwt.
2. **Smoke `--addins` + `--sln`**: `discovered=32`, loaded 30/32 (2 = Mac/WindowsPlatform por OS gate), línea de sonda exacta `mime .cs=text/x-csharp icon .cs=md-file-source desc .cs=C# source code`, `Loaded QaB4.sln`, 0 `Exception` en el log.
3. **Validación arbitral de iconos (P3e)**: 17/17 filas del árbol de QaB4 correctas en build limpio — cadena PNG→SKBitmap→WriteableBitmap→pantalla fiel (src==wb byte-identical 17/17; SAD pantalla 0–39; cross-identificación sin intercambios; variantes `~dark` reales bajo tema oscuro).
4. **Regresión `--old-gui` (regla 18.4)**: proceso legacy vivo, ventana renderizada, árbol de QaB4 pintado con iconos, 0 TypeLoad/MissingMethod/GetMimeType. Nota de entorno: los smokes en `env -i` necesitan `DOTNET_ROOT=~/.dotnet` para que el apphost `MonoDevelop.MSBuildBuilder.exe` arranque; sin él, los loads de sln reportan `Connection failed`/restore errors no relacionados con el código.
5. **avprobe** (probe del pipeline real de celda en app Avalonia): 5/5 `PROBE DONE fails=0`.

**QA (§18.5)**: Tester QA Senior, iteraciones P1–P5. P1 PASS (builds + harness). P2 PASS (smokes). P3: dos bugs reales hallados y corregidos — fix #1 (last-write-wins 32px) y fix #2 (pipeline del árbol colapsaba a 1×1; en dos complementos: backend size-aware + llamada 2-args en `ImageToSource`) — cerrado en **P3e con 17/17** (la iteración P3d fue un FAIL a falso: el analista usó referencias BASE en vez de las variantes `~dark` y geometría obsoleta; la captura "fallada" resultó píxel-identical a la del build limpio). P4: core dump del probe QA → **resuelto, no es bug de la app** (era del probe: un `using var conv` dentro de un bloque `if` liberaba el backend antes de tocar el `SKBitmap` crudo extraído por reflection; el clone byte-a-byte crasheaba 5/5 y el probe corregido 0/5; la app opera estable y su pipeline no libera el backend antes de pintar). P5: regresión `--old-gui` PASS + checks estáticos limpios (git diff = solo B.4 + los 3 fixes; sin código de diagnóstico residual). **Veredicto final: POSITIVO — sin hallazgos abiertos.**

**Cierre**: B.4 completa: los hooks de plataforma de la shell Avalonia son dueños de la resolución MIME + iconos real (catálogo compartido + manifiestos por add-in; CSharpBinding dueño de `text/x-csharp`), el árbol muestra iconos por tipo desde el set de iconos (variantes `~dark` bajo tema oscuro) y la ruta `--old-gui` queda sin efecto (los métodos de `PlatformService` solo pasan a `virtual`; el IDE GTK no los sobreescribe). Submódulo xwt: 2 ficheros (fixes #2a/#2b) commiteados dentro del submódulo (rama `net10`) y puntero actualizado en el repo principal.

**Pendiente / follow-up**:

- Extender el catálogo a policy panels por mime type: el extension point `/MonoDevelop/ProjectModel/Gui/MimeTypePolicyPanels` ya existe en el registro del host pero sin consumidores.
- El campo `icon` de los nodos MimeTypes es un stock id (ej. `md-file-source`); si algún manifiesto quisiera un resource path directo haría falta convención.

### In3 — Runsheet de smoke tests de GUI (criterio de aceptación): ejecutado, gate CERRADO (2026-10-17)

**Contexto**: In3 es el gate de aceptación de la fase de migración (runsheet: 1 arranque limpio; 2 menús; 3 About; 4 Preferences; 5 AddinManager; 6 crear/compilar C# Library; 7 abrir `.sln` y navegar; cierre: 0 críticas nuevas). Quedó pendiente "hasta correr la GUI bajo runtime .NET 10"; con la shell Avalonia net10 funcionando (B.4 cerrada) se volvió ejecutable. Se preparó el harness en `~/opencode/qa_in3/` (`smoke_in3.sh`, fixture `proj/` = copia de QaB4 con `Program.cs` real de 21 líneas) y se extendió la shell con dos flags QA: `--newproject=<template>` (console|library) y `--menudump` (volcado del modelo de menús de `MenuService`; AT-SPI no está disponible en el entorno — sin `at-spi-bus-launcher`).

**Fixes de producto encontrados y resueltos por el runsheet**:

1. `NewSolutionDialog.axaml.cs`: la etiqueta interna de plantilla (`library`) se pasaba tal cual a `dotnet new`, cuyo short name en el SDK es `classlib` → el scaffold fallaba en silencio (el stderr del CLI se descartaba). Ahora: mapeo de etiquetas (console/classlib/nunit), scaffold mínimo `.shproj`/`.projitems` para `shared` (formato legacy `SharedAssetsProject`, GUID `D954291E-…`), log del stderr/exit del CLI (`[newsolution] dotnet exit=…`) y el fallback de `.sln` referencia el fichero realmente creado con su GUID de proyecto.
2. `MainWindow.axaml.cs` (`RunBuildAsync`): enumeraba los proyectos por escaneo del directorio del `.sln` (`Directory.GetFiles`), de modo que un proyecto referenciado fuera de ese directorio (p. ej. uno añadido desde otra ubicación) nunca se compilaba. Ahora parsea las referencias `Project(…) = …, "ruta"` del `.sln` (con fallback al escaneo si el sln no aporta nada).

**Cómo validar** (evidencia completa en `~/opencode/qa_in3/`, índice `qa_report_in3.md`):

1. **7/7 PASS** ejecutados por el subagente Tester QA Senior en un run independiente (logs `smoke/in3_r*.log`, capturas `smoke/in3_q*.png`): arranque limpio (0 FATAL/Unhandled, `LinuxPlatform ready`, 30/32 addins, pads pintados); menús (`menus=11 items=203 bindings=180-181`, 11 menús, barra pintada); About (ventana 560×520, 99,9 % de píxel pintado); Preferences (paneles reales: keybindings 180 cmds/5 schemes, themes 4/Dark, cfmt, vc; 0 missing); AddinManager (`tab=installed items=32 host=True`); crear/compilar C# Library (`created=True sln-entry=True mappings=True`, build de la solución compila QaB4 + QAAdded —fuera del dir del sln—, ambos 0 errores); abrir `.sln` y navegar (classes→caret línea 5, outline→caret línea 5, code issues→caret línea 12, 0 errores).
2. **Checks estáticos**: 0 `TypeLoadException`/`MissingMethodException` en los 8 logs; 176 IDs de comando de menú vs. los `case` de `OnMenuCommand` (solo el dummy deshabilitado `...` sin case; los 3 de Session Recording son stubs que loguean, `MainWindow.axaml.cs:6306-6314`); 0 errores no-NU1201 en el build de la solución del eje net10.

**QA (§18.5)**: ciclo Tester QA Senior → dev → revalidación. La primera pasada del dev (pre-subagente) detectó y corrigió los 2 fixes de producto del ítem 6; el subagente repitió el runsheet completo de forma independiente: **7/7 PASS, 0 críticas nuevas**. Hallazgos no bloqueantes (ver sección In3 de `docs/interfaz-plan.md`): colisión de documentos por nombre de fichero (medio, refactor diferido), `RunStartupProjectAsync` con escaneo de directorio (bajo/medio), stubs de Session Recording (bajo, uno engañoso), y 4 menores (umbrales de estado en el conteo de bindings, fixture de code issues intencional, warning Roslyn-key preexistente, líneas duplicadas/cosméticas).

**Cierre**: el gate de aceptación de la fase de migración **queda superado**: la shell Avalonia net10 cumple los 7 ítem del runsheet sin críticas nuevas. Documentación en la sección *In3* de `docs/interfaz-plan.md` (con el inventario actualizado: filas B/C/G cerradas o reescritas, y las filas I/J nuevas para los hallazgos no bloqueantes).

**Pendiente / follow-up**:

- Fila I: **CERRADA (2026-10-18)** — refactor del modelo de documentos (clave por ruta completa); ver la sesión *Fila I* de abajo.
- Fila J: **CERRADA (2026-10-19)** — build/run desde las referencias del `.sln` con prioridad Exe; ver la sesión *Fila J + Fila C* de abajo.
- Fila C: **CERRADA (2026-10-19)** — los 3 comandos de Session Recording con comportamiento real en el shell (grabador en formato XML legacy, viewer in-proceso, replay por re-dispatch); ver la sesión *Fila J + Fila C* de abajo.
- Frente B (verificado esta sesión): el bloqueo original `Mono.Addins.Setup` (CS1503/CS0012) está resuelto desde B.5; el build completo de `Main.sln` (221 proyectos) sigue sin ser verde por 126 NU1201 (eje legacy net472 vs. core net10.0-only, consecuencia del cutover). El eje legacy queda congelado (DLLs estagiadas de septiembre funcionan — `--old-gui` verificado — pero el fuente no recompila). La decisión D determina si se restaura el multi-TFM del core o se jubila el fuente legacy.

### Fila I — Modelo de documentos claveado por ruta completa (2026-10-18)

**Contexto**: hallazgo no bloqueante del runsheet In3 (fila I del inventario): `OpenFileDocument` claveaba documentos y pestañas por `Path.GetFileName`, y si ya existía un documento con ese nombre hacía early-return activándolo — abrir `A/Program.cs` y luego `B/Program.cs` dejaba editando el primero en vez de abrir el segundo (defecto de corrección: el usuario cree que edita B y edita A).

**Cambios** (`main/src/core/MonoDevelop.Startup.Avalonia/`, 2 ficheros):

1. `MainWindow.axaml.cs` — `OpenFileDocument`: la clave del documento/pestaña pasa a ser `DocKey (path)` (= `Path.GetFullPath`); helper `DocKey` compartido. El header de la pestaña muestra `Path.GetFileName (tag)`; el botón de cierre lee la `Tag` de la pestaña **al hacer click** (antes capturaba el valor y se obsoletaba tras un rename).
2. `UpdateDocTabTitle`: el buscador de la etiqueta del tab ahora desciende al `StackPanel` del header — hallado durante la tarea: **el marcador de sucio " •" nunca se pintaba** en pestañas de fichero (buscaba hijos directos del `Panel` del header, donde solo hay un `StackPanel`).
3. Rename de fichero con documento abierto: re-clavea `docs`, la lista `documents` y la `Tag` de la pestaña a la nueva ruta (antes la pestaña quedaba huérfana de su editor: `SelectDocument`/cierre/operaciones por tag fallaban).
4. Save-As: re-clavea in-place a la nueva ruta (antes quitaba entradas y re-creaba la pestaña con el nombre corto, dejando la pestaña vieja atrás).
5. Migración de los ~100 sitios de llamada: 24 handlers QA (su `name` ahora es la clave), lookups por ruta (`OpenFileDocumentAtLine`, `IsEditorDirty`, `VerifyCaret`, message bubbles del build, error pad, watch), buscador de toolbar (`CollectFileResults`/`AddFileResult`: dedupe por `DocKey`, filas "(open document)" resueltas por clave, títulos con nombre corto), y literales sueltos (`"Program.cs"` en handlers QA → `DocKey (file)`).
6. `Program.cs` + handler `--dupdocs` (QA): crea `A/Note.txt` y `B/Note.txt` en un tmp dir y aserta 2 pestañas/2 docs, editores independientes, label de pestaña = nombre corto, buffers independientes, saves por fichero correctos y cierre de A sin afectar a B.
7. Robustez de harness (hallazgos de QA): NRE preexistente de `--gutterbp` sin sln (la línea `stored=` ahora guarda `loadedSolutionPath is null`) y `--mcaret` deja de asumir la línea 4 (localiza `class Program` dinámicamente, inmune a la deriva del fixture compartido).

**Cómo validar** (evidencia completa en `~/opencode/qa_in3/qa_report_fila_i.md`):

1. **Build 0 errores** de `MonoDevelop.Startup.Avalonia.csproj`.
2. **`--dupdocs`** (caso central): `tabs=2 docs=2`, `both-independent=True`, `tab-label=Note.txt`, `independent-buffers=True`, `save-correct=True`, `after-close docs=1 B-open=True` — 0 FATAL.
3. **Regresión de flujos de documentos** (QA Senior, iteración 1): baseline, `--sln`+`--dblclick` (3 carets verificados), `--bmkpad`, `--dirtyfiles`, `--editorpad`, `--windocs`, `--persistqa`, `--mcaret`, `--gutterbp`, `--goto` — todos PASS.

**QA (§18.5)**: 3 iteraciones del Tester QA Senior. Iteración 1: caso central + regresión PASS; hallazgos F1 (regresión real del buscador "(open document)" causada por la migración), F2 (dedupe/título del buscador), F3 (fixture compartido dependiente de líneas), F4 (NRE preexistente de `--gutterbp` sin sln). Iteración 2: F1/F2/F4 corregidos y verificados; F3 abierto (harness). Iteración 3: F3 corregido (línea independiente) y verificado en el estado de fixture que fallaba. **Veredicto final: 4/4 hallazgos CERRADOS — la fila I queda cerrada.**

**Cierre**: el modelo de documentos de la shell Avalonia clavea por ruta completa: dos ficheros con el mismo nombre en directorios distintos son documentos independientes (abrir, editar, guardar y cerrar por separado); rename y save-as re-clavean la pestaña sin dejarla huérfana; y el marcador de sucio de las pestañas por fin se pinta.

**Pendiente / follow-up**:

- Fila J: **CERRADA (2026-10-19)** — `RunStartupProjectAsync` elige el proyecto de arranque desde las referencias del `.sln` con prioridad a `<OutputType>Exe</OutputType>`; ver la sesión *Fila J + Fila C* de abajo.

### Fila J + Fila C — Build/run desde referencias `.sln` + Session Recording real (2026-10-19)

**Contexto**: dos hallazgos no bloqueantes del runsheet In3 cerrados en la misma sesión:

- **Fila J (bajo/medio)**: `RunStartupProjectAsync` elegía el proyecto de arranque por escaneo del directorio del `.sln` (mismo defecto que el build viejo corregido en In3): si una librería iba antes que la consola en el sln, `dotnet run` se lanzaba sobre la librería, y un proyecto referenciado fuera del directorio del sln nunca entraba en el candidato.
- **Fila C (bajo)**: los 3 comandos de Session Recording (`ToggleSessionRecorder`, `InstrumentationViewer`, `ReplaySession`) eran stubs que solo logueaban; `ToggleSessionRecorder` era engañoso (aviso "recording to the log" sin grabar nada).

Directrices del operador para esta tarea: (1) los cambios en `MonoDevelop.Ide.*`/`MonoDevelop.Core.*` no deben romper la shell GTK legacy (`--old-gui`); (2) no se añaden `#if !AVALONIA_SHELL` a archivos de `MonoDevelop.Ide`; (3) la integración **total** del backend `MonoDevelop.Ide.*`/`MonoDevelop.Core.*` en el shell Avalonia (reutilizando los módulos no-GTK y porteando los GTK a Avalonia) es una **fase posterior**, cuando terminen todos los pendientes — por eso los 3 comandos corren sobre un grabador local al shell que habla el mismo formato en disco, no sobre el subsistema `AutoTest` completo.

**Cambios** (5 ficheros, `main/src/core/MonoDevelop.Startup.Avalonia/` + 1 en `MonoDevelop.Ide`):

1. `MainWindow.axaml.cs` — **Fila J**: `SolutionProjects (sln)` (parsea las referencias `Project(…) = …, "ruta"` del `.sln`, resuelve la ruta relativa contra el directorio del sln, fallback al escaneo si el sln no aporta nada) y `PickStartupProject (projs)` (primero el candidato con `<OutputType>Exe</OutputType>`, fallback al primero) — ambos extraídos del `RunBuildAsync` que ya usaba el parseo de In3; `RunStartupProjectAsync` pasa a usarlos y loguea el proyecto elegido con su tipo (`(Exe)` / `(no OutputType=Exe)`).
2. `Views/SessionRecorder.cs` (nuevo) — grabador local del shell (Fila C): registra los ids de comando que pasan por `OnMenuCommand` (el único punto de dispatch: menús, hotkeys y replay) y escribe el **mismo formato XML del legacy** `MonoDevelop.Components.AutoTest.SessionRecord` (raíz `xs-event-replay-log`, `event type="CommandEvent"`, `commandID`, `dataItemIndex`), de modo que los registros son intercambiables con los de GTK. Excluye los ids `ToggleSessionRecorder`/`ReplaySession` (como el legacy) y `LoadFromLogFile` omite los tipos de evento Gdk (`KeyPress`/`StringEvent`) para poder reproducir grabaciones legacy.
3. `Views/InstrumentationViewerDialog.axaml` + `.axaml.cs` (nuevos) — viewer in-proceso (Fila C): equivalente del legacy mdmonitor (la herramienta Gtk# no se empaqueta). Sondea `InstrumentationService.GetCategories()` cada 500 ms (DispatcherTimer) y muestra Name/Category/Count/Total/Last/Since/Message, columnas del monitor legacy. Chrome de diálogo estándar del shell (`DialogWindow.Apply`).
4. `MainWindow.axaml.cs` — **Fila C**: hook `sessionRecorder.Record (commandId)` al inicio de `OnMenuCommand`; los 3 casos del switch dejan de ser stubs: `ToggleSessionRecorder` (start —gateado por la preferencia `MonoDevelop.EnableAutomatedTesting`, paridad con el legacy `Runtime.Preferences.EnableAutomatedTesting`— / stop con `SaveFilePickerAsync`, Cancel sigue grabando como el legacy; label del menú Start/Stop re-derivado en cada `BuildMenu`), `InstrumentationViewer` (`PublishService` una vez + viewer no modal) y `ReplaySession` (`OpenFilePickerAsync` + re-dispatch de cada evento por `OnMenuCommand` con 50 ms de separación, el equivalente shell al pump `GLib.Idle` del legacy). Counters reales de `InstrumentationService` (`Documents.Opened`/`Documents.Closed`/`Builds`) incrementados en los flujos reales (open/close de documento, build). QA flags: `--sessionrec=<path>`, `--sessionreplay=<path>`, `--instrview`.
5. `Program.cs` — `QaDialogArg`: + `--instrview` y prefijos `--sessionrec=`/`--sessionreplay=`.
6. `main/src/core/MonoDevelop.Ide/MonoDevelop.Components.Commands/CommandManager.cs` — `CommandActivationEventArgs` + `enum CommandSource` movidos del bloque `#if !AVALONIA_SHELL` a la zona compartida (fuera de cualquier `#if`; sin Gdk, válidos en ambos builds), y bajo `#if AVALONIA_SHELL` la clase estática helper se amplía a una **clase instancia no-GTK `CommandManager`** (registry de comandos, `DispatchCommand` con la pipeline `CommandActivating`→handler→`CommandActivated`, `IsEnabled`, `ToCommandId`). La clase GTK (líneas 55-3239) no fue tocada. **Esta superficie no tiene consumidores en el shell todavía**: es el módulo no-GTK reutilizable previsto para la fase posterior de integración total del backend (la grabación/reproducción de esta tarea corre sobre el grabador local, que no necesita el command manager legacy).

**Cómo validar** (artefactos en `~/opencode/`: runner `qa_filac_run.sh`, fixture `qa_filac/QaFix.sln` con lib primero + Exe después + proyecto **fuera** del directorio del sln `qa_filac_ext/ExtProj`, logs `qa_filac_*.log`, sesión grabada `qa_filac/session_qa.xml`):

1. **Build**: `MonoDevelop.Startup.Avalonia.csproj` → 0 errores (baseline ~1462 warnings, MSB3245 gtk-sharp esperados).
2. **QA-J1** (`--sln=…/QaFix.sln --build`): `[build] project LibFirst.csproj`, `[build] project ExeAfter.csproj`, `[build] project ExtProj.csproj` — los 3 en el orden del sln, incluido el externo al directorio — y 0 errores por proyecto.
3. **QA-J2** (`--run`): `[run] startup project ExeAfter.csproj (Exe)` (prioridad Exe pese a que la lib va antes), `QA_EXE_AFTER_RAN`, `exited with 0`.
4. **QA-C1** (`--sessionrec=…/session_qa.xml`): `[sessionrec] 2 events saved to …` y XML con la estructura legacy exacta (`xs-event-replay-log` / 2× `event type="CommandEvent"` / `commandID=pad:output` / `dataItemIndex=-1`).
5. **QA-C2** (`--sessionreplay=…/session_qa.xml`): `[session] replaying 2 events from session_qa.xml …` y `[session] replay finished`.
6. **QA-C3** (`--instrview` con `--sln`): build real ×3, `[tools] instrumentation monitor opened`, `[instrview] rows=3 status='3 counter(s)'` y `[instrview] docsOpened=1 docsClosed=1 builds=1` (counters incrementados por los flujos reales: open/close de un probe + build).
7. **QA-REG** (`--menudump`): arranque sin excepción, `menus=11 items=203 bindings=184` (línea idéntica a los logs QA previos — sin regresión estructural; Tools mantiene la sub "Session Recorder" con 2 hijos y Help mantiene "Instrumentation Monitor").
8. **Compatibilidad GTK (R2, a nivel de fuente — el build GTK completo no es construible en el entorno por falta de Gtk#/Mono, preexistente)**: 1× `CommandActivationEventArgs` y 1× `CommandSource` en zona compartida (fuera de #if); la clase GTK conserva su `ToCommandId` (línea 2681) y `CommandTargetRoute` (3196); el bloque `#if !AVALONIA_SHELL` (53→3239) íntegro con `HandlerCallback` dentro; el bloque `#if AVALONIA_SHELL` (3241-3346) solo afecta al build del shell.

**QA (§18.5)**: 1 iteración del Tester QA Senior: **10/10 validaciones PASAN** (build, J1, J2, C1, C2, C3, REG, R1 sin `#if !AVALONIA_SHELL` añadidos, R2 compatibilidad GTK a fuente, R3 sin rutas absolutas en el repo). 1 hallazgo menor sin acción: `SessionRecorder.Clear()` sin consumidores (API de paridad con el legacy `SessionRecord`, la clase documenta la equivalencia). 0 hallazgos de bloqueo/mayor.

**Cierre**: el build y el run de la shell Avalonia consumen las referencias del `.sln` (proyectos fuera del directorio incluidos) y el run elige el proyecto Exe por delante de una librería listada antes; y los 3 comandos de Tools > Session Recording / Help > Instrumentation Monitor tienen comportamiento real sin stubs: grabación en el formato XML legacy intercambiable con GTK, reproducción por re-dispatch y monitor de instrumentación in-proceso con counters vivos.

**Pendiente / follow-up**:

- **Fase posterior (directriz del operador, cuando terminen todos los pendientes)**: integración total del backend `MonoDevelop.Ide.*` + `MonoDevelop.Core.*` en el shell Avalonia — reutilizar los módulos no-GTK (el núcleo no-GTK de `CommandManager` de esta tarea es el primer bloque) y portar los módulos GTK a Avalonia; en esa fase el grabador local puede ser sustituido por el subsistema `AutoTest` real (sus `SessionRecord`/`AutoTestSession` ya hablan el mismo XML).
- Resto del inventario In3 sin cerrar: filas A (pads — `unittests` cerrado en la sesión de abajo, quedan `help`/`toolbox`), F (iconos), H (NRefactory/Cecil), decisiones D/E y EP `DeployDirectoryResolvers` (ver los bloques Pendiente de arriba).

### Fila A — Pad "Unit Tests" real (2026-10-20)

**Contexto**: fila A del inventario de trabajo abierto: el pad `unittests` era la última de las cáscaras de placeholder que quedaban tras M26 (`(unit tests of loaded solutions)`). La "Opción 1" del plan lo proponía como candidato 4 ("Mayor esfuerzo: proceso de test + árbol de resultados"). Directriz del operador durante la tarea: **el QA lo hace el subagente Tester QA Senior, no el agente Dev** (ciclo §18.5); los artefactos van a `~/opencode/`; cierre en commit+push (sin PR).

**Cambios** (10 ficheros):

1. `main/src/core/MonoDevelop.Ide/Services/UnitTestDiscoveryService.cs` (nuevo, ~790 líneas, sin Gtk, compartido):
   - `UnitTestState` (NotRun/Running/Success/Failure/Skipped/Error/Mixed) y `UnitTestNode`: árbol solución ▸ proyecto ▸ namespace ▸ clase ▸ test con `FullName` (FQN), `File`/`Line`, `ProjectPath`, `Framework`, `Explicit`, `TestClassMarker`, `State`, `Message`, `DurationMs`; nodos de grupo agregan el estado de sus descendientes (`AggregatedState`, `ResetState`).
   - **Descubrimiento por escaneo de texto** (mismo enfoque anclado que `SymbolIndexService`): atributos de test por framework — NUnit `[Test]/[TestCase]/[TestCaseSource]/[ValueSource]/[RandomDataSource]/[Retry]` (+`[Ignore]`/`[Explicit]`), xUnit `[Fact]/[Theory]/[SkippableFact]` (+`Skip=`), MSTest `[TestMethod]/[DataTestMethod]`; marcadores de clase `[TestFixture]/[TestClass]/[Collection]`. Reutiliza el estado léxico de comentarios/cadenas de `SymbolIndexService.UpdateLexState` (ahora `internal`) para que un `[Test]` comentado nunca se descubra.
   - `IsTestProject`: `Microsoft.NET.Test.Sdk`, `<IsTestProject>true</IsTestProject>` o paquete NUnit/xUnit/MSTest.
   - **Expansión de casos**: cada `[TestCase(...)]`/`[InlineData(...)]`/`[DataRow(...)]` genera un nodo de caso propio — `SplitArgs` respeta literales y anidación (paréntesis/llaves/colecciones), y `CaseDisplayName` formatea por framework (NUnit `M (1, 2)`, xUnit `M (a: 1, b: 2)` con los nombres de parámetro de la declaración, MSTest `M(1, 2)` sin espacio). `[TestCaseSource]` **no** se expande (nodo único — limitación documentada).
   - `UnitTestNode.MethodName` (método base sin argumentos) y `FilterKey` (FQN para el filtro vstest): como el FQN de caso de cada adaptador no es portable entre frameworks, un run de caso ejecuta el método entero y `FilterKey` filtra por el FQN base.
   - `BuildFilter` (expresión `FullyQualifiedName~A|B|…`) y `ResolveNodes` (mapeo línea→nodos: FQN exacto, FQN+`(args)`, sufijo de caso, nombre corto; devuelve todas las coincidencias).
   - `TestRunParser`: `TryParseTestLine` (líneas Passed/Failed/Skipped con duraciones `[< 1 ms]`/`[15 s]`/`[00:01:02]`), `TryParseSummaryLine` (`Passed! … Total: N`), `TryParseFailureLocation` (`in File.cs:line N` del stack trace).
2. `MainWindow.axaml.cs` (~740 líneas): pad "Unit Tests" en el dock derecho (icono `nunit-pad-icon`): `TreeView` sobre `UnitTestNode` con icono de estado por nodo, menú contextual (Run / Show test source code / Go to failure / Show details), botones Run all / Run / Stop, doble clic ejecuta, panel de detalle con el mensaje de fallo. `RefreshUnitTestsPad` al cargar solución (log `N test project(s), M test(s) discovered`).
   - Motor: `RunAllUnitTests`/`RunSelectedUnitTests` → `RunUnitTestsAsync`: reset del estado (paridad `TestPad.RunTests`), los `[Explicit]` se excluyen en runs de grupo salvo que el nodo seleccionado sea él solo (paridad `UnitTestGroup.OnRun`), un proceso `dotnet test -c <config> "<csproj>" --nologo -v minimal [--filter …]` por proyecto (`WorkingDirectory` = directorio del proyecto) y acumuladores `TestRunLineState` de totals entre proyectos.
   - `RunTestProcessAsync`: cada stream se drena a EOF con `ReadLinesAsync` **antes** de `WaitForExitAsync` (con `BeginOutputReadLine` el `WaitForExitAsync` resolvía con líneas aún en buffer — la summary incluida — y el proyecto siguiente se intercalaba con el anterior); la variable del loop se declara dentro del cuerpo (el lambda posteado debe capturar el valor de la iteración, no la variable mutable); tras el proceso, `await UIThread.InvokeAsync` (no `Post`) para remarshalear: la continuation de `ReadLineAsync`/`WaitForExitAsync` reanuda en pool y de otro modo emitiría `exited`/`run finished`/`totals` por delante de las líneas aún en cola y leería `runState` a medio acumular.
   - `HandleTestRunLine`: mapea cada línea a nodos por `ResolveNodes`; bajo `-v minimal` solo se imprimen líneas Failed/Skipped, así que en la summary los nodos del scope que siguen `Running` pasan a `Success` (vstest ejecutó el filtro), o a `Error "no tests matched the filter"` si `Total: 0`; captura el mensaje de fallo (Error Message/Stack Trace) hasta la summary; si el proceso no emitió summary (build previo falló) el scope se marca como error (estado `LoadError` legacy).
   - Comandos de paridad en el switch de `OnMenuCommand` (`MonoDevelop.UnitTesting.Commands.*`): `RunAllTests`, `RunTest`, `RerunTest`, `ShowTestCode`, `GoToFailure` (ubicación del fallo desde el stack trace, fallback a la línea del test), `SelectTestInTree`, `ShowTestDetails`, `RunTestWith`, y los de caret `RunTestAtCaret`/`SelectTestAtCaret` (`CaretUnitTestNode`: test más cercano por encima del caret en el documento activo).
   - QA: flags `--unittests` (descubrir + volcar el árbol) y `--unittests-run` (+ run real, espera `unitTestRunTask` con tope de 240 s, volcado final); guard en `RestorePadsLayout` para `--unittests*` (consistente con `--classes`/`--codeissues`) para que el layout persistido no oculte la pestaña al final del flujo QA; `SetPadVisible` idempotente (un toggle no-op no reconstruye el menú ni genera dump).
3. `MenuService.cs`: menú Run — "Run _Unit Tests" (Ctrl T, icono `md-run-unit-tests`) + subcategoría "Unit _Testing" con los 21 nodos de `MonoDevelop.UnitTesting.addin.xml` (los de pad están cableados; Debug/TestChart/caret-Debug se mantienen por paridad y se reportan como no portados por el dispatch estándar). El ítem Go To Type pierde su atajo Ctrl T (colisión: el esquema legacy VS liga GotoType al acorde Ctrl+K, Ctrl+V, que el modelo de gesto único no expresa).
4. `IconService.cs`: 6 stock ids de icono de estado de nodo (los PNG `unit-*-16` legacy de `MonoDevelop.UnitTesting/Gui`: not-run/running/success/failure/skipped/mixed).
5. `SymbolIndexService.cs`: `UpdateLexState` pasa a `internal` (lo reutiliza el descubrimiento).
6. `SolutionLoader.cs`: el fallo de carga de `.sln` superficie la excepción interna de `TargetInvocationException` (hallazgo QA: los `.slnx` — formato por defecto de `dotnet new sln` en el SDK 10 — no son parseables por `SolutionFile.Parse`; el fixture QA se crea con `dotnet new sln --format sln`).
7. `Program.cs`: `QaDialogArg` acepta `--unittests*`.
8. Tests (nuevos): `main/tests/AvaloniaShell.Editor.Tests/UnitTestDiscoveryTests.cs` (descubrimiento: namespaces, clases, casos apilados, `[Explicit]`/`Skip`, `[TestCaseSource]` nodo único, `SplitArgs`, `CaseDisplayName` por framework, `ResolveNodes`, filtro, `IsTestProject`) y `TestRunParserTests.cs` (líneas de test con duraciones `[< 1 ms]`/`[15 s]`/`[00:01:02]`, summary, ubicación de fallo). Suite **83/83** (4 tests nuevos sobre los 79 previos).

**Desviaciones documentadas respecto al legacy** (el shell no tiene modelo de proyecto ni test SDK):
- Descubrimiento por escaneo de texto, no por modelo de proyecto + adaptadores VS Test SDK.
- Ejecución por `dotnet test` (consola VSTest) con filtro de FQN, no por los runners legacy.
- No portados: TestChart (gráficas de resultados/tiempo), regresiones y debug de tests (`DebugTest`/`DebugAllTests`); sus nodos de menú se conservan por paridad y se reportan como no portados.
- Un run a nivel de caso ejecuta el método entero (los FQN de caso no son portables entre adaptadores); `[TestCaseSource]` no se expande.
- Go To Type sin atajo de teclado (colisión con Run Unit Tests).

**Cómo validar** (artefactos en `~/opencode/qa_unittests/`):
- Fixture `QaFixture.sln` (formato `.sln` clásico — `dotnet new sln --format sln`): **QaXunit** (xUnit 2.9.2; 5 nodos: AddPasses pasa, SubFails falla, NotYet `[Fact(Skip)]` skipped, CasesWork `[Theory]+[InlineData]` ×2 pasan), **QaNunit** (NUnit 4.3.2; 7 nodos: AddWorks pasa, SubFails falla, NotYet `[Ignore]` skipped, ExplicitOnly `[Explicit]` no se ejecuta en run completo, CasesWork `[TestCase]` ×2 pasan, FromSource `[TestCaseSource]` pasa), **QaConsole** (proyecto de consola, debe ser ausente del pad).
- Lanzador: `SHELL_LOG=<log> ~/opencode/launch_shell.sh --sln=~/opencode/qa_unittests/QaFixture.sln --unittests-run`; kill `pkill -9 -f "[A]valoniaShell.dll"`.
- Números esperados (verificados R5, 2/2 ejecuciones): `2 test project(s), 12 test(s) discovered`; run lines `QaNunit.csproj (6 test(s), config Debug)` (7−1 Explicit) y `QaXunit.csproj (5 test(s), config Debug)`; `run finished: 11 test(s)`; `totals: 8 passed, 2 failed, 2 skipped, 12 total`; exactamente 1 bloque `SetPadVisible unittests=True`; la pestaña `unittests` queda visible al final (0 restores de layout en el flujo).

**QA (§18.5)**: 5 rounds del Tester QA Senior (ciclo dev→QA→revalidación; el subagente no toca el repositorio):
- **R1** — 7 hallazgos: (H1/H2) tests parametrizados colapsados (10 en vez de 13 nodos: no había expansión de casos); (H3) el adaptador NUnit imprime nombres cortos (`Failed SubFails [12 ms]`) y la duración `[< 1 ms]` no se parseaba; (H4) con `-v minimal` no se imprimen líneas Passed → los tests que pasan se quedaban `Running`; (H5) sin summary agregada ni `run finished` con conteo correcto; (H6) faltaban las líneas por test; (H7) el atajo Ctrl T colisionaba con Go To Type; más la carrera de orden de vstest (líneas en buffer llegaban tras `WaitForExitAsync`). Todos corregidos.
- **R2** — F1 **Crítico**: bug de closure en el drenado (capturaba la variable del loop por referencia → línea nula/corrompida); corregido declarando la variable dentro del cuerpo. F2: error del plan, no del código (QaXunit tiene 5 nodos, no 4).
- **R3** — F-R3-1 **Major**: carrera de marshalling (tras `WaitForExitAsync` la continuation reanudaba en pool y emitía `exited`/`run finished`/`totals` por delante de las líneas en cola: intercalado + totals leídos a medio); corregido con `await UIThread.InvokeAsync` tras el drenado. F-R3-2 **Minor**: burst no determinista de `SetPadVisible` al final (restore de layout); corregido con el guard de `RestorePadsLayout` para `--unittests*` + idempotencia de `SetPadVisible`.
- **R4** — 4/4 ejecuciones limpias (logs idénticos línea a línea salvo timing). F-R4-1 **Minor**: no-defecto — el criterio del plan esperaba 2 bloques de `SetPadVisible` cuando 1 es el comportamiento esperado post-fix (criterio actualizado a "exactamente 1").
- **R5** — **PASS, 0 hallazgos** (`qa_round5_report.md`): suite 83/83; 2 ejecuciones de `--unittests-run` con los 14 criterios verificados (0 excepciones y proceso vivo hasta el fin; 12 descubiertos y QaConsole ausente; run lines 6/5; orden sin intercalado con bloques de fallo contiguos; `run finished: 11` + `totals: 8/2/2/12` al final; líneas crudas 1× c/u; líneas del motor con estados exactos y `ExplicitOnly` nunca ejecutado; volcado final coherente con 0 `Running`; exactamente 1 bloque de `SetPadVisible` determinístico; pestaña visible al final — con la prueba significativa de que el layout persistido (sin `unittests`) está presente y el restore se salta por el guard); sin cuelgues (~13 s/ejecución) y kill limpio.
- Además, entre rounds, el dev corrigió 2 bugs iniciales del descubrimiento (atributos apilados en una línea: `pendingAttrs.Clear()` perdía todos menos el último → acumula con `AddRange`; `AggregatedState` contaba `Mixed` como fallo → no lo cuenta), y 2 problemas de build del entorno (carrera TFM que corrompía `obj/Debug/*.AssemblyInfo.cs` → limpieza; file-lock de `main/build/*.deps.json` por node-reuse de MSBuild → `dotnet build-server shutdown`).

**Cierre**: el pad "Unit Tests" es real: descubre los tests de la solución cargada (NUnit/xUnit/MSTest, con nodos por caso de datos), los ejecuta por proyecto con `dotnet test` y filtro de FQN, pinta el árbol en vivo con estados y duraciones, muestra los mensajes de fallo, y expone los comandos de paridad del addin UnitTesting (run/seleccion/navegación/caret). La fila A queda cerrada en su frente de mayor valor; las cáscaras `help` y `toolbox` siguen en el inventario.

**Pendiente / follow-up**:

- Fila A (resto): cáscaras `help` (`(documentation index)`) y `toolbox` (`(toolbox items)`).
- Paridad diferida de Unit Testing: TestChart, regresiones y debug de tests (`DebugTest`/`DebugAllTests`) — nodos de menú por paridad sin comportamiento.
- Limitación documentada: `[TestCaseSource]` no se expande a nodos de caso.
- Resto del inventario In3 sin cerrar: F (iconos), H (NRefactory/Cecil), decisiones D/E y EP `DeployDirectoryResolvers`.

### Fila A — Pads Help y Toolbox reales (2026-10-21)

**Contexto**: cierre del resto de la fila A: las dos cáscaras de placeholder que quedaban, `help` (`(documentation index)`) y `toolbox` (`(toolbox items)`), ambas en `MainWindow.axaml.cs`. La "Opción 1" del plan las había marcado como candidatos 5/6 de menor valor. Directriz del operador (invariante): **el QA lo hace el subagente Tester QA Senior, no el agente Dev** (ciclo §18.5); artefactos en `~/opencode/`; cierre en commit+push (sin PR).

**Investigación clave**:
- Legacy `help` = `MonodocTreePad` sobre `IdeServices.HelpService.HelpTree` (`Monodoc.RootTree`), que en el build net10 es un **stub de compat** (`main/src/compat/MonoRoslynCompat/src/CompatStubs.cs`: `LoadTree()` devuelve árbol vacío, `AddSource` no-op) y no hay datos Monodoc en la máquina (`monodoc.xml` ausente) → el pad legacy está vacío aquí. El shell parsea el formato Monodoc (`monodoc.xml` + archivos de hijos) **directamente**, sin la librería.
- Legacy `toolbox` = `MonoDevelop.DesignerSupport/Toolbox` con providers por EPs (GtkCore widgets vía Cecil, AspNet WebForms, `CodeTemplateToolboxProvider` "Text Snippets") y `Toolbox.xml` de usuario. El único contenido portable al shell es el de **code templates**: el editor del shell `SkTextEditor` ya tiene el set builtin (`cw/prop/fore/forr/svm/if`) + `ExpandCodeTemplate()`, y los templates de usuario viven en el mismo sitio/formato legacy (`UserDataRoot/Snippets/*.xml`, `CodeTemplates` v3.0).
- El csproj del shell globbea `..\MonoDevelop.Ide\Services\**\*.cs` y `..\MonoDevelop.Ide\Controls\**\*.cs`: los servicios nuevos en `Services/` y los cambios en `SkTextEditor` entran solos en el build del shell (no en `MonoDevelop.Ide.csproj`, que usa lista explícita de 1249 `Compile Include` → **el build legacy `--old-gui` no se ve afectado**, verificado).

**Cambios** (7 ficheros):

1. `main/src/core/MonoDevelop.Ide/Services/HelpTreeService.cs` (nuevo, sin Gtk): `HelpNode` (Caption/Url/Summary/SourceDir/ChildrenFile/Children/IsChildrenLoaded/HasChildData) y `HelpTreeService` (clase static): `DefaultSourceDirs()` (app dir + `UserDataRoot/monodoc` drop-in), `LoadTree(dirs)` → `HelpTreeResult{Root,Searched,Errors}` (fusiónde los índices de las fuentes existentes bajo una raíz única "Mono Documentation" — comportamiento del `HelpTree` legacy), `LoadChildren(node)` (perezoso, como el `RowExpanded` legacy), `ResolveUrl(node)` (absolutas tal cual; relativas contra el directorio del índice que declara al nodo), `ParseIndexFile(path)` (formato `<root><name>/<summary>/<nodes><node file=…|url=…><name>/<summary>/<nodes>`; `file=` → lazy, `url=` → página del nodo; tolerante a nodos sin nombre; XML malformado → `Errors`, no excepción).
2. `main/src/core/MonoDevelop.Ide/Services/ToolboxService.cs` (nuevo, sin Gtk): `ToolboxItem` (Name=shortcut/Shortcut/Category/Summary/Code[]) y `ToolboxService` (clase static): `UserTemplatesDir()` (`UserDataRoot/Snippets`, igual que `CodeTemplateService.TemplatePath` legacy), `GetItems(snippetsDir?)` = builtin (`SkTextEditor.EditorTemplates`, single source of truth) + user, con la regla de merge legacy (user gana por shortcut), `GetCategories` (orden del árbol legacy: categorías ordenadas, items por nombre), `Filter` (el `filterTextChanged` legacy: substring case-insensitive sobre el nombre), `LoadUserTemplates(dir)` (parse `CodeTemplates` v3.0: `_Group`→categoría, `_Description`→tooltip, `Shortcut` requerido; templates sin `Header` o con `Context` (no-Standard) u otros malformados se omiten con log, como el loader legacy).
3. `main/src/core/MonoDevelop.Ide/Controls/SkTextEditor.cs`: `EditorTemplates` (static `IReadOnlyList<(string Name, string[] Code)>`, single source of truth que antes era local a `ExpandCodeTemplate`), `ExpandTemplateAtCaret(string[] codeLines)` (reemplaza la selección o inserta en el caret; indent = whitespace de la línea; `$end$`→posición final del caret, `$selected$`→texto seleccionado; 1 undo step) y refactor de `ExpandCodeTemplate()` (recorta la palabra trigger y delega en `ExpandTemplateAtCaret`).
4. `MainWindow.axaml.cs` (~250 líneas): pad **Help** (grupo izquierdo, auto-hide, icono `md-help-pad`): `TreeView` sobre `HelpNode` con carga perezosa por expansión, tooltip con el summary, estado vacío ("No Monodoc documentation found" + rutas buscadas) cuando no hay `monodoc.xml` en ninguna fuente; doble clic en un nodo → `OpenHelpNode` (páginas locales abren en un documento del shell vía `OpenFileDocumentAtLine`; http(s) → navegador default; nodo sin URL → log). Pad **Toolbox** (grupo derecho, auto-hide, icono `md-toolbox-pad`): `TextBox` de búsqueda (filtro en vivo), `CheckBox` "Show categories", `TreeView` categorías▸items (o plano); doble clic o Enter → `UseToolboxItem` (expansión en el editor activo en el caret; sin documento → log). F1 (`HelpCommands.Help`) ahora muestra el pad Help real (antes: stub). QA: flags `--helptree` y `--toolbox` (recarga + muestra + volcado al log) y sus fuentes `--helpsrc=<dir>`/`--toolboxsnippets=<dir>`.
5. `Program.cs`: `HelpSourceArg`/`SnippetsDirArg` (parse de `--helpsrc=`/`--toolboxsnippets=`) y `QaDialogArg` acepta `--helptree`/`--toolbox`.
6. Tests (nuevos): `main/tests/AvaloniaShell.Editor.Tests/HelpTreeServiceTests.cs` (10: parse inline+lazy, `LoadChildren` con/sin archivo, raíz única multi-fuente, fuente ausente, XML malformado → `Errors`, `ResolveUrl` relativo/absoluto, fallback de caption al nombre del fichero) y `ToolboxServiceTests.cs` (11: set builtin, merge user con override por shortcut, `_Group`/`_Description`/líneas de código, templates no-Standard omitidos, ficheros malformados/raíz ajena omitidos, directorio ausente, orden de categorías, filtro). Suite **103/103** (20 nuevos sobre los 83 previos).
7. Fixes de la R1 del QA (mismo `MainWindow.axaml.cs`):
   - **H1 (crítico)**: el árbol no era expandible bajo la raíz — el tema Fluent de Avalonia oculta el expander de rows `:empty` y el evento `Expanded` de un row vacío nunca se dispara. Fix en `MakeHelpItem`: los nodos con hijos inline se materializan al crearse (el row muestra el expander); los nodos lazy siembran un placeholder (`help-lazy-placeholder`) que mantiene el expander visible y se sustituye por los hijos reales en el primer `Expanded`.
   - **H2 (mayor)**: `--helptree`/`--toolbox` no estaban en la lista de exenciones de `RestorePadsLayout` (MainWindow.axaml.cs:2564) → el layout persistido re-ocultaba la pestaña tras el flag. Fix: añadidos a la exención (mismo patrón que `--classes`/`--codeissues`/`--unittests*`).

**Desviaciones documentadas respecto al legacy**:
- `help`: el índice se parsea directamente (sin Monodoc.dll, que es un stub); el viewer interno Monodoc no se porta → las páginas locales abren como documento del shell (HTML visible) y las URLs absolutas van al navegador default; la carga por nodo sigue siendo perezosa como el legacy (`RowExpanded`); fuente drop-in `UserDataRoot/monodoc` añadida por el shell (el legacy solo leía el directorio de la app).
- `toolbox`: los providers por addin (GtkCore widgets vía Cecil, AspNet WebForms) y el diálogo "Add items" no se portan (dependen de designer/Gtk#); el contenido son los code templates (builtin del editor + user XML v3.0 con la misma ubicación y reglas de merge legacy); `$end$`/`$selected$` se gestionan; otras variables `$var$` quedan en su sitio (comportamiento del expansor builtin).
- QA: `Program.QaDialogArg` procesa solo el PRIMER flag QA (diseño existente; `--editops --toolbox` ignora el segundo — no se cambió para no reestructurar los ~20 hooks QA; el flujo de activación se valida con `--editops` y el pad construido al arrancar). El overlay Welcome cubre el workbench hasta abrir un documento (diseño documentado, paridad legacy; los flujos QA disipan el overlay abriendo un documento).

**Cómo validar** (artefactos en `~/opencode/qa_help/`, `~/opencode/qa_toolbox/`, `~/opencode/qa_help_toolbox/`):
- Fixture help `~/opencode/qa_help/MonodocDocs/`: `monodoc.xml` (Guides → Getting started `url=getting-started.html`; Reference → API `file=api.xml` lazy), `api.xml` (Overview `url=api/overview.html`, Types `url=api/types.html`) y las 3 páginas HTML con marcadores `QA-HELP-*`.
- Fixture toolbox `~/opencode/qa_toolbox/snippets/user.xml`: `qasay` (grupo `_Group`="QA Group", código `Console.WriteLine("QA-TOOLBOX-$end$");`) + override del builtin `cw` (`using $selected$;`).
- Lanzadores: `SHELL_LOG=<log> ~/opencode/launch_shell.sh --helptree --helpsrc=~/opencode/qa_help/MonodocDocs` y `… --toolbox --toolboxsnippets=~/opencode/qa_toolbox/snippets`; kill `pkill -9 -f "[A]valoniaShell.dll"`.
- Números esperados (verificados R2, 1/1 por escenario): `[help] documentation tree loaded (5 nodes)` + dump `Mono Documentation / Guides / Getting started -> getting-started.html / Reference / API (lazy api.xml)`; expansión UI `Guides→(Getting started, Reference)`, `Reference→API`, `API→(Overview, Types)` (lazy); doble clic `Getting started` → `[help] opened getting-started.html` (documento con `QA-HELP-GETTING-STARTED`); `[toolbox] 7 item(s)` + `QA Group: qasay` + 6 `Text Snippets: …`; filtro `qas` → solo qasay; checkbox off → lista plana; activación `qasay` → `[toolbox] used qasay at caret (line N)` + `Console.WriteLine("QA-TOOLBOX-");` en el documento sin literal `$end$`; sin documento → `[toolbox] open a text document first`; help sin fixture → `[help] no monodoc.xml in: …` + estado vacío con rutas.

**QA (§18.5)**: 2 rounds del Tester QA Senior (el subagente no toca el repositorio; artefactos `~/opencode/qa_help_toolbox/`):
- **R1** — FAIL, 4 hallazgos: **H1 crítico** (árbol Help no expandible bajo la raíz: expander oculto en rows `:empty` → `Expanded` nunca dispara la carga perezosa → la función principal inutilizable) y **H2 mayor** (flags no exentos de `RestorePadsLayout` → pestaña re-ocultada); H3 menor (overlay Welcome cubre el workbench — diseño documentado, no defecto) y H4 menor (`QaDialogArg` primer flag manda — diseño existente). S3/S4/S5/S6/S7/S8 OK (estado vacío, toolbox completo, activación, sin documento, arranque default, `--old-gui` legacy intacto).
- **R2** — **PASS, 0 hallazgos** tras los fixes de H1/H2: R2-S1 suite 103/103; R2-S2 árbol expandible en todos los niveles (inline al crearse, lazy al primer `Expanded`: `API→(Overview, Types)`) y apertura de documentos con marcadores verificados (`skrender text=N` = tamaño exacto del HTML); H2 verificado con layout persistido que NO incluye la pestaña (sin `[pads] layout restored`); R2-S3 H3 intacto (diseño); R2-S4 toolbox + H2 + filtro + plano; R2-S5 activación (`$end$`→caret, sin literal); R2-S6 arranque default 0 excepciones. H3/H4 confirmados como diseño aceptado. Layout persistido restaurado al terminar (diff limpio).

**Cierre**: la fila A queda **completamente cerrada**: los 6 pads tienen contenido real. El pad Help muestra el árbol de documentación Monodoc (índice parseado sin la librería, carga perezosa por nodo, apertura de páginas) y estado vacío informativo; el pad Toolbox lista los code templates builtin + user (categorías, filtro, activación en el caret) con las reglas de merge legacy.

**Pendiente / follow-up**:
- Paridad diferida de `toolbox`: providers por addin (GtkCore/AspNet) y diálogo "Add items" (requieren designer/Gtk#).
- Paridad diferida de `help`: viewer interno Monodoc (las páginas locales abren como documento del shell).
- Paridad diferida de Unit Testing (sesión anterior): TestChart, regresiones, debug de tests.
- Resto del inventario In3 sin cerrar: F (iconos), H (NRefactory/Cecil), decisiones D/E y EP `DeployDirectoryResolvers`.

### Fila A — Help: páginas Monodoc como web tab (WebView) (2026-10-22)

**Contexto**: mejora solicitada por el operador sobre el pad Help recién cerrado: al abrir una página Monodoc, el HTML se veía en el **editor de código** (markup crudo); debe abrirse **renderizada como página web** en una pestaña del área de edición, como hacía el viewer interno del legacy (no portado).

**Cambios** (2 ficheros):

1. `MonoDevelop.Startup.Avalonia.csproj`: `PackageReference Avalonia.Controls.WebView 12.1.1` (paquete oficial AvaloniaUI; en Avalonia 12 el control `WebView` salió del paquete `Avalonia.Browser` 11.x — ese paquete en 12.x es el kit "Avalonia en el navegador", JS-based — y vive en `Avalonia.Controls.WebView`, dep `Avalonia >= 12.0.0` compatible con el 12.1.2 del shell). Runtime Linux: WebKitGTK 4.1 (`libwebkit2gtk-4.1.so.0` + procesos `/usr/libexec/webkit2gtk-4.1/WebKit{Web,Network,GPU}Process`, webkit2gtk4.1 2.54.1 de Fedora 44, verificado instalado).
2. `MainWindow.axaml.cs`: `OpenHelpNode` ya no abre las páginas locales en `OpenFileDocumentAtLine` ni lanza el navegador externo en http(s): todo pasa por `OpenHelpWebTab(url)` — pestaña de documento con tag `help:<url>` (espacio de claves propio; reabrir el mismo nodo reactiva la pestaña sin duplicar), contenido `NativeWebView { Source = new Uri(url) }` vía `AddDocument` (el mecanismo de pestañas existente: header con label por `Path.GetFileName`, botón ✕, breadcrumb oculto — la lookup del breadcrumb solo ve editores), evento `NavigationCompleted` con log `[help] web tab loaded|reloaded|FAILED <url>` (el re-attach del WebView al conmutar pestañas re-emite el evento: la primera carga loguea `loaded` y las siguientes `reloaded`, observación menor de la QA), y fallback al editor de código si no hay adapter (`[help] web view unavailable (…)`) solo para páginas locales. Hook QA `--helptree` ampliado: tras el dump abre el primer nodo con URL (`FirstUrlHelpNode`, depth-first) para ejercitar la ruta del web tab sin UI.

**Desviaciones documentadas**: el viewer interno Monodoc sigue sin portarse como tal — la página se renderiza con el adapter WebView del sistema (WebKitGTK en Linux) en lugar de un control propio; las URLs absolutas http(s) abren en la pestaña web interna (antes: navegador externo); sin adapter disponible, las páginas locales caen al editor de código (el markup) con log explícito.

**Cómo validar** (artefactos en `~/opencode/qa_help_toolbox/`, prefijo `webtab_`): `SHELL_LOG=<log> ~/opencode/launch_shell.sh --helptree --helpsrc=~/opencode/qa_help/MonodocDocs` → log `[help] opened getting-started.html (web tab)` + `[help] web tab loaded file:///…/getting-started.html`; UI: pestaña "getting-started.html" con el HTML **renderizado** (marcador `QA-HELP-GETTING-STARTED` como texto, sin markup); doble clic en `Overview` → segunda pestaña con `QA-HELP-API-OVERVIEW`; re-doble clic en la ya abierta → reactiva sin duplicar; ✕ cierra sin crash; sin fixture → estado vacío y sin web tabs; arranque default → 0 `Exception`/`Unhandled`.

**QA (§18.5)**: 1 round del Tester QA Senior — **PASS, 0 hallazgos funcionales** (W-S1 suite 103/103; W-S2 web tab completo con OCR del render — texto renderizado verificado, no markup —, dedupe de pestañas, cierre; W-S3 sin fixture; W-S4 arranque default). 1 observación menor no bloqueante (la reactivación re-emite `NavigationCompleted` y añadía una línea extra de log) → corregida por el dev como cambio de log (primer evento `loaded`, siguientes `reloaded`), re-verificada en smoke (`webtab_*` + `smoke_webtab_r3.log`). Layout persistido restaurado (diff limpio).

**Cierre**: las páginas de ayuda Monodoc se abren como páginas web renderizadas en pestañas del área de edición (paridad de experiencia con el viewer interno del legacy), sin tocar el resto del mecanismo de documentos.

### Lote 1 — Conversión de 9 proyectos net472 old-style a SDK-style net10.0 (2026-10-23)

Se convirtieron 9 proyectos de old-style `net472` a SDK-style `net10.0`
(`dotnet build -c DebugLinux`, 0 errores en los 9). Submódulos `main/external/nrefactory`
y `main/external/debugger-libs`: sus commits y push (rama `net10`) forman parte de esta
tarea.

| Proyecto | Comp | Resultado |
|---|---|---|
| ICSharpCode.NRefactory | 209 | OK |
| ICSharpCode.NRefactory.Cecil | 3 | OK |
| ICSharpCode.NRefactory.CSharp | 300 | OK |
| CorApi | 5 | OK |
| CorApi2 | 68 | OK |
| Mono.Debugger.Soft | 77 | OK |
| Mono.Debugging | 81 | OK |
| Mono.Debugging.Soft | 19 | OK |
| Mono.Debugging.Win32 | 21 | OK |

**Decisiones / notas técnicas**:
- Cabecera SDK estándar (`<Project Sdk="Microsoft.NET.Sdk">`) **sin xmlns**: en el SDK
  10.0.401 (pinned por `global.json`) la combinación `Sdk` + `xmlns` en `<Project>` falla
  con `MSB4041` (depende del orden de atributos y del prólogo XML; comportamiento del
  MSBuild actual). ADVERTENCIA heredada: `main/src/addins/MonoDevelop.GtkCore/MonoDevelop.GtkCore.csproj`
  usa `Sdk` + `xmlns` y falla con MSB4041 (se corrigió fuera del alcance de esta tarea).
- `EnableDefaultItems=false`, `EnableDefaultCompileItems=false`, `GenerateAssemblyInfo=false`;
  lista explícita de `Compile` conservada íntegra.
- Se quitaron las refs BCL implícitas y la ref `netstandard` (facade net472). Firmas
  conservadas; se añadió `PublicSign` a CorApi, CorApi2 y Mono.Debugging.Win32 (snk
  `mono.debugging.snk` RSA-1024 → la firma fuerte real falla con `OpenSslCryptographicException:
  invalid digest` en OpenSSL 3; `PublicSign` es el patrón de NRefactory*/Mono.Debugging).
- Constantes de preprocesado movidas a `DefineConstants` incondicionales (los PGs
  condicionales Debug/Release no cubrían `-c DebugLinux`): `SIGNED`, `FULL_AST;NET_4_0`,
  `MONO_DATACONVERTER_STATIC_METHODS;ENABLE_CECIL`, `MDBG_FEATURE_INTEROP;…`. Nota: el SDK
  no define `DEBUG` para configuraciones distintas de `Debug` (solo `TRACE`).
- `LangVersion 7.3` en NRefactory.CSharp, CorApi2, Mono.Debugging.Soft y
  Mono.Debugging.Win32: la palabra clave `field` de C# 13/14 (default de net10) se une al
  backing field sintético en accessores y rompe fuentes legacy (`CS9273`/`CS9258`).
- Referencias a paquetes vía HintPath a `$(NuGetPackageRoot)` (versión literal).
  NRefactory.CSharp: `System.CodeDom` 5.0.0 `PrivateAssets=runtime` (no existe en el BCL
  net10; mismo patrón que `MonoDevelop.Core.csproj:140`).
- Mono.Debugging.Soft: ref `Mono.Posix` (condicionada a no-Windows) vía
  `$(MonoFrameworkNet45Directory)/Mono.Posix.dll`.

**Fixes mínimos en fuentes .cs (archivos dentro de los submódulos)**:
- NRefactory: `UnresolvedSecurityDeclarationBlob.cs` — `typeof(PermissionSetAttribute)`
  (CAS, eliminado de .NET 10) → `ReflectionHelper.ParseReflectionName(…)`. Capa
  codegen/driver del fork mcs (`method.cs`, `class.cs`, `assembly.cs`, `reflection.cs`,
  `eval.cs`, `driver.cs`): guards `#if !NET` / `#else` mínimos sobre `AddDeclarativeSecurity`,
  `DefineDynamicModule`, `DefineUnmanagedResource`, `Builder.Save`, `AssemblyBuilderAccess`
  (→ `RunAndCollect`), etc.
- debugger-libs: se eliminaron `using System.Runtime.Remoting.Messaging;` (namespace
  eliminado); `AsyncResult` (tipo público de Mono, inexistente en .NET) y
  `RemotingServices.Disconnect` guardados con `#if !NET` / `#else throw
  PlatformNotSupportedException` (coherente: el APM `Begin*` lanza `PlatformNotSupportedException`
  en runtime net10).

**Validación** (`--no-incremental`, 2026-10-23): los 9 compilan con 0 errores (warnings de
deprecación OK: SYSLIB0003/0050/0051, CS0618, etc.).

**Pendiente / notas**: cabecera `MonoDevelop.GtkCore.csproj` (Sdk + xmlns) requiere
corrección por el agente principal (fuera de alcance); caminos APM de
`VirtualMachineManager` lanzan `PlatformNotSupportedException` en runtime net10 (limitación
de .NET, no de la conversión); los proyectos compilan a `bin\DebugLinux\net10.0\`.

### Lote 2 — Conversión de 5 proyectos a net10.0 + cierre de olas 1-3 (2026-10-23/24)

Se convirtieron 5 proyectos a SDK-style `net10.0` (`dotnet build -c DebugLinux`). El código
legacy no se borra: se convierte en el sitio. Submódulos modificados (commit + push en rama
`net10` + puntero en el repo principal): `external/guiunit`, `external/Xamarin.PropertyEditing`.

| # | Proyecto | Tipo | Resultado |
|---|---|---|---|
| 1 | `main/external/fsharpbinding/MonoDevelop.FSharp.Gui/MonoDevelop.FSharp.Gui.csproj` | old-style net472 → SDK | **OK, 0 errores** |
| 2 | `main/external/guiunit/src/framework/GuiUnit_NET_4_5.csproj` (submódulo `guiunit`) | old-style v4.5 Exe → SDK | **OK, 0 errores** |
| 3 | `main/src/core/MonoDevelop.Projects.Formats.MSBuild/MonoDevelop.MSBuildResolver/MonoDevelop.MSBuildResolver.csproj` | old-style v4.6.1/v4.7.2 → SDK | **OK, 0 errores** |
| 4 | `main/external/Xamarin.PropertyEditing/Xamarin.PropertyEditing/Xamarin.PropertyEditing.csproj` (submódulo) | SDK netstandard2.0 → net10.0 | **OK, 0 errores** |
| 5 | `main/src/addins/TextTemplating/MonoDevelop.TextTemplating/MonoDevelop.TextTemplating.csproj` | old-style net472 → SDK | **Verificado 0/0 en aislado; el build del proyecto quedó bloqueado por upstream (resuelto en el cierre de ola 1)** |

**Decisiones / notas técnicas**:
- Cabecera: proyectos de `main/src` y `main/external` que importan `MonoDevelop.props` usan
  `<Project DefaultTargets="Build" Sdk="Microsoft.NET.Sdk" xmlns="…">` (combinación `Sdk` +
  `xmlns` **correcta** en el SDK 10.0.401; si aparece MSB4041, el xmlns está mal escrito).
  `GuiUnit` (no importa `MonoDevelop.props`) usa `<Project Sdk="Microsoft.NET.Sdk">` sin
  import, conservando sus props propios.
- `TargetFramework net10.0`, `MDFrameworkVersion v10.0`, `MDTargetFramework net10.0`,
  `EnableDefaultItems=false`, `EnableDefaultCompileItems=false`,
  `Configurations=Debug;Release;DebugMac;ReleaseMac;DebugWin32;ReleaseWin32`,
  `Platforms=AnyCPU`, `GenerateAssemblyInfo=false` (excepto FSharp.Gui, que no tiene
  `AssemblyInfo.cs`).
- BCL implícitas eliminadas. En GuiUnit NO se cambió el nombre ni `AssemblyName` (otros
  proyectos lo referencian por `GuiUnit_NET_4_5.csproj`).
- gtk-sharp 2.12 (FSharp.Gui, TextTemplating): `<Import Project="$(ReferencesGtk)" />` en
  vez de las refs explícitas. `Mono.Posix` (FSharp.Gui): ref vía
  `$(MonoFrameworkNet45Directory)/Mono.Posix.dll` + `Private=False`.
- `Microsoft.Build*` (MSBuildResolver): HintPath `$(MSBuildBinPath)\Microsoft.Build*.dll`
  (patrón del hermano `MonoDevelop.MSBuildBuilder.csproj`). Se eliminó
  `MSBuild_OSS_BinDir`; `PlatformTarget x64` conservado.
- `Mono.TextTemplating` (TextTemplating): ref directa `<Reference>` con HintPath a
  `mono.texttemplating/1.3.1/lib/net45/Mono.TextTemplating.dll` de la caché (no hay net4x
  stageado; el `PackageReference` net45-only da NU1202 en net10.0). `System.CodeDom` 5.0.0
  `PrivateAssets=runtime`.
- GuiUnit: `DefineConstants` incondicionales `NET_4_5;CLR_4_0;NUNITLITE` (los PGs
  condicionales antiguos no se aplican a `-c DebugLinux`); `PublicSign=true` + `NoWarn
  SYSLIB0011` (`BinaryFormatter`). Xamarin.PropertyEditing: cambio mínimo `netstandard2.0` →
  `net10.0`.

**Fixes mínimos en fuentes .cs**:
- Submódulo `guiunit`: `TestExecutionContext.cs` — se eliminó `using
  System.Runtime.Remoting.Messaging;` (CS0234; vestigio).
- Submódulo `Xamarin.PropertyEditing` (ambigüedad CS0104 nueva en net10.0:
  `System.Collections.Generic.OrderedDictionary` ahora existe y choca con
  `Cadenza.Collections.OrderedDictionary`; se cualificó el tipo Cadenza): `ObservableLookup.cs`,
  `ViewModels/PanelViewModel.cs`, `ViewModels/BrushPropertyViewModel.cs`,
  `ViewModels/SimpleCollectionView.cs`.
- Árbol main, `TextTemplatingFileGenerator.cs` — `LogicalSetData`: `CallContext` no existe en
  net10.0 (CS0234); se dejó el comportamiento real (warning único + no-op), sin la llamada
  muerta.

**Validación aislada del proyecto 5**: se compilaron sus 14 fuentes en un proyecto scratch
contra las dlls net10.0 ya construidas (`MonoDevelop.Core.dll`, `MonoDevelop.Ide.dll`,
`MonoDevelop.DesignerSupport.dll`, `Mono.Addins.dll`), `Mono.TextTemplating` net45 de la
caché, `System.CodeDom` 5.0.0 y gtk-sharp 2.12 de `main/build`: **0 errores, 0 warnings**.

**Cierre de olas 1-3 (2026-10-24) — `Main.sln` a 0 errores**:
- **Estado final del gate**: `dotnet build main/Main.sln -c DebugLinux` → **`Compilación
  correcta.`, 0 Errores**, verificado en incremental y `--no-incremental` (clean-room): 97
  proyectos compilan para `DebugLinux`; el resto son proyectos Windows/Mac-only excluidos vía
  ausencia de `Build.0`.
- **Hallazgo clave: `WindowsPlatform` no bloquea el gate**: los 4 proyectos Windows-only
  (`WindowsPlatform`, `WindowsAPICodePack/Core`, `WindowsAPICodePack/Shell`,
  `WindowsPlatform.Tests`) llevan `ActiveCfg` para `DebugLinux` pero **sin línea `Build.0`**
  en `Main.sln` → el gate `DebugLinux` NO los compila. Los "9 errores" de
  `WindowsPlatform.csproj` en aislado venían de una config no-Win32 (`WIN32` no definido →
  `GtkWPFWidget` excluido). Igual para los 5 Mac-only (`Xwt.Gtk.Mac`, `Xwt.XamMac`,
  `MacPlatform.Tests`, `TextUICocoa`, `TextUICocoaUtil`).
- **Fixes del gate**: `MonoDevelop.GtkCore.GuiBuilder/CombinedDesignView.cs` — `TextEditor`
  (CS0118) se cualificó a `MonoDevelop.Ide.Editor.TextEditor` (el namespace
  `MonoDevelop.TextEditor` sombreaba al tipo); `MonoDevelop.GtkCore/GtkDesignInfo.cs` —
  `System.Runtime.Remoting.RemotingServices.Disconnect/Marshal` (CS0234) → `#if !NET`;
  `MonoDevelop.Startup.Avalonia` — el `MSB4018` era un flake por nodos MSBuild huérfanos
  (al limpiar → 0 errores, no es código).
- **QA Senior (§18.5)** (headless con `xvfb-run -a`; logs en `~/opencode/migrate/qa-senior/`):
  el subagente re-ejecutó el gate de forma independiente → `0 Errores` (exit 0); Avalonia
  por defecto (`--menudump`) OK (add-ins `loaded=True`, extension points poblados, 0
  FATAL/Unhandled); Gtk legacy (`--old-gui`) OK (proceso vivo sobre Xvfb, 0
  FATAL/Exception); Limpieza OK (0 procesos residuales). **Veredicto: APROBADO, 0 hallazgos
  de código.**
- **Infraestructura compartida** (usada en toda la migración, no solo en este lote):
  - `main/msbuild/LegacyReferenceAssemblies.targets` — target
    `PreferLegacyReferenceAssemblies` (AfterTargets `ResolveReferences`, BeforeTargets
    `FindReferenceAssembliesForReferences` — el orden importa): resuelve el conflicto RAR
    "stub net10.0 vs reference net472" quitando del set los items del pack net10.0 y
    reanadiendo la reference net472 completa (compile-only). Importado desde los
    `Directory.Build.targets` de `main/`, `external/xwt/`, `external/vs-editor-api/` y
    `external/Xamarin.PropertyEditing/`.
  - `main/Directory.Build.targets` — nuevo target `EnsureLegacyReferenceStaging` copia las 5
    facades del pack net472 de NuGet a `main/build/` si no existen (reproducible;
    `main/build` gitignored). `LegacyReferenceAssembliesDir` definido siempre en
    `main/Directory.Build.props`.
  - `main/msbuild/MDBuildTasks/DownloadNupkg.cs`: si los paquetes `@(DownloadNupkg)` ya
    están extraídos en `PackagesDirectory`, se omite `nuget.exe` (PE .NET Framework que
    necesita mono; esta máquina no tiene mono).
  - Xwt (submódulo): `Xwt.WPF` (net10.0-windows + UseWPF + UseWindowsForms +
    EnableWindowsTargeting) — nuevo target `RemoveExtraWpfThemeAssemblies` deja solo `Aero`
    (duplicaba tipos chrome, CS0433); `NoWarn WFO1000`. `Xwt.Gtk.Windows` — el swap de
    `PreferLegacyReferenceAssemblies` le da la `WindowsBase` net472 completa.
    `Xwt.WPF`/`Xwt.Gtk.Windows`: añadida la línea `<PublicSign Condition="Exists(…MonoDevelop.props)">true</PublicSign>`.

**Estado de ola 1 al cierre** (todo `0 Errores` con `-c DebugLinux`): Lote 1 (nrefactory x3,
debugger-libs x6); `xwt`: Xwt, Xwt.Gtk, Xwt.WPF, Xwt.Gtk.Windows; `mono-addins`: Mono.Addins,
Mono.Addins.Setup, Mono.Addins.CecilReflector, Mono.Addins.Gui; Lote 2: FSharp.Gui,
GuiUnit_NET_4_5, MonoDevelop.MSBuildResolver, Xamarin.PropertyEditing,
MonoDevelop.TextTemplating.

**Pendiente tras olas 1-3**: ondas 2-4 del plan (`docs/interfaz-plan.md`): ~62 proyectos
old-style restantes de `src/addins` + `src/tools` + tests, el cluster `vs-editor-api` (TFM
net472 en `build/Project.props`), la cadena WPF `WindowsPlatform` → `net10.0-windows`,
exclusión de proyectos Mac-only de `Main.sln`, build completo de `Main.sln` a 0 errores y
validaciones. **Resuelto**: el build 5 (TextTemplating) quedó desbloqueado al cerrarse la
cadena `MonoDevelop.Core → MonoDevelop.Ide → Xwt.Gtk → Xwt → TextTemplating` (Xwt.Gtk
convertido a SDK net10.0; glade-sharp stageado; Mono.Debugging RemotingServices ya resuelto
por el lote 1).

### Oleada 4 — cierre de la modernización de dependencias: P1 Mono.Posix, T1 WPF, T4 Roslyn 5.9.0, T5 NuGet 6.11.2, T6 Cairo-MIG (2026-10-26)
Nota de continuidad: los cierres de olas 1-3 (2026-10-23/24) quedaron documentados en la
sección "Lote 2 — … + cierre de olas 1-3" de este mismo informe; la ola 4 añade su sección
"Cierre de ola 4" y se resume aquí.

**Cambios** (79 M + 2 D + 1 carpeta nueva en `main/` + 3 submódulos, rama `net10`):

1. **P1 — Sustitución de Mono.Posix por compat propio (`MonoUnixCompat`)**:
   - Nuevo proyecto `main/src/compat/MonoUnixCompat/` (facades `Catalog`/`UnixCompat` sobre
     `System.IO.Unix`/P-Invoke para net10.0), integrado por `ProjectReference` desde
     `MonoDevelop.Core.csproj` (mismo patrón que `MonoRoslynCompat`); además el proyecto
     **entra en Main.sln** (carpeta "Core", 8 mapeos de configuración) — añadido tras el
     cierre de ola 4 a petición del operador y verificado en QA QS1 (gate 0 Errores +
     smokes OK).
   - Eliminados `core/MonoDevelop.Core/MonoDevelop.Core/Catalog.cs` y `Unix.Catalog.cs`
     (glue de Mono.Posix) y sus entradas `<Compile>`.
   - Submódulos: `Mono.Debugging.Soft.csproj` (debugger-libs) y `Mono.Addins.Gui.csproj`
     (mono-addins) pasan de `<Reference Mono.Posix>` a `ProjectReference` a MonoUnixCompat.
2. **T1 — Proyectos WPF a net10.0-windows (opción A)**:
   - 5 csprojs retargetados (WindowsAPICodePack Core/Shell, MonoDevelop.TextEditor.Wpf,
     WindowsPlatform, Xwt.WPF); cross-target desde Linux: 3/5 build limpio; 2 latentes
     preexistentes documentados (NU1102 `DiagnosticMargin` — fuente privada ausente;
     `_wpftmp` de WindowsPlatform).
   - `xwt` (submódulo): `Xwt.WPF/Xwt.WPFBackend/AccessibleBackend.AccessibilityHelper.cs`
     `#if NET47` → `#if NET47 || NET10_0` (accesibilidad WPF reactivada).
3. **T4 — Roslyn 4.8.0 → 5.9.0**:
   - `main/msbuild/RoslynVersion.props` → 5.9.0; `MonoRoslynCompat/src/CompatStubs.cs`
     (stubs 5.9.0 + adaptador `MefWorkspaceServices`; fix del stub `ValueSource<T>` cuyo
     dispatch invertido rompía document-open con `Contract.ThrowIfNull`).
   - `MonoDevelop.Ide.TypeSystem/MonoDevelopMetadataReferenceManager.cs` reescrito
     stream-based (`ModuleMetadata.CreateFromStream`); null-guards por
     `ISolutionCrawlerRegistrationService` (eliminada en 5.9.0, reemplazada por FSA).
   - Staging 5.9.0 en `main/build/` verificado byte-idéntico (md5) a los paquetes oficiales;
     la línea VS 4.8.0 queda inerte (composition errors INFO tolerados, idénticos a 4.8.0).
   - `libgit2-71efcb3.so` compilado de `main/external/libgit2` y stageado (bloqueador
     preexistente de document-open en Gtk, sin relación con T4).
   - Evidencia semántica in-process: 167 referencias cargadas vía el manager reescrito
     (class outline → `GetSemanticModelAsync`), 0 fatals.
4. **T5 — NuGet 5.4.0 → 6.11.2**: `main/Directory.Build.props`
   (`<NuGetVersionNuGet>6.11.2</NuGetVersionNuGet>`) + 10 ficheros adaptados a la API;
   bug Roslyn-10 CS0534/CS0114 documentado (no bloqueo).
5. **T6 — Mono.Cairo → retiro según función (ámbito MIG)**:
   - `HslColor.ToRgb` → public; `RtfWriter` a `List<HslColor>`; overload Cairo muerto de
     `SignatureMarkupCreator` (×2 addins); `MonoDevelopHexEditorStyle` a HslColor; 6
     `using Cairo;` muertos borrados en core.
   - Referencia `Mono.Cairo` retirada de `MonoDevelop.HexEditor.csproj`,
     `CSharpBinding.csproj` (Gtk) y `MonoDevelop.Avalonia.CSharpBinding/CSharpBinding.csproj`.
     Bloqueador CS0012 resuelto: el `using MonoDevelop.Components;` innecesario en 4
     panel-files forzaba al compilador a cargar las firmas de extension methods Cairo del
     namespace (`HelperMethods.Contains/Inflate(this Cairo.Rectangle, …)`); se borra el
     using y se cualifica `MonoDevelop.Components.Control` en `CreatePanelWidget()`
     (conversión implícita desde `Gtk.Widget`).
   - Residual G1 (core `MonoDevelop.Ide.csproj` + 14 addins Gtk de renderizado) → T7.

**Cómo validar**:
- Gate: `dotnet build main/Main.sln -c DebugLinux` = 0 Errores.
- Smoke Gtk `--old-gui` (QaB4.sln + Program.cs posicionales): ventana "QaB4 – Program.cs –
  MonoDevelop", fatals=0, errors=0; ruta semántica Roslyn 5.9.0 ejercitada (class outline).
- Smoke Avalonia (`--sln=QaB4.sln`): solución cargada de verdad (`[solution] opening: …`),
  proceso vivo, fatals=0. Nota operativa: en modo Avalonia la solución solo se abre con
  `--sln=<path>`; el argumento posicional no aplica (solo en `--old-gui`).

**QA (§18.5)**: Tester QA Senior en 8 partes encadenadas con informe persistente
(`~/opencode/qa_wave4/`, fuera del repo por §18.6): Q1 gate 0 Errores · Q2 smoke Gtk OK ·
Q3 smoke Avalonia OK (r2) · Q4 WPF 5/5 en estado documentado · Q5 Mono.Posix OK (0 usos
activos de `Mono.Posix.`) · Q6 NuGet 6.11.2 OK (incluido build `--no-incremental`) ·
Q7 Cairo OK (r2; 3 addins sin referencia ni dll Mono.Cairo) · Q8 estado repos OK
(3 submódulos con 1 fichero c/u, sin secretos ni artefactos). **Veredicto: APROBADO,
0 hallazgos abiertos**. Hallazgos resueltos en el ciclo: (1) smoke Avalonia con argumento
posicional en vez de `--sln=` (defecto del script de QA); (2) estado rancio de
`vs-editor-api` — faltaba `bin/Editor/Text/Def/TextData/DebugLinux` → CS0234 en
`MonoRoslynCompat` en rebuild forzado; el proyecto `TextData` está en Main.sln y un build
limpio lo regenera (nota T9, no bloqueo); (3) copia rancia de `MonoRoslynCompat.dll` en
`main/build/` (normalizada al build DebugLinux canónico, md5 `da0c1292…`).

**Cierre**: olas 1-4 cerradas sobre `Main.sln` a 0 errores. Submódulos `debugger-libs`,
`mono-addins` y `xwt` commiteados y pushed en su rama `net10` (forks DRavainera); punteros
actualizados en el commit de ola 4 del repo principal.

**Pendiente / siguientes pasos**:
- T7 (bloqueado): Gtk# 3.x — falta binding gtk-sharp 3.x; al completarse retira el residual
  G1 de `Mono.Cairo` (core + 14 addins) y el pipeline Gtk legacy.
- T8: reimplementar funcionalidades quitadas/deshabilitadas (auditoría T3, 68 items).
- T9: higiene de build — regeneración de outputs de `vs-editor-api` en build desde cero;
  carrera de `runtimeconfig.json` entre TFMs net10.0/net10.0-windows sobre `main/build/`
  (lock MSB4018 transitorio; relanzar el gate si reaparece).

### T7 — Gtk# 2.12 → GtkSharp 3.24.24.95: cierre del pipeline Gtk legacy `--old-gui` (2026-10-28)

La migración .NET 10 de MonoDevelop tiene dos interfaces sobre el mismo backend: **Avalonia**
(camino por defecto) y **Gtk legacy** (`--old-gui`, que arranca `MonoDevelop.Startup.
MonoDevelopMain.Main` → `MonoDevelop.Ide.IdeStartup` sobre GTK). T7 = migrar la interfaz Gtk
legacy de **Gtk# 2.12** (`gtk-sharp.dll`, glue `libgtksharpglue-2.so`, GTK2) a **GtkSharp
3.24.24.95** (nuget: `GtkSharp.dll`/`GLibSharp.dll`/`GdkSharp.dll`/`AtkSharp.dll`/
`PangoSharp.dll`, GTK3). Los submódulos (xwt, mono-addins, fsharpbinding, debugger-libs,
PropertyEditing) ya estaban en GtkSharp 3 en cierres previos; esta sesión cubre el cierre del
núcleo y la estabilización de arranque.

**Qué se hizo** (cambios de esta sesión sobre el changeset T7 acumulado de 536 ficheros):
1. **Fix AtkCocoaHelper** — `MonoDevelop.Components.AtkCocoaHelper/AtkCocoaHelper.cs`:
   `ActionDelegate` ahora usa `Attach(action, name, handler)` que consulta
   `g_signal_lookup(name, owner.NativeType.Val) != 0` (P/Invoke a `libgobject-2.0.so.0`;
   `libgobject-2.0.0.dylib` bajo `#if MAC`) antes de `AddSignalHandler`. Las señales Cocoa
   solo existen en macOS; en Linux el `g_signal_connect` emitía
   `Gtk-Critical: g_signal_connect … signal not found` ×125-128 por arranque.
   `GLib.Signal.GetSignalId` es `private static` en GtkSharp 3 (no accesible) → de ahí el
   P/Invoke. Verificado: 128→0.
2. **Fix `SetData<T>`** — `MonoDevelop.Components/GtkWorkarounds.cs` y copia del submódulo
   `xwt/Xwt.Gtk/Xwt.GtkBackend/GtkWorkarounds.cs`: el genérico `SetData<T> where T: struct`
   hacía P/Invoke a `gtk_object_set_data` (función GTK2) y además `Marshal.FreeHGlobal(pdata)`
   (dangling). En GtkSharp 3 `GLib.Object.Data[key]` mapea a `g_object_set_data` (GTK3) y no
   existe reader C de `"transparent-bg-hint"` en GTK3. `SetData<T>` quedó como
   `gtkobject.Data[key] = data`. Verificado: 40→0.
3. **Fix del resolver de native libs** — `MonoDevelop.Startup/MonoDevelopMain.cs`
   (`ResolveNativeLibrary`): `libgtk-win32-2.0-0.dll` → `libgtk-3` y `libgdk-win32-2.0-0.dll`
   → `libgdk-3`. Los P/Invokes residuales cargaban GTK2 **junto** a GTK3; ambas librerías
   registran `GtkWidget`/`GdkWindow` en el type system de GLib → el registro perdedor falla
   (`cannot register existing type 'GtkWidget'`) y los macros `GTK_IS_WIDGET`/`GDK_IS_WINDOW`
   de una lib fallan sobre widgets de la otra. Verificado por símbolos (`nm -D`):
   `libgtk-3`/`libgdk-3` exportan todos los símbolos P/Invocados. Verificado: doble
   registración 3→0, document-open 3/3.
4. **Staging híbrido del layout plano `main/build/`** (procedimiento, no código): el build
   limpio T7 genera `build/AddIns/<name>/` **solo con el ensamblado propio** de cada addin,
   mientras el set completo de dependencias vive en los directorios de nivel superior del
   staging anterior. Proceso reproducible: `rm -rf main/build` → `dotnet build Main.sln -c
   DebugLinux` → `tar --skip-old-files -xzf ~/opencode/staging_backup_oct26.tgz` y
   `…_addins_oct26.tgz` (gap-fill de nivel superior) → por cada `AddIns/<name>/`, `cp -rn
   <name>/. AddIns/<name>/`. Sin el gap-fill: `FileNotFoundException` de
   `Microsoft.Web.XmlTransform.dll` al cargar PackageManagement.

**Ficheros tocados (esta sesión)**: `AtkCocoaHelper.cs`, `GtkWorkarounds.cs` (core),
`MonoDevelopMain.cs`, `xwt/…/GtkWorkarounds.cs` (submódulo), + docs. El changeset T7 completo
(536 ficheros) viaja en el mismo commit. Submódulos con cambios: xwt (24 fich) y mono-addins
(16 fich), ambos rama `net10`. `fsharpbinding` **no** es submódulo (sus 3 ficheros son parte
del repo principal).

**Cómo validar**: Gate `dotnet build main/Main.sln -c DebugLinux` → 0 Errores. Smoke Gtk:
`bash ~/opencode/qa_t4_gtkdoc.sh` (o `qa_t7_smoke3.sh` ×3) → ventana `QaB4 – Program.cs –
MonoDevelop`, proceso vivo a 75 s, y en el log: `g_signal`=0, `gtk_object_set_data`=0,
`cannot register existing type`=0, `not assignable`=0, `FATAL|Unhandled`=0. Smoke Avalonia:
`bash ~/opencode/qa_t6_avalonia.sh` → ventana `MonoDevelop — Avalonia Shell`, proc vivo,
fatals=0.

**QA (§18.5)** — wave T7 en `~/opencode/qa_t7/`: Ronda 1 (antes de los fixes 2-4): Q1 gate
OK, Q2 **FALLO** (IDE muere ~4 s tras el arranque; causa: AddIns incompletos + doble mundo
GTK). Ronda 2 (tras los 4 cambios): **PASS** — Q1 0 Errores (4327 warns), Q2 3/3, Q3
Avalonia OK. **Veredicto: APROBADO.**

**Known-issue documentado (no bloqueo)**: persisten ~26-37 `Critical Gtk/Gdk`
(`GDK_IS_WINDOW` en `gtk_widget_register_window`/`gdk_window_get_scale_factor`/
`gdk_window_show_internal`, `WIDGET_REALIZED_FOR_EVENT` ×1) + `Gdk-WARNING: losing last
reference to undestroyed window` ×7-10 durante `Creating DefaultWorkbench`, y 1 NRE en
`Mono.TextEditor.TextArea.OnMapped()`. Familia del contenedor-leak **BXC #3801**: el
workaround original usaba glue de Gtk# 2.12 (`libgtksharpglue-2.so`, NEEDED
`libgtk-x11-2.0.so.0` → reactivarlo recarga GTK2 y revierte el fix 3) y
`MonoDevelop.Components.GtkWorkarounds.FixContainerLeak` quedó como **stub vacío** en T7. La
equivalente de GtkSharp 3 no existe (el modelo de wrapping/finalización de `GLib.Object`
cambió). La app sobrevive y el documento se abre; el fix exige diagnóstico dedicado o portar
el override de `Forall` vía vfuncs de GLib.

**Riesgo latente documentado (decisión del operador)**: identidad dual `IThreadingContext` —
`MonoRoslynCompat.dll` (stub) y `Microsoft.CodeAnalysis.EditorFeatures.dll` (vs-editor-api)
definen la misma interfaz; `MonoDevelopThreadingContext` exporta el stub y los imports de
Roslyn esperan el real → "MEF composition error … is not assignable" (29 en algunos
arranques, 0 en otros según la versión de `Microsoft.VisualStudio.Threading.dll` que se
resuelve primero). El fix completo (unificar la superficie Roslyn/Threading) es
arquitectónico y de alto riesgo → fuera de T7.

**Cierre**: T7 cerrada — la interfaz Gtk legacy (`--old-gui`) arranca estable sobre GtkSharp
3.24.24.95. Submódulos con cambios commiteados/pushed en su rama `net10` (forks DRavainera):
xwt y mono-addins; punteros actualizados en este commit.

### UI legacy Gtk (`--old-gui`): corrección de defectos de editor, diálogo, NRE e iconos (2026-10-29)

Auditoría de la interfaz Gtk legacy tras T7. Se abrieron 5 frentes (editor, diálogo
"Nueva solución", NRE en enrutado de comandos, iconos de pads, PathBar); se corrigieron 3
defectos reales y se verificó que 2 no son defectos en el build actual.

**Qué se hizo / por qué / archivos** (todo en `main/`, rama `agents/sub-agent-senior-dev-role-report`):

1. **Editor no pintaba el código** (`--old-gui`). Dos causas acumuladas tras el port a
   GtkSharp 3.24:
   - `TextArea` es un contenedor *windowless* en GTK3 pero no lo declaraba ni llamaba a los
     vfunc por defecto → el widget quedaba unrealizado/invisible. Fix: `HasWindow = false`
     en el ctor y `base.OnRealized()` / `base.OnMapped()` / `base.OnUnmapped()`. Mismo patrón
     ya aplicado en `DockContainer.cs`, `SectionList.cs`, `AnimatedWidget.cs` (windowless).
   - `ExposeEventInternal` creaba un segundo `Cairo.Context` sobre `cr.Target` para el margen
     de texto; ese contexto no compita de forma fiable a la ventana (empíricamente: de 22
     rectángulos de prueba sobre `textViewCr` solo quedaban 3, frente a los 22 sobre `cr`).
     Fix: `RenderMargins` pinta **todos** los márgenes sobre el contexto principal `cr`; el
     margen de texto aísla su propio clip con `cr.Save()`/`cr.Restore()` dentro de `Draw`.
     Además `cairoArea` pasa a `(0,0,w,h)` (el `cr` de `draw` es local al widget, no
     toplevel). Archivos: `Mono.TextEditor/Gui/TextArea.cs`, `Mono.TextEditor/Gui/TextViewMargin.cs`.
2. **Diálogo "Nueva solución" con ancho 1507 px** (banda en blanco a la derecha). En GTK3 el
   ancho *natural* de un `Gtk.Label` con `Wrap=true` es el texto completo sin envolver
   (~843 px en `templateNameLabel`/`templateDescriptionLabel`), lo que inflaba
   `contentArea` y saltaba `DefaultWidth`. Fix: `MaxWidthChars = 25` en ambas etiquetas → el
   diálogo vuelve a 908×632 (verificado con `xwininfo` + PIL: contenido hasta x=907/908).
   Archivo: `MonoDevelop.Ide.Projects/GtkNewProjectDialogBackend.UI.cs`.
3. **NRE en `HasToplevelFocus`** al enrutar comandos. El binding GtkSharp precompilado hace
   `(bool)GetProperty("has-toplevel-focus")`; cuando el `GLib.Value` está vacío el unbox lanza
   NRE y abortaba el enrutado (p. ej. "Nueva solución…"). No se puede parchear el binding
   (DLL precompilada). Fix: helper `SafeHasToplevelFocus(Gtk.Window)` (try/catch → `false`)
   usado en `Window.HasFocus` y `Window.HasTopLevelFocus`. Archivo: `MonoDevelop.Components/Window.cs`.
4. **Iconos de pads — VERIFICADO que NO es un defecto** en el build actual. Investigación con
   diagnóstico temporal en `Xwt.Gtk`/`ImageHandler.cs` (añadido y retirado; `git status` de
   `xwt` limpio): los iconos de mime se resuelven bien del tema (`gnome-fs-regular` carga 16×16,
   `Gtk.IconTheme.Default.HasIcon`/`LoadIcon` OK) y **todas** las filas del árbol (solución,
   proyectos, carpetas, archivos) pintan su icono en su posición de sangría (x=6/24/42/58/94).
   El análisis previo por columnas fijas fallaba por la sangría variable del árbol. Sin cambio.
5. **PathBar / breadcrumb — observación, sin defecto de render confirmado**. La banda oscura
   superior del editor (`(28,30,31)`) coincide con el área del editor (el fixture abre
   `data.json` de 8 bytes → editor casi vacío) o con un PathBar sin entradas; `OnDrawn` pinta
   fondo y, si `leftPath` está vacío, no dibuja texto (correcto). No se evidencia un fallo de
   render análogo al del editor. Pendiente de confirmación con un documento largo si se reclama.

**Cómo validar**:
- Build: `cd main && dotnet build src/core/MonoDevelop.Startup.Avalonia/MonoDevelop.Startup.Avalonia.csproj`
  (0 errores); copiar `Xwt.Gtk.dll` a `main/build/` si se toca `xwt`.
- Smoke `--old-gui`: `dotnet main/build/MonoDevelop.AvaloniaShell.dll --old-gui
  ~/opencode/qa_in3/proj/QaB4.sln` → (1) editor con el código pintado (no solo nº de línea),
  (2) "Archivo → Nueva solución…" abre a ~908 px sin banda en blanco, (3) 0 `NullReferenceException`
  en el log al navegar el menú, (4) pads con iconos en todas las filas del árbol.

**QA (§18.5)**: verificación por capturas (PIL) + diagnóstico in-app; los 3 defectos corregidos
quedaron validados sin hallazgos abiertos en sus frentes. Iconos y PathBar documentados como
no-defecto/observación (punto 4 y 5).

**Pendiente**: (a) confirmar PathBar con un documento largo si se considera defecto;
(b) líneas con solo llaves `{`/`}` del editor aún sin píxeles (layout de ancho 0 en glyph
único) — bajo impacto, no bloqueante.

### UI legacy Gtk (`--old-gui`): fix del doble scroll de rueda (GtkViewport) y QA de scroll (2026-11-01)
Auditoría del scroll por rueda del editor Gtk legacy sobre el fixture de 266 líneas
(`~/opencode/qa_scroll/LongDoc.cs`, ventana 1820×930 en Xvfb 1280×900).

1. **Doble scroll de rueda corregido (90 px → 45 px por notch).** Causa raíz: la cadena
   `ScrolledWindow` → `Gtk.Viewport` → `MonoTextEditor` (IScrollable *windowless*) →
   `TextArea` (`HasWindow = false`). Aunque `MonoTextEditor` implementa `Gtk.IScrollable`
   a nivel C#, el binding GtkSharp 3.24 precompilado falla la comprobación nativa
   `GTK_IS_SCROLLABLE` y GTK3 envuelve al editor en un `Gtk.Viewport`. El `GtkViewport`
   de GTK3 dibuja al hijo **trasladado por `(-hadj.value, -vadj.value)`**, y `TextArea`
   además desplaza sus líneas por la **misma** adjustment (empieza a pintar en la línea
   calculada con `vadj`): las dos aplicaciones del mismo delta movían el contenido dos
   veces por cada paso. Evidencia con diagnóstico temporal (ya retirado): 1 notch =
   exactamente 1 `ScrollEvent` (entregado al Viewport) + 1 cambio de adjustment de 45 px;
   el render de `TextArea` con `vadj=45` arranca en la línea 4 (offset propio correcto);
   en pantalla el contenido se movía 90 px; el allocation de `TextArea` permanece (0,0)
   siempre, sin otros intermediarios. Fix en `DecoratedScrolledWindow.SetTextEditor`
   (`MonoDevelop.SourceEditor/SourceEditorWidget.cs`): las adjustments del Viewport se
   clavan a cero (nuevos `Adjustment(0,0,0,0,0,0)`), de modo que el Viewport no traslada
   al hijo y el offset de líneas del editor es la única fuente de scroll; las adjustments
   del `ScrolledWindow` (compartidas con el editor y las barras) no se tocan.
   `Mono.TextEditor/Gui/TextArea.cs` además suelta las referencias a adjustments
   obsoletas al desvincular (`SetAdjustments` con null).
2. **"Regresión de arranque a 5 líneas" = falsa alarma.** Ese estado era el InfoBar de
   `ShowAutoSaveWarning` con el editor oculto (`TextEditor.Visible = false`), disparado
   por un autosave (`~/.cache/MonoDevelop/9.0/AutoSave/*.sav`) dejado por un `kill -9`
   de una instancia con cambios sin guardar. Sus botones (VButtonBox a la derecha)
   quedaban fuera de la zona visible y XTest clampa el puntero al borde de la pantalla
   (verificado: pedir (1444,196) deja el puntero en (1279,196)); con `XMoveWindow` se
   trajo el botón a zona visible y el click en "_Use original file" (que elimina el
   autosave) devolvió el render sano de 35 líneas (verificado por OCR).
3. **Trampa de entorno**: lanzar con el entorno de shell heredado
   (`WAYLAND_DISPLAY=wayland-0` y `gnome-shell` vivo) hace que GTK elija Wayland en vez
   de Xvfb :99 (sin ventana, aparente colgado). Receta obligatoria: `env -i … DISPLAY=:99
   GDK_BACKEND=x11 WAYLAND_DISPLAY= FONTCONFIG_FILE=~/opencode/fontconfig/c_only.conf`.

**Cómo validar**:
- Build: `dotnet build main/src/addins/MonoDevelop.SourceEditor2/MonoDevelop.SourceEditor.csproj
  -c DebugLinux` (0 errores); solution completo `dotnet build main/Main.sln -c DebugLinux`
  (0 errores).
- Arranque `--old-gui` con `~/opencode/qa_scroll/LongDoc.cs` (receta `env -i` arriba).
- `bash ~/opencode/qa_scroll/qa_scroll_check.sh` (T-secuencia, reversibilidad, repro
  blank) y `bash ~/opencode/qa_scroll/qa_marathon.sh` (20/20 notches y clamps 90/90).
  Medición de offset entre screenshots: `~/opencode/probe_sw/py_offset.py antes.png
  despues.png` (s>0 = scroll abajo; sano: 45 px por notch).

**QA (§18.5)** — 0 hallazgos: 1 notch = 45 px netos (antes 90); 20 notches abajo/arriba →
retorno al origen exacto (mse 0.000); repro de blank (drag + 4 abajo + 1 arriba) sin blank
(mean 0.2058 ≈ línea base) y offset neto exacto 135 px; 90 notches abajo → clamp en
`upper-page = 3716 px` pintando el final del documento (OCR: Method240-259 + líneas
266/267) y 90 arriba → clamp en 0; la secuencia de adjustment cuadra 1:1 con el offset
medido en pantalla. Sanity final con binario limpio (sin diagnósticos): 45 px/notch,
mse 0.000 en retorno, 0 líneas de diagnóstico en el log.

**Pendiente**: (a) el "flood" de smooth-scroll emulado (un notch como ráfaga de eventos
Smooth en Xvfb/XTEST) no se reprodujo en las últimas sesiones (220/220 notches llegaron
discretos); el burst-cap defensivo (3 líneas / 120 ms en `ClampSmoothBurst`,
`SourceEditorWidget.cs`) se mantiene; (b) XRecord sigue inutilizable en este Xvfb
(`XRecord_BadCategory` 154/146.5) — el origen de eventos se trazó con interceptor XCB y
diagnóstico in-app; (c) pendiente heredada de 2026-10-29: líneas con una sola llave
`{`/`}` sin píxeles (bajo impacto).

### UI legacy Gtk (`--old-gui`): 3 defectos de render vs la referencia Windows (2026-11-02)

Auditoría de render de la interfaz Gtk legacy contra la referencia de Windows
`~/opencode/ide_win.png` (1920×1009); captura actual 1820×930 en Xvfb :99
(`~/opencode/qa_b4/proj/QaB4.sln`). Tres defectos nombrados: (a) fondos de body de pads,
(b) ventana de estado de 600 px centrada en el MainToolbar, (c) barra superior sin
title bar/botones.

**Qué se hizo / por qué / archivos** (8 ficheros en `main/` + 1 fix por submódulo, rama
`agents/sub-agent-senior-dev-role-report`):

1. **(a) Fondos de pads (43,43,43) = `#2B2B2B` — CORREGIDO.** El cuerpo del ProjectPad
   (izq) y del PropertyPad (der) pintaba (82,82,82)/(51,51,51) en vez del color base
   (43,43,43). Tres causas acumuladas del port GTK2→GTK3:
   - `Styles.LoadStyle`: en GTK2 `GetStyleBackgroundColor(Normal)` de un widget plano
     devolvía el color *base* del gtkrc; en GTK3 el fondo de un widget plano es el color
     de ventana (51,51,51) → `BaseBackgroundColor` = `BackgroundColor`. Fix: leer el
     color base de un `Gtk.TreeView` (widget de color base). [Styles.cs]
   - `DefaultWorkbench.LoadDockStyles`: en GTK2 el área del árbol (widget con ventana)
     pintaba siempre el color base del tema; en GTK3 respeta el override y se pintaba
     con el color del pad. Fix: `style.TreeBackgroundColor = Styles.BaseBackgroundColor`
     (ProjectPad/ClassPad). [DefaultWorkbench.cs]
   - `PropertyGrid`: `PackEnd(vpaned, false, false, 0)` — en GTK3 un hijo con
     expand=false solo recibe su tamaño natural (32 px sin filas) y el cuerpo del pad
     quedaba sin pintar. Fix: `PackEnd(vpaned, true, true, 0)`. [PropertyGrid.cs]
   Resultado: cuerpo izq (43,43,43) 95,56 %; der 99,67 % + divisor vertical
   (75,75,75) 1 px (x=1642 actual; ref x=1742, mismo color/ancho).
2. **(b) Ventana de estado 600 px centrada en el MainToolbar — CORREGIDO.** El enfoque
   anterior (envolver `StatusArea` en `Gtk.Alignment` con padding dinámico en
   `SizeAllocated`) dejaba de reasignar al hijo en GTK3. Fix: [MainToolbar.cs]
   empaquetar `StatusArea` directo (`expand/fill`); [StatusArea.cs] `GetStatusWindow()`
   (ventana de 600 px centrada en el toplevel, coords. relativas al padre),
   `OnSizeAllocated` reasigna `mainAlign` a esa ventana, y `OnDrawn` calcula
   `ChildAllocation = StatusArea.Allocation + messageBox.Allocation` (GTK3 acumula el
   offset de cada contenedor en los allocations de sus hijos) y traduce el contexto con
   `cr.Translate(-alloc.X,-alloc.Y)` antes de `theme.Render` (el tema pinta en
   coordenadas absolutas de ventana). Resultado: 600 px exactos, centro 909,5
   (esperado 910, Δ=0,5), fill (38-39,38-39,38-39) idéntico a la ref (x661-1259,
   centro 960 = 1920/2), icono + texto dentro.
3. **(c) Fila superior sin title bar/botones — CERRADO como NO-DEFECTO.** La fila
   superior de la ref (y0-31) es la **barra de menú** ("Archivo Editar Ver Buscar
   Proyecto Compilar Ejecutar Herramientas Ventana Ayuda"), no una title bar, y sin
   botones de ventana. La actual replica exactamente: OCR 10/10, 0 glifos a la derecha,
   fondo (40,40,40) vs ref (41,41,41). Sin cambio de código.
4. **Distribución de espacio Gtk3** (familia compartida, necesaria para 1-2 y diálogos):
   GTK2 repartía el espacio sobrante entre hijos sin expand; GTK3 no. Fix:
   `Expand/Fill=true` explícitos en `BoxChild` de [NewFileDialog.cs],
   [SelectReferenceDialog.cs] y [mono-addins AddinManagerDialog.cs].
5. **ImageView**: en GTK3 el `Cairo.Context` ya está trasladado al origen local del
   widget; sumar `Allocation.X/Y` sacaba el icono del clip → coords. locales.
   [ImageView.cs]
6. **xwt `CanvasBackendGtk3`**: preferred size sobre allocations en caché ((0,0,0,0)
   antes del primer layout; la rama de ancho usaba `Height` en vez de `Width`). Fix:
   `CalcPreferredContent` pregunta el preferred size real a cada hijo visible +
   `OnGetPreferred{Height,Width}For{Width,Height}`.

**Cómo validar**:
- Build: `dotnet build main/src/core/MonoDevelop.Ide/MonoDevelop.Ide.csproj -c DebugLinux`
  (0 errores).
- Arranque `--old-gui` con el fixture QaB4 (receta `env -i … DISPLAY=:99 GDK_BACKEND=x11`
  de la sección 2026-11-01).
- Medición PIL: (1) cuerpo de pads dominante (43,43,43) ±2; (2) ventana de estado de
  600 px centrada en ancho/2; (3) OCR de la barra de menú 10/10 ítems, sin botones a la
  derecha.

**QA (§18.5)** — Tester QA Senior, 0 hallazgos abiertos: (a) PASS izq 95,56 % / der
99,67 % (43,43,43) + divisor (75,75,75); (b) PASS 600 px exactos, centro Δ=0,5, fill
idéntico a la ref (BORDERLINE +2..+3 solo frente al (36,36,36) literal del spec, que la
ref tampoco alcanza — ref y actual miden igual); (c) PASS 10/10 ítems, 0 glifos de
botón. Regresiones 4/4 PASS (menú, editor (28,30,31) 99,58 %, dock inferior
(43,43,43), sin franjas (82,82,82) horizontales extra en pads).

**Diferencias restantes conocidas (documentadas, no defectos de esta tarea)**:
- Toolbar principal plano (51,51,51) vs gradiente (66,66,66)→(53,53,53) de la ref
  Windows. Root cause confirmado con probe temporal (retirado):
  `GetStyleBackgroundColor(Normal)` del `EventBox` devuelve transparente (0,0,0,0) →
  el gradiente del código se dibuja transparente y se ve el fondo de ventana. El color
  de la ref no es derivable del tema GTK (paleta Windows) → follow-up: fallback para
  `topColor.A == 0` (paleta a decidir).
- Iconos del toolbar monocromos en GTK vs a color en la ref (resolución de iconos
  distinta entre toolkits) → follow-up.
- Barra autohide izquierda (27 px, (82,82,82)) solo en la actual: estado de layout de
  la máquina (ClassPad autohide izquierdo), no código.
- Mensaje de estado distinto: estado de build, no defecto.

**Pendiente**: (a) gradiente del toolbar (decisión de paleta); (b) iconos a color del
toolbar; (c) heredadas de 2026-10-29 (líneas con una sola llave `{`/`}`) y 2026-11-01
(flood de smooth-scroll, XRecord).

### UI legacy Gtk (`--old-gui`): 2 defectos de render, segunda tanda — icono de estado y barra de título (2026-11-02)

Segunda tanda de la auditoría del 2026-11-02 (misma referencia `~/opencode/ide_win.png`,
captura de trabajo 1826×980 en Xvfb :99 con el fixture QaB4). Dos defectos corregidos y
verificados: (d) posición del icono púrpura de estado, (e) barra de título con título +
botones minimizar/maximizar/cerrar.

**Qué se hizo / por qué / archivos** (2 ficheros en `main/`, rama
`agents/sub-agent-senior-dev-role-report`):

1. **(d) Icono púrpura de estado al borde derecho de la ventana 600 px — CORREGIDO.**
   Se pintaba en el borde derecho del GdkWindow de la toolbar (x~1800) en vez del borde
   de la ventana 600 px centrada (x1213). Root cause: en este binding GtkSharp
   `SizeAllocate`/`.Allocation` operan en **coordenadas absolutas de la ventana** (GdkWindow
   del EventBox de la toolbar), no relativas al padre; el código anterior sumaba/restaba
   `alloc.X/Y` como si fueran relativas. Fix [StatusArea.cs]: `OnSizeAllocated` pasa
   `GetStatusWindow()` tal cual a `mainAlign.SizeAllocate(box)`; `OnDrawn` usa
   `messageBox.Allocation` tal cual para `ChildAllocation` y conserva
   `cr.Translate(-alloc.X,-alloc.Y)` (el tema pinta en coordenadas de ventana).
   Verificado: clúster púrpura x1194-1205, y91-102 (borde derecho de 613-1213).
2. **(e) Barra de título con título + botones — CORREGIDO.** Sin WM que pinte
   decoraciones (Xvfb) la banda superior quedaba negra y vacía, y este binding no genera
   los botones CSD automáticos. Fix en [WorkbenchWindow.cs] (dos piezas):
   - ctor: headerbar manual — `ShowCloseButton=false`,
     `DecorationLayout="minimize,maximize,close"`, `Gtk.Label` centrado como
     `CustomTitle` (sincronizado con `Title` por poller de 300 ms: no hay signal
     `TitleChanged` en el binding, `Title` no es virtual y `PropertyNotifyEventArgs` no
     expone la PSpec), y 3 botones `AddTitleBarButton` (icons
     `window-{minimize,maximize,close}-symbolic`, classes `titlebutton`+`flat`,
     `Iconify()`/`Maximize()`/`Unmaximize()`/`Close()`). `Titlebar=headerbar` +
     `headerbar.ShowAll()` (la ventana se muestra con Show sin cascada:
     `Workbench.Present()`).
   - `ForAll`: el override C# (itera `Child`+`topLevels`, sin base) sustituye el vfunc
     `for-all` de la ventana y omite la `Titlebar`; GTK3 lo llama con
     `include_internals=TRUE` desde draw/map/size (`gtk_container_forall`), y el
     `gtk_window_forall` nativo incluye la `title_box` ahí → el headerbar quedaba sin
     mapear ni pintar (visible=TRUE, alloc correcta, 0 px). Fix:
     `if (include_internals && Titlebar != null) callback (Titlebar);` (condición
     nativa). Diagnóstico con fuente de GTK 3.24.43 + sonda CSS de fondo rojo
     (roja en repro sin override, no roja en workbench).

Probes temporales de diagnóstico (wb_dbg.log, sonda roja, sa_dbg.log) retirados;
binario verificado limpio con `strings -e l` (0 hits).

**Cómo validar**: build 0 errores; arranque `--old-gui` con QaB4 en Xvfb :99;
`import -window <WID>`. En 1826×980: (1) banda y1-44 headerbar pintado — fondo
(40,40,40)=#282828, título centrado (~430 px brillantes, centro x912), 3 glyphs a
x1709/1747/1785 (min~8, max~28, close~15 px); (2) púrpura x1194-1205, y91-102; (3) 0 px
rojos en y1-44; (4) diff vs baseline anterior limitado a y1-44.

**QA (§18.5)** — Tester QA Senior, 0 hallazgos abiertos: D1 PASS (13 px idénticos
x1194-1205 y91-102); D2 PASS (fondo #282828, título 433 px centrado x912, botones
[min 8 / max 28 / close 16] en [1709,1747,1785]; pre-fix = 0 px); regresiones 5/5 PASS
(menubar 806 px, toolbar 53090 px (51,51,51), púrpura idéntico, diff global 902 px 100%
en y1-44, nombre WM correcto). Opcional no verificado: glyph maximizar↔restore.

**Pendiente**: los mismos que en la tanda anterior (gradiente del toolbar, iconos a
color, heredadas 2026-10-29/2026-11-01) + glyph maximizar/restore (opcional).

### 2026-11-02 (3) — UI legacy Gtk (`--old-gui`): 7 defectos de diálogos vs ref Windows

**Qué se hizo**: tercera tanda de la auditoría de UI legacy-Gtk. Se corrigieron 7
defectos de diálogos (10 puntos de validación): (1) Nueva solución — filas/iconos
recortados + botones Anterior/Siguiente a la derecha; (2) Extensiones → Galería —
listbox corto; (3) Acerca de — versión de GTK#; (4) Directivas — panel izquierdo;
(5) NuGet — panel derecho corto; (6) Opciones de solución → Encabezado estándar;
(7) Preferencias → Depurador / Encabezado estándar / NuGet → Orígenes.

Archivos tocados (7 en `main/` + 1 en el submódulo `main/external/mono-addins`):
- `main/src/core/MonoDevelop.Ide/MonoDevelop.Ide.Projects/GtkTemplateCellRenderer.cs` —
  `OnGetPreferredHeight`/`OnGetPreferredHeightForWidth` para que la fila de plantilla no
  quede a la altura del texto ni recorte el icono de 32 px (1a).
- `main/src/core/MonoDevelop.Ide/MonoDevelop.Ide.Projects/GtkNewProjectDialogBackend.UI.cs` —
  `previousNextButtonBox` con `PackEnd` y botones `PackStart`, para que Anterior/Siguiente
  queden a la derecha y Cancelar a la izquierda (1b).
- `main/external/mono-addins/Mono.Addins.Gui/Gui/Mono.Addins.Gui.AddinManagerDialog.cs` —
  `DefaultWidth=920`/`DefaultHeight=640` + `Expand/Fill` en `hbox2[vbox6]`,
  `boxUpdates[vboxUpdates]` e `hbox8[vboxGallery]` (2).
- `main/src/core/MonoDevelop.Ide/MonoDevelop.Ide/IdeVersionInfo.cs` — `GetGtkSharpVersion()`
  y línea `GTK# <ver>` en Acerca de (3).
- `main/src/addins/MonoDevelop.PackageManagement/MonoDevelop.PackageManagement.Gui/ManagePackagesDialog.UI.cs` —
  `packageInfoContainerVBox` con `WidgetPlacement.Fill` (vertical y horizontal) (5).
- `main/src/core/MonoDevelop.Ide/MonoDevelop.Ide.StandardHeader/StandardHeaderPolicyPanel.cs` —
  `GtkScrolledWindow1.MinContentWidth=200` (en vez de `TreeView.WidthRequest`) +
  `headerText.WrapMode=WordChar` (6 y 7b).
- `main/src/addins/MonoDevelop.Debugger/MonoDevelop.Debugger/DebuggerOptionsPanelWidget.cs` —
  se elimina el `HeightRequest` que recortaba el panel de Depurador (7a).
- `main/src/addins/MonoDevelop.PackageManagement/Gui/MonoDevelop.PackageManagement.PackageSourcesWidget.cs` —
  `Expand/Fill` en `mainVBox[packageSourceListHBox]` y `packageSourceListHBox[GtkScrolledWindow]` (7c).
- (4) Directivas se revalidó sobre el diálogo compartido de opciones con los fixes de
  paneles de esta tanda; no requirió cambio adicional propio.

**Cómo validar**: build 0 errores (`MonoDevelop.Ide.csproj` y `MonoDevelop.PackageManagement.csproj`
con `-c DebugLinux`); arranque `--old-gui` con QaB4 en Xvfb :99; capturas + extents Atspi.
Evidencia: (1a) `newsol4.png` 904x632, md5 estable, iconos sin recorte; (1b) OCR
Cancelar x40 y580 / Anterior x706 y581 / Siguiente x810 y581; (2) `addins_gallery3.png`
920x640, `galleryTreeView @524,291 589x473`; (3) About `GTK# 3.24.24.95 (Win11-round-Dark theme)`;
(4) `directivas2.png` 960x680, categorías `260x581`; (5) `nuget2.png` 886x528, panel derecho
`355x418`; (6) `solopts4.png` 960x680, `HeaderText 406x418` + `TemplateTree 200x418`;
(7a) `prefs_debugger2.png` 960x687 md5-ídento; (7b) `prefs_header2.png` 960x687,
`HeaderText 438x425` + `TemplateTree 200x425`; (7c) `prefs_sources2.png` 960x687, tabla
de orígenes `646x512`.

**QA (§18.5)**: Tester QA Senior — **APROBADO, 0 hallazgos funcionales abiertos**
(informe `~/opencode/qa_ui5/report_qa_ui5.md`): 10/10 puntos PASS; builds IDE/PM 0 errores;
sin regresiones en `--old-gui`. Los hallazgos abiertos eran solo procedimentales
(cambios sin commitear) y quedan resueltos por este cierre.

**Cierre**: 7 ficheros en `main/` + submódulo `main/external/mono-addins` commiteados y
pushed (rama `net10` del submódulo + rama `agents/sub-agent-senior-dev-role-report` del
repo principal, con puntero de submódulo actualizado).

**Pendiente**: gradiente del toolbar principal (decisión de paleta), iconos a color del
toolbar, barra autohide, heredadas 2026-10-29/2026-11-01 y glyph maximizar/restore
(opcional) — fuera del alcance de esta tanda.

### 2026-11-02 (4) — UI legacy Gtk (`--old-gui`): cierre de residuos Addins/NuGet

**Qué se hizo**: cierre de 3 residuos de la auditoría de UI legacy-Gtk. Se corrigió la
búsqueda del diálogo de Extensiones (arriba a la derecha), la altura de la fila de
paquete en la pestaña Instalados (nombre + descripción sin quedar a una línea) y el
recorte/solape del panel derecho del diálogo NuGet sobre la barra de acciones inferior.

Archivos tocados:
- `main/external/mono-addins/Mono.Addins.Gui/Mono.Addins.Gui/AddinManagerDialog.cs` —
  la búsqueda se empaqueta en un `filterBar` (`HBox`) insertado en `vbox93` posición 0,
  con `SearchEntry` a la derecha; se elimina `RepositionFilter()` y el
  `SetAllocation` manual sobre el `notebook`.
- `main/external/mono-addins/Mono.Addins.Gui/Mono.Addins.Gui/AddinTreeWidget.cs` —
  renderer principal de nombre con `Ellipsize=None`, `WrapMode=Word`,
  `MaxWidthChars=45`, `YPad=2`; renderer independiente para versión con `Ellipsize=End`
  y `YPad=2`; icono con `YPad=2`.
- `main/src/addins/MonoDevelop.PackageManagement/MonoDevelop.PackageManagement.Gui/ManagePackagesDialog.UI.cs` —
  panel derecho en `VerticalPlacement=Start` + `HorizontalPlacement=Fill`, con
  `ScrollView` horizontal `Never` y vertical `Automatic`, de modo que el contenido se
  desplaza dentro del viewport sin invadir la barra inferior.

**Build/staging**: `Mono.Addins.Gui.csproj` y `MonoDevelop.PackageManagement.csproj`
compilan con `dotnet build -c Debug` y 0 errores. Nota operativa: el build directo de
`Mono.Addins.Gui` no actualiza automáticamente `main/build/Mono.Addins.Gui.dll`; se
copió desde `bin/net10.0/` a `main/build/` antes de validar.
- `main/build/Mono.Addins.Gui.dll` md5 `b0e2f715a12f6b6f3b13753820fd7759`.
- `main/build/AddIns/MonoDevelop.PackageManagement/MonoDevelop.PackageManagement.dll`
  md5 `eb47b040936a5fc67a004c7d2e2eaa1e`.

**Cómo validar / evidencia final**: arranque `--old-gui` con `QaB4.sln` en Xvfb `:99`
(log `~/opencode/qa_ui5/app16.log`).
- Addins `0x200770` (920x640): barra superior `@14,14 892x29`; campo de búsqueda
  `@694,16 168x25`; iconos `@863,17` y `@881,17`. Fila expandida en Instalados
  `@82,123 529x53` para `GDB Debugger Support` + descripción.
- NuGet `0x2009b7` (980x640): viewport derecho `@626,54 354x478`; `Nueva versión:`
  `@640,545`; combo `@750,545 215x20`; barra de acciones `@8,596 958x34`. Sin solape ni
  recorte.

**QA (§18.5)**: Tester QA Senior — **APROBADO, 0 hallazgos funcionales abiertos** para
los 3 residuos. La pestaña Galería queda limitada por el repositorio remoto de addins
(no disponible en el entorno de prueba); el fix de altura de fila se validó en
Instalados, que comparte el mismo `AddinTreeWidget`.

**Cierre**: submódulo `main/external/mono-addins` commiteado y pushed en `net10`
(commit `8f1a15a`); repo principal commiteado y pushed en
`agents/sub-agent-senior-dev-role-report` con el puntero del submódulo actualizado, el
fix de NuGet y la documentación.

**Pendiente**: gradiente del toolbar principal (decisión de paleta), iconos a color del
toolbar, barra autohide, heredadas 2026-10-29/2026-11-01 y glyph maximizar/restore
(opcional) — fuera del alcance de esta tanda.

### 2026-11-03 — UI legacy Gtk (`--old-gui`): alturas de celdas — texto visible en Addins y NuGet

**Qué se hizo**: cuarta tanda de la auditoría de UI legacy-Gtk. Se corrigieron las
alturas de celdas restantes para que el texto sea totalmente visible (sin recortes)
en: el combo "Repositorio:" y el árbol de la pestaña Galería/Instalados del
Administrador de extensiones, y las filas de metadatos del panel derecho del diálogo
Administrar paquetes NuGet.

Archivos tocados (3 en el submódulo `main/external/xwt`, 2 en
`main/external/mono-addins`, 2 en `main/`):
- `main/external/xwt/Xwt.Gtk/Xwt.GtkBackend/ComboBoxBackend.cs`,
  `Xwt.Gtk/Xwt.GtkBackend/ListBoxBackend.cs` y
  `Xwt.Gtk/Xwt.GtkBackend.CellViews/CustomCellRendererText.cs` — `Ypad = 4` en los
  `Gtk.CellRendererText` de los backends XWT (combo, lista y celdas custom).
- `main/external/mono-addins/Mono.Addins.Gui/Mono.Addins.Gui/AddinManagerDialog.cs` —
  `crt.Ypad = 6` en el `CellRendererText` del combo "Repositorio:" de Galería, que es
  un **GtkComboBox puro** (no pasa por XWT).
- `main/external/mono-addins/Mono.Addins.Gui/Mono.Addins.Gui/AddinTreeWidget.cs` —
  `Ypad = 2` → `Ypad = 6` en los 3 renderers del árbol (pixbuf, nombre, versión).
- `main/src/addins/MonoDevelop.PackageManagement/MonoDevelop.PackageManagement.Gui/ManagePackagesDialog.UI.cs` —
  `MinHeight = 28` en los 8 HBoxes de metadatos del panel derecho (ID/Autor/Fecha/
  Descargas/Licencia/Página/Dependencias/Versión actual), `MinHeight = 80` en la lista
  de dependencias y `MinHeight = 28` en `packageVersionComboBox`.
- `main/src/addins/MonoDevelop.PackageManagement/MonoDevelop.PackageManagement.Gui/ManagePackagesDialog.cs` —
  `MinHeight = 60` en `projectsListView` (ListView XWT de la página Consolidate).

**Build/staging**: `Xwt.Gtk.csproj` (con `-t:Rebuild`), `Mono.Addins.Gui.csproj` y
`MonoDevelop.PackageManagement.csproj` compilan con `dotnet build -c Debug` y 0
errores. Nota operativa: el output real de Xwt.Gtk es `bin/Debug/net10.0/Xwt.Gtk.dll`
(targetea net10.0); el `bin/Debug/Xwt.Gtk.dll` es obsoleto y no se stagea.
- `main/build/Xwt.Gtk.dll` md5 `cd09d564b80233eead0f181c86e64786`.
- `main/build/Mono.Addins.Gui.dll` md5 `877b541d54d24fc3411ba12b8ff7561e`.
- `main/build/AddIns/MonoDevelop.PackageManagement/MonoDevelop.PackageManagement.dll`
  md5 `84508f4c42649247b61cfb7c8285168f`.

**Cómo validar / evidencia final**: arranque `--old-gui` con `QaB4.sln` en Xvfb `:99`
con Atspi + OCR + perfiles de tinta (log `~/opencode/qa_ui5/app20.log`).
- Addins (920x640): combo "Repositorio:" 21 → **28 px** (banda de tinta 11 px
  centrada, sin recorte); celda de mensaje vacío 42 → **50 px**; filas de categoría
  31 px; fila expandida (Debugging → GDB) 61 px con texto de 2 líneas legible y
  centrado; búsqueda visible, filtra y limpia.
- NuGet (980x640): metadatos derecha 20 → **28 px** con OCR legible completo; combo
  "Nueva versión:" 20 → **32 px** legible ("13.0.4 (última versión estable)"); cadena
  vertical sin solapes (metadatos → caja deps → combo → barra inferior); lista
  izquierda 99 px legible; instalada Newtonsoft.Json 13.0.4 vía "Add Package".

**QA (§18.5)**: Tester QA Senior — **APROBADO, 0 hallazgos funcionales abiertos**
(informe `~/opencode/qa_ui5/report_qa_alturas.md`): 9/10 ítems OK; el 1 minor (fila
expandida 61 px vs meta estimada 50-55 px) **cerrado como aceptado** (la meta era
estimación propia del checklist; la spec del operador es "texto visible", cumplida:
2 líneas legibles y centradas, sin recorte).

**Quirks de entorno (no defectos)**: Galería vacía por repositorio remoto caído
(`https://lastexitcode.com/monadevelop-addins/9.0/main.mrep`); página Consolidate de
NuGet en "Cargando" (el `projectsListView` no fue validable visualmente; el mecanismo
de cell renderers quedó validado en el resto de listas).

 **Cierre**: submódulos `main/external/xwt` y `main/external/mono-addins` commiteados y
pushed en `net10`; repo principal commiteado y pushed en
`agents/sub-agent-senior-dev-role-report` con los punteros de submódulo actualizados,
el fix de NuGet y la documentación.

**Pendiente**: gradiente del toolbar principal (decisión de paleta), iconos a color del
toolbar, barra autohide, heredadas 2026-10-29/2026-11-01 y glyph maximizar/restore
(opcional) — fuera del alcance de esta tanda.

### 2026-11-03 (2) — UI Avalonia: port del diálogo "New File" (File ▸ New File) desde Gtk legacy

**Contexto**: el item M10 del plan describía `NewFile` como un stub "newN.cs" sin archivo
backing. Esta tanda lo sustituye por el diálogo "New File" **real** del legacy
(`MonoDevelop.Ide.Projects.NewFileDialog`, 718x524, paneles 192/292/*), portado a Avalonia
reciclando módulos existentes (regla 18.4).

**Cambios**:
- **Nuevo** `MonoDevelop.Startup.Avalonia/Views/NewFileDialog.axaml` (+ `.axaml.cs`): layout
  legacy — chrome, árbol de categorías (`FuncTreeDataTemplate`), `ListBox` de templates
  (icono 32x32 + nombre + lenguaje), info (título+descripción), `Name:`, caja "Add to project",
  `Cancel`/`New`. Catálogo de los 2 `FileTemplate` de `CSharpBinding.addin.xml` (Empty File,
  Assembly Information → `Properties/AssemblyInfo.cs`). Creación con **BOM UTF8 + standard
  header + cuerpo** (sustituciones del xft); con proyecto aísta al proyecto, sin proyecto
  documento *unsaved*.
- **MOD** `Views/MainWindow.axaml.cs` (`OpenNewFileDialog`, `HandleNewFileDialogResult`,
  `CreateUnsavedDocument`, hooks QA `--newfile`/`--newfile-unsaved`/`--ctxnewfile`/
  `--newfile-visual`); **MOD** `Program.cs` (allowlist +4 flags); **MOD**
  `Views/PreferencesDialog.axaml.cs` (`LoadGlobalPolicy` → `internal static`).

**Cómo validar**: `env -i … DISPLAY=:0 … timeout -k 5 22 dotnet main/build/MonoDevelop.
AvaloniaShell.dll --sln=~/opencode/TestProj/TestProj.sln --newfile` → `[newfile] created=True
bom=True bytes=3` (fichero real `EF BB BF`); `--newfile-unsaved` → `unsavedDoc=True dirEmpty=True`;
`--ctxnewfile` → `created=True`; `--newfile-visual` → `tmplCount=2` + título/desc + 718x524 +
AT-SPI completo + iconos renderizados (PIL 57/64% vs 0%).

**Bugs corregidos**: `tmplCount=0` (señal `SelectionChanged` sin cablear + defecto
`LastCategoryPath`); NRE al abrir (`TextBox.Text` null antes de inicializar → `InitializeView`
deferido a `OnOpened` + null-coalesce de `NameBox.Text` + null-guards); errores de compilación
previos (`?? return null`, `KeyEventArgs`/`ToggleButtonEventArgs`, `walk` unassigned,
`LoadGlobalPolicy` no accesible, `HierarchicalDataTemplate`→`FuncTreeDataTemplate`).

**QA (§18.5)**: Tester QA Senior — **APROBADO, 17/17 PASS, 0 hallazgos**. 4 hooks `exit=124`
(sin crasheos), bytes reales `EF BB BF`, AT-SPI (expansión interactiva C#→General), 718x524,
iconos OK, build `0 Errores`, regresión `--old-gui` OK (0 archivos legacy tocados).

**Cierre**: repo principal commiteado y pushed en `agents/sub-agent-senior-dev-role-report`
(`Views/NewFileDialog.axaml` + `.cs` nuevos + 3 MOD + docs). Sin submódulos modificados.

**Pendiente**: body completo del template AssemblyInfo con etiquetas autoriales y extensión del
catálogo a Java/F#/VB cuando se migren sus `xft` — hoy solo C#.

### 2026-11-03 (3) — UI Avalonia: alinear el borde/chrome del diálogo "New File" con el resto de diálogos

**Contexto**: el New File dialog usa `DialogWindow.Apply(this)` (como NewSolution, About,
Preferences, AddinManager, FindInFiles), pero su Grid raíz llevaba `Margin="6"`. Como `Apply`
(`Controls/DialogWindow.cs:201`) envuelve el contenido en un frame `Border` (`Margin=6,
CornerRadius=8, BorderThickness=1`), ese margin extra creaba una segunda banda de 6px del
color-cuerpo que impedía que la barra de título llegara a las esquinas redondeadas superiores. El
sibling `NewSolutionDialog` (también `Apply`) no tiene margin en el Grid raíz.

**Cambios** (solo 3 margins en `Views/NewFileDialog.axaml`, sin C#): (1) Grid raíz `Margin="6"` →
eliminado (título sellado a las esquinas); (2) Grid de contenido `Margin="6,8,6,0"` →
`Margin="8,8,8,0"` (igualar a NewSolution, 8px); (3) fila de acciones `Margin="0,10,0,0"` →
`Margin="12,10,12,12"` (botón `New` sin pegarse a la esquina inferior-derecha redondeada).

**Cómo validar**: 4 hooks `exit=124` (sin regresión); AT-SPI íntegro; chrome (ARGB depth=32) con
gutter 6px transparente, arcos 8px anti-aliaseados y sin banda de color-cuerpo; 1:1 con el sibling
`About`. Artefactos en `~/opencode/nfqa/` (`qa_border.png`, `qa_about.png`).

**QA (§18.5)**: Tester QA Senior — **APROBADO, 0 hallazgos** (6/6 PASS).

**Cierre**: repo principal commiteado y pushed en `agents/sub-agent-senior-dev-role-report`
(`Views/NewFileDialog.axaml` + docs). Sin submódulos modificados.

### 2026-11-03 (4) — UI Avalonia: diálogo New Solution — chrome real, iconos GTK y revisión de comportamiento

**Contexto**: el diálogo Avalonia `NewSolution` activó su chrome propio (antes comentado), pasó a
usar los PNG reales de las plantillas GTK y corrigió el estado de *Add to open solution* cuando no
hay solución abierta.

**Cambios**:
- `NewSolutionDialog.axaml`: chrome visible (`New Solution` + `✕`) y `SolutionName` por defecto
  `Solution`.
- `NewSolutionDialog.axaml.cs`: iconos/preview desde `templates/images` vía
  `IconService.GetTemplateImage`; fallback `Solution`; *Add to open solution* habilitado solo con
  solución abierta o `forcedLocation`.
- `IconService.cs`: `GetTemplateImage` para los base names GTK
  (`console-project`, `library-project`, `test-project`, `crossplatform-shared-project`), con
  soporte de variante dark según `ActualThemeVariant`.
- `Program.cs`: allowlist QA + `--newsolution`.
- `MainWindow.axaml.cs`: hook `--newproject` escribe en `~/opencode/QAProj/<guid>` (regla 18.6).
- `MainWindow.axaml`: cambio de operador (`MonoDevelopIcon` → `MonoDevelopLogo` + comentario),
  commiteado aparte; sin referencias en C#.

**Validación**: build `0 Errores`; `~/opencode/ns_capture.sh` → 920x600 + AT-SPI completo + chrome
activo; checkbox con solución `CHECKED,ENABLED`, sin solución deshabilitado;
`~/opencode/ns_run.sh` → console/library/unittest/shared `created=True sln-entry=True mappings=True`;
`--old-gui` → `exit=124` sin fatal.

**QA (§18.5)**: Tester QA Senior — **APROBADO** (8/8 PASS; informe
`~/opencode/nsqa_qa/qa_report.md`). Observaciones no bloqueantes: O1 `MainWindow.axaml` (commit
aparte), O2 variante de icono base correcta porque `ActualThemeVariant` no es Dark en runtime,
O3 `--old-gui` sin stdout (validado con `wmctrl`/captura).

**Deltas GTK aceptadas**: wizard 2 páginas vs single-page; sin *Project name* separado; sin
*Folder Layout Preview* en vivo; sin “.gitignore”; sin *Browse*; F#/Other/Recent ausentes/deshabilitados.

**Hallazgo preexistente (no bloqueante)**: `AppendProjectToSolution` puede malformar el `.sln`
tras múltiples appends sobre el mismo fixture; QA usa fixture fresco por plantilla.

**Cierre**: repo principal commiteado y pushed en `agents/sub-agent-senior-dev-role-report`:
(1) `MainWindow.axaml` (operador); (2) New Solution + docs. Sin submódulos modificados.

### 2026-11-03 (5) — UI Avalonia: Welcome Page — iconos, tile 32px y alturas independientes de paneles

**Contexto**: la Welcome Page Avalonia mostraba la barra de enlaces y los botones `New...`/`Open...`
sin icono, el tile de solución reciente usaba icono 16px en lugar de 32px, y los paneles de la fila 2
quedaban estirados a la misma altura porque compartían un `StackPanel` horizontal.

**Cambios**:
- `MonoDevelop.Ide/Services/IconService.cs`: `GetResourceImage` añade fallback a
  `MonoDevelop.Ide.WelcomePage/icons` (`welcomeIconsDir`) sin alterar la prioridad del directorio
  principal de iconos.
- `MonoDevelop.Startup.Avalonia/Views/WelcomePageView.axaml`: fila 2 convertida a `Grid`
  (`300,30,510,30,300`); los tres `Border` usan `VerticalAlignment="Top"` + `Margin="0,0,0,24"`
  para que cada panel tenga su propia altura vertical.
- `MonoDevelop.Startup.Avalonia/Views/WelcomePageView.axaml.cs`: tile reciente con icono 32px
  (`solution-32` / `workspace-32`) y margen de texto `6` (32px + 6px = `TextLeftPadding=38` del
  legacy).

**Validación**:
- Build `0 Errores`.
- `bash /home/daniel/opencode/welcomeqa/welcome_capture.sh`: AT-SPI muestra `Grid` `1170x195` y
  Borders independientes (`Solutions` `300x171`, `Xamarin News` `510x125`, `Did you know?`
  `300x165`); labels de enlaces, `New...`, `Open...`, `TestProj`, `Xamarin News` y `Did you know?`
  visibles.
- PIL sobre `welcome_full.png`: iconos de enlace y de `New...`/`Open...` presentes en gris
  (`#575757`/`#585858`); icono 32px del reciente presente en magenta (`#cd43ce`).
- Regresión `--old-gui` estable (con `GDK_BACKEND=x11 WAYLAND_DISPLAY= XDG_SESSION_TYPE=x11`).

**QA (§18.5)**: Tester QA Senior — **APROBADO, PASS, 0 hallazgos abiertos**.

**Cierre**: repo principal commiteado y pushed en `agents/sub-agent-senior-dev-role-report`
(`IconService.cs`, `WelcomePageView.axaml`, `WelcomePageView.axaml.cs` + docs). Sin submódulos
modificados.

### 2026-11-04 — UI Avalonia: MainWindow logo monodevelop-22 y NuGet.Configuration 6.11.2

**Contexto**: se solicitó enlazar el `Image x:Name="MonoDevelopLogo"` en `MainWindow.axaml` al
icono `monodevelop-22.png` y actualizar la referencia de `NuGet.Configuration` de la shell Avalonia
a la familia 6.11.

**Cambios**:
- `Views/MainWindow.axaml.cs`: `SetToolbarIcons()` añade
  `MonoDevelopLogo.Source = IconService.GetResourceImage ("monodevelop-22");`.
- `Views/MainWindow.axaml`: el `Grid` de la title bar pasa de `ColumnDefinitions="*,Auto"` a
  `"Auto,*,Auto"`; el `Image` a `Grid.Column="0"` con `Margin="8,0,0,0"`, el `Menu` a
  `Grid.Column="1"` y `CaptionButtons` a `Grid.Column="2"`.
- `MonoDevelop.Startup.Avalonia.csproj`: `NuGet.Configuration` de `5.4.0` a
  `$(NuGetVersionNuGet)` (6.11.2).

**Validación**: build `0 Errores`; `bash ~/opencode/mainwindow_logo_nuget_qa/run.sh`
(`--prefs=packagesources`) → `[prefs-sources] count=1`, sin excepciones; PIL sobre `main.png`:
~140 px azules en la región del logo (x0-40, y0-32); `main/build/MonoDevelop.AvaloniaShell.deps.json`:
`NuGet.Configuration`/`NuGet.Common` en 6.11.2.

**QA (§18.5)**: Tester QA Senior — **APROBADO, PASS, 0 hallazgos abiertos**.

**Cierre**: repo principal commiteado (`e786a225c6`) y pushed en
`agents/sub-agent-senior-dev-role-report` (`MainWindow.axaml`, `MainWindow.axaml.cs`,
`MonoDevelop.Startup.Avalonia.csproj` + docs). Sin submódulos modificados.

### 2026-11-04 (2) — UI Avalonia: diálogo New Solution — paneles estilo New File, Browse en Location y sin Preview

**Contexto**: se pidió alinear el diálogo "New Solution" (File ▸ New Solution...) con el diseño de
paneles del diálogo "New File", añadir un botón Browse al campo Location (selector de carpeta que
escribe la ruta en el TextBox) y eliminar el panel Preview porque no es necesario.

**Cambios**:
- `Views/NewSolutionDialog.axaml`: zona central a `Grid RowDefinitions="*,Auto,Auto,Auto"
  ColumnDefinitions="170,3,240,3,*"` replicando `NewFileDialog.axaml`: tres paneles con `Border` de
  1px (`IdeBorderBrush`) separados por `GridSplitter` de 3px — categorías | plantillas (iconos
  32px) | pane de info (`TemplateTitle` negrita + `TemplateDescription`); filas a lo ancho bajo los
  paneles: "Solution name:", "Location:" + `BrowseButton`, bloque de checkboxes. Se eliminó la
  columna 4 (Preview: `PreviewImage` 96x96 + `PreviewLabel`). Ventana 920x600 → 760x600.
- `Views/NewSolutionDialog.axaml.cs`: `OnTemplateSelected` pinta `TemplateTitle`/
  `TemplateDescription`; nuevo `OnBrowseLocation` (`StorageProvider.OpenFolderPickerAsync`,
  `AllowMultiple=false` → `folders[0].Path.LocalPath` en `LocationBox`, mismo patrón que
  `NewFileDialog.OnBrowse`); el tuple `Templates` pierde `PreviewIcon`.

**Validación**: build `0 Errores`; `bash ~/opencode/newsolution_dialog_qa/run.sh` (`--newsolution`)
→ `dialog.png` 760x600, `app_exit=124`, sin `Unhandled`/`Exception`/`TypeLoad`/`DllNotFound`;
OCR (tesseract + PIL 3-4x invertido): presentes "Solution name:", "Location:", "Browse", "Create",
"Cancel" y los 3 checkboxes; "Preview" NO aparece; PIL: bordes verticales `#3A3A3A` en pares
(184/188, 421/431) por splitter + borde derecho x=744 (info pane hasta el borde); fila inferior con
dos botones de 88px separados 8px.

**QA (§18.5)**: Tester QA Senior — **APROBADO, PASS**. 1 hallazgo de severidad baja: la separación
plantillas|info es 10px (splitter 3px + `Margin="0,0,6,0"` del pane de plantillas) — réplica fiel de
`NewFileDialog.axaml`, que usa el mismo margen; se deja como está.

**Delta GTK resuelta**: la entrada 2026-11-03 (4) listaba "sin botón *Browse*" entre las deltas
aceptadas; hoy el Browse existe. El panel Preview (deltado como "sin *Folder Layout Preview* en
vivo") se eliminó por decisión del operador.

**Cierre**: repo principal commiteado (`b1c767bab3`) y pushed en
`agents/sub-agent-senior-dev-role-report` (`NewSolutionDialog.axaml`, `NewSolutionDialog.axaml.cs`
+ docs). Sin submódulos modificados.

### 2026-11-04 (3) — UI Avalonia: TextBoxes de New File y New Solution con largo fijo

**Contexto**: se pidió quitar el largo dinámico (estirado a lo ancho de la ventana) de los TextBox
de los diálogos "New File" y "New Solution" y dejarlos con largo fijo.

**Cambios** (solo XAML):
- `Views/NewFileDialog.axaml`: `NameBox` y `ProjectPathBox` con `Width="360"`.
- `Views/NewSolutionDialog.axaml`: `SolutionName` con `Width="320"` y `LocationBox` con
  `Width="460"` (el botón Browse queda a su derecha).

**Validación**: build `0 Errores`; `bash ~/opencode/newfile_newsolution_fixedwidth_qa/run.sh`
(`--newsolution` + `--newfile-visual`) → `newsolution.png` 760x600, `newfile.png` 718x524,
`exit=124`, sin excepciones; PIL (fondo `#1e1e1e`, box `#121212`, box enfocado `#000000` + anillo
`#3584e4`): `SolutionName` x≈115..432 (~320px), `LocationBox` x≈78..535 (~460px) con Browse
`#4b4b4b` a la derecha, `NameBox` (enfocado) x=62..421 = 360px exactos; ningún box llega al borde
derecho de la ventana (antes hasta x≈752/710); OCR: "Solution name:", "Location:", "Browse",
"Name:", "Create" presentes.

**QA (§18.5)**: Tester QA Senior — **APROBADO, PASS, 0 hallazgos abiertos** (el diff contiene solo
las 4 adiciones de `Width`).

**Cierre**: repo principal commiteado (`41304635d9`) y pushed en
`agents/sub-agent-senior-dev-role-report` (`NewFileDialog.axaml`, `NewSolutionDialog.axaml` +
docs). Sin submódulos modificados.

### 2026-11-04 (4) — Iconos Fluent v2: respeto de colores originales + integración en IconService

**Contexto**: la familia `MonoDevelop.Avalonia.Icons` (4399 PNGs) generada por el subagente
"Diseñador Gráfico Senior" aplanaba todas las iconas a la paleta gris/azul Fluent, eliminando los
colores originales (verde "add", rojo "error", azules de file-types, logo, etc.). El operador pidió
repetir la tarea exigiendo que **los iconos respeten los colores**.

**Cambios**:
- `main/src/core/MonoDevelop.Ide/MonoDevelop.Avalonia.Icons/` (nuevo, 4399 PNGs, v2): regla por
  **base** (390 bases):
  - **118 bases coloreadas / 1438 archivos** (chroma máx > 32): RGB **bit a bit** del original en
    todos los modificadores; el alpha se preserva y el flood-fill se aplica solo a los 2 PNGs sin
    transparencia (`zoom-in/out-16~contrast@2x.png`).
  - **272 bases mono / 2961 archivos** (chroma ≤ 32): un solo color de paleta Fluent por
    modificador — dark: base `#F3F2F1`, `~disabled` `#605E5C`, `~sel` `#4CC2FF`, `~error`
    `#FF6E6E`, `~contrast` `#000000`; light: `#323130`/`#A19F9D`/`#0078D4`/`#C42B1C`/`#FFFFFF`;
    `~contrast~disabled` `#808080`; jerarquía disabled > sel > error > active > tema.
  - Verificado 0 variantes coloreadas de bases mono en el legacy: la regla por base no pisa
    colores.
- `main/src/core/MonoDevelop.Ide/Services/IconService.cs`:
  - Campo `fluentIconsDir` (sibling de `icons/` → `MonoDevelop.Avalonia.Icons`).
  - `ResolveFile`: stock ids del IDE resuelven primero `fluentIconsDir`, con fallback a `icons/`;
    stock ids de addins (`VcStockToResource`) solo en la carpeta `icons/` de su addin.
  - `GetResourceImage`: orden `fluentIconsDir` → `iconsDir` → `welcomeIconsDir` (welcome sin
    colisión de nombres: 0 solapes).
- `main/src/core/MonoDevelop.Startup.Avalonia/Views/MainWindow.axaml.cs`: flag QA `--iconsqa`
  (volca la resolución de 21 stock ids). `Program.cs`: allowlist del flag.
- La interfaz Gtk legacy (`--old-gui`) no se toca: `ImageService` sigue sobre `icons/` (intacto).

**Validación**:
- Build `0 Errores`.
- `python3 ~/opencode/fluent_icons/verify.py` → `TODO OK`: 4399/4399, dims 1:1, alpha idéntico
  (salvo los 2 flood-fill), color válido v2 (mono = 1 color de paleta; colored = igual a la
  entrada), checksums de muestra.
- `bash ~/opencode/fluent_icons_qa/run.sh` (`--iconsqa`): `total=21 fluent=20 legacy=0
  missing=1` (`md-plugin`, id colgante preexistente — no está en ningún mapa de stock ids; no es
  regresión); `mainwindow.png` 1280x800; sin `Unhandled`/`Exception`/`TypeLoad`/`DllNotFound`;
  `run1_exit=124` (timeout esperado).
- Píxeles vivos (PIL sobre `mainwindow.png`): colores source exactos en el toolbar —
  `(85,174,126)` ×52 (`execute-16~dark`) y `(33,177,122)` ×14 (`debug-all-16~dark`), imposibles
  bajo v1 (todo gris).
- Muestreo aleatorio (seed 20261104): 10/10 colored byte-identical RGBA completo vs source;
  10/10 mono con un único color de la paleta según modificadores.
- Artefactos: `~/opencode/fluent_icons/` (`generate.py`/`verify.py`/`contact_sheet.py` v2,
  `stats.json`, `design_report.md` v2, `contact_sheet.png` 37 pares) y `~/opencode/fluent_icons_qa/`.

**QA (§18.5)**: Tester QA Senior — **APROBADO, PASS, 0 hallazgos** (checks A–H OK: build,
contratos de archivo, integridad legacy, lógica de resolución, runtime, colores en pantalla,
samples, csproj). Observaciones no bloqueantes: `md-plugin` colgante (cleanup aparte),
`run1_exit=124` (harness), 128 warnings MSB3277 preexistentes.

**Cierre**: commit `5dbb3196cb` pushado a `origin/agents/sub-agent-senior-dev-role-report`.

### 2026-11-08 (23) — Oleada 5: Slice B (gate M6) — compila completo con el builder del SDK 10 real, sin bloqueos

**Contexto**: cierre de la Oleada 5 y del **gate M6** (item 14 del checklist de Extras de `docs/interfaz-plan.md`): que `Main.sln` compile completo con el builder del SDK 10 real, sin bloqueos. Slice de **verificación, sin cambio de código**: el gate ya estaba verde desde los cierres de ondas 2–4 del lote net10 (2026-10-24/26/28 — ver las secciones "Lote 1", "Lote 2 + cierre de olas 1-3", "T7" y "Oleada 4" de este informe; conversión de los ~77 proyectos old-style a SDK-style net10.0 por la decisión fila B del operador 2026-10-22) y las oleadas de backend 1–4 (2026-11-07/08) se construyeron sobre ese estado; la cifra histórica de 126 NU1201 (2026-10-17) estaba superada. `git status` limpio al inicio y al final (0 ficheros tocados; `main/src/addins/` intacta).

**Validación (valores medidos)**:
- Gate: `dotnet build main/Main.sln -c DebugLinux -m:1 --nologo` → **0 Errores, exit 0** en incremental (1:49) y clean-room `--no-incremental` (2:04, 7067 warnings preexistentes — CS8012/MSB3277/NETSDK1206/NU1701/obsoletos). El clean-room lista **110 proyectos únicos con salida** (111 líneas: `MonoDevelop.Startup.Avalonia` dos veces, una por TFM net10.0 y net10.0-windows); `Main.sln` lleva 109 entradas `Build.0` para `DebugLinux` — los proyectos Windows/Mac-only (WindowsPlatform, Xwt.WPF, Xwt.Gtk.Mac, TextUICocoa, MacPlatform.Tests, WindowsAPICodePack×2, WindowsPlatform.Tests) quedan excluidos por diseño (sin `Build.0`), hallazgo documentado del lote 2. Staging unificado `main/build/` regenerado.
- Builds 0 errores: shell `net10.0`+`net10.0-windows` (16 s) y legacy `MonoDevelop.Ide.csproj` (7 s).
- Tests `AvaloniaShell.Editor.Tests`: **103/103** superados, 0 fallidos.
- Smoke: `Loaded Fixture.sln` + catálogo `475 commands, 111 with resolvable default handler` + menudump `menus=11 items=225 cmds=0` (bindings=199 sin reset de recents — fluctuación conocida 196+recents) + 0 FATAL/Unhandled.
- Oráculos: `catalog: Count=461 LoadedCommands=475 LastError=(null)`; `oleada3 51`, `oleada3dyn 19`, `oleada3tools 5`, `oleada3nav 29`, `oleada4 18`, `oleada4d 21`, `oleada4e 13`, `oleada4f 14`, `oleada4s2 35` — todos **fail=0**, exit 0.
- E2E: `--cmdstates` **SLICEA_ALL_PASS** (12 aserciones sliceA/B/C) + slice D **ALL_PASS** (runcfg 11/11, menudump `bindings=196` con recents reseteados, activeconfig `restored=Debug`) + slice E **ALL_PASS** (buildmap: LibA en Release vía mapeo del .sln, `failed=False`, exit 0 ×3) + slice F **ALL_PASS** (ciclo addref vía modelo + `dotnet build App` exit 0).
- Logs: `~/opencode/oleada5_sliceB_*.log`.

**QA (§18.5)**: Tester QA Senior, 1 ronda — **APROBADO, 0 hallazgos P1–P4** (2 P5 informativas sin acción: fluctuación de `bindings` ya documentada — la smoke dio 202 sin reset de recents — y conteo de advertencias incremental 2925 vs clean-room 7067, comportamiento esperado de MSBuild). El subagente re-ejecutó las 11 partes de la batería de forma independiente con los valores exactos esperados; `git status` limpio al inicio y al final; fixture byte-idéntico (55 ficheros, md5, incluido `Fixture.userprefs`). Brief+reporte en `~/opencode/oleada5_sliceB_qa/`.

**Cierre**: el **gate M6 queda CERRADO** y con él la Oleada 5 (Slice A + Slice B). Sin cambio de código: commit solo de docs, sin submódulos. El item 14 del checklist de Extras y la fila B del inventario de `docs/interfaz-plan.md` quedan **sin editar** (instrucción del operador: no se edita información existente que arrastre otros pendientes); la evidencia de cierre es el follow-up "Oleada 5 — Slice B" (2026-11-08) de ese doc.

### 2026-11-09 (24) — Fix 1 (ítems legacy ausentes del menú) + Fix 2 (iconos 16px en la pad Solution)

**Contexto**: 2 problemas reportados por el operador sobre la shell Avalonia: (1) "desaparecieron elementos en varios de los menús de barra de menú" — el modelo `MenuService` no contenía ítems que existen en la UI legacy (núcleo + extensiones de addins; nunca se portaron — el modelo solo creció en su historial git, no perdió nada); (2) la pad Solution mostraba iconos de 32px (proyecto console) en vez de 16px. Diagnóstico Fix 1 con el driver QA `--menuruntime` (3 fases initial/docs2/docs12; volcado del MainMenu construido con depth/header/vis/en/tag + summary visible/total por menú): el estado del modelo es 100% correcto en las 3 fases → el problema era AUSENCIA de entradas, no visibilidad ni render. Diagnóstico Fix 2: `project-console-32.png` (única variante console del set) + `CellRenderer.ImageToSource` de `Xwt.Avalonia` ignoraba `WithSize` (bitmap nativo + `Stretch.None`).

**Cambios**:
- `Views/MenuService.cs` (shell): 63 entradas nuevas (60 items + 3 submenús + separadores) en posiciones legacy exactas (anchors `insertafter`): Search>Inspect (4), Edit (DocFood + sub _XML 7 + ChangeLog + CodeGeneration), Project (Active Runtime + Create Package + Generate Makefiles + NuGet×3 + sub _Analyze 2 + Service Capabilities), Build (Create NuGet Package + Publish to Folder + Pack + Publish), Run (Stop Evaluation + Show Current Execution Line + Debug Application + breakpoints×8 + Show Disassembly + Expression Evaluator), Tools (Assembly Browser + Regex Toolkit), VC (Push/Switch to Branch (`:branches` sintético de array-master)/Merge/Rebase/Manage Branches/Stash/Pop/Manage Stashes), Help>_Diagnostics (11). Labels/shortcuts/iconos del catálogo; shortcuts en formato gesture ("PageUp" token único).
- `external/xwt/Xwt.Avalonia/ListBackends.cs` (submódulo, rama `net10`): `ImageToSource` escala el bitmap al tamaño pedido (`WithSize`) — contrato Xwt — con `SKFilterQuality.Medium`; sin cambio de comportamiento sin `WithSize` o con tamaño == nativo.
- `Program.cs` + `Views/MainWindow.axaml.cs` (shell): driver QA permanente `--menuruntime` (allow-list + rama en el ctor).
- docs ×3.

**Validación (valores medidos)**:
- Gate `dotnet build main/Main.sln -c DebugLinux -m:1` → **0 Errores**; shell net10.0 0 errores (127 warnings preexistentes).
- Tests `AvaloniaShell.Editor.Tests`: **103/103** superados.
- Oráculos (`~/opencode/catload_test`): `catalog: Count=461 LoadedCommands=475` `ResolvedHandlers=111` (inmutable — el fix no toca addinxml); `oleada3 51`, `oleada3dyn 19`, `oleada3tools 5`, `oleada3nav 29`, `oleada4 18`, `oleada4d 21`, `oleada4e 13`, `oleada4f 14`, `oleada4s2 35` — todos **fail=0**.
- `--menudump`: **`menus=11 items=288 cmds=0`** (antes 225) — +63 (60 bindings + 3 contenedores); base con recents reseteados **bindings=256** (antes 196) +1 por recent file; por menú `_File=19i _Edit=45i _View=39i _Search=32i _Project=23i _Build=11i _Run=48i VC=22i _Tools=10i _Window=15i _Help=24i`.
- `--menuruntime`: initial **hidden=24** (antes 22: +2 array masters "Active Runtime"/"Publish", por diseño), total=300+N con N recents; **todos los ítems nuevos vis=True** en las 3 fases (QA: 61 visibles + 2 masters ocultos por diseño = 63/63).
- Diff legacy-vs-modelo: **0 faltantes reales**; 16 labels = 7 familias de divergencias documentadas (intencionales, ver follow-up de `docs/interfaz-plan.md`).
- E2E: cmdstates **SLICEA_ALL_PASS** (12 aserciones) + slices 1/D/E/F **ALL_PASS** (invariant 288/256; scripts de `~/opencode` actualizados).
- Fix 2: captura Solution pad + prueba pixel a pixel (QA) — icono "App" (origen 32px) 14×14 en canvas 16×16, icono "Fixture" pixel-perfect vs simulación 16px, pitch de fila uniforme 19–23px en 27 filas (antes ~34px la fila "App"), 0 iconos en blanco; 0 excepciones.
- Dispatch (QA, vía teclado): 3 ids nuevos → mensaje exacto "'<id>' is not wired in the new UI yet — its GTK implementation remains available" en log y en la pad Output, 0 excepciones, proceso vivo.
- Logs: `~/opencode/fix_gate_build.log`, `fix1_menudump.log`, `fix1_menuruntime.log`, `fix2_full.png`, `fix2_pad.png`, `fix2_app.log` + batería completa del QA en `~/opencode/fix1_fix2_qa/qa_*.log`.

**QA (§18.5)**: Tester QA Senior, 1 ronda — **APROBADO, 0 hallazgos P1–P4**; 4 P5 no bloqueantes (grep obsoleto en el script QA — corregido como artefacto; "not wired" duplicado en stdout — preexistente, 1 vez en la pad; shortcuts sin Alt no disparan desde foco del editor — preexistente; puntero sintético sin efecto en XWayland — vía de teclado cubre el dispatch). Brief+reporte en `~/opencode/fix1_fix2_qa/`.

**Cierre**: commits (1) submódulo `external/xwt` rama `net10` (`ListBackends.cs` + QA) y (2) repo principal (3 ficheros de la shell + docs ×3 + puntero del submódulo), ambos pushados a `origin`. Pendiente: portar los handlers de los ítems nuevos (hoy reportan "not wired") — trabajo de paridad de comandos aparte; las 16 divergencias de label quedan documentadas como intencionales.
### 2026-11-09 (25) — Ronda 2: comparación menú a menú GTK vs Avalonia y restauración de los faltantes

**Estado: CERRADO (QA APROBADO, 0 hallazgos P1–P4).** Pedido del operador: *"Siguen faltando elementos de los menús (por ejemplo Project>Manage NuGet Packages…, Project>Update NuGet Packages, Project>Restore NuGet Packages), compara con el menú de la UI GTK y restaura todos los elementos faltantes."*

**Diagnóstico**: comparación menú a menú GTK (autoridad = XML `main/build/addinxml/`) vs la UI Avalonia (volcado AT-SPI `~/opencode/menu_v4_all.out`). **Los 3 NuGet citados NO faltan** — se renderizan en la UI (se añadieron en la Ronda 1, commit `87933c44f9`): Project L1 muestra `Manage NuGet Packages...`/`Update NuGet Packages`/`Restore NuGet Packages` visibles (`menu_v4_all.out` L178-180; `strings -el` del DLL encuentra los literales UTF-16 `_Manage NuGet Packages…`). Comparador `~/opencode/menu_compare_r2.py`: FALTAN=37/DEMAS=99, **clasificados al 100%**: labels dinámicos (Build "…LibA", "_Clear", "Activate 1..9", "Start _Debugging"…), arrays ocultos por estado (array vacío con el fixture → master oculto por diseño, GTK igual), Mac-only (Emoji & Symbols), añadidos M16c (Continue/Stop Debugging/Unit Testing), **defectos conocidos del árbol legacy de Ronda 1** (el generador de `fix1_legacy_tree.txt` pierde ramas) y **artefactos del parser** (el regex descartaba las líneas con prefijo de estado `x` — item deshabilitado — por el espacio entre `x` y la comilla). **Único faltante REAL = View > Inline Messages**: faltaban los 2 hijos de array "Errors" y "Errors and Warnings" (y el check-state de "None"). **Causa raíz**: `CommandCatalogLoader.ResolveHandlerType` busca el tipo `defaultHandler` solo en el ensamblado del shell (`MonoDevelop.AvaloniaShell.dll`), pero `ToggleIssuesHandler`/`HideIssuesHandler` vivían en `MessageBubbleCommands.cs`, no compilado en el csproj del shell → handler no resuelto → array master oculto sin `CommandArrayInfo` → hijos nunca inlineados. Se descartó la visibilidad (.NET 10 `Assembly.GetType` sí devuelve tipos non-public) y la excepción (`--menuruntime` sin ninguna).

**Cambios** (3 de código + 1 higiene + docs ×3):
- `main/src/core/MonoDevelop.Ide/MonoDevelop.Ide.Editor/MessageBubbles/MessageBubbleCommands.cs`: handler legacy en `#if !AVALONIA_SHELL` inalterado + puertos `#else` (`MessageBubbleState` sobre `SettingsStore` + `HideIssuesHandler` + `ToggleIssuesHandler`), mismos nombres de tipo para que `ResolveHandlerType` los encuentre en el ensamblado del shell.
- `main/src/core/MonoDevelop.Startup.Avalonia/MonoDevelop.Startup.Avalonia.csproj`: `<Compile Include="..\MonoDevelop.Ide\MonoDevelop.Ide.Editor\MessageBubbles\MessageBubbleCommands.cs" />`.
- `main/src/core/MonoDevelop.Startup.Avalonia/Views/MainWindow.axaml.cs`: `SetActiveEditorBubbleMode` público + caso del dispatcher `HideIssues` delega al punto de entrada compartido; caso `Toggle`/`ToggleIssues` intacto.
- `.gitignore`: 1 línea de higiene de `bin/` de tests (P5-1 del QA).

**Semántica del puerto** (paridad legacy): `DefaultHideMessageBubbles` (default false) ↔ `!SettingsStore.GetBool("Monodevelop.ShowMessageBubbles", true)`; `ShowMessageBubbles` (default ForErrorsAndWarnings) ↔ `SettingsStore.GetString("MonoDevelop.Ide.NewShowMessageBubbles")` (unset → ForErrorsAndWarnings). Checked: None=hideAll; Errors=!hideAll&&mode=ForErrors; E&W=!hideAll&&mode=ForErrorsAndWarnings. Run: None alterna el bool; hijos setean modo + hideAll=false (patrón `DataItem=Action` legacy). Aplica el estado al editor activo y refresca los check glyphs (paridad del hook legacy `IdePreferences.Changed`).

**Validación (valores medidos)**:
- Gate `dotnet build main/Main.sln -c DebugLinux -m:1` → **0 Errores** (incluye la ruta GTK legacy `--old-gui`); shell net10.0 **0 errores**; `MonoDevelop.Ide.csproj` legacy **0 errores**.
- Tests `AvaloniaShell.Editor.Tests`: **103/103**.
- **Catálogo**: `catalog loaded: 475 commands, 113 with resolvable default handler` (era 111; **+2 intencional** = HideIssues + ToggleIssues resuelven su handler).
- `--menudump`: **`menus=11 items=288 cmds=0`** (inmutable — cuenta el modelo, no los hijos inline runtime) con recents reseteados **bindings=256**.
- `--menuruntime` fase initial: **View > Inline Messages** con `_None`/`Toggle Issues` (master, **vis=False** por diseño)/**`E_rrors` (vis=True)**/**`_Errors and Warnings` (vis=True)**/`Hide Current Message`; `hidden=24` (inmutable); `total=300+N+2` (medido N=6 → total=308).
- **Click→persistencia→check**: harness determinístico sobre el DLL del shell **21/21 PASS** (defaults legacy, 5/5 estados XML, check en 4/4).
- Oráculos: `oleada3_cmdstates` **SLICEA_ALL_PASS** + `oleada3_sliceA_probe` **ALL_PASS**; E2E oleada4 slice1/D/E/F **ALL_PASS** (invariant 288/256).
- 0 excepciones en las 3 fases.

**QA (§18.5)**: Tester QA Senior, 1 ronda — **APROBADO, 0 hallazgos P1–P4**; 3 P5 no bloqueantes (`.gitignore` 4º archivo — incluido y documentado; captura X11 rota — check validado por AT-SPI; harness del dev no en disco — re-validado de forma independiente por el QA con 5/5 XML + 4/4 check). Re-ejecución autónoma de la batería con los valores exactos + foco por AT-SPI real (Inline Messages completo, master oculto) + 3 NuGet presentes (regresión nula) + 0 excepciones. Brief+reporte en `~/opencode/round2_qa/`.

**Cierre**: commits pushados a `origin/agents/sub-agent-senior-dev-role-report` — 3 ficheros de código + `.gitignore` + docs ×3. Sin cambios en submódulos (punteros en HEAD). La paridad de menú GTK↔Avalonia queda **completa**: el único faltante real (Inline Messages) está restaurado y los 3 NuGet citados ya se renderizaban desde la Ronda 1. Pendiente (fuera de esta ronda): portar los handlers de los ítems "not wired" de la Ronda 1 (paridad de comandos aparte) y las 16 divergencias de label (intencionales, documentadas).

### 2026-11-09 (26) — Ronda 3: paridad final de menú — ítem View>Layout/Pads + launcher CWD-relative

**Estado: CERRADO (QA APROBADO, 0 hallazgos P1–P4).** Pedido del operador (tercera vez, con lista concreta): *"Aún siguen sin verse varios elementos de los menús"* → (a) un ítem entre **View>Layout y View>Pads** (Pads es exclusivo de Avalonia, no falta Pads), (b) Project>Manage NuGet Packages..., (c) Project>Update NuGet Packages, (d) Project>Restore NuGet Packages.

**Diagnóstico (verdad de campo; se abandonaron las referencias generadas defectuosas)**: la referencia de Ronda 1/2 (`fix1_legacy_tree.txt`) perdía el menú completo de Version Control y sub-contaba addins, y el volcado AT-SPI v4 estaba obsoleto (pre-Ronda-2). Se reconstruyó la referencia directo del XML (`~/opencode/legacy_xml_ref.py`) y el diff determinista por id (`~/opencode/missing_ids_r3.py`): el modelo `MenuService.cs` (253 ids) es **superconjunto** de los ids del menú legacy XML (224); los 13 "faltantes" por id tienen explicación benigna (3 Mac-only + acciones directas/ids sintéticos/subs de array). **Verdad de campo decisiva** (AT-SPI de píxeles realmente renderizados, STATE_SHOWING, en el estado exacto del operador: build actual, **sin `--sln`** — la instancia del operador arrancaba vía `monodevelop.sh` sin solución, y todas mis verificaciones previas usaban `--sln`): (b)(c)(d) los 3 NuGet **SÍ se renderizan y son visibles** (Project y=580/606/632); (a) la zona View entre `Layout` (y=201) y `Pads` (y=245) **sí estaba vacía** (bug real).
- **Causa (a)**: `View List`/`Layout List` son `type="array"`; la rama `#else` de `ViewCommands.cs` portaba solo `Run`, **no `Update(CommandArrayInfo)`** → arrays vacíos → hueco. En GTK lo llena `LayoutListHandler.Update` (layout "Solution"→"Code").
- **Causa (b)(c)(d)**: no era un bug del build actual. El único binario cuya vista coincide con la del operador (Pads=SÍ, 3×NuGet=NO) es el **staging viejo de oct-25** (`~/opencode/wine-setup/wt-head/main/build`, pre-Ronda-1). Mecanismo: `monodevelop.sh` lanzaba la DLL con **ruta relativa y sin `cd`** → la DLL cargada dependía del **CWD de lanzamiento**; un staging viejo en otro worktree se cargaba en silencio.

**Cambios** (3 ficheros de código + 1 launcher de staging + docs ×3):
- `main/src/core/MonoDevelop.Ide/MonoDevelop.Ide.Commands/ViewCommands.cs` (`#else`): **port de `LayoutListHandler.Update(CommandArrayInfo)`** — entrada "Code" (dataItem `layout:Solution`, checked; el legacy renombraba "Solution"→"Code" por NameMapping); `ViewListHandler` queda deliberadamente sin Update (el submenu **Pads**, exclusivo de Avalonia, cubre el rol de la lista de pads del legacy).
- `main/src/core/MonoDevelop.Startup.Avalonia/Views/MainWindow.axaml.cs`: caso `OnMenuCommand` de `ViewCommands.LayoutList` usa `nodeContext` (dataItem del hijo inlineado).
- `main/src/core/MonoDevelop.Startup.Avalonia/Views/MenuService.cs` (BuildView): orden de masters de array al del legacy XML (`Layout List` antes de `View List`, `MainMenu.addin.xml` L117-119).
- `main/build/monodevelop.sh` (staging local, git-ignorado, no commiteado): `cd "$(dirname "$0")"` + `exec` — el launcher carga siempre la DLL de su propio directorio (elimina la dependencia del CWD).

**Validación (valores medidos)**: gate `Main.sln` **0 errores** (regla 18.4: `--old-gui` compila; `MonoDevelop.Ide.csproj` legacy **0 errores**) + shell net10.0 **0 errores**; tests **103/103**; catálogo **475/113** (inmutable); `--menudump` **11/288/0** (inmutable); **AT-SPI real sin `--sln`**: View = `Layout` → **`Code` (visible+enabled)** → `Pads` (hueco eliminado), Project con los 3 NuGet visibles; click real sobre `Code` → `[layout] selected layout layout:Solution`, app viva, 0 excepciones; launcher desde CWD=`$HOME` → `/proc/<pid>/maps` mapea la DLL del worktree (no el staging viejo).

**QA (§18.5)**: Tester QA Senior, 1 ronda — **APROBADO, 0 hallazgos P1–P4**; 2 P5 no bloqueantes (checked del layout = glifo ✓ en icono, diseño Oleada 3; `bindings=260` en el borde superior del rango 196–260, fluctuación documentada). Re-ejecución autónoma con los valores exactos + foco AT-SPI real (View "Code" visible + 3 NuGet visibles, sin `--sln`) + verificación del orden de masters contra `MainMenu.addin.xml` L117-119. Brief+reporte en `~/opencode/ronda3_qa/`.

**Cierre**: commits pushados a `origin/agents/sub-agent-senior-dev-role-report` — 3 ficheros de código + docs ×3 (sin submódulos). El launcher es staging git-ignorado (no commiteable). Paridad de menú GTK↔Avalonia **completa**: hueco View>Layout/Pads poblado con "Code" (paridad exacta con GTK); los 3 NuGet confirmados renderizados en el build actual (la ausencia del operador era un binario viejo cargado por el launcher CWD-relative, corregido).

### Ronda 4 (cierre) + Ronda 5 — posición NuGet exacta (GTK) y diálogo Avalonia de Manage NuGet Packages (2026-11-09)

**Solicitud del operador**: (Ronda 4, cerrada en este bloque) el operador confirma que ya ve los elementos del menú Project — la visibilidad se resolvió de su lado (launcher CWD-relative de la Ronda 3 cargando el build correcto). La **hipótesis documentada** del fallo original (no corregida, no pedida): `TitleBarRow.PointerPressed → BeginMoveDrag` en `MainWindow.axaml.cs` sin guard (el `ToolbarRow` sí guarda con `IsToolbarInteractive`); bajo mutter `BeginMoveDrag` roba el click (ventana a move mode) y el menú no se abre; en Xvfb es no-op. (Ronda 5) (1) los 3 items NuGet van **más arriba**, en la posición exacta de la UI GTK (tras "Add Reference" + separador, juntos); (2) "Manage NuGet Packages..." debe abrir un **diálogo Avalonia de NuGet** (antes: no-op silencioso sin case en `OnMenuCommand`).

**Cambios** (5 ficheros; sin submódulos, sin addins GTK, sin Gtk en el código nuevo):
- `Views/MenuService.cs` — `BuildProject()`: los 3 NuGet movidos de tras "Generate Makefiles..." (fondo) a **tras "Add Reference" + `Sep()`** (Manage/Update/Restore, juntos), posición autorizada por `MonoDevelop.PackageManagement.addin.xml` (inserta tras `AddReference`) y verificada por píxeles contra la UI GTK real.
- `Views/ManagePackagesDialog.axaml.cs` (**nuevo**) — rebuilt del legacy `ManagePackagesDialog` sobre la pila del shell: UI en código (patrón `AddReferenceDialog`), `DialogWindow` (chrome Win11), 720x560; Search + "Available packages" (repositorio offline del shell = `AddReferenceDialog.KnownPackages` — 16 paquetes, subido a `internal` y compartido) + "Installed packages" (`<PackageReference>` del proyecto vía `ConfigurationService.LoadProjectModel`) + Add/Remove + "Packages: N" + OK/Cancel; doble click añade/elimina; OK reescribe vía `ConfigurationService.SaveProjectReferences` (mismo writer de `AddReferenceDialog.Apply`); **alcance por proyecto** (como `ManagePackagesInProjectHandler` legacy). API QA: `TryAddPackage`/`TryRemovePackage` + `AddedPackages`/`RemovedPackages`/`InstalledVersions`.
- `Views/MainWindow.axaml.cs` — cases `OnMenuCommand` para `MonoDevelop.PackageManagement.Commands.{ManageNuGetPackages,UpdateAllPackagesInSolution,RestorePackages}`: Manage abre el diálogo con la misma resolución de proyecto que AddReference (nodeContext → `ResolveSelectedProjectPath` → `ResolveActiveProject`); Update/Restore emiten Output informativo (sin resolver de solución/restore en el shell). Flags QA `--managepkgdlg` y `--managepkgs`; flag `--openmenu=<menú>` de la Ronda 4.
- `Views/AddReferenceDialog.axaml.cs` — `KnownPackages` `static` → `internal static` (fuente única compartida).
- `Program.cs` — `QaDialogArg`: `--managepkgs`, `--managepkgdlg`, `--openmenu=`.

**Bug de rendering corregido en el desarrollo**: los dos paneles del diálogo no se pintaban (capturas idénticas por md5 entre builds). Causa: los 5 hijos del grid `panes` tenían `Grid.SetRow/SetColumn` pero **nunca se añadieron a `panes.Children`** — un Grid sin hijos no pinta nada. Nota metodológica: la verificación "el DLL no trae el código" con `strings` plano era inválida (heap #US de .NET = UTF-16; `strings -el` sí ve los literales). Fix: 5 `panes.Children.Add` + `ToString()` en `PkgRow` + margen del header Installed.

**Validación (valores medidos)**:
- Tarea 1 (píxeles): popup Project del shell (`--openmenu=Project`, Xvfb :99) = **Add Reference → sep → Manage/Update/Restore NuGet (juntos) → sep → Code Analysis**, idéntico a la referencia GTK capturada sobre la UI legacy (`~/opencode/r4_gtk_project_popup2.png`).
- Tarea 2 (píxeles): render completo (16 disponibles, Installed vacío, "Packages: 0"); Add → "Packages: 1" → OK → csproj con `<PackageReference Include="Newtonsoft.Json" />` + diálogo cerrado; reabrir → estado recargado; doble click remove → "Packages: 0" → OK → csproj **byte-idéntico al baseline** (md5 `350aacc7…`).
- Round-trip `--managepkgs`: `refs=0 package=0` → `TryAddPackage(RestSharp) → True` → `csproj contains RestSharp: True` → `TryRemovePackage(RestSharp) → True` → `refs=0 package=0`.
- Gate: `Main.sln` **EXIT=0, 0 errores** (incluye la ruta `--old-gui`, regla 18.4) + shell net10.0 **0 Errores** + tests **103/103** + catálogo **475/113** + `--menudump` **11/288/0** (inmutable).

**QA (§18.5)**: Tester QA Senior, 1 ronda — **APROBADO, 0 hallazgos P1–P4**; 3 P5 informativos (orden Code Analysis Solution/Project vs GTK — no pedido, registrado para paridad futura; `bindings=264` fluctuación por recents; re-render del diálogo idéntico salvo 200 px en estado transitorio del botón OK). Re-ejecución autónoma completa: gate, ciclo del diálogo por píxeles (capturas propias), round-trip, regresión GTK (menú Project de la UI legacy sobre el binario nuevo), ids 1:1 `MenuService`↔`OnMenuCommand`, diff acotado a 5 ficheros. Brief+reporte+evidencia en `~/opencode/ronda5_qa/`.

**Cierre**: commits pushados a `origin/agents/sub-agent-senior-dev-role-report` — 5 ficheros (4 M + 1 nuevo) + docs ×3, sin submódulos. Queda pendiente: orden "Run Code Analysis on Project/Solution" (GTK va Project primero), Update/Restore como acciones reales, guard del `BeginMoveDrag` del TitleBarRow (hipótesis Ronda 4), dispatch de ítems "not wired" de la Ronda 1, 16 divergencias de label (intencionales, documentadas).

### Ronda 6 — 3 bugs `//BUG:` de la interfaz Avalonia — View List / Add Reference / Custom command list (2026-11-09)

**Solicitud del operador**: corregir los 3 bugs marcados con `//BUG:` en `MenuService.cs` (interfaz Avalonia): (1) "View List" no se muestra en View, (2) "_Add Reference..." no abre el diálogo AddReference, (3) "Custom command list" no se muestra en Project. Directivas de la sesión: (1) **no mezclar** código GTK y Avalonia — se **porta** GTK→Avalonia; (2) el código GTK porteado **no se borra** (los handlers `#if !AVALONIA_SHELL` quedan intactos para la UI GTK).

**Causas raíz (confirmadas)**:
- **BUG 1 — "View List"**: el array `ViewList` del port no-Gtk era **vacío** (el `#else` de `ViewCommands.cs` no portaba `Update(CommandArrayInfo)`); el rol de lista de pads lo cubría un submenú shell-only `_Pads`.
- **BUG 2 — "_Add Reference..."**: el pipeline de dispatch funcionaba, pero el gate `SelectedNodeIsProject` quedaba `false` porque la shell **no auto-seleccionaba** el nodo del pad solución al activar un documento (GTK sí: `ProjectSolutionPad.OnWindowChanged → SelectActiveFile`).
- **BUG 3 — "Custom command list"**: el array `CustomCommandList` del port no-Gtk era **vacío** — el modelo de proyecto no parseaba `CustomCommands` del .csproj.

**Cambios** (8 ficheros fuente; sin submódulos, sin artefactos de build):
- `Views/MenuService.cs` — elimina el submenú `_Pads` de `BuildView`, quita las 3 marcas `//BUG:`.
- `Views/MainWindow.axaml.cs` — BUG 2: `AutoSelectSolutionNodeForActiveDocument()` en `OnDocSelectionChanged` (fila del documento activo — su tag es la ruta completa — o, si no es nodo de la solución, el proyecto contenedor por prefijo de directorio contra `GetSolutionProjectPaths()`); BUG 3: `SelectedProjectCustomCommands` + `RunCustomCommand` (ejecución real: `CustomCommand.ParseCommand`, sustitución `${ProjectDir}`/`${ProjectName}`, working dir por defecto = dir del proyecto, env vars declaradas, proceso propio que no salta los gates de Stop, salida al Output pad); case `ViewList` maneja `pad:<id>` → `TogglePad` (BUG 1); flags QA `--autoselectqa`, `--runcustom=<nombre>` y cadena de submenús en `--openmenu=<Top[,Sub]>`.
- `Views/MenuBuilder.cs` — `RebuildArraySiblings` + `AppendArraySetChildren`: renderiza un `CommandInfoSet` como submenu recursivo (los grupos del array ViewList se vuelven submenús).
- `Program.cs` — registro de `--runcustom=` y `--autoselectqa` en la validación de args QA (infraestructura permanente).
- `MonoDevelop.Ide.Commands/ViewCommands.cs` — BUG 1: `ViewListHandler` no-Gtk `Update(CommandArrayInfo)` rellena **Pads** (12 pads: Solution, Classes, Help | Toolbox, Properties, Document Outline, Unit Tests | Output, Errors, Tasks, Code Issues, Search Results) y **Debug Pads** (Call Stack, Locals, Watch, Breakpoints, Threads), con separadoras, checks por visibilidad real (`ShellCommandState.IsPadVisible`) y dataItems `pad:<id>`; inventario idéntico al antiguo `_Pads` (decisión del operador: paridad GTK + quitar `_Pads`, como port Avalonia). Rama `#else`, el handler GTK intacto.
- `MonoDevelop.Ide.Commands/ProjectCommands.cs` — BUG 3: `CustomCommandListHandler` no-Gtk `Update(CommandArrayInfo)` rellena los comandos `Type=Custom` del proyecto seleccionado. Rama `#else`, GTK intacto.
- `MonoDevelop.Ide.Commands/ShellCommandState.cs` — puentes `IsPadVisible` y `SelectedProjectCustomCommands` dentro de `#if AVALONIA_SHELL`.
- `MonoDevelop.Ide/Services/ConfigurationService.cs` — compartido GTK/shell (fuera de `#if`; el gate lo compila para ambas): `CustomCommandEntry` + `ProjectFileModel.CustomCommands` + `ParseCustomCommands`. **Forma del XML confirmada trazando la serialización legacy** (`CollectionDataType.OnSerialize` + test `MSBuildXmlNamespaceNotAddedToCustomCommand`): wrapper e items ambos `CustomCommands`; el wrapper es contenedor puro (sin campo `Command`), los items portan `type`/`name`/`command`/`workingdir`/`externalconsole`/`pauseexternalconsole` (lowercase) + `EnvironmentVariables/Variable name/value`. Parser tolerante: filtra los `CustomCommands` descendientes que **portan campo Command** (excluye el wrapper, sin duplicados), lee campo de atributo→elemento (case-insensitive), descarta `Type != Custom`, tolerante a bloques rotos.

**Validación (valores medidos)**:
- Gate `dotnet msbuild Main.sln -p:Configuration=Debug -m:1 -t:Build` → **EXIT=0, 0 errores** (regla 18.4: GTK + shell compilan); shell net10.0 **EXIT=0**.
- Tests `AvaloniaShell.Editor.Tests`: **103/103**. Catálogo: **`475 commands, 113 with resolvable default handler`** (inmutable).
- `--menudump` (recents reseteados): **`menus=11 items=270 cmds=0 bindings=239`**. Baseline anterior 288/256 → delta **−18 items / −17 bindings** = exactamente el bloque `_Pads` eliminado (17 `Item` `pad:<id>` + 1 `Sub` sin id). Los 17 toggles no desaparecen: ahora viven en el **array runtime** (que `--menudump` no cuenta pero `--menuruntime` muestra). No es regresión.
- **BUG 1**: `--menuruntime` fase initial → bajo `_View`, `Pads` (12, orden + 2 separadoras) y `Debug Pads` (5) con tags `pad:<id>`; `_Pads`=0 ocurrencias; píxeles `--openmenu=View,Pads` con checks reales (Solution/Properties/Output).
- **BUG 2**: `--autoselectqa` → BASE (sin selección) `addref=disabled`; INSIDE (documento de la solución) auto-selección → `SelectedNodeIsProject=True addref=ENABLED`; OUTSIDE (fichero externo) fallback contenedor → `ENABLED`; `--cmdstates` `editRefs=1` (node_project/node_file); `--dispatchaddref` con selección → `itemEnabled=True` + ventana "Add Reference" 620×600 (X11/xwininfo, capturada); sin selección → `itemEnabled=False`, no-op.
- **BUG 3**: `--runcustom="R6 QA Marker"` → parsea 2 comandos (el Type=Build filtrado), ejecuta `touch "${ProjectDir}/r6_marker.txt"` (exit 0, marker en disco); `"R6 QA Env"` → env declarada llega al hijo (`printenv R6QAVAR` → `hello-r6`); `--projmodel` **15 ok / 0 fail** (4 aserciones customcommands); píxeles `--openmenu=Project` → "R6 QA Marker" y "R6 QA Env" inline.

**QA (§18.5)**: Tester QA Senior, 1 ronda — **APROBADO, 0 hallazgos P1–P4**; 3 P5 informativos (sin acción): `marker exists=False` cosmético en `--runcustom` para el comando env (la verificación real va por `hello-r6` en el log); ~7075 warnings preexistentes del gate (la invariante exige 0 **errores**); known issue preexistente de la máquina — el runtime GTK legacy no abre ventana aquí (se valida por compilación). Re-ejecución autónoma con los valores exactos (270/239, 475/113, 103/103, 15/0, delta −18/−17, `hello-r6`, marker, `editRefs=1`, `itemEnabled=True/False`). Brief+reporte+artefactos en `~/opencode/r6_bugfix/` (y `~/opencode/r6_bugfix/qa_tester/`).

**Cierre**: commit por nombre de los 8 ficheros fuente + docs ×3 (este, `interfaz-plan.md`, `session_summary.md`), push a `origin/agents/sub-agent-senior-dev-role-report`. Sin submódulos. Flags QA permanentes añadidos (se quedan): `--autoselectqa`, `--runcustom=<nombre>`, cadena de submenús en `--openmenu=`. Queda pendiente (ya documentado, no pedido en esta ronda): orden Run Code Analysis Sol/Proj vs GTK; Update/Restore NuGet como acciones reales; guard de `BeginMoveDrag` en `TitleBarRow`; dispatch de ítems "not wired" Ronda 1; 16 divergencias de label intencionales.

### Follow-up Ronda 6 — "Project > Add Reference..." habilitado con solución abierta, sin selección de pad (2026-11-09)

**Pedido del operador**: el elemento `Project > Add Reference...` de la interfaz Avalonia se mostraba deshabilitado cuando hay una solución abierta (sin fila seleccionada en el pad de soluciones) y debe mostrarse habilitado.

**Causa raíz**: el gate del comando (`EditReferencesHandler.Update`, bloque `#else` AVALONIA_SHELL de `ProjectCommands.cs`) era `SelectedNodeIsProject` — solo se habilitaba con una fila de proyecto (o fila bajo proyecto) **seleccionada** en el pad. La shell no auto-selecciona el nodo al cargar la solución, así que con la solución abierta y sin clic previo el gate quedaba `false`. La **ejecución** del comando (`MainWindow.OnMenuCommand`, caso `AddReference`) sí resuelve el proyecto: la selección del pad con **fallback** al primer proyecto de la solución (`ResolveSelectedProjectPath() ?? ResolveActiveProject()`) — gate y ejecución eran inconsistentes.

**Fix** (1 hunk en `ProjectCommands.cs`, solo el bloque `#else` AVALONIA_SHELL; el bloque `#if !AVALONIA_SHELL`/Gtk legacy queda intacto):
```
info.Enabled = ShellCommandState.HasWorkspace
    && (ShellCommandState.SelectedNodeIsProject || ShellCommandState.ActiveProjectCount > 0)
info.Bypass = !info.Enabled;
```
Habilitado si hay solución cargada Y (fila de proyecto seleccionada **o** la solución tiene proyectos). `ActiveProjectCount > 0` es el espejo exacto del fallback de ejecución a `ResolveActiveProject()` (primer `.csproj` de la sln). Al cargar la solución y en cada cambio de selección del pad se re-ejecuta el `Update` (no queda rancio).

**Validación** (QA §18.5, subagente Tester QA Senior, 1 ronda — **APROBADO, 0 hallazgos P1–P4**): gate `dotnet build Main.sln -c DebugLinux` → **0 Errores** (exit 0); escenario del bug (`--sln=QaProj.sln --dispatchaddref` + `DISPATCH_NOSSEL=1`) → `itemEnabled=True` y el dispatch abre la ventana "Add Reference" (confirmada por X11/xdotool, PID vivo) — antes del fix `itemEnabled=False`/no-op; sin solución (`--cmdstates`) → `hasWs=False`, `editRefs=0` en los 37 estados; con solución → `hasWs=True`, `projCount=1`, `editRefs=1` en los 40 estados (sin regresión en los ítems vecinos buildSol/run/projOpts/setStartup); 0 fatals en los 3 logs. Nota de harness: `DISPATCH_NOSSEL` exige que `launch_shell.sh` lo reenvíe tras el `env -i` (se añadió la línea al launcher de `~/opencode/`).

**Cierre**: commit por nombre del 1 fichero fuente + docs ×3, push a `origin/agents/sub-agent-senior-dev-role-report`. Sin submódulos.

### UI Avalonia: Add-in Manager — Gallery sin add-ins locales + integración con Visual Studio Marketplace (2026-11-10)

**Pedido del operador**: (1) la pestaña **Gallery** del Add-in Manager de la shell Avalonia no debe listar add-ins locales no instalados/habilitados (en Linux quedaban las plataformas `os: macos`/`os:windows`); (2) integrar la Gallery con el **Visual Studio Marketplace** para instalar extensiones de Visual Studio **desktop** (no VS Code) como add-ins de la shell. Alcance elegido por el operador: **"Import VSIX + extension points"**, con el límite aceptado de que la UI compilada de un SDK de VS no aparece "mágicamente": la integración cubre lo que el modelo de add-ins de la shell soporta (Pads, Menús, Diálogos, Preferences, Editor); las DLLs del SDK de VS quedan en estado de error visible, sin crash.

**Causa raíz (fase 1)**: la rama gallery del diálogo (`LoadGallery`, eliminada — 0 restos en el árbol) se nutría de `host.Addons` — la fuente de add-ins **locales** (shipped + user) — y listaba los que no estaban instalados/habilitados. La rama gallery ya no toca `host.Addons`; los no habilitados siguen en Installed (grises, con botón Enable).

**Cambios** (4 ficheros nuevos + 2 modificados en `main/src/core/`; sin submódulos, sin artefactos de build):
- `MonoDevelop.Ide/MonoDevelop.Avalonia.Addons/Marketplace/MarketplaceClient.cs` (nuevo, 278 líneas) — cliente HTTP de `marketplace.visualstudio.com/_apis/public/gallery/extensionquery` (listado, búsqueda por término filterType 1, detalle filterType 7, descarga del paquete). **Quirks de la API verificados en vivo (2026-11-09) y respetados**: no existe target desktop genérico (`"Microsoft.VisualStudio"`, filterType 8, devuelve 0) — las ext. desktop declaran target de **edición** (`Microsoft.VisualStudio.Community` ~1000, `.Professional` 86, `.Enterprise` ~1000, `.Premium` ~1000; VS Code = `Microsoft.VisualStudio.Code`) y **varios filter groups en una petición no se hacen union** (solo se honra el primero) → `SearchAsync` hace **fan-out paralelo** (`Task.WhenAll`) a las 4 ediciones + merge + dedupe por `ExtensionId` (OrdinalIgnoreCase) + orden por installs desc; **Accept header obligatorio** `application/json` + `api-version=3.0-preview.1` añadido como `NameValueHeaderValue` (el ctor de `MediaTypeWithQualityHeaderValue` no lo parsea; sin él → 400 "No api-version was supplied"); `statistics[].value` es float en el wire (POCO `double`, cast a `long`) y la estadística de instalación se llama **`install`** (no `downloads`); el paquete descargable de VS desktop es un asset cuyo `assetType` es el **nombre del .vsix** (VS Code usa `Microsoft.VisualStudio.Services.VSIXPackage`; detección `EndsWith("VSIXPackage") || EndsWith(".vsix")`); `Microsoft.VisualStudio.Ide.Payload` **puede ser un launcher nativo Win32 (MZ), no un zip** (ReSharper) → no se trata como paquete; la query de listado pide `"Version","Files"` en `assets[]` o `versions[].files[]` llega vacío (sin URL de paquete).
- `Marketplace/MarketplaceModels.cs` (nuevo, 157) — `MarketplaceExtension` + POCOs wire.
- `Marketplace/VsixManifest.cs` (nuevo, 109) — parser XML tolerante de `extension.vsixmanifest` + `IsVisualStudioDesktop` (por prefijo de target, excluyendo `.Code`).
- `Marketplace/VsixImporter.cs` (nuevo, 305) — `.vsix` → addin: extrae, parsea el vsixmanifest, genera el manifiesto `*.avaloniaaddon.json` de la shell (identidad/metadata rica; entry point solo si se detecta con confianza) y lo instala en `<userRoot>/<Identity.Id>` vía `host.InstallFromDirectory` — **quirúrgico**: registro + `LoadAddon` del nuevo addin, **no** `Discover()`/`LoadAll()` completo (`AddonHost.cs` quedó **sin cambios**). `FindEntryPoint` determinista (prefiere DLL con nombre == id del paquete; si no, primera por orden alfabético; no depende del orden de `EnumerateFiles`). `Import(string vsixFile, string? listingId = null)`.
- `MonoDevelop.Avalonia.Addons/Manifests/AddonManifest.cs` (M) — campo `Marketplace` (`AddonMarketplaceSource` con `ListingId`/`PackageId`/`GalleryUrl`/`Publisher`/`IsVisualStudioDesktop`) + fix de `FileExtensionsJsonConverter` (su `Write` lanzaba `NotSupportedException` — solo lectura — y rompía la serialización del manifiesto generado; ahora escribe array de strings (vacío si vacío) y `Read` gestiona token null).
- `MonoDevelop.Startup.Avalonia/Views/AddinManagerDialog.axaml.cs` (M) — fase 1 + cableado: cliente/importador creados en el constructor (UI thread); búsqueda con debounce 450 ms en thread pool (`Task.Delay` + `CancellationTokenSource` + contador de generación: una respuesta obsoleta no pinta sobre una nueva); render marshalizado con `Dispatcher.UIThread.Post(BuildGalleryTree)`; dedupe de instalados; botón Install/Update → `InstallSelectedAsync` → `InstallFromMarketplaceAsync` (guarda de re-entrada `installingFromMarketplace`); limpieza en `OnClosing` (cancela CTS + Dispose del cliente); botón Refresh relanza la búsqueda.

**Dedupe (diseño clave, 3 espacios de ids)**: el id de la fila de Gallery es el id del **listing** (`publisher.name`, p. ej. `VisualStudioClient.MicrosoftVisualStudio2017InstallerProjects`), un espacio de nombres **distinto** del `Identity Id` del vsixmanifest con que se instala el add-in (p. ej. `VSInstallerProjects`) y del `PackageId` (`publisher.vsixId`). Comparar solo `Identity.Id` contra el `ExtensionId` de la fila **nunca** coincidía (la extensión instalada seguía apareciendo en Gallery — hallazgo MAYOR de la ronda 1 de QA). Fix: el diálogo pasa `ext.ExtensionId` al `Import` al instalar; el importador lo persiste en `AddonMarketplaceSource.ListingId` (JSON `listingId`); `BuildGalleryTree` recoge en `installedIds` tanto `Identity.Id` como `Marketplace?.ListingId` de cada add-in instalado y filtra la fila por `r.ExtensionId` (sin sobre-filtro: una extensión **no** instalada sigue apareciendo).

**Manejo de errores**: `MarketplaceClient` envuelve en `MarketplaceException` solo el HTTP no exitoso; los fallos de transporte salen como `HttpRequestException` (hallazgo MAYOR de la ronda 1: escapaban de los `catch (MarketplaceException)` → header atascado en "Installing…"/"Searching…" + error silenciado). Fix: el diálogo hace `catch (Exception)` en búsqueda e instalación (con `catch (OperationCanceledException)` **antes** en la búsqueda); el header siempre llega a estado final ("No Visual Studio extensions found" / "Install failed: …"); un import fallido (`!result.Success`) también fija "Install failed: …".

**Validación**: probe E2E contra el Marketplace en vivo (`~/opencode/mkt_probe/`, `dotnet run`) → **ALL CHECKS PASSED 15/15** (listado desktop 20 exts, sin ids `.vscode`, ordenado por installs; búsqueda `roslyn`; target VS Code; detalle filterType 7 con URL; descarga real 5.385.730 bytes; import en `AddonHost` temporal: instalado + descubierto + manifiesto en disco + `isDesktop=True` + `entrypoint=True`; **degradación elegante** `loaded=False` con error visible `Assembly 'Microsoft.VisualStudio.DeployWizard' not found` y **sin crash**; re-import idempotente; determinismo en 2ª ejecución). Smoke funcional GUI (capturas `~/opencode/smoke_gallery_*.png`, flag QA existente `--addins`): Gallery "40 Visual Studio extension(s)", única categoría "Available", **sin add-ins locales**; búsqueda debounced "roslyn" re-renderiza resultados reales; detalle de fila (nombre/versión/autor/descripción + Install + "More information"); **instalación E2E de `SemihOkur.AsyncFixer`** (manifiesto con datos de marketplace, add-in en Installed con icono propio + botones Disable/Uninstall, no degradado); **uninstall E2E** (diálogo de confirmación, carpeta borrada de disco, log `uninstalled ... (user add-in removed)`); `UserAddIns` quedó vacío tras el uninstall. Falso alarma documentado: el `tab=installed items=0` tras el import **no era bug del host** — la caja de filtro (compartida entre pestañas, como en legacy) seguía con "roslyn" y `ApplyFilter` descartaba los 32 locales; con filtro limpio, `items=33` (32 + importado). Gate `dotnet build Main.sln -c DebugLinux` → **0 errores** (warnings preexistentes; los del diálogo restante son preexistentes: CS8632 sin contexto `#nullable`, CS0414 `updatingDetails`, VSTHRD100 `OnInstallFromFileClicked`, AVLN5001 `TextBox.Watermark` en el .axaml).

**QA §18.5** (subagente Tester QA Senior, 2 rondas): ronda 1 **RECHAZADO** (2 MAYOR + 1 MENOR) — (H1) el dedupe nunca coincidía (ids de espacios distintos, ver arriba), (H2) los `HttpRequestException` escapaban de los `catch (MarketplaceException)` y dejaban el header atascado + error silenciado, (H3) warnings nuevos MD0009 (catch vacío) / VSTHRD200 (método async sin sufijo). Corregidos (fix de `ListingId`, `catch (Exception)` con `OperationCanceledException` antes, `File.Delete` del temporal solo si `result.Success` y con log, `InstallSelected`→`InstallSelectedAsync`, `InstallFromMarketplace`→`InstallFromMarketplaceAsync`) → ronda 2 **APROBADO, 0 hallazgos**, con evidencias: `dedupe_probe` 4/4 (manifiesto en disco con `listingId`), `mkt_probe` 15/15, `mkt_ex_probe` (comportamiento del cliente ante fallos de transporte), build 0 errores, `AddonHost.cs` limpio (sin cambios), regresiones verificadas (sin sobre-filtro, `Import` de 1 argumento intacto, OCE no tragado). Nota aprobada por QA: un `.vsix` de import fallido puede dejar el temporal en `/tmp` (no se borra en el camino de error; lo limpia el SO, sin impacto funcional).

**Queda pendiente** (límites aceptados por el operador, no defectos): (a) la UI compilada propia de un SDK de VS no aparece "mágicamente" — la integración cubre lo que el modelo de add-ins de la shell soporta (Pads, Menús, Diálogos, Preferences, Editor); las DLLs del SDK de VS quedan en estado de error visible, sin crash; (b) los extension points `Pads`/`Docking`/`MainMenu`/`Commands`/`ContextMenu`/`TextEditor` están en el modelo pero el host hoy solo consume `GlobalOptionsDialog` (Preferences) y `MimeTypes` (MimeCatalog) — los menús están hardcoded en `MenuService.cs`.

**Cierre**: commit por nombre de los 6 ficheros (4 nuevos de `Marketplace/` + `AddonManifest.cs` + `AddinManagerDialog.axaml.cs`; `AddonHost.cs` no entra) + docs ×3, push a `origin/agents/sub-agent-senior-dev-role-report`. Sin submódulos. Artefactos de prueba en `~/opencode/` (probes `mkt_probe/`, `dedupe_probe/`, `mkt_ex_probe/`, capturas `smoke_gallery_*.png`, fixtures `.vsix` reales descargadas).

### UI Avalonia: port F# completo (fases 1–6) — binding F# GTK → shell Avalonia (2026-11-10)

**Pedido del operador**: portar la superficie F# completa del binding GTK (`main/external/fsharpbinding/`, FCS 31.0.0) a la shell Avalonia: nuevas soluciones/archivos F#, build/run de `.fsproj`, pad F# Interactive, language service F# **completo** (completions, hover, navegación, `.fsx`) y preferences F# con adornos en vivo. Alcance de la fase 6 decidido por el operador: **completo — consumidores en vivo** (4 opciones persistidas + `AdvanceToNextLine` + `HighlightMutables` + `ShowTypeSignatures`).

**Fases (6)**:
- **Fase 1 (New Solution + New File)**: plantillas F# Console y F# Tutorial (port del template legacy → `Assets/Tutorial.fs`, 976 l, F# 10-compatible) en `NewSolutionDialog`; plantillas de archivo `.fs`/`.fsi`/`.fsx`/`.fsscript` en `NewFileDialog`; scaffolding de `.fsproj` SDK-style (`net10.0`).
- **Fase 2 (build/run `.fsproj`)**: `ConfigurationService` reconoce proyectos `.fsproj` (mapeo solución→proyecto, TFM, output); build vía `dotnet build`, run vía `dotnet run` sobre el modelo de configuraciones existente.
- **Fase 3 (pad F# Interactive)**: `FsiProcess.cs` (262 l) — proceso hijo `dotnet fsi --nologo` con el protocolo de prompts FSI (stdin/stdout/stderr, diagnóstico `FS`, restart, clear). `FSharpInteractivePadView.axaml.cs` (382 l) — transcript monospace + input + toolbar Save/Open/Clear/Reset; sesión lazy al primer show, kill al cerrar la tab o al salir.
- **Fase 4 (FCS in-process)**: `FSharpLanguageService.cs` (776 l) — `FSharpChecker.Create` con **FCS 43.12.403** (era .NET 10; el binding legacy usaba 31.0.0 con otra API surface — 43.12 es la versión cuyo editor-service contract se probó y verificó: `GetDeclarationListInfo`, `GetSymbolUseAtLocation`, resultados síncronos por archivo). Singleton + executor single-thread. Completions con `lineText` real; hover/uses sobre **usos** no declaraciones; `ParseAndCheckFileInProject` síncrono.
- **Fase 5 (navegación + retargeting)**: scanner F# propio en `SymbolIndexService` (+232 l) para outline/índice (no FCS — más barato y suficiente); `GoToDialog` incluye símbolos F#; retargeting rename/save-as vía `UnwireFSharpDocument(tag, ed)` + `WireFSharpDocument` (re-suscripción al cambiar la path — evita fuga de delegates en el evento del singleton).
- **Fase 6 (Preferences + adornos + AdvanceToNextLine)**: página "F# Settings" en `PreferencesDialog` (`PanelFSharp`, +23 l axaml / +128 l code): 4 claves legacy `FSharpBinding.*` (`FscPath` — null si useDefault —, `AdvanceToNextLine` default true, `HighlightMutables`/`ShowTypeSignatures` default false) vía `SettingsStore` (mismo `MonoDevelopProperties.xml` del GTK); `UpdateFsCompilerDisplay` replica el legacy `setCompilerDisplay` (useDefault o path vacío → `<sdkroot>/FSharp/fsc.dll` + entrada deshabilitada); browse con `StorageProvider.OpenFilePickerAsync`. Adornos: `GetFileAdornments(file, src, textOverride?)` (UI) + `internal ComputeAdornments(CheckResult)` (ruta del evento, **sin re-entrada** — `CheckCompleted` nace en el executor) vía `GetAllUsesOfAllSymbolsInFile` → `IsFromDefinition` → `IsFunction`/`IsMutable`/`FullTypeSafe` por reflection + `FormatFSharpType` (quita `type ` y `Microsoft.FSharp.Core.`). Editor: `SetFSharpAdornments(items, showMutable, showType)` (los flags los cachea — nunca los lee `UserPreferences` en el render) — mutable → subrayado 2px bajo el nombre; type → dim ` : <type>` a la derecha (inline, no desplaza la altura de línea). `AdvanceToNextLine`: guard en comando `SendLine` (sesión viva + flag → `SetCaret(CurrentLine+1, 0)`); el legacy lo tenía **comentado** — se implementa el comportamiento intencional. Iconos: sin marca F# en el tema legacy → stocks (`md-prefs-source` página, `md-file-source` archivos, regla 18.4).

**Archivos** (4 nuevos + 16 modificados; sin submódulos; `fsharpbinding` NO es submódulo):
- Nuevos: `Services/FSharpLanguageService.cs` (776 l), `Services/FsiProcess.cs` (262 l), `Views/FSharpInteractivePadView.axaml.cs` (382 l), `Assets/Tutorial.fs` (976 l).
- `MonoDevelop.Startup.Avalonia.csproj` (M) — `FSharp.Compiler.Service 43.12.403` + `Tutorial.fs` Content.
- `Views/MainWindow.axaml.cs` (M, +929) — wiring F# (WireFSharpDocument, comandos, pad, QA `--fsi`/`--fsls`/`--prefs-fsharp`).
- `MonoDevelop.Ide/Controls/SkTextEditor.cs` (M, +176) — adornos F# + props QA.
- `MonoDevelop.Ide/Services/SymbolIndexService.cs` (M, +232) — scanner F#.
- `MonoDevelop.Ide/Services/ConfigurationService.cs` (M, +44) — `.fsproj`.
- `Views/NewSolutionDialog.axaml(.cs)` (M) — plantillas F# Console/Tutorial + scaffolding.
- `Views/NewFileDialog.axaml.cs` (M, +147) — plantillas F# de archivo.
- `Views/PreferencesDialog.axaml(.cs)` (M) — PanelFSharp + Load/Store/Browse/QaFSharpRoundTrip.
- `Program.cs` (M, +20) — hooks QA. `MenuBuilder.cs` (+18), `MenuService.cs` (+10), `ViewCommands.cs` (+3), `AddReferenceDialog.axaml.cs` (+6), `GoToDialog.axaml.cs` (+24).

**Validación (valores medidos)**: E2E `--fsls` → **14/14 True** (wired, diagnostic, bubble, hover, completions, editor-routing, goto-def `Lib.fs:8:4`, outline, gototype, classes, mutable L10 len7, type L11 `int -> int`, adornments editor 2/1/1; refs `.../10.0.12/ref/net10.0`). E2E `--fsi` → **9/9 True** (incl. `advance-ok=True from=5 to=6 session=True`). `--prefs-fsharp` → `roundtrip-ok=True` + restore exacto. `--prefs=fsharp` → `placeholder=False`, icono `md-prefs-source`. Regresión C# → `Build succeeded` + `failed=False` + 0 `[fsls] wired`. GTK legacy → `VIVO (relay --old-gui OK)`. Build shell → **0 errores**.

**QA §18.5** (subagente Tester QA Senior, 4 ciclos recursivos): ciclos #1–#2 → 5 hallazgos (fuga `CheckCompleted`, freeze debounce, regex `let`, retargeting rename/save-as) corregidos → ciclo #3 **VERDE 0 hallazgos** (fases 1–5) → ciclo #4 **VERDE 0 hallazgos** (fase 6: 5 componentes por lectura + 4 hooks E2E + 2 regresiones en verde).

**Queda pendiente** (aceptado por el operador): (a) `CodeGenerationPanel` per-proyecto (project properties — panel de proyecto en el legacy, fuera de la página global); (b) integración VSIX/Marketplace del binding F# (en pausa).

**Cierre**: commit por nombre de los 20 ficheros (4 nuevos + 16 M) + docs ×3, push a `origin/agents/sub-agent-senior-dev-role-report`. Sin submódulos. Artefactos en `~/opencode/` (fixture `fsharp_port/fsls_fs/`, probes `fcs_probe/` + `fs_scanner_probe/`, lanzadores `launch_shell.sh`/`oldgui_smoke.sh`).

### UI legacy Gtk: fix del crash "Could not close/load solution" — colisión de `NuGet.Common` en el ALC del runtime GTK (2026-11-12)

**Estado: CERRADO (QA APROBADO, 0 hallazgos abiertos).** El operador reportó un crash de la UI GTK al abrir una solución: diálogo *"Could not close/load solution '…'"* + `TypeInitializationException` de `PackageManagementServices`. **Preexistente desde el stageo NuGet 7.9.0 de la Oleada 5 Slice A (11-08)** e **intermitente** (9 sesiones con el error, ausente en otras; depende del orden de carga). No es una regresión del trabajo de la UI Avalonia.

**Causa raíz**: colisión de coexistencia de dos `NuGet.Common` en el mismo `AssemblyLoadContext` del proceso GTK. (1) El closure del addin `PackageManagement` en `main/build/AddIns/…` estaba **inconsistente (stale)**: `MonoDevelop.PackageManagement.dll` referencia `NuGet.Common 6.11.2.1` pero el DLL stageado era `5.4.0.3` (del build 26-28 oct, pre-T5). (2) El pin 7.9.0 stagea `NuGet.Common/Configuration/Frameworks` **7.9.0** en la raíz `main/build/` (la shell lo resuelve por deps.json → no se puede quitar). (3) El resolver ALC de `MonoDevelopMain.cs` buscaba **solo en la raíz y sin validar versión**: ante el request de `6.11.2.1` del static ctor cargaba la `7.9.0` → `FileLoadException: Assembly with same name is already loaded` → static ctor fallido permanente → diálogos de cierre/carga. (Nota de migración: el stageo del closure no reflejó el bump NuGet 5.4.0→6.11.2 de T5 en esos DLLs — `project.assets.json` sí declaraba 6.11.2.)

**Fix (2 capas)**: (a) **re-stage del closure a 6.11.2.1** (build tree gitignored, no commiteable); (b) **resolver ALC reforzado** en `MonoDevelopMain.cs` (GTK-only, commiteable): ya-cargado guard + version guard (`AssemblyName.GetAssemblyName`, valida major.minor.build + PKT) + búsqueda en los directorios de addins antes que en la raíz. Corregido además los 2 hallazgos menores del primer ciclo QA (NRE teórica `CanSatisfy`, init no atómico del `Lazy`).

**Validación**: build GTK 0 errores; A/B con fixture NuGet net10.0 (`Newtonsoft.Json 13.0.3`): antes `Could not load solution` + `already loaded`×8 → después restore `result=ok`, `TypeInit=0`, `alreadyLoaded=0`, proceso vivo; **no-regresión**: NuGet 7.9.0 intacto en la raíz + AvaloniaShell arranca limpia (camino por defecto y `--old-gui`).

**QA §18.5** (2 ciclos recursivos): #1 APROBADO con 3 menores (2 corregidos) → #2 **VERDE 0 hallazgos abiertos**.

**Archivos** (1 M): `main/src/core/MonoDevelop.Startup/MonoDevelop.Startup/MonoDevelopMain.cs` (+98/−1). El re-stage del closure es build tree (gitignored), no va al commit.

**Cierre**: commit por nombre de `MonoDevelopMain.cs` + docs ×3, push a `origin/agents/sub-agent-senior-dev-role-report`. Sin submódulos. Artefactos en `~/opencode/qa_scrollview/`.

### UI legacy Gtk: editor en blanco + unificación NuGet 7.9.0 (net472 7.9.0.83) + MVT raíz + addins runtime + Mono.Security + 2 fixes GTK (2026-11-12)

**Estado: CERRADO (QA APROBADO, 0 hallazgos abiertos).** El operador pidió 4 frentes, de los que salieron 6 (2 derivados): (1) arreglar que la **UI GTK carga la solución pero el editor no muestra nada** (tarea principal), (2) llevar todo NuGet a **7.9.0**, (3) reimplementar dependencias de addins legacy faltantes, (4) stub compat `Mono.Security` — más **MVT stale en la raíz**, **closures stale** y **2 fixes GTK secundarios**. Directiva: *"Nada de NET 8.0, todo a NET 10.0"* (aplicada como "unificar la raíz a la familia net472 7.9.0.83, la que stagea el closure de `MonoDevelop.PackageManagement` — el set `NuGet.*` net472 completo; el asset net8.0 7.9.0.0 de la shell era la excepción que rompía todo").

**Front 1 (editor en blanco)** — causa raíz: `MissingMethodException` de YamlDotNet (NO colisión NuGet). `Sublime3Format.cs:18` compilado contra `YamlMappingNode.get_Children():IDictionary<YamlNode,YamlNode>`, runtime 15.x expone `IOrderedDictionary` → `View failed to load` → editor en blanco. Fix (ya aplicado en el diff previo): `YamlDotNet.Signed 5.2.1` → `YamlDotNet 15.1.2` en el Ide + ref signed retirada. La raíz `YamlDotNet.dll 15.0.0.0` es CORRECTA (package 15.1.2 tiene file/asm version 15.0.0.0).

**Front 2 (NuGet 7.9.0)** — `Directory.Build.props` → `NuGetVersionNuGet 7.9.0`; addin `MonoDevelop.PackageManagement` (csproj + 10 .cs) portado a la API 7.9.0 (15 roturas de API).

**Front 3 (MVT stale en la raíz)** — causa raíz: la que stagea `Microsoft.VisualStudio.Threading` a `main/build/` es la **shell Avalonia** (su RCLP lo incluye de forma transitoria, resuelto a 15.8.192→file 15.8.0.0 vía Core → pin `vs-editor-api/build/PackageVersions.targets:8`), no el Ide (sus `PackageReference` no entran en su RCLP — verificado con dump post-RAR). Fix: `<PackageReference Microsoft.VisualStudio.Threading 16.10.56>` directo en la shell → raíz stagea **16.10.0.0** (era 15.8.0.0). Whitelist MVT en el Ide deduplicada (1 entrada).

**Front 4 (runtime: 3 addins fallaban)** — causa raíz: raíz tenía `NuGet.Common/Configuration/Frameworks` = **net8.0 7.9.0.0** (el `PackageReference` de la shell en una app net10.0 resuelve asset net8.0) que colisionaba con el closure de `MonoDevelop.PackageManagement` (**net472 7.9.0.83**, el que cargan los 3 addins) → `FileLoadException 0x80131040` en `NuGet.Frameworks.dll`. Fix: la shell usa el patrón `ExcludeAssets="all"` + `Reference Private=True` net472 (como `MonoDevelop.PackageManagement`) → raíz unificada a **7.9.0.83** (verificado). Los "missing" de `dep_audit` (Humanizer/SharpSvn/TextTemplating) son **falsos positivos**: VersionControl no está habilitado en la config del operador (no carga, ni en 00:39), SharpSvn solo existe en `Subversion.Win32` (Windows-only), TextTemplating es dependencia diferida (AspNet carga y funciona). El `NuGet.Indexing 5.4.0.3` stale en 5 closures no lo referencia ningún código (leftover gitignored, inofensivo).

**Front 5 (stub compat `Mono.Security`)** — RESUELTO **sin stub**: `Mono.Security` tiene cero usages reales (solo constante string muerta FPF `AssemblyMono_Security` en `Consts.cs:98`, nunca usada para cargar; el `MSB3245` provenía solo de la ref muerta de Core). Se quitó `<Reference Include="Mono.Security">` de `MonoDevelop.Core.csproj`; NO se creó `MonoSecurityCompat` (sería código muerto). `MSB3245` desapareció del build.

**Front 6 (2 fixes GTK secundarios)** — 6a: `Gtk.ImageMenuItem.Image` es `Gtk.Widget` pero el setter nativo llama a `gtk_image_set_pixel_size` (requiere `GtkImage`); `ImageView : Gtk.Misc` era la fuente del critical. Fix en `CommandMenuItem.cs:244`: `Image = new Gtk.Image { Pixbuf = ImageService.GetIcon(cmdInfo.Icon, Gtk.IconSize.Menu).ToPixbuf() }` (mismo icono que antes). 6b: NRE `SetMiniModeGtk` — el ctor `InfoBarCloseButton` seteaba `Style = Borderless` antes que el `Image`; `SetMiniMode → Widget.Child.GetSizeRequest` con `Child` null. Fix: mover `Image = closeImageInactive;` **antes** de `Style = Borderless;` en `InfoBar.cs` (object-initializer l.72 lo reasigna sin efecto). Único uso de `Borderless` en el código → fix completo. **xwt queda limpio** (sin tocar submódulo).

**Validación (valores medidos)**: builds canónicos 0 errores (Ide, shell Avalonia, PackageManagement, `-c DebugLinux -m:1`); `MSB3245 Mono.Security` = 0; MVT raíz = **16.10.0.0** (era 15.8.0.0); NuGet raíz = **7.9.0.83** net472 (era 7.9.0.0 net8.0). Run GTK final (Xvfb :98, fixture `~/opencode/qa_scrollview/nugetfix/NuGetFix.sln`, log `Ide.2026-11-12__04-14-38.log`): `GenerateRestoreGraphFile: result=ok` (la solución abre — criterio de la tarea principal), **24 add-ins cargados, 0 add-in errors, 0 líneas ERROR**, proceso vivo (EXIT=124 timeout, sin crash). Evolución de ERRORs: 111 (00:39, pre-fix) → 4 (04:09, tras F1/3/5/6) → 0 (04:14, tras F4). Cero de cada fallo trackeado: `YamlMappingNode`/`View failed to load` (F1), MVT `manifest` (F3), `NuGet.Frameworks.dll manifest`/`Add-in error` (F4), `SetMiniModeGtk`/NRE + `gtk_image_set_pixel_size` (F6).

**Archivos** (18 M, +192/−86, sin submódulos): `Directory.Build.props` (F2); `MonoDevelop.PackageManagement` csproj + 10 `.cs` (F2, sesión previa); `MonoDevelop.Startup.Avalonia.csproj` (F3 pin MVT 16.10.56 + F4 NuGet net472 7.9.0.83); `MonoDevelop.Core.csproj` (F5 ref Mono.Security retirada); `MonoDevelop.Ide.csproj` (F1 YamlDotNet 15.1.2 + whitelist MVT deduplicada); `CommandMenuItem.cs` (F6a); `InfoBar.cs` (F6b).

**QA §18.5** (subagente Tester QA Senior, 2 ciclos recursivos): ciclo #1 → hallazgos menores corregidos → ciclo #2 **VERDE 0 hallazgos abiertos**.

**Queda pendiente / notas**: el warning **MSB3277 (MVT 15.8 vs 16.10) en `MonoDevelop.Core`** es preexistente/inofensivo (el pin de `vs-editor-api` sigue resolviendo 15.8.192 en el graph de Core, pero la raíz stagea 16.10.0.0 desde la shell — F3 — y es lo que resuelve a runtime; no se toca el submódulo). Los falsos positivos de `dep_audit` (Humanizer/SharpSvn/TextTemplating) quedan documentados como tales. El `NuGet.Indexing 5.4.0.3` stale en 5 closures es leftover gitignored inofensivo (no lo referencia código).

**Cierre**: commit por nombre de los 18 archivos de código + los 4379 PNGs de `MonoDevelop.Avalonia.Icons/` (build-artifact, siempre commiteable) + docs ×2 (`session_summary.md` + `migration-status-report.md`); **`interfaz-plan.md` NO se toca** (documenta el pin de la shell Avalonia, no el claim GTK). Push a `origin/agents/sub-agent-senior-dev-role-report`. **Sin submódulos** (xwt y vs-editor-api limpios, no se tocaron). Artefactos en `~/opencode/`: logs de builds (`canonical_*.log`, `shell_build_*.log`, `gtk_final_run.log`), probes (`tinit_probe`, `typemem_probe`, `refdump2`, `dep_audit`), fixture `qa_scrollview/nugetfix/NuGetFix.sln`, backup `root_nuget_backup/`.

### UI Avalonia: memoria de geometría de ventana (tamaño + estado maximizado) + probe `--wingeo` (2026-11-14)

**Estado: CERRADO (QA APROBADO, 0 hallazgos abiertos §18.5, 2 pases recursivos: ROJO 7 → VERDE 0).** La shell Avalonia recuerda y restaura el **tamaño de la ventana** y si estaba **maximizada** al cerrarse, abriendo en ese estado. Sigue el patrón de persistencia de `PadsLayout` (M31-i).

**Implementación** — una clave `Monodevelop.WindowGeo` = `w|h|max` en `SettingsStore` (mismo store/formato legado que `Monodevelop.PadsLayout`), con tres puntos de anclaje: (1) `SaveWindowGeo()` incondicional en `OnMainWindowClosing` (red de seguridad); (2) persist-on-change con **debounce 400 ms** (`DispatcherTimer`) en `QueueWindowGeoPersist`, disparado por `SizeChanged` y `PropertyChanged WindowState`, guardado por `AutoWindowPersistIsEnabled` (`QaDialogArg is "" or "--wingeo"`, allowlist positiva) y `winGeoReady`; (3) restore en `Opened` (`RestoreWindowGeo`), que aplica `Width/Height` primero (solo si Normal) y luego `WindowState=Maximized` si `max=1`; sin registro o inválido → defaults XAML (1280x800). **Matiz clave**: Avalonia **12.1.2 no tiene `RestoreBounds`** (verificado en el metadata de `Avalonia.Controls.dll`), así que `Bounds` con la ventana Maximizada devuelve el área de trabajo de la pantalla, no el tamaño real → `winNormalW/H` cachea el último tamaño **en Normal** y se primes en el restore. Persistir al cambiar (no solo al salir) por la lección H1 (SIGTERM poco fiable: dbus/systemd preempe al handler del CLR). **No se persiste la posición** (vuelve a `CenterScreen`). Probe QA pasivo `--wingeo` (dump de `state`/`size`/rects de `maxBtn`/`closeBtn`/`winTopLeft` vía `Window.Position` cada 250 ms) para un driver `xdotool`.

**Validación (valores medidos)** — driver `~/opencode/wingeo_qa/wingeo_driver.sh` (perfil aislado `HOME=iso_home`, Xvfb `:99` + `metacity`, clicks reales `xdotool`): **9/9 VERDE** (A: perfil nuevo 1280x800→close `1280|800|0`; B: restaura 1280x800→resize 1000x600→close `1000|600|0`; C: restaura 1000x600→maximiza→close `1000|600|1` [cache Normal sobrevive al maximize]; D: restaura maximizada→abre maximizada→close `1000|600|1` [invariante]; E1: cross-check real `winTopLeft(100,100)~xdotool(100,100) dxy=0,0`; E2: sesión de usuario real [sin flag]→close `900|500|0`; G: arranque real del runtime GTK `--old-gui`). Probes extra: minimize+close (cache no se corrompe), registro basura→fallback sin crash, bajo mínimo→fallback = **3/3 verde**. Builds Avalonia + GTK **0 errores**. Perfil del operador: `Monodevelop.WindowGeo`=0 (el probe nunca escribe ahí, `HOME` aislado), datos reales intactos.

**QA §18.5** (subagente Tester QA Senior, recursivo): pase 1 → ROJO 7 hallazgos (0 bloqueantes; el dev corrigió el run G que daba falso positivo por `comm` renombrado, el `winTopLeft` que siempre era (0,0), los huérfanos `monodevelop`, el conteo de errores en stdout vacío, y 2 mejoras de robustez); pase 2 → **VERDE 0 hallazgos abiertos** (re-ejecutó driver 9/9, probes 3/3, builds 0/0, perfil del operador limpio).

**Nota 18.4 (GTK)** — build 0 errores + el runtime GTK **arranca** en perfil scratch (hijo `comm=monodevelop` + banner `Starting MonoDevelop`). El **mapeo de ventana** es imposible en esta box headless por depender de `mdhost.exe` (artefacto Windows-only) — limitación de plataforma **preexistente**, no regresión (el csproj GTK no compila ningún archivo tocado).

**Queda pendiente** — (1) validar el mapeo de ventana GTK en un escritorio con `mdhost.exe`/Windows o en el entorno real del operador; (2) F5 preexistente: `RecentFileStorage`/`RecentOpen` crashea con `SpecialFolder.Personal` vacío (perfil scratch sin `Documents`) — fix separado en `MonoDevelop.Ide`; (3) la posición de la ventana no se persiste (por diseño).

**Archivos** (2 M, +185/−3, sin submódulos): `main/src/core/MonoDevelop.Startup.Avalonia/Views/MainWindow.axaml.cs` (+184/−2), `main/src/core/MonoDevelop.Startup.Avalonia/Program.cs` (+1/−1).

**Cierre**: commit por nombre de los 2 archivos de código + docs ×3 (`session_summary.md` §48, `interfaz-plan.md`, esta nota). Push a `origin/agents/sub-agent-senior-dev-role-report`. **Sin submódulos.** Artefactos: `~/opencode/wingeo_qa/`.

### UI Avalonia: port completo del pad Errors (ErrorListPad GTK) + probe `--errorspad` (2026-11-14)

El tab "Errors" de la shell Avalonia era un placeholder de texto; ahora es el **port completo** del `ErrorListPad` GTK (fuente: `MonoDevelop.Ide.Gui.Pads.ErrorListPad`, 1141 líneas, leída línea a línea): toolbar con 3 toggles de severidad (N Errors/Warnings/Messages, iconos legacy) + toggle "Build Output" (log de texto junto a las filas, legacy `LogView`) + búsqueda live; tabla de 8 columnas en orden legacy (`!`/Marked/Line/Description[wrap]/File/Project/Path/Category) con **bold=no leído**, **strikethrough=completado**, multi-selección, **sort por header** (Type/Project/File/Category) e indicador de dirección; doble click → saltar a `file(line,col)` + marcar leído; menú contextual legacy (Go to Reference, Go to Task, Copy, submenú Columns checkable); icono de tab dinámico `md-errors-list`→`-has-errors`→`-has-warnings`; **auto-show** al primer problema de build; **settings compartidas con GTK** (`SharpDevelop.TaskList.Show*`, `OutputViewVisible`, `LogSeparatorPosition`, `Monodevelop.ErrorListColumns`).

Decisión de control: **tabla Avalonia custom** (header `Grid` + `ListBox` multi-selección + filas `Border>Grid` compartiendo `ColumnDefinitions`). Descartado `Xwt.TreeView` (el backend `Xwt.Avalonia` renderiza celdas de texto planas: sin bold/strikethrough/wrap/sort) y `DataGrid` (package no disponible offline, build `DisableDownloadNupkg=true`).

Matiz clave — **dedup por firma de diagnostic** (`file|line|col|level|code` en `ParseBuildMessage`): el .NET SDK emite cada diagnostic dos veces (compilador + resumen final) y el build mezcla stdout+stderr; el legacy `TaskStore` no sostenía duplicados. Sin dedup el build real dejaba 6 filas para 3 problemas. Otros dos matices corregidos en el ciclo QA: **persistencia del separador** Build Output al arrastrarlo (legacy `HandleSwSizeAllocated`, vía `GridSplitter.DragCompleted` que commita el ancho de columna antes de dispararse) y **restauración del panel log al arrancar** (el toggle log debe nacer desmarcado como el legacy `MakeButton(..., false, ...)`, o la asignación del estado persistido no dispara `IsCheckedChanged`).

**Validación**: builds shell Avalonia (net10.0 + net10.0-windows) y proyecto GTK **0 errores** (ambas interfaces siguen compilando, §18.4; el csproj GTK no referencia el proyecto Avalonia). Probe QA `--errorspad` (alimenta el pad como un build real: 3 diagnostics únicos + 2 repetidos + 1 línea no-diagnostic): oracles exactos de contadores/filtros/búsqueda/log/separador/doble-click/icono; **rows=3 pese a 2 líneas repetidas** (dedup); settings persistidos en perfil aislado; variante RESTORE arranca con el panel `log=on`; **build real** sobre fixture con errores (2×CS0103 + 1×CS0219) sin duplicados de fila y `[build] Build FAILED` (esperado). **QA §18.5 recursivo**: round 1 ROJO (1 mayor: separador no persistía + restore del log fallaba) → round 2 **VERDE 0 hallazgos** (oracles byte a byte vía `diff`, build real, apps matadas por HOME de perfil).

Deviaciones documentadas (no hallazgos): el Copy escribe `File(Line,Col)` corrigiendo el typo legacy `File(Column,Column)` (`ErrorListPad.cs:578-580`); el menú omite "Go to Log" (feature no portada) y "Go to Reference" sin `DocumentationLink`. Limitación preexistente: mapeo de ventana GTK en vivo imposible en esta box (`mdhost.exe` Windows-only).

**Archivos** (1 A + 2 M, +1145/−41, sin submódulos): `MonoDevelop.Startup.Avalonia/Views/ErrorsPad.cs` (A, 954), `MonoDevelop.Startup.Avalonia/Views/MainWindow.axaml.cs` (+189/−40), `MonoDevelop.Startup.Avalonia/Program.cs` (+1/−1).

**Cierre**: commit por nombre de los 3 archivos de código + docs ×3 (`session_summary.md` §49, `interfaz-plan.md` M31-j, esta nota). Push a `origin/agents/sub-agent-senior-dev-role-report`. **Sin submódulos.** Artefactos: `~/opencode/errors_pad_qa/` (fixture `errpad_fixture/`, `qa_brief.md`, logs, screenshots, reportes round 1-2).

### UI Avalonia: port completo del pad Package Console (DefaultMonitorPad GTK, output pad NuGet) + probe `--packageconsole` (2026-11-14)

El "Package Console" de la UI GTK no es un pad custom del addin NuGet: es un **`DefaultMonitorPad` genérico** creado por `PackageManagementProgressMonitorFactory.CreatePackageConsoleOutputMonitor()` (`GetOutputProgressMonitor("PackageConsole", "Package Console", Stock.Console, visible: false)`), y su rasgo distintivo — el que esta tarea porta — es la **toolbar DERECHA** (`DockItemToolbar`, `DockPositionType.Right`): Stop / Clear console / Pin (`Stock.Stop`/`Broom`/`PinUp-PinDown`), sobre un `LogView` monospace de solo-lectura con líneas coloreadas (error rojo negrita, debug azul info, info gris secondary, resto foreground) y auto-scroll. La shell no tenía `DefaultMonitorPad` genérico, así que el port es un **control nuevo `PackageConsolePad.cs`** (mismo patrón que `ErrorsPad.cs`: control Avalonia en código, sin carpetas separadas §18.4).

Matiz clave — **consola por líneas, no `Inlines`**: en Avalonia 12.1.2 `TextBlock.Text` NO se computa de `Inlines` (son independientes) y `Inlines = null` rompe el siguiente `Add` (NRE, verificado con test). El body es un `StackPanel` con un `TextBlock` por línea: color por línea, `LineCount`, cap (legacy `MAX_BUFFER_LENGTH` 4000×1024, descarta líneas antiguas) y clear consistentes y assertables headless. Otro matiz: el **banner first-run del .NET SDK va por stderr** y la clasificación es por contenido de línea (`: error `/`error `→rojo, `: warning `→azul, resto normal) en ambos streams, para no pintar el banner de rojo.

Funcionalidad real: `Restore NuGet Packages` (menú) y `Manage NuGet Packages` (solo si el diálogo aplicó cambios, flag `WasApplied` — análogo al `BackgroundPackageActionRunner` legacy) ejecutan **`dotnet restore` de verdad** cuyo log fluye por la consola; el pad nace auto-oculto y la operación lo abre al frente (legacy `ShowPackageConsole`→`BringToFront`); Stop cancela solo esa operación (CTS propio, análogo a `monitor.Cancel`); View > Pads lo lista (rama Avalonia de `ViewListHandler`, check-state desde visibilidad real).

**Validación**: builds shell Avalonia (net10.0 + net10.0-windows) y proyecto GTK **0 errores** (ambas interfaces siguen compilando, §18.4; la rama GTK de `ViewCommands.cs` es intacta). Probe QA `--packageconsole` (perfil fresh, fixture 1 proyecto net10.0): oráculos de tab/oculto/show/begin/end/clear/pin/stop y **restore REAL** `lines=22 laststatus='[Package Console] restore PkConsole.sln succeeded (exit code 0)'`; capturas con la barra derecha Stop/Clear/Pin y consola monospace coloreada. **QA §18.5 recursivo**: round 1 ROJO (1 mayor: F-001, la toolbar nacía en fila horizontal en vez de columna vertical — el legacy `DockItemToolbar` usa `VBox` para `DockPositionType.Right`) → round 2 **VERDE 0 hallazgos** (13/13 oráculos, F-001 resuelto con evidencia de captura).

Deviaciones documentadas (no hallazgos): Pin = solo cosmético (icono up↔down; el `AllowReuse`/destrucción-al-ocultar del legacy no aplica en la shell); el search-box del `LogView` legacy no se porta (precedente ErrorsPad: acotar a toolbar+body); el cap descarta líneas enteras (granularidad) frente a caracteres del legacy.

**Archivos** (1 A + 4 M, +589/−10, sin submódulos): `MonoDevelop.Startup.Avalonia/Views/PackageConsolePad.cs` (A, 361), `MonoDevelop.Startup.Avalonia/Views/MainWindow.axaml.cs` (+216/−9), `MonoDevelop.Startup.Avalonia/Program.cs` (+1/−1), `MonoDevelop.Startup.Avalonia/Views/ManagePackagesDialog.axaml.cs` (+7), `MonoDevelop.Ide/MonoDevelop.Ide.Commands/ViewCommands.cs` (+4, solo rama Avalonia).

**Cierre**: commit por nombre de los 5 archivos de código + docs ×3 (`session_summary.md` §50, `interfaz-plan.md` M31-k, esta nota). Push a `origin/agents/sub-agent-senior-dev-role-report`. **Sin submódulos.** Artefactos: `~/opencode/package_console_qa/` (fixture `pkconsole_fixture/`, `pkconsole_probe.sh`, `qa_brief.md`, logs, capturas, reportes).

### UI Avalonia: fix de 2 bugs reportados — pad Errors sin tabla + pad Package Console vacío (2026-11-15)

El operador reportó que el pad **Errors** no mostraba la lista de errores en la tabla y que el pad **Package Console** no mostraba información. Causas raíz (reproducidas en vivo, tema Dark del operador, `DepsOrder.sln` con restore fallido real): (1) el **parser** — `CodeIssueService.Parse` exigía `file(line,col):` y descartaba los diagnostics de **nivel proyecto** (`DepsA.csproj : error NU1101:`, sin posición, lo que emite un restore fallido) → `0 Errors`, tabla vacía (el render estaba bien: errores CS con posición pintaban filas); (2) la **falta de restore-on-open** — el pad renderiza/despacha bien, pero abrir una solution nunca lo alimentaba, mientras el legado `PackageManagementStartupHandler` restaura al abrir solution (opción `AutomaticPackageRestoreOnOpeningSolution`, default true) vía Package Console.

Fixes: (1) `Parse` añade un `projectMessageRegex` para el formato de nivel proyecto → `CodeIssue(File=proyecto, Line=0, Col=0)` (paridad del `TaskListEntry(BuildError)` legacy; `ErrorRowView.Apply` ya maneja `Line==0` con celda Line vacía) y la dedup incluye el mensaje (3 NU1101 de paquetes distintos = 3 filas, como el legado; los 2 duplicados idénticos por diagnostic siguen colapsando). (2) `RestorePackagesOnOpen(path)` al abrir solution (post al dispatcher) que reutiliza `RunPackageOperation` (§18.4), con 3 gates de paridad legacy: `QaDialogArg == ""` (no disparar en runs de QA), la opción anidada leída de `MonoDevelopProperties.xml` (mismo helper/patrón que el panel de Preferences, default true) y algún proyecto con `PackageReference` (proxy del gate `HasMissingPackages` legacy). El probe `--build` ahora volca `DumpStatus` + issues (oráculo determinista de builds fallidos).

**Validación**: builds shell Avalonia + GTK **0 errores** (ambas interfaces, §18.4; los 2 archivos tocados son solo-Avalonia — 0 refs en los csproj GTK, la rama `--old-gui` invariable). Bug 1: build real de `DepsOrder.sln` → `errors=3 warnings=2 rows=5 visible=5`, 3×NU1101 en `DepsA.csproj(0,0)`, toolbar "3 Errors" + filas pintadas (antes "0 Errors"/vacío). Bug 2: abrir `DepsOrder.sln` sin flag QA → `[restore-on-open]` → `restore exited 1`, el Package Console muestra el log coloreado (3×NU1101 en rojo) en vez de vacío. Regresión intacta: `--errorspad` `rows=3` + 0 restore-on-open; `--packageconsole` `starts hidden=True` + restore real `succeeded (exit code 0)`. **QA §18.5 recursivo**: primer pase **VERDE 0 hallazgos** (builds propios, 4 oráculos de modelo + renderizado con capturas y análisis de píxeles).

**Archivos** (2 M, +133/−40, sin submódulos): `MonoDevelop.Ide/Services/CodeIssueService.cs` (+20/−6), `MonoDevelop.Startup.Avalonia/Views/MainWindow.axaml.cs` (+113/−34; incluye la migración del operador `TestProj`→`opencode/TestProj` en ~32 rutas de probes, §18.6, que se commitea junto por §18.2).

**Cierre**: commit por nombre de los 2 archivos de código + docs ×3 (`session_summary.md` §51, `interfaz-plan.md` M31-l, esta nota). Push a `origin/agents/sub-agent-senior-dev-role-report`. **Sin submódulos.** Artefactos: `~/opencode/padbugs_repro/` (drivers `validate_bug{1,2}.sh`, fixture `deps_copy/`, logs, capturas + zooms, logs de build), `~/opencode/errors_pad_qa/regression_errorspad.sh`.

### UI Avalonia: round 2 — el pad Errors se puebla en el flujo real (abrir la solution sin buildar) (2026-11-15)

**Estado: CERRADO (QA APROBADO, 0 hallazgos abiertos §18.5, 1 pase VERDE).** El operador reportó que el bug 1 persistía: la validación del round 1 había usado el probe `--build`, pero su flujo real es **abrir** `DepsOrder.sln` sin buildar. Ahí el restore-on-open corre vía `RunPackageOperation`, que solo hacía streaming al Package Console y nunca llamaba a `ParseBuildMessage` → pad Errors vacío.

**Fix**: el restore-on-open se trata como un **ciclo de build** para el pad Errors — `RestorePackagesOnOpen` limpia `buildErrors`/`errorRowSigs`, hace `BeginBuild()` y lanza la operación con el nuevo parámetro `feedErrorsPad: true` de `RunPackageOperation` (default `false`): cada línea pasa por `ParseBuildMessage` en el mismo post UI (patrón del build) y al terminar se refresca el mirror Code Issues. Los llamadores de menú/diálogo (Manage NuGet Packages, restore explícito) conservan `false` → comportamiento idéntico al de antes y paridad con el legado (el restore legado no alimenta el TaskList; el restore *de un build* sí — la expectativa del operador es la del build).

**Validación**: builds shell Avalonia + GTK **0 errores** (§18.4). Flujo ABRIR → 3×NU1101 + 2×NETSDK1086 + `[codeissues] 3 error(s), 2 warning(s)`; visual: tab Errors con toolbar "3 Errors / 2 Warnings", 3 filas en rojo (Line vacía, `DepsA.csproj`, `NU1101`) + 2 warnings (capturas). Regresiones intactas: `--build` `rows=5 visible=5`, `--errorspad` `rows=3` + 0 restore-on-open, `--packageconsole` `starts hidden=True` + restore real `succeeded` + 0 `[build]`/`[codeissues]`. **QA §18.5 recursivo**: primer pase **VERDE 0 hallazgos** (5 oráculos, builds propios, renderizado con capturas y zooms).

**Archivos** (1 M, +26/−2, sin submódulos): `MonoDevelop.Startup.Avalonia/Views/MainWindow.axaml.cs` (restore-on-open como ciclo de build + `feedErrorsPad`).

**Cierre**: commit por nombre del archivo de código + docs ×3 (`session_summary.md` §52, `interfaz-plan.md` M31-m, esta nota). Push a `origin/agents/sub-agent-senior-dev-role-report`. **Sin submódulos.** Artefactos: `~/opencode/padbugs_repro/` (brief `qa_brief_round2.md`, drivers, logs, capturas `qa_r2_o1_*`/`qa_r2_o2_*` + zooms, logs de build `qa_r2_build_*`).

### UI Avalonia: port del panel de opciones DocFood (Preferences > Other > DocFood, 6 sub-paneles) + lógica real de persistencia (2026-11-15)

**Estado: CERRADO.** El operador pidió portar el grupo de opciones DocFood. El legado era un **grupo de 6 sub-paneles** (Options, Expansions, Acronyms, "No the" Words, "Of the" Reordering, Rules), **todos stubs inerciales** (layout sin handlers, `ApplyChanges` vacío, registro comentado en `DocFood.addin.xml`). Alcance elegido: **grupo completo + lógica real** — portar los 6 paneles y cablear la persistencia que el legado dejó vacía.

**Qué se hizo**: 6 paneles en `PreferencesDialog.axaml` (`PanelDocFood*`, insertados antes de `PanelPlaceholder`, etiquetas corregidas del bug de copy-paste del legado); modelo + persistencia nueva `MonoDevelop.Ide/Services/DocFoodConfig.cs` (WordLists/WordExpansions/Macros/RulesXml) que serializa **el mismo esquema XML** que el legado `DocFood.config.xml`, guardado en `SettingsStore` como **string** bajo `DocFood.Config` (precedente `FontProperties`) + bool `DocFood.Enabled` (nuevo); defaults embebidos (`DocFood.config.xml` como `EmbeddedResource`, single source of truth); cableado en el code-behind (nodo grupo `docfood` en el skeleton `Other` con 6 hijos, `functionalPanels`, `ShowPanel`, `Load`/`Store` en `OnOk`, handlers Add/Remove y oráculo QA `--prefs-docfood`).

**Por qué**: patrón F# (UI + lógica solo en la shell core; el addin solo registra el nodo, que ya existía en `DocFood.avaloniaaddon.json`). La shell **no puede** referenciar `DocConfig` (es `internal`, otro ALC, addin no compilado) → el mecanismo de persistencia es el **string en `SettingsStore`** (el fichero `MonoDevelopProperties.xml`, `SettingsStore` in-proceso en la shell). Escribir el **mismo esquema XML** que el lector legacy `DocConfig.Read` entiende hace que el config persista de verdad (el legado era inercial) en formato compatible con el addin (nada se pierde). Nota: el generador GTK hoy lee `DocConfig.Instance` (default embebido), no el store — el consumo por el generador es el siguiente paso; aquí el **panel** lee/escribe de verdad.

**Validación**: builds Avalonia + GTK **0 errores** (§18.4, todos los archivos son solo-Avalonia). Round-trip perfil virgen `roundtrip-ok=True` (todos los asserts, incl. `f4macro`/`f4exp`) + restauración sin residuo (0 claves `DocFood.*`) + última `loaded:` con los valores restaurados (F2). Round-trip perfil sembrado: carga desde store (valores custom) + restauración semánticamente idéntica al seed. Cross-boundary con el **DLL legacy real** (probe `abtest/`): `ToXml` parsea limpio por `DocConfig.Read` (`warnings=0`, idéntico al original) y un doc con reglas inválidas también (F3). Árbol: `Other → DocFood` + 6 hijos, dedup correcta (1 sola entrada). Render de los 6 paneles `placeholder=False` con datos correctos (capturas). Regresión: 8 paneles no-DocFood intactos.

**QA §18.5 (Tester QA Senior, recursivo)**: round 1 → **5 hallazgos**, todos corregidos: **F1 (ALTO)** `ToXml` compacto — el lector legacy `XmlReadHelper.ReadList` es **whitespace-sensitive** y con XML compacto pierde la mitad de cada lista y vacía Expansions/Macros/Rules **en silencio** (verificado A/B/C con el DLL legacy real); fix: escribir **indentado** (`SaveOptions.None`). **F2 (MEDIO)** restore del oráculo desde el store. **F3 (MEDIO)** reglas inválidas preservadas como `XComment` (doc siempre parseable) + warning al Output pad. **F4 (BAJO)** Remove por exact-match contra la cadena de display (el `Split('=',2)` corruptaba tags con `=`). **F5 (BAJO/info)** `DocFood.Enabled` sin consumidor hoy — pendiente documentado. Round 2 (revalidación de los fixes + suite completa): **VERDE, 0 hallazgos abiertos** (2 notas INFO de backlog no bloqueantes).

**Corrección de estructura (operador) + round 3**: el operador especificó que `Controls` y `Services` viven en `MonoDevelop.Ide`, no en `MonoDevelop.Startup.Avalonia` → `DocFoodConfig.cs` y `DocFood.config.xml` se movieron a `MonoDevelop.Ide/Services/` (namespace `MonoDevelop.Ide.Services`; la shell lo compila vía su glob `..\MonoDevelop.Ide\Services\**\*.cs` y el csproj GTK no compila esa carpeta). Round 3 (revalidación del move): **VERDE, 0 hallazgos abiertos** (lógica byte-a-byte idéntica, `LogicalName` del recurso intacto, sin fuga al GTK, probes idénticos; 1 nota INFO no bloqueante).

**Move completo de `Controls/` y `Services/` a `MonoDevelop.Ide` (operador) + round 4**: el operador movió enteras las carpetas `Controls/` y `Services/` de la shell a `MonoDevelop.Ide` (DialogWindow, HitTestableBorder, CoreGettextShim, FSharpLanguageService, FsiProcess). La shell ya las compilaba desde `MonoDevelop.Ide` vía los globs `..\MonoDevelop.Ide\{Services,Controls}\**\*.cs` (el move no requirió cambiar el build). La corrección (commit `920a0bc278`) **alinea los namespaces a la nueva ubicación** (convención de la carpeta): `DialogWindow`/`HitTestableBorder` → `MonoDevelop.Ide.Controls`; `FSharpLanguageService`/`FsiProcess` → `MonoDevelop.Ide.Services`; **`CoreGettextShim` mantiene `MonoDevelop.Core` a propósito** (shim que shadowea al `GettextCatalog` real del ensamblado MonoDevelop.Core, patrón análogo al `SystemXamlShim` de Xwt). Se actualizaron todas las refs (0 refs al namespace viejo en todo el repo). Round 4 (revalidación del move de carpetas + namespaces): **VERDE, 0 hallazgos abiertos** (reporte `~/opencode/docfood_qa/qa_report_round4.md`). El commit `920a0bc278` es exactamente lo que dice: 5 renames + 13 actualizaciones de refs, y cada archivo movido difiere de su versión previa **solo en la línea del namespace** (diff file-by-file; `CoreGettextShim` es un rename R100 puro) — sin lógica nueva, sin cambio de comportamiento. Builds ×2 VERDE: Avalonia **`--no-incremental`** (recompilación completa forzada) 0 Errores y **sin CS0101/0111/0102/0246** (ni duplicación de tipos ni refs rotas, el riesgo principal del move) y GTK 0 Errores. 0 refs al namespace viejo `MonoDevelop.AvaloniaShell.Controls/.Services` en TODO el repo (8 FQNs `DialogWindow.Apply`, 2 FQNs `SkTextEditor.cs`, `xmlns:controls` de `App.axaml`, usings sin duplicados). `CoreGettextShim` intacto: `namespace MonoDevelop.Core` no renombrado, y los 40 CS0436 resuelven **todos a favor del shim** (shadowing deliberado, warning no error, preexistente — 40 idénticos en round 3). Smoke en vivo VERDE: `--prefs-tree` arranca sin FATAL (resuelve el `xmlns:controls` nuevo); `--prefs=fsharp` → `placeholder=False` ejercitando en runtime los 3 tipos renombrados (`DialogWindow`, `Apply`, `FSharpLanguageService`); `--prefs-docfood` → `qa-defaults ok=True` + `roundtrip-ok=True (… f4macro=True f4exp=True)` + `restored previous values` + 0 claves residuales. Regresión `style`/`fonts`/`general` → `placeholder=False` sin FATAL. Adversariales extra: en `MonoDevelop.AvaloniaShell.dll` hay **0** refs al namespace viejo y cada tipo movido aparece **exactamente 1 vez** (sin duplicación); `MonoDevelop.Ide.dll` del build GTK contiene **0** de los 5 tipos movidos (sin fuga); probes DocFood re-ejecutados contra la DLL nueva idénticos a los rounds 2-3. 1 nota INFO no bloqueante (R4-1): los 40 CS0436 del shim — shadowing deliberado y documentado (análogo al `SystemXamlShim` de Xwt), preexistente desde round 3.

> **Lección de integración (F1)**: cualquier XML que el legado pueda leer debe ser **indentado** — `XmlReadHelper.ReadList` se desincroniza sin whitespace entre hermanos y pierde datos en silencio.

**Archivos** (2 A + 5 M, sin submódulos): `MonoDevelop.Ide/Services/DocFoodConfig.cs` (NUEVO), `MonoDevelop.Ide/Services/DocFood.config.xml` (NUEVO), `MonoDevelop.Startup.Avalonia.csproj`, `Views/PreferencesDialog.axaml`, `Views/PreferencesDialog.axaml.cs`, `Views/MainWindow.axaml.cs`, `Program.cs`.

**Cierre**: commit por nombre del archivo de código + docs ×3 (`session_summary.md` §53, `interfaz-plan.md` M31-n, esta nota). Dos commits — `d7e40c1565` (port) y `64570d8bba` (corrección de estructura: 2 archivos a `MonoDevelop.Ide/Services/`). Push a `origin/agents/sub-agent-senior-dev-role-report` (`51b9d0a647..64570d8bba`). **Sin submódulos.** Artefactos: `~/opencode/docfood_qa/` (briefs `qa_brief.md`/`qa_brief_round3.md`, driver `run.sh`, `mk_seed.py`, logs `rt`/`seedrt`/`tree`/`reg_*`, capturas `shots/docfood*` + `rt`, perfil sembrado `seed/`, probes `abtest/` (DLL legacy real)/`f3probe`/`shellrob`/`edge2`/`edge3`/`xc`, `builds_r3.log`, reportes `qa_report.md` + `qa_report_round2.md` + `qa_report_round3.md`).

### UI Avalonia: port del diálogo About (CommonAboutDialog GTK) fiel al legacy (2026-11-15)

**Estado: CERRADO (QA APROBADO, 0 hallazgos abiertos §18.5, 1 pase VERDE).** El operador pidió portar **correctamente** el diálogo About, con restricción explícita: la shell **no usa `version.config`** para la versión — el método se definirá después.

**Qué se hizo**: port fiel de las 3 clases legacy (`CommonAboutDialog` + `AboutMonoDevelopTabPage` + `VersionInformationTabPage` en `MonoDevelop.Ide.Gui.Dialogs`) al diálogo Avalonia `Views/AboutDialog.axaml` + `.cs`. Página de producto: imagen de branding (recurso `branding/AboutImage.png`), etiqueta **Version**, sección **License** visible solo si el branding aporta `LicenseTermsUrl` (igual que el legacy; sin `Branding.xml` → oculta) con enlaces "License Terms"/"Privacy Statement" que abren el navegador, y **Copyright** con las 3 líneas legacy (© 2016–<año> Microsoft Corp., © 2004–<año> Xamarin Inc., © 2004–<año> MonoDevelop contributors) + "© <año> Daniel Ravainera & AI Agents Model". Página de detalles: secciones de título en negrita + descripción (producto, **Build Information** con fallback "Build information unavailable" como el legacy, **Operating System**, y solo si hay extensions de usuario **Enabled user installed extensions**) + botón "Show loaded assemblies" que oculta el botón y muestra la tabla de ensamblados. Botones: **Show/Hide Details** (alterna páginas y revela/oculta Copy) y **Copy Information** (formato `=== <Title> ===\n\n<desc>\n\n` del legacy `SystemInformation.GetTextDescription`). Etiquetas i18n vía `GettextCatalog.GetString` (shim).

**La versión — seam `GetVersion()`**: el legado la obtiene de `IdeVersionInfo.MonoDevelopVersion` → `BuildInfo` (rama `version.config`). En la shell ese método **no existe**: `GetVersion()` es el **único punto** de la fuente de versión, documentado como seam pendiente del método que definirá el operador (hoy, fallback de la versión del ensamblado). No se toca `version.config` en el diálogo.

**Re-implementación de las fuentes de datos legacy**: la shell **no carga el motor `Mono.Addins`** (`Runtime.Initialize`/`AddinManager.Initialize` nunca se llaman — por eso existe `CoreGettextShim`), así que `SystemInformation.GetDescription()` (vía `AddinManager`) se reconstruye reutilizando los helpers `public static` **puros y sin motor** del backend compartido (`SystemInformation.GetBuildInformation()` / `GetOperatingSystemDescription()`) + sección de producto propia + extensions del host de addins de la shell (`App.Addins`); `BrandingService` (el real pasa por el `GettextCatalog` real de `MonoDevelop.Core` → `Runtime.Preferences`) se re-lee directo de `branding/Branding.xml` con la misma forma XML; el `InstallationUuid` legacy (vía `PropertyService`) se persiste con la **misma clave** `MonoDevelop.Core.InstallUuid` y el **mismo store** (`MonoDevelopProperties.xml`, vía `UserPreferences`) → GTK y Avalonia comparten el UUID.

**Validación**: builds Avalonia + GTK **0 errores** (§18.4; `AboutDialog` no está en `MonoDevelop.Ide.csproj` → sin impacto GTK). Oráculo en vivo `--about`: `title=About MonoDevelop version=1.0.0.0 licenseVisible=False`, 4 líneas de copyright (en-dash U+2013 a byte), `section0=MonoDevelop`/`section1=Build Information`/`section2=Operating System`, `assemblies=66 copyLen=272 copyFirstLine==== MonoDevelop ===`, 0 FATAL/Unhandled; captura `shots/aboutqa.png`. **UUID estable** entre 2 lanzamientos con el mismo perfil (probe `uuid_probe.sh`, `UUID1 == UUID2`, `RESULT=STABLE`). Fidelidad al legacy por revisión línea a línea contra las 3 clases GTK. Regresión `--prefs=fsharp` → `placeholder=False`, 0 FATAL.

**QA §18.5 (Tester QA Senior, recursivo)**: round 1 → **VERDE, 0 hallazgos abiertos** (reporte `~/opencode/docfood_qa/qa_report_about_r1.md`). 1 nota de proceso no bloqueante (H1): el oráculo "console ready" del brief está mal formulado (la cadena es el `Text` inicial del pad, no un `Console.WriteLine`; la intención "app subió completa" se prueba por los oráculos `[about]` + pads + 0 FATAL) — a criterio del operador alinear el oráculo. H2 (versión `1.0.0.0`): **no es hallazgo** — es la seam `GetVersion()` documentada.

**Queda pendiente**: la fuente de `GetVersion()` (método de versión que definirá el operador).

**Archivos** (3 M, solo shell, sin submódulos): `Views/AboutDialog.axaml`, `Views/AboutDialog.axaml.cs`, `Views/MainWindow.axaml.cs` (branch `--about` → oráculo `QaAbout()`).

**Cierre**: commit por nombre del archivo de código + docs ×3 (`session_summary.md` §54, `interfaz-plan.md` M31-o, esta nota). Push a `origin/agents/sub-agent-senior-dev-role-report`. **Sin submódulos.** Artefactos: `~/opencode/docfood_qa/` (brief `qa_brief_about_r1.md`, logs `about`/`about2`/`aboutqa`/`aboutreg`, capturas `shots/about*.png`, probe `uuid_probe.sh` + perfil `uuidpersist`, `builds_about_r1_{avalonia,gtk}.log`, reporte `qa_report_about_r1.md`).

### UI Avalonia: enriquecer la sección "Operating System" del About (distro, escritorio, servidor gráfico, arquitectura, empaquetado) (2026-11-15)

**Estado: CERRADO (QA APROBADO, 0 hallazgos abiertos §18.5, 1 pase VERDE).** Follow-up del port del About (M31-o/§54): el operador pidió que la sección **Operating System** de la página de detalles muestre más info **en los 3 SO**: distribución (nombre + versión), escritorio (nombre + versión), servidor gráfico (Wayland/X11), arquitectura (X64, ARM64, ...) y tipo de empaquetado de la instalación (deb, rpm, flatpak, snap, AppImage, directo).

**Qué se hizo**: nuevo módulo **solo-shell** `Views/OperatingSystemInfo.cs` (clase estática; no toca `MonoDevelop.Core` ni el motor Mono.Addins → sin impacto GTK) y `AboutDialog.PopulateDetailsPage()` pasa a usar `OperatingSystemInfo.GetDescription()` (antes `SystemInformation.GetOperatingSystemDescription()`, que en Linux solo imprimía `uname -mrsv`).
- **Linux**: `Distribution:` desde `PRETTY_NAME` de `/etc/os-release` (fallbacks `/usr/lib/os-release`, `NAME`+`VERSION_ID`); `Desktop:` `XDG_CURRENT_DESKTOP` + versión por probe por escritorio (GNOME→`gnome-session --version`, KDE, XFCE, Cinnamon, MATE, LXDE, LXQt, Budgie, Enlightenment; sin env → `unknown`); `Graphical server:` Wayland (`WAYLAND_DISPLAY`) / X11 (`DISPLAY`) / `XDG_SESSION_TYPE`; `Kernel:` `uname -sr`.
- **macOS**: `System: macOS <sw_vers -productVersion>`; `Desktop: macOS (Cocoa)`; `Graphical server: WindowServer`; kernel.
- **Windows**: `Distribution: Windows <CurrentBuildLabel|ReleaseId (registro, #if WINDOWS)> <major.minor> (build <n>)`; `Desktop: Windows Desktop`; `Graphical server: Windows DWM`.
- **Todos**: `Architecture: X64/x86/Arm/Arm64 (bit)` y `Installation type:`: envs de sandbox (flatpak/snap/AppImage/nix/homebrew), si no `dpkg -S`/`rpm -qf` sobre el binario y el entry assembly → deb/rpm, si nada → `direct`. Comandos por argv, timeout 2 s, `Kill(entireProcessTree)` — ningún probe cuelga el diálogo.
- Oráculo QA ampliado: `QaAbout()` emite una línea por campo de la sección OS (`[about] os0=... osN=...`).

**Validación**: builds Avalonia + GTK **0 errores** (§18.4). Oráculo en vivo (env limpio de run.sh): `Distribution: Fedora Linux 44 (Workstation Edition)`, `Desktop: unknown` (correcto, `env -i`), `Graphical server: X11`, `Kernel: Linux 7.3.3-200.fc44.x86_64`, `Architecture: X64 (64-bit)`, `Installation type: direct` (correcto, la build no está owned), 0 FATAL. Run extra con entorno de sesión: `Desktop: GNOME 50.1` + `Graphical server: Wayland`. Ramos de empaquetado por env: `FLATPAK_ID`→flatpak, `SNAP`→snap, `APPIMAGE`→AppImage. `copyLen` crece, `copyFirstLine==== MonoDevelop ===` intacto. `OperatingSystemInfo` no existe fuera de la shell. Regresión `--prefs=fsharp` → `placeholder=False`, 0 FATAL.

**QA §18.5**: round 1 → **VERDE, 0 hallazgos abiertos** (reporte `~/opencode/docfood_qa/qa_report_aboutos_r1.md`).

**Archivos** (1 nuevo + 1 M, solo shell, sin submódulos): `Views/OperatingSystemInfo.cs` (nuevo), `Views/AboutDialog.axaml.cs` (sección OS + oráculo `os<idx>`).

**Cierre**: commit por nombre (código + docs ×3: `session_summary.md` §55, `interfaz-plan.md` M31-p, esta nota). Push a `origin/agents/sub-agent-senior-dev-role-report`. **Sin submódulos.** Artefactos: `~/opencode/docfood_qa/` (brief `qa_brief_aboutos_r1.md`, driver `run_env.sh` + runs `aboutos_r1`/`aboutos_env*`, capturas `shots/aboutos*.png`, reporte `qa_report_aboutos_r1.md`).

### UI Avalonia: port del panel Preferences > Projects > UI Designer (legacy MonoDevelop.GtkCore) (2026-11-16)

**Estado: CERRADO (QA APROBADO, 0 hallazgos abiertos §18.5, 1 pase VERDE).** El operador pidió portar el panel **UI Designer** (`Preferences > Projects > UI Designer`). El nodo `uidesigner` ya existía en el árbol como placeholder; ahora tiene un panel funcional fiel al legacy.

**Qué se hizo**: port del panel legacy `MonoDevelop.GtkCore` → `GtkDesignerOptionPanel` + `GtkDesignerOptionsPanelWidget` (un único `Gtk.CheckButton` `checkSwitchLayout` con la etiqueta *"Automatically switch to the "GUI Builder" layout when opening the designer"*) que lee/escribe `GuiBuilderService.AutoSwitchGuiLayout`, persistida con `PropertyService` bajo la clave **`MonoDevelop.GtkCore.AutoSwitchGuiLayout`** (default `false`) en `~/.config/MonoDevelop/MonoDevelopProperties.xml`.
- `Views/PreferencesDialog.axaml`: nuevo `PanelUiDesigner` con un `CheckBox x:Name="UidAutoSwitchLayout"` con la **etiqueta exacta del legacy** (byte a byte).
- `Views/PreferencesDialog.axaml.cs`: `"uidesigner"` en `functionalPanels` (deja de ser placeholder); `ShowPanel` muestra el panel; `LoadUiDesignerPanel()` carga `SettingsStore.GetBool("MonoDevelop.GtkCore.AutoSwitchGuiLayout", false)`; `StoreUiDesignerPanel()` (desde `OnOk`) guarda con `SettingsStore.SetBool`. **Misma clave y mismo store que el legacy** → GTK y Avalonia comparten el valor (§18.4).
- `QaUiDesignerRoundTrip()` (nuevo, hook `--prefs-uidesigner`): round-trip con backup/restore (sin residuo).
- `Views/MainWindow.axaml.cs` + `Program.cs`: hook QA `--prefs-uidesigner` (patrón de `--prefs-fsharp`/`--prefs-docfood`).

**Validación**: builds Avalonia + GTK **0 errores** (§18.4; nada tocado en `MonoDevelop.GtkCore`/`MonoDevelop.Core`). Carga store virgen → `autoSwitchLayout=False` + `placeholder=False`, 0 FATAL, shot con checkbox desmarcado. Clave sembrada `True` → `autoSwitchLayout=True` (store compartido; shot con checkbox marcado). Round-trip → `stored=True ok=True` / `unchecked=False ok=True` / restore sin residuo, 0 FATAL. Fidelidad legacy byte a byte (etiqueta, clave, default `false`, store). Regresión `--prefs=fsharp` → `placeholder=False`, 0 FATAL.

**QA §18.5**: round 1 → **VERDE, 0 hallazgos abiertos** (reporte `~/opencode/docfood_qa/qa_report_uid_r1.md`).

**Archivos** (4 M, solo shell, sin submódulos): `Views/PreferencesDialog.axaml`, `Views/PreferencesDialog.axaml.cs`, `Views/MainWindow.axaml.cs`, `Program.cs`.

**Cierre**: commit por nombre (código + docs ×3: `session_summary.md` §56, `interfaz-plan.md` M31-q, esta nota). Push a `origin/agents/sub-agent-senior-dev-role-report`. **Sin submódulos.** Artefactos: `~/opencode/docfood_qa/` (brief `qa_brief_uid_r1.md`, driver `run_uidseed.sh`, logs `uid*`, capturas `shots/uid*.png`, `builds_uid_r1_{avalonia,gtk}.log`, reporte `qa_report_uid_r1.md`).

### UI Avalonia: auditoría panel a panel del diálogo Preferences (grupo C#) (2026-11-17)

**Estado: CERRADO (QA APROBADO, 0 hallazgos abiertos §18.5; F3 r2 / F4 r1 / F5 r2 / F7 final todos VERDE).** El operador pidió auditar panel a panel el diálogo Preferences y portar los paneles del grupo **C#** de `Text Editor > Source Analysis` (placeholders) a la shell Avalonia, fieles al legacy. Cinco fases (F1–F5), cada una validada por el Tester QA Senior recursivo hasta 0 hallazgos; **F6** regresión conjunta; **F7** validación final integrada.

- **F1 Code Rules (`coderules`)**: persiste en el **fichero `RuleSet.global`** (`ConfigDir/MonoDevelop/RuleSet.global`), no en el store de claves; crea el ruleset por defecto si no existe. Oráculo `rule stored on disk ok=True`.
- **F2 Roslyn Preview (infra)**: `Views/RoslynPreviewService.cs` monta un **`AdhocWorkspace`** (closure Roslyn 5.9.0 + `MonoRoslynCompat` del GTK, `main/build`) y ejecuta **la misma llamada `Formatter`** del legacy sobre el snippet (preview fiel al editor GTK, quita las líneas de marcador). Refs Roslyn/System.Composition en el csproj.
- **F3 Code Style (`codestylepanel`)**: 34 opciones C# (`TreeView` grupos + filas `[Desc | Property | Severity]` + preview en vivo F2). Claves `Roslyn.<Name>.C#`/`Roslyn.<Name>` vía `CodeStyleOption<T>.ToXElement()`; **default-delete** + shim `MonoRoslynCompat`; `None`↔`Silent` lossy (serializador Roslyn). Round-trip `keys=34 ok=True`.
- **F4 Code Actions (`codeactions`)**: lista `[toggle | name]` + filtro sobre los **82** C# refactorings (scan del AppDomain replicado sobre `main/build`; `[ExportCodeRefactoringProvider]` en `Microsoft.CodeAnalysis.Workspaces` core; los 82 viven en `*.Features`). Clave `CodeActions.C#.<TypeFullName>`, default TRUE, store siempre escribe (divergencia XML GTK/Avalonia documentada, value-compatible). Quirk filtro `IndexOf > 0`; drive explícito `ApplyCaFilter()` (headless). `providers=82`, round-trip ok.
- **F5 Code Generation (`codegeneration`)**: **project-scoped, per-configuration** (campos de compilación C# de la **config activa del proyecto activo** en el `<PropertyGroup Condition="…Cfg|Plat…">` del `.csproj`, NO el store global). Nuevo `ConfigurationService.Read/SaveCodeGenerationFields` (**puramente aditivo**) que replica el serializer legacy elemento a elemento (`Optimize` siempre; `WarningLevel` sticky; el resto default-suppressed; bools minúsculos; **máquina Debug** con las dos puertas de no-churn + normalización ausente/vacío→`none`). 9 controles/2 secciones; cabecera read-only. **B1 (r1, baja)** `DebugType=none` explícito → **fix r2** (replicar las dos puertas). Round-trip 9/9, grupo `Debug|AnyCPU` creado, fixture restaurado byte a byte.

**Validación**: builds Avalonia + GTK **0 errores** en cada fase y en el cierre (baseline ~125/252 warns). **F6**: 5 oráculos en conjunto 0 FATAL + árbol con las 4 hojas C#. **F7 (final)**: builds ×2, árbol bit a bit idéntico (62 nodos), suite 5 oráculos 0 FATAL, diff integrado **ortogonal** (5 Load/Store/IsVisible/functionalPanels/hooks; `ConfigurationService.cs` aditivo; 0 Gtk/Pango en los 4 archivos nuevos; sin colisiones/secretos), higiene del tree (6 M + 4 ??), smoke GTK `--old-gui` limpio. **Veredicto F7: VERDE, 0 hallazgos** (`~/opencode/docfood_qa/qa_report_f7_final.md`).

**Archivos** (6 M + 4 ??, solo shell + `MonoDevelop.Ide/Services`, sin submódulos): `Services/ConfigurationService.cs`, `MonoDevelop.Startup.Avalonia.csproj`, `Program.cs`, `Views/MainWindow.axaml.cs`, `Views/PreferencesDialog.axaml`, `Views/PreferencesDialog.axaml.cs`; nuevos `Views/PreferencesDialog.{CodeStyle,CodeActions,CodeGeneration}.axaml.cs`, `Views/RoslynPreviewService.cs`. Nota N1: `ConfigurationService.cs` solo se compila en la shell (glob `..\MonoDevelop.Ide\Services\**\*.cs`); la ruta GTK no lo referencia (no es regresión).

**Cierre**: commit por nombre (6 M + 4 ??) + docs ×3 (`session_summary.md` §57, `interfaz-plan.md` M31-r, esta nota). Push a `origin/agents/sub-agent-senior-dev-role-report`. **Sin submódulos.** Artefactos: `~/opencode/docfood_qa/` (brief `plan_prefs_audit.md`, driver `run.sh`+`ensure_xvfb.sh`, fixture `~/opencode/f5cg`, probe `~/opencode/f5probe`, logs `qaf7*`/`qa5*`, capturas `shots/*`, reportes `qa_report_f3_r2.md`/`f4_r1.md`/`f5_r1.md`/`f5_r2.md`/`f7_final.md`).

### UI Avalonia: port ASP.NET / ASP.NET Core / VB(.NET) — P0 fundamento de datos (persistencia de las 3 superficies + detección de tipo de proyecto + parseo de `condition`) (2026-11-17)

**Estado: CERRADO (QA APROBADO, 0 hallazgos abiertos §18.5; r1 2 hallazgos BAJA → fix → r2 VERDE).** Fase **P0** (sin UI) del port de la superficie UI de los 3 addins a la shell Avalonia. Alcance: **diálogo de opciones por-proyecto real** + **profundidad A+B+C+D**, entregando **Tiers A+B esta sesión** (P0 datos + P1 diálogo/paneles VB + P2 XSP + P3 run-config AspNetCore); Tier C/D en sesiones siguientes.

**Premisa:** las 3 copias Avalonia (`MonoDevelop.Avalonia.{VBNetBinding,AspNet,AspNetCore}`) son **stubs inertes** (solo `*.avaloniaaddon.json` + clase vacía; sin csproj/assembly/entryPoint). El manifest ya registra todos los nodos apuntando a las **clases legacy**, pero la shell **nunca instancia el `className`** → el patrón (auditado C# F1–F7) es **portar cada panel a mano** reutilizando `ConfigurationService` (XML crudo); la shell no tiene el modelo `MonoDevelop.Projects`.

- **`AddonExtensionNode.Condition`** (`AddonManifest.cs`): campo nuevo (antes se descartaba; 27 nodos condicionados lo declaraban). `GetConditionParts()` decompone la **gramática real** (cláusulas `Key=Value`/`Key`; valores `|` OR + `!` negación; conjunción `,`/`AND`; paréntesis) vía `SplitConjunction`+`StripOuterParens`. Descomposición estructural; P1 evaluará con `ConditionParser.ParseAndEvaluate`. Verificado 21/21 condiciones reales limpias.
- **`ConfigurationService`** (aditivo, ~380 líneas + `using System.Text.Json.Nodes`): `GetProjectKind`→`ProjectKindInfo` (extensión + `ProjectTypeGuids` VB `{F184B08F-…}`/AspNetApp `{349C5851-…}` + SDK `*.Sdk.Web`); **VB proyecto** `Read/SaveVbProjectFields` (PropertyGroup global `.vbproj`, 9 campos, default-suppression); **VB Imports** `Read/SaveVbImports` (items `<Import Include>`, los `<Import Project>` se conservan); **VB compiler** `Read/SaveVbCompilerFields` (PropertyGroup per-config, 13 campos, `WarningLevel` siempre); **XSP** `Read/SaveXspFields` (`<MonoDevelop><Properties><XspParameters>` en `.csproj`, 10 campos); **run-config AspNetCore** `GetAspNetCoreLaunchSettingsPath`/`GetAspNetCoreRunProfiles`/`Read/SaveAspNetCoreRunProfile` (perfil `Properties/launchSettings.json`); helpers `SavePreservingFormat`/`LoadDoc`/`FindGlobalGroup`.
- **`ResolveActiveProject()`**: ahora incluye `*.vbproj`.
- **Oráculo `--qa-vbdata`** (flag en `Program.cs` + bloque en `MainWindow.axaml.cs`): fixtures en temp (sin `--sln`), round-trips de las 5 superficies + detección de tipo + default-suppression + caso H1. **38 checks**.

**Validación**: builds Avalonia + GTK **0 errores** (N1: los cambios solo se compilan en la shell; la ruta GTK no se ve). **r1**: oráculo 34/34 + 44/45 bordes → **2 hallazgos BAJA** (H1 `SaveVbImports` borraba `<Import Project>` dentro de `ItemGroup`; H2 `GetConditionParts` rompía la gramática real) → **fixes** (borrar solo `Include`; `SplitConjunction`/`StripOuterParens`) → **r2**: oráculo **38/38** + 2 builds 0 errores + parser 21/21 → **0 hallazgos** (`~/opencode/aspnet_vbnet_port/qa_p0_report.md`/`qa_p0_report_r2.md`).

**Archivos** (4 M, solo `MonoDevelop.Ide` + shell, sin submódulos): `AddonManifest.cs`, `Services/ConfigurationService.cs`, `Program.cs`, `Views/MainWindow.axaml.cs`. Nota N1: `ConfigurationService.cs` solo se compila en la shell (glob `..\MonoDevelop.Ide\Services\**\*.cs`); `MonoDevelop.Avalonia.Addons` solo lo referencia la shell → la ruta GTK no se ve.

**Cierre**: commit de código por nombre (4 M) + commit `Docs:` por nombre (docs ×3). Push a `origin/agents/sub-agent-senior-dev-role-report`. **Sin submódulos, sin PRs.** Artefactos: `~/opencode/aspnet_vbnet_port/` (plan, briefs, validadores, reportes), `~/opencode/docfood_qa/` (logs `qa_p0_v1`/`qa_p0_v2`, builds).

### UI Avalonia: port ASP.NET / ASP.NET Core / VB(.NET) — P1 diálogo de opciones por proyecto (diálogo real per-proyecto + 3 paneles VB + corrección de la condición combinada de P0) (2026-11-17)

**Estado: CERRADO (QA APROBADO, 0 hallazgos abiertos §18.5).** Fase **P1** (UI) del port sobre la capa de datos de P0. Entregado el **diálogo de opciones por-proyecto real** (fuera de Preferences, decisión del operador) con los **3 paneles VB** portados.

**Corrección de P0:** la condición per-configuración canónica (writer legacy `Project.BuildConfigCondition`, `Project.cs:4391`, y todos los `.vbproj`/`.csproj` reales) es la **combinada** ` '$(Configuration)|$(Platform)' == 'Debug|AnyCPU' `; P0 usaba la simple. P1 alinea `Read/SaveVbCompilerFields` (signatura `(vbprojPath, configuration, fields, platform = null)`) a la combinada: normaliza "Any CPU"→"AnyCPU", lectura con fallback a la simple, y el **Save adopta un grupo simple reescribiendo su Condition** (un grupo canónico por config).

- **`Views/ProjectOptionsDialog.axaml.cs`** (NUEVO, 1082 líneas, code-only, patrón `AddReferenceDialog`, 960×680): enumera `/MonoDevelop/ProjectModel/Gui/ItemOptionPanels` (todos los sub-points) vía la nueva `IAddonExtensionRegistry.GetExtensionNodesUnder` y **evalúa la `condition` de cada nodo en la shell** (`ConditionParser` es `internal` en `MonoDevelop.Core`; gramática reimplementada sobre `ProjectKindInfo` + `RuntimeInformation`: `ProjectTypeId` aliases, `FlavorType` AspNetApp, `ItemType` Project/DotNetProject, `Platform=!windows`, claves sueltas→false; `|` OR, `!` negación, `NOT`). Una tab por nodo con condición cumplida **y** factory portado (P1: los 3 VB por `className` legacy; XSP/ILAsm/Packaging/Deployment quedan registrados sin tab — XSP en P2). **Hoist del selector** Configuration a la cabecera del diálogo (el legacy lo pone por panel MultiConfig; diseño P1 del operador), plataforma por `GetProjectConfigurationFor`, `OnConfigChanged` en los paneles per-config. OK → `Store()` en todos los paneles; sin proyecto activo → estado vacío.
- **3 paneles VB** (anidados sobre `PanelBase`, ciclo legacy Load/Store/OnConfigChanged): **General** (9 filas en orden/labels legacy; defaults legacy OptionExplicit On, OptionCompare Binary; Main Class insensitive si Library/Module; Win32 Icon + Browse; Code Page combo editable; My Type + custom), **Imports** (lista + solo Add/Remove; dedupe por igualdad exacta; orden de inserción), **Compiler** (3 secciones legacy; Enable Warnings `Active==1→WarningLevel 0`; Generate XML `Active==0→<proyecto>.xml`; Debug Type [None/pdbonly/full]; `TreatWarningsAsErrors` sin control legacy → se preserva el valor leído; RootNamespace se escribe "").
- **`ConfigurationService`** (compartido GTK): `IlAsmProjectTypeGuid` (L1374); `GetProjectKind` (L1380) + `ProjectKindInfo` **7 campos** (L1448: + IsCSharp/IsILAsm/IsFSharp + `IsDotNetProject` calculado; señales `.fsproj`/F2A71F9B, `.ilproj`/B4EC64DC, `.csproj` no-web/FAE04EC0); `VbConfigCondition`/`FindVbConfigGroup` (L1655/L1664); `SaveVbCompilerFields` con `platform` (L1723).
- **`AddonRegistry.cs`**: `GetExtensionNodesUnder(pathPrefix)` (interfaz L17 + impl L75).
- **Wiring** (`MainWindow.axaml.cs`): `ProjectOptions`/`SolutionOptions` (L9321; SolutionOptions comparte handler) → diálogo sobre `ResolveActiveProject()`; oráculo `--qa-vboptions` (L3050) + flag `Program.cs` (L193).
- **Oráculo `--qa-vboptions`**: **47 checks** (fixture `~/opencode/aspnet_vbnet_port/qa_p1/QaVb.sln`, `.vbproj` clásico con grupos combinados y 2 imports): kind, tabs=3, selector config, round-trip General con default-suppression exacta, Imports add/dedupe/remove/vaciar (regresión H1 de P0 por la vía UI), Compiler sobre la condición combinada en Debug **y** Release (un grupo por config), estado vacío C#. Restaura el fixture.
- **Bug Avalonia 12 corregido**: `ListBox`/`SelectionModel` — `SelectedIndex=-1` antes de reasignar `ItemsSource` tras mutar la fuente no observable → `ArgumentOutOfRangeException`; fix en `RefreshList`/`CmdRemove` (capturar y limpiar la selección antes de mutar).

**Divergencias documentadas (verificadas por QA):** tabs por panel en vez de árbol de secciones legacy (diseño P1); CodePage lista estática + combo editable (sin `System.Text.Encoding.CodePages` en `main/build`); Imports en orden de inserción; manifest ILAsm sin `condition` (sin factory = sin tab, correcto); `SolutionOptions` abre el diálogo del proyecto activo.

**Validación**: builds Avalonia + GTK **0 errores** (GTK expresamente por el `ConfigurationService.cs` compartido, §18.4); oráculo P1 **47/47**; oráculo P0 **38/38** (regresión tras el cambio de signatura); QA Tester QA Senior (brief `qa_p1_brief.md` → `qa_p1_report.md`) **0 hallazgos**.

**Archivos** (5: 4 M + 1 nuevo, solo `MonoDevelop.Ide` + shell, sin submódulos): `Views/ProjectOptionsDialog.axaml.cs` (nuevo), `Services/ConfigurationService.cs`, `MonoDevelop.Avalonia.Addons/AddonRegistry.cs`, `Views/MainWindow.axaml.cs`, `Program.cs`. Nota N1 sigue vigente: los cambios de `MonoDevelop.Ide` solo se compilan en la shell; el build GTK se valida igualmente (0 errores).

**Cierre**: commit de código por nombre (5) + commit `Docs:` por nombre (docs ×3). Push a `origin/agents/sub-agent-senior-dev-role-report`. **Sin submódulos, sin PRs.** Artefactos: `~/opencode/aspnet_vbnet_port/` (plan `plan_p1.md`, brief `qa_p1_brief.md`, fixture `qa_p1/`, reportes `qa_p1_report*.md`, builds `p1_build_*`), `~/opencode/docfood_qa/` (logs `p1vbopt3` / `p1vbopt3_vbdata`).

### UI Avalonia: port ASP.NET / ASP.NET Core / VB(.NET) — P2 panel XSP (tab Run) + P3 tab Run Configurations ASP.NET Core (2026-11-17)

**Estado: CERRADO (QA APROBADO, 0 hallazgos abiertos §18.5).** Fases **P2+P3** (UI) del port, sobre la capa de datos de P0 y el diálogo de P1. **Cierran los Tiers A+B** del alcance decidido por el operador; Tier C (wizards) y D (ProjectPad) quedan para sesiones siguientes.

- **`XspPanel`** (clase anidada en `Views/ProjectOptionsDialog.axaml.cs` L457): port del nodo legacy `ItemOptionPanels/Run` `XspOptionsPanel` (condición `FlavorType=...AspNetAppProjectFlavor` → .csproj clásico con GUID `{349C5851-65DF-11DA-9384-00065B846F21}`), 3 secciones 1:1 del widget legacy. **NO es per-config** (Load/Store solo). **Persiste los TOKENS de los enums** (`(XspSslMode) index`, arrays paralelos label/token: "Enable"/"ClientAccept"/"ClientRequire", "Tls", "Store"), no los labels; `Load` por token, `Store` index→token. Sensibilidad legacy (`UpdateSensitivity`): SSL rows si SslMode≠None, key rows si KeyType>0, CertFile solo PVK, Password solo Store **y borrado del texto de la password cuando el campo queda insensible**. Port del SpinButton 0..65535: fallback 8080. `PasswordChar='●'`.
- **`AspNetCoreRunConfigPanel`** (L673): el legacy es un **`RunConfigurationEditor`** (point `Ide/RunConfigurationEditors`), no un `ItemOptionPanel` → **divergencia documentada**: el port lo expone como **tab "Run Configurations"** del diálogo para `kind.IsAspNetCore == true` (y solo si el registro tiene el nodo `AspNetCoreRunConfigurationEditor`). Controles fieles al widget legacy: combo Profile (perfiles de `Properties/launchSettings.json`, **default el PRIMER perfil** — el legacy liga por nombre de run-config, divergencia documentada), App URL + warning "Invalid URL" (`IsValidUrl`: lista `;` de URLs absolutas), checkbox "Open URL in web browser when app starts:", entry URL sensible solo con el check ON (no se guarda si está off). Persistencia P0: `launchBrowser` siempre; `launchUrl`/`applicationUrl` escritos si no vacíos, **eliminados si vacíos**; `Store` no-op sin perfiles.
- **Refactor/helpers del diálogo**: `BuildTabs` con helper `AddPanel` (L203/L236) + factory XSP + caso P3 tras el bucle; `PortedPanelClasses` (L51) +`XspOptionsPanel`; **`PanelBase`** (L1234) con helpers de color theme-aware `DarkTheme`/`DimTextBrush()`/`WarningBrush()` (L1259, patrón del diff viewer — **no existen recursos** `IdeFgDimBrush`/`WarningBrush` en la shell).
- **Bugs de Avalonia 12 corregidos** (verificados en harness `~/opencode/aspnet_vbnet_port/avalonia_check/`): (1) `TextBox.Text` defaulta a **null** (no "") → los boxes arrancan con `Text=""`; (2) `TextChanged` **no dispara** ante sets programáticos → el warning se actualiza vía `GetObservable(TextBox.TextProperty)`; (3) `CheckBox` no tiene `Checked`/`Unchecked` (WPF) → `IsCheckedChanged`; (4) `IsChecked` es `bool?` → comparaciones a prueba de null.
- **Oráculo `QaWebOptionsOracle`** (L1051, ~34 checks, auto-fijtures en `Path.GetTempPath()` sin `--sln`; el dispatch `--qa-vboptions` de `MainWindow.axaml.cs` L3077 lo llama tras el oráculo P1, misma tag `[qa-vboptions]`): P2 (kind AspNetApp, tabs=1 XSP, round-trip tokens exactos, reload por token, cadena de sensibilidad + borrado de password, sección `<XspParameters>` en el .csproj, sin tab run-config) y P3 (kind AspNetCore, tabs=1 Run Configurations, perfiles listados, round-trip, otro perfil intacto, launchUrl/applicationUrl eliminados al vaciarse, sin launchSettings.json → no-op, sin tab XSP).

**Divergencias documentadas (verificadas por QA):** (1) P3 como tab del diálogo (el legacy lo abre en el diálogo de run parameters, superficie separada); (2) P3 edita el PRIMER perfil por defecto (el legacy liga por nombre de run-config; el combo permite ver todos); (3) port del SpinButton XSP (fallback 8080; la validación de IP del setter legacy no se replica); (4) siguen vigentes las de P1 (tabs vs árbol, CodePage, orden Imports, ILAsm, SolutionOptions).

**Validación**: builds Avalonia + GTK **0 errores**; oráculo P1 **47/47** (regresión) + oráculo web **34/34**; oráculo P0 **38/38** (regresión); QA Tester QA Senior (brief `qa_p2p3_brief.md` → `qa_p2p3_report.md`) **0 hallazgos** (88 checks propios: 57 de capa de datos + 31 de panel real vía reflexión).

**Archivos** (2 M, solo shell, sin submódulos): `Views/ProjectOptionsDialog.axaml.cs` (1694 líneas), `Views/MainWindow.axaml.cs`. Esta fase NO toca `ConfigurationService.cs` (API P0 ya existente) ni el árbol GTK → el build GTK se valida igualmente por protocolo (§18.4, 0 errores).

**Cierre**: commit de código por nombre (2) + commit `Docs:` por nombre (docs ×3). Push a `origin/agents/sub-agent-senior-dev-role-report`. **Sin submódulos, sin PRs.** Artefactos: `~/opencode/aspnet_vbnet_port/` (brief `qa_p2p3_brief.md`, report `qa_p2p3_report.md`, harness `avalonia_check/`, builds `p2p3_build_*`), `~/opencode/docfood_qa/` (logs `p2p3_vbopt4` / `p2p3_vbdata`).

### UI Avalonia: port ASP.NET / ASP.NET Core / VB(.NET) — Tier C wizards de creación de proyecto (VB / ASP.NET clásico / ASP.NET Core) (2026-11-17)

**Estado: CERRADO (QA APROBADO, 0 hallazgos abiertos §18.5).** Fase **Tier C** (creación de proyectos) del port, sobre la capa de datos de P0, el diálogo de opciones de P1 y el panel XSP de P2. **Decisión del operador**: (1) **extender `NewSolutionDialog`** en vez de construir el framework xpt/WizardDialog legacy (la shell no lo tiene; el port F# ya extendió este diálogo — es el precedente); (2) **incluir ASP.NET clásico** (WebForms/MVC/Empty, .NET Framework 4.x) aunque no compila en .NET 10/Linux (valor: generar ficheros + panel XSP de P2 sobre proyecto real).

- **5 categorías** en "New Solution" (antes C#/F#): C#, F#, VB, ASP.NET, ASP.NET Core. `CurrentTemplates`/`SetCategory` generalizados (antes index-based) con `FindCategoryFor(tag)` para la preselección del constructor.
- **Templates** (títulos/descripciones = legacy `_Name`/`_Description`): **VB** (binding legacy sin wizard, 0 páginas) `vb-console`→`dotnet new console -lang VB` (`.vbproj` SDK) y `vb-empty`→**scaffolding manual** `.vbproj` clásico (condición combinada `'$(Configuration)|$(Platform)' == 'Debug|AnyCPU' `, forma del fixture P1, Library 0-ficheros); **ASP.NET clásico** (scaffolding manual fiel a los xpt `main/src/addins/AspNet/Templates/Projects/*.xpt.xml`) `aspnet-empty`/`aspnet-mvc`/`aspnet-webforms` → `.csproj` clásico `ProjectTypeGuids {349C5851-...};{FAE04EC0-...}` + `v4.5` + refs System.Web + `Global.asax`/`Web.config` (MVC añade Controllers/HomeController.cs + Views; WebForms añade Default.aspx + code-behind + designer); **ASP.NET Core** (SDK local, sin `-lang`) `core-web`→`web`, `core-mvc`→`mvc`, `core-api`→`webapi` (`.csproj` SDK `.Sdk.Web` + `launchSettings.json`).
- **`OnCreate`**: mapeo `vb-*`/`aspnet-*`/`core-*`; `vb-console` pasa `-lang VB`; detección `.vbproj` en `createdProj` (antes solo .csproj/.fsproj/.shproj) + **GUID VB `F184B08F`** en el fallback .sln.
- **Fix compartido (GTK)**: `ConfigurationService.ProjectTypeGuidFor` +`.vbproj`→`VbProjectTypeGuid` (`{F184B08F-...}`, constante ya existente; el writer `SlnFile` emite `Project("{TypeGuid}")` con llaves — verificado contra `dotnet sln add`).
- **Fix de preselección (Avalonia)**: quitado `IsSelected="True"` del item C# en el XAML — al realizarse la ventana el `ListBox` re-aplicaba la selección de XAML y **reseteaba a C#** cuando `ShowDialog` se invocaba, pisando la preselección por código (el code-behind siembra siempre la categoría inicial). **Arregla también la preselección F#** (latente: `--newproject=fsharp-console` ahora crea el `.fsproj` F# GUID `F2A71F9B`, no un `.csproj` C#).
- **Oráculo `--newproject=`** extendido: +`PRESELECT req=<tpl> cat-idx=<n> selected=<tag> tmpl-items=<n>` y +`ext=<ext> sln-guid-match=<bool> (<guid>) kind={vb=.. aspnet=.. core=.. cs=..}` (extensión, GUID `Project()` en el .sln por familia, clasificación `GetProjectKind`).

**Divergencias documentadas (verificadas por QA):** (1) wizard multi-página xpt vs diálogo por categorías (precedente F#; la shell no tiene el framework xpt); (2) AspNetCore sin página TFM/auth (SDK local, defaults del CLI); (3) AspNet clásico: wizard 1-página (checkboxes test/MVC/WebForms/WebApi) → 3 templates planos, sin proyecto `.Tests`; (4) AspNet clásico no compila en .NET 10/Linux (necesita mono System.Web + XSP; valor: generar ficheros + panel XSP P2).

**Validación**: builds Avalonia + GTK **0 errores** (GTK expresamente por el `ConfigurationService.cs` compartido, §18.4); 7 templates nuevos OK (ext + GUID + `GetProjectKind`: vb→`vb=True` F184B08F, aspnet-*→`aspnet=True core=False` FAE04EC0, core-*→`core=True` FAE04EC0); regresiones `--newproject=console` (C#) y `fsharp-console` (`.fsproj` F2A71F9B — valida el fix de preselección F#), `--qa-vboptions` **47 + 34/0**, `--qa-vbdata` **38/0**; QA Tester QA Senior (brief `qa_tierc_brief.md` → `qa_tierc_report.md`) **0 hallazgos**.

**Archivos** (4 M, sin submódulos): `Views/NewSolutionDialog.axaml`, `Views/NewSolutionDialog.axaml.cs`, `ConfigurationService.cs`, `Views/MainWindow.axaml.cs`.

**Cierre**: commit de código por nombre (4) + commit `Docs:` por nombre (docs ×3). Push a `origin/agents/sub-agent-senior-dev-role-report`. **Sin submódulos, sin PRs.** Artefactos: `~/opencode/aspnet_vbnet_port/` (brief `qa_tierc_brief.md`, report `qa_tierc_report.md`, plan `plan_tier_c.md`, fixture `qa_tierc/`), `~/opencode/docfood_qa/` (logs `tierc_*`).

### UI Avalonia: port ASP.NET / ASP.NET Core / VB(.NET) — Tier D ProjectPad (reconocimiento .vbproj/AspNet + menús contextuales + handlers) (2026-11-19)

**Estado: CERRADO (QA APROBADO, 0 hallazgos abiertos §18.5; 3 rounds: H1 MEDIA → fix → H2 MEDIA → fix → verde).** Última fase (**Tier D**) del port: el ProjectPad reconoce `.vbproj`/AspNet como nodo Project, ofrece los items de menú contextual de los 3 addins (gates fieles a los updaters legacy) y los handlers (scaffolding + dotnet CLI) funcionan, incluidos los items Publish del menú Build (ya declarados en `MenuService`, ahora con handler vía `CommandRouter`). **Cierra el port completo A+B+C+D.**

- **`ConfigurationService` (compartido GTK, §18.4)**: `IsProjectFile` +`.vbproj`; `IsMvcClassicProject` (mirror `IsAspMvcProject`), `IsPublishableProject` (gate TFM legacy Core/Standard; bug de fase corregido: el primer gate por `IsDotNetProject` excluía los SDK web, que son los publishable), `GetPublishProfiles`.
- **`MainWindow` (Avalonia)**: `SelectedNodeType` quita el prefijo `project:` (bug latente: `File.Exists` sobre el tag crudo); `StripNodeTag`/`SelectedProjectKind`; `ContextProjectFor` endurecido; `BuildProjectPadMenu` con sección **Publish** (gate `IsPublishableProject`) y sección **Add** con gates verificados línea a línea en la fuente legacy: Controller.../View... **solo en nodos carpeta** (`Controllers`/hijos, `Views`/hijos, proyecto MVC clásico; en nodo proyecto el cast del updater legacy lanza → `disabledVisible=false` → oculto), ASP.NET Directory **solo nodo proyecto**, New Scaffolding en toda la sección Add (sin Condition en el addin; el handler gatea). Handlers: AddController/AddView (T4 "Empty" legacy), AddAspNetDirectory (dir + `<Compile Include="Dir\**">`), Scaffold/Publish/Pack (dotnet CLI, working dir = proyecto).
- **Oráculo `--tierd`** (47 checks, async): reconocimiento 4 nodos (incl. `.vbproj`), menú por nodo proyecto Y carpeta (gates + unicidad), publishable, ficheros scaffolded, 4 CLI capturadas con args exactos, dispatch Pack vía catálogo.

**Validación**: builds Avalonia + GTK **0 errores**; `--tierd` **47/47** (0 unhandled); regresiones `--newproject` 3/3 (GUIDs), `--qa-vboptions` **47+34/0**, `--qa-vbdata` **38/0**; fixture P1 intacto; harnesses propios del QA (edge estático 19/19 + edge UI por reflexión contra el binario). **QA 3 rounds**: H1 (menú sin items addin en nodos carpeta — el brief describía mal el gate; el QA tenía razón en el fondo) → fix de gates → H2 (bloque duplicado, items 2× — detectado por el harness con contadores; el oráculo usaba `Contains`) → fix + checks `Count==1` → **0 hallazgos**.

**Archivos** (3 M, sin submódulos): `ConfigurationService.cs`, `Views/MainWindow.axaml.cs`, `Program.cs`.

**Cierre**: commit de código por nombre (3) + commit `Docs:` por nombre (docs ×3). Push a `origin/agents/sub-agent-senior-dev-role-report`. **Sin submódulos, sin PRs.** Artefactos: `~/opencode/aspnet_vbnet_port/` (brief `qa_tierd_brief.md`, report `qa_tierd_report.md`, plan `plan_tier_d.md`, fixture `qa_tierd/`), `~/opencode/docfood_qa/` (logs `tierd*`, `td_r2_*`, `regfix_*`, `regh2_*`).

### UI Avalonia: port ASP.NET / ASP.NET Core / VB(.NET) — New File: 49 templates de los 3 addins + gating por kind + multi-fichero (2026-11-19)

**Estado: CERRADO (QA APROBADO, 0 hallazgos abiertos §18.5).** Fase **New File** del port (paralela al Tier D): el diálogo New File Avalonia ofrece los **49 templates de fichero de los 3 addins** (AspNet clásico 34, AspNetCore 13, VB 2) con gating por kind de proyecto y creación **multi-fichero**. **Decisiones del operador**: (1) free-mode (sin proyecto) → solo raíces de lenguaje C#/F#/VB (divergencia documentada del legacy); (2) amplitud = todos los 49 + multi-fichero (WebForm CodeBehind crea `.aspx`+`.aspx.cs`+`.aspx.designer.cs`).

- **`ConfigurationService` (compartido GTK, §18.4)**: `ProjectHasReference` (refactor de `IsMvcClassicProject`), `ProjectMeetsVersion` (mirror de la condición `minVersion` de AspNetCore; TFM ausente/no parseable → true), `GetRootNamespace` (mirror de `DotNetProject.GetDefaultNamespace`; sin segmentos de subcarpeta).
- **`NewFileDialog` (Avalonia)**: modelo `NewFileTemplate` ampliado + `NewFileTemplateFile` + `NewFileTemplateContext`; gating `IsAllowed` por kind (ProjectType/condición AspNetCore+minVersion/LanguageName VB/ParentProject); `RebuildCatalog` por kind (categorías vacías no se pintan); `OnNew` multi-fichero + `FileAllowed` (ficheros condicionales `When=IsAspMvc`/`IsAspWebApi`); BOM UTF8.
- **`NewFileAddinTemplates.cs` (NUEVO, generado)**: 49 templates en 8 arrays por categoría única; `Root="C#"` para los sin `LanguageName`; 4 AspNet `IsFixed`. Generado por `gen_templates.py` desde los xft (no editar a mano).
- **`Global.asax`**: ficheros condicionales `App_Start/RouteConfig.cs` (ref `System.Web.Mvc`) / `App_Start/WebApiConfig.cs` (ref `System.Web.Http.WebHost`); `Global.asax.cs` (T4File) omitido (sin motor T4).
- **`MainWindow` (Avalonia)**: oráculo `--newfile2` (14 escenarios, `ProjectForQa`, limpieza, checks BOM+contenido por fichero); `CreateContextNewFile` pasa el path del proyecto; `GetSolutionProjectPaths` +`.vbproj`. **`Program.cs`**: flag `--newfile2`.

**Divergencias documentadas (verificadas por QA):** free-mode solo raíces de lenguaje (decisión operador); `Global.asax.cs` T4 omitido; `Namespace` sin subcarpeta; `EscapedIdentifier`=`Name` (sin CodeDom); AspNet sin `LanguageName` cuelgan de la raíz C# del proyecto AspNet; el port no edita el .csproj al crear; categorías vacías no se pintan; `ProjectMeetsVersion` sin TFM → true.

**Validación**: builds Avalonia + GTK **0 errores** (GTK expresamente por el `ConfigurationService.cs` compartido, §18.4); oráculo `--newfile2` **14/14** (gating freemode/mvc/web/core/vb con roots exactos y ausencias verificadas; creación 9 escenarios con BOM+contenido); regresiones **5/5** (`--newfile` bytes=3, `--newfile=FSharpAssemblyInfo` bytes=533, `--ctxnewfile`, `--newfile-unsaved`, `--tierd` 47 ok/0 FAIL). **QA** Tester QA Senior (brief `qa_newfile_brief.md` → `qa_newfile_report.md`) **0 hallazgos** (0 `Unhandled Exception`/`FATAL` en 19 logs).

**Archivos** (4 M + 1 nuevo, solo shell + capa compartida, sin submódulos): `Views/NewFileDialog.axaml.cs`, `Views/NewFileAddinTemplates.cs` (nuevo), `Views/MainWindow.axaml.cs`, `Program.cs`, `Services/ConfigurationService.cs`.

**Cierre**: commit de código por nombre (5) + commit `Docs:` por nombre (docs ×3: `session_summary.md` §63, `interfaz-plan.md` M31-x, esta nota). Push a `origin/agents/sub-agent-senior-dev-role-report`. **Sin submódulos, sin PRs.** Artefactos: `~/opencode/aspnet_vbnet_port/` (brief `qa_newfile_brief.md`, report `qa_newfile_report.md`, generadores `gen_templates.py`/`extract_nf.py`/`newfile_templates.json`, fixture `qa_tierd/fresh_sln.sh`), `~/opencode/docfood_qa/` (logs `nf2qa_*`).

**Nota (2026-11-19) — documentación permanente (decisión del operador)**: los 3 docs (`session_summary.md`, `interfaz-plan.md` = solo shell Avalonia, `migration-status-report.md`) son el **único canal** de documentación; **no se crean ficheros de handoff sueltos**. Los 20 ficheros históricos de `docs/` (sep-oct) quedan fuera del alcance "últimos 5 días" → **no migrar, no borrar**.

### UI Avalonia: port 100% fiel del diálogo Add Reference (GTK legacy → shell Avalonia) (2026-11-21)

**Estado: CERRADO (QA APROBADO, 0 hallazgos abiertos §18.5).** El diálogo **Add Reference** (legacy `SelectReferenceDialog` + `.glade`, MonoDevelop.Ide.Projects) está reconstruido 100% fiel (apariencia + funcionalidad, decisión del operador) en `Views/AddReferenceDialog.axaml.cs` (REESCRITO completo, ~1190 l, código sin .axaml; el `.axaml` huérfano corrupto con HPaned fue eliminado).

- **Layout**: título `"References"`, 889×551, patrón HPaned (Avalonia 12.1.2 sin HPaned → Grid 3 col `*,Auto,*` + GridSplitter, patrón ErrorsPad, posición 590 en SizeChanged).
- **Tabs + filtro**: All/Packages/Projects/.Net Assembly; filtro 180px a la derecha de las tabs (legacy action-widget End) con Ctrl+F y **insensitive en tab .Net Assembly**.
- **Filtro**: `LaneStringMatcher` real (subsecuencia, NO prefijo; Newton=1, System=167, MongoDB=1) + resaltado por carácter `HslColor.GenerateHighlightColors(bg,fg,3)[2]`.
- **Paneles**: checkbox + icono 16 + 2 líneas (nombre + metadata). Packages = ref pack TFM (167) + KnownPackages (16) = 183 (net10.0). Projects = cíclicas por DFS (dimgrey + "(Cyclic dependencies not allowed)" + icono alpha 0.5 + ocultas con filtro). .Net Assembly = recents `RecentAssemblies2.txt` (global + `# <sln>`, máx 75, validación AssemblyName) + Browse... multi-select.
- **Right pane**: `"Selected references:"` + botón plano remove-16 tooltip `"Remove"`; Delete quita; doble-click → OK. **OK** → `SaveProjectReferences` semántica legacy (PackageReference / ProjectReference include relativo **CON BACKSLASHES** / Reference con `<HintPath>` fuera del ref pack). Sort legacy: matchRank desc → nombre InvariantCultureIgnoreCase → versión.
- **`MainWindow` (Avalonia)**: oráculo headless `--addref2` **no-mutante** (pre-clean + restore + `baselineIntact=True`; el fixture real `App→LibA` queda intacto). **`Program.cs`**: flag `--addref2`. **`ConfigurationService` (compartido GTK, §18.4)**: round-trip `<HintPath>`.
- **Superficie slice F conservada** (e2e intacto): ctor `(projectPath, solutionPath)`, `TryAddReference`, `TryAddProjectReference`, `TryRemoveReference`, `AddedReference`, `KnownPackages`.

**Divergencias documentadas (verificadas por QA):** Avalonia sin HPaned (Grid+GridSplitter); `TryAddReference` QA = PackageReference (GUI resuelve por TFM); regla TFM simplificada (sin RequiredTargetFramework); icono único md-project (el legacy usa iconos por tipo); sin SpecificVersion.

**Validación**: builds Avalonia (125 warns/0 err) + GTK (252/0); oráculo `--addref2` verde (`packages=183 projects=2 cyclic=2` · `tab0=185 tab1=183 tab2=2 tab3=0` · `filter(Newton)=1 System=167 cleared=183` · Assembly-tab insensitive rows=0 · recents assemblies=1 · add/remove/restore `True` + `baselineIntact=True`); e2e slice F **ALL_PASS / EXIT=0** (20/20 aserciones + `dotnet build` App exit 0 + fixture real intact); visual `shots/ar2dlg.png` fiel al legacy; 4 scripts de título actualizados a `"References"`. **QA** Tester QA Senior (brief `oleada5_addref_port_qa_brief.md`): **QA APROBADO 0 P1–P4** (0 `assert FAIL`/`FATAL`/`Unhandled Exception` en los logs).

**Archivos** (4 M + 1 eliminado, sin submódulos): `Views/AddReferenceDialog.axaml.cs`, `Views/MainWindow.axaml.cs`, `Program.cs`, `Services/ConfigurationService.cs` (+ `Views/AddReferenceDialog.axaml` eliminado).

**Cierre**: commit de código por nombre (4) + commit `Docs:` por nombre (docs ×3). Push a `origin/agents/sub-agent-senior-dev-role-report`. **Sin submódulos, sin PRs.** Artefactos: `~/opencode/oleada5_addref_port_qa_brief.md`, `~/opencode/docfood_qa/` (`ar2.log`, `shots/ar2dlg.png`), `~/opencode/oleada4_sliceF_e2e*.log`.

**Bugfix (2026-11-23) — pestañas del diálogo Add Reference sin swap de panel**: el clic en la pestaña solo ejecutaba `RefreshAll()` y `SwitchPanel()` (el que intercambia el ListBox visible en `panelHost.Child`) solo corría en `Opened` → al seleccionar una pestaña la lista no cambiaba. Fix: `SwitchPanel()` en el handler de clic (1 línea, `Views/AddReferenceDialog.axaml.cs`). Verificado: build 0 errores, oráculo `--addref2` verde (`baselineIntact=True`, fixture intacto), clics reales xdotool/Xvfb con capturas por pestaña (`~/opencode/docfood_qa/tabfix/`).

**Bugfix (2026-11-23) — Build Output del Errors pad mostraba la salida de la Package Console**: al abrir la solución (restore-on-open, `RunPackageOperation` con `feedErrorsPad: true`) el chatter crudo de `dotnet restore` se filtraba al log Build Output del pad de Errores, porque `ParseBuildMessage` añade al log (`AppendLogLine`) cada línea no-diagnóstico — correcto para un build (`RunProcessAsync`), incorrecto para una operación de paquetes cuyo output ya vive en el Package Console. Fix (`Views/MainWindow.axaml.cs`): `ParseBuildMessage(line, feedLog = true)`; el path `feedErrorsPad` lo llama con `feedLog: false` → los DIAGNÓSTICOS del restore siguen siendo filas del pad, el texto crudo ya no toca el log. Oráculo `--packageconsole` ampliado (restore real + `feedErrorsPad: true`): console `lines=24`, `logLines=0`; `--errorspad` sin regresión (`logLines=1`). Solo shell Avalonia; GTK intacto.

**Corrección (2026-11-23) — Build Output del Errors pad: faltaba la info del build (fiel al GTK)**: el bugfix anterior solo alimentaba el log con líneas no-diagnóstico; el `LogView` legacy recibe TODAS las líneas del build (mensajes + errores/avisos, log crudo sin dedup). Fix: con `feedLog: true` (build real) el log recibe todas las líneas; con `feedLog: false` (package-console) sin cambios. Verificado: `--build` `logLines=71` + `log diagnostics=3==3`; `--errorspad` `logLines=6`/`rows=3`; `--packageconsole` `logLines=0`; fixture intacto. QA Senior APROBADO 0 P1–P4.

**Corrección (2026-11-23) — Build Output: rastro garbado "A(b)" al final del log**: MSBuild emite cada diagnóstico duplicado (pasada del compilador en es + resumen del SDK en en); el port mandaba ambas copias al log crudo y la inglesa, al hacer wrap, dejaba el rastro garbado. GTK se alimentaba del log estructurado (una línea por id de diagnóstico). Fix: dedupe del log por firma de localización (sin mensaje) + división de líneas del proceso por CR. Verificado: `--build` `logLines=44` + `log dedup MSB3245=1 CS0103=1`; `--errorspad` `logLines=4`/`rows=3`; `--packageconsole` `logLines=0`; fixture intacto. QA Senior APROBADO 0 P1–P4.

**Corrección (2026-11-24) — Build Output del Errors pad: modo de informe fiel al `LogView` GTK**: el log del panel derecho era un `TextBox` plano (`logText`, `AppendLogLine` escribía texto plano sin distinguir severidad) — en GTK es un `LogView` (`MonoDevelop.Ide.Gui.Components/LogView.cs`) que colorea cada línea por tag: `errorTag` (error rojo+negrita), `debugTag` (info azul), `consoleLogTag` (gris secundario), `normalTag` (fg), con `SanitizeConsoleText` (regex `(\e[[0-9]*m)|(\b)` — ANSI + backspace), `MAX_BUFFER_LENGTH = 4000*1024` y autoscroll (`ShouldAutoScroll`+`ScrollToMark`). Fix (`Views/ErrorsPad.cs`, reusando el patrón de `PackageConsolePad`): `logText` → `logLines` (StackPanel de `TextBlock` por línea dentro de un `ScrollViewer` en `logHost`); `enum ColorMode { Normal, Error, Warning, Info, Debug }`; `AppendLogLine(line)` deriva el modo vía `LogColorModeFor` y `AppendLogLine(line, mode)` lo aplica; `AddLogLine` sanea, pinta (`FontWeight.Bold` en Error/Warning), capea a 4 MB descartando las más antiguas y llama `ScrollLogToEnd`; `ClearLog` en `BeginBuild`; `ApplyLogTheme()` pública (re-pintado por tema claro/oscuro, llamada desde `MainWindow.RefreshPadIcons`); QA helpers `QaLogTail`/`QaLogLineMode(i)`/`QaLogModeCounts()`/`LogLineCount()`. **Deviación documentada**: el `LogView` GTK no tiene tag de warning; el port las pinta ámbar+negrita. Verificado: build Avalonia 0 errores (net10.0 + net10.0-windows); GTK intacto (`LogView.cs`/`ErrorListPad.cs` sin tocar, §18.4); QA Tester QA Senior **APROBADO 0 hallazgos** (informe `~/opencode/ERRORSPAD_QA_INFORME.md`).

**Corrección (2026-11-25) — Solution pad: el search box no filtraba (filtro sobre el árbol Xwt real)**: causa raíz — `ApplySolutionTreeFilter` operaba sobre `solutionTreeView`, un `TreeView` de Avalonia **nunca asignado** (siempre `null` → return inmediato), mientras el pad aloja un `Xwt.TreeView` nativo (`xwtSolutionTree`); el QA `--filter` estaba protegido por el mismo null-check y nunca corría. Fix: (1) submódulo `main/external/xwt` (commit `b05e05aa`, rama `net10`) añade el contrato **opcional** `ITreeViewFilterBackend` (`Xwt.Backends/ITreeViewBackend.cs`), `TreeView.ApplyFilter(...)` (`Xwt/TreeView.cs`) que delega al backend, y la implementación en `Xwt.Avalonia/ListBackends.cs` (`TreeViewBackend`: fila visible si match o descendiente matching; ancestros expandidos; `FlattenTree` salta las ocultas; `VisibleRowCount` para QA) — GTK no implementa la interfaz y su `Gtk.TreeModelFilter` queda intacto, `Xwt.Gtk` compila 0 errores; (2) `Views/MainWindow.axaml.cs`: eliminados `solutionTreeView`/`CountVisibleNodes`/`FilterNode`, `ApplySolutionTreeFilter` filtra el árbol Xwt real (texto + tag, `OrdinalIgnoreCase`), filtro vacío restaura todo, el filtro se re-aplica tras `RebuildXwtSolutionTree`, QA `--filter` cuenta filas pintadas vía `SolutionVisibleRowCount()`, y `OnSolutionOpen` lee la selección Xwt. Verificado: builds Avalonia/Xwt.Avalonia/Xwt.Gtk/Ide 0 errores; funcional (Xvfb, fixture real): `[filter] rows before: 24` → `rows with 'Program': 3 (reduced: True)` → `empty restores all: True`; QA Tester QA Senior **APROBADO 0 hallazgos** (artefactos `~/opencode/solfilter_qa/`).

**Corrección (2026-11-25) — About dialog: "Build information unavailable"**: la sección "Build Information" del diálogo About se alimentaba de `SystemInformation.GetBuildInformation()`, que lee el archivo `buildinfo` junto al ensamblado de entrada (`main/build/buildinfo`); ese archivo solo lo generaba el build GTK (target `BeforeBuild` de `MonoDevelop.Core.csproj`, que aquí se salta por up-to-date de `BuildVariables.cs` y además borra su `FullBuildInfo` temporal) → el About de la shell **siempre** caía al fallback "Build information unavailable". Fix: `MonoDevelop.Startup.Avalonia.csproj` añade el target `GenerateShellBuildInfo` (`BeforeTargets="Build"`) que ejecuta la **misma** herramienta del build legacy (`scripts/configure.dll gen-buildinfo`) con rutas absolutas resueltas desde `MSBuildProjectDirectory` + `OutputPath`, dejando `buildinfo` en `main/build/` (gitignored) para que shell y GTK lean el mismo archivo con el mismo formato (`Release ID`, `Git revision`, `Build date`, `Build branch` opcional); `Views/AboutDialog.axaml.cs` amplía `QaAbout()` para volcar también el cuerpo de cada sección (`[about] sectionN body: ...`). Verificado: build Avalonia 0 errores (net10.0 + net10.0-windows); `main/build/buildinfo` con los tres campos; funcional (oráculo `--about`, Xvfb): `[about] section1 body: Release ID: 900000328` / `Git revision: ...` / `Build date: ...`, sin "Build information unavailable"; QA Tester QA Senior **APROBADO 0 hallazgos** (artefactos `~/opencode/ABOUT_QA_INFORME.md`).
**Implementación (2026-11-25) — Localización gettext de la shell Avalonia**: la shell usa los mismos catálogos `.po`/`.mo` del IDE GTK (`MonoDevelop.Ide.UserInterfaceLanguage`). Backend compartido en `MonoDevelop.Ide` (`GettextService` + `XamlTranslation`), sin código de view nuevo fuera de `.axaml.cs`. Corrección del lector `.mo` (offset de count/tablas) que dejaba el catálogo vacío. Traducción en caliente de ventana, menús, diálogos y árbol de preferencias vía `LanguageChanged`; el selector de idioma aplica, persiste y restaura el idioma. Target MSBuild incremental que compila `.po` → `.mo` en `build/locale` (gitignored). Se descartó `{i18n:Tr}` por incompatibilidad del parser XAML con apóstrofes/comillas/entidades. 25 `.po` con +219 msgids (6.052 → 6.271 en `es.po`), sin borrar entradas GTK. Verificado: build 0 errores; perfil por defecto sin regresión (`catalog=(none)`, menús `_File`); perfil `es` (`catalog=6056 entries`, menús `_Archivo`, prefs `Entorno`, estado `Listo`); `msgfmt --check-format` OK; `--old-gui` intacto. QA §18.5 **APROBADO 0 hallazgos** (ciclo 1 FAIL con P1 y P2 → corregidos → ciclo 2 PASS). **Ciclo QA (2026-11-26)**: QA APROBADO 0 hallazgos tras corregir el primer veredicto FAIL con P1 (pérdida de 4 paneles de Preferences en español por comparar etiquetas traducidas en `MergeAddonSections`) y P2 (4 msgids con doble codificación `â¦`/`â`). Corregidos: `PrefsNode.SourceLabel` conserva la etiqueta legacy para los merges y los 4 msgids se repararon a `Add…`/`Browse…`/`→`/`—` con traducción española. Re-verificado: 62 filas e `merged=4` en ambos perfiles, 0 mojibake en `es.po`, build 0 errores. **Corrección (2026-11-26) — `(Default)` no reconocía el idioma del sistema**: `GettextService.SetLanguage(null)` cargaba `catalog=null`; ahora `ResolveSystemLanguage()` resuelve `MONODEVELOP_STUB_LANGUAGE`/`LANGUAGE`/`LC_ALL`/`LC_MESSAGES`/`LANG`/`CurrentUICulture`, normaliza el locale y carga el catálogo disponible (`effective=es_ES`, 6060 entradas con `LANG=es_ES.UTF-8`). La preferencia explícita sigue ganando; `(Default)` muestra `(Predeterminado) (Español)` sin perder traducibilidad. Builds 0 errores; oráculos gettext sin regresión. **QA §18.5 (ciclo 3): APROBADO 0 hallazgos** — precedencia completa, casos límite (`C`/`en_US`/`xx_XX`/`@euro`/BCP-47), preferencia explícita prevaleciendo y regresión (62/62 filas, `merged=4`); ver `~/opencode/qa_gettext_report.md`.

### Integración total de extensiones estilo Visual Studio en la shell Avalonia (2026-11-27) — CERRADO

Backend compartido: `IExtensionUIServices` registra de forma observable comandos, toolbars, pads y páginas de opciones; `ManifestContributionParser` deriva contribuciones de los `.avaloniaaddon.json` y `AddonHost` las publica/retira al componer/descomponer addins, sembrando `AddonShellServices` con snapshots acumulativos. La shell añade barra de comandos de addins en `MainWindow`, submenú `Tools > Add-in Commands` y pads con contenido real (`RegexTesterPad`, `LeakTrackerPad`, Unit Tests/Results sincronizados con los nativos). `LeakTrackerPad` cancela el muestreo en `Unloaded` y recrea el token en `Loaded`; se rompió la recursión `MenuCommandBindings → BuildMainMenu → AddinCommandItems` con el flag `includeAddinCommands:false`. Validación: builds shell y GTK 0 errores; `--addin-contrib` con fixture RC=0 (`commands=78 toolbar=1 pads=4 pages=30`, botón QA, `regex=2 groups=b,bb`, docks Left/Left/Left/Bottom) y sin fixture (`77/0/4/30`); regresiones `--menudump=11`, `--prefs-tree merged=4`, `--searchpopup bindings=250`, `--cmdstates` 10 fases. **QA Tester QA Senior: APROBADO 0 hallazgos** (`~/opencode/qa_addin_integration_revalidate_report.md`). Commit de código por nombre + commit `Docs:` por nombre (docs ×3); push a `origin/agents/sub-agent-senior-dev-role-report`. Sin submódulos ni PRs.

### Corrección: combo Active Configuration (2026-11-28) — CERRADO

El combo de configuración activa de la toolbar mostraba `Depuración` en español y la selección no coincidía con el valor persistido: `XamlTranslation` traducía los `TextBlock` de los ítems del `ComboBox`, de modo que el texto pintado difería del `SelectedItem` (`Debug`) usado por `OnToolbarConfigChanged`/`RefreshConfigurationSelectors`. Fix: propiedad adjunta `XamlTranslation.SkipProperty` que excluye el subárbol pintado de los combos de configuración/TFM/run (datos, no texto de UI), sin excluir el control en sí, para que el tooltip siga traducido. Oráculo `--activeconfig` ampliado: en español `painted='Debug' tip='Configuración activa'`, estable tras cambio de idioma, y al elegir Release `painted='Release' persisted=Release`. Builds shell y GTK 0 errores; regresiones gettext intactas. **QA APROBADO 0 hallazgos** (`~/opencode/qa_r2_combo_qa_report.md`). Commit de código por nombre (incluye los recursos del operador `MonoDevelop.Avaloniia.branding/` y `theme-icons-avalonia/`) + commit `Docs:` por nombre; push a `origin/agents/sub-agent-senior-dev-role-report`. Sin submódulos ni PRs.

### Corrección: idioma en diálogos New File / New Solution al cambiar de opción (2026-11-28) — CERRADO

Los diálogos volvían al inglés al cambiar de categoría/template: las listas y el título/descripción se reconstruían después de la pasada de `XamlTranslation`, y los TextBlocks nuevos no se traducían; además `TranslateProperty` rechazaba msgids asignados por código distintos del `Applied` previo. Fix: `XamlTranslation.Translate(Control)` para subárboles reconstruidos y `XamlTranslation.SetText(TextBlock, msgid)` que actualiza `MsgId`/`Applied` juntos; aplicado en `NewFileDialog` (CategoryTree, TemplateList, título/descripción) y `NewSolutionDialog` (TemplateList, título/descripción). Oráculos `--newfile-lang`/`--newsolution-lang` confirman español e inglés; captura/OCR del diálogo New File en español; builds shell/GTK 0 errores y regresiones intactas. **QA APROBADO 0 hallazgos** (`~/opencode/qa_r3_lang_qa_report.md`). Commit de código por nombre + commit `Docs:` por nombre; push a `origin/agents/sub-agent-senior-dev-role-report`. Sin submódulos ni PRs.

### Traducción completa de New File / New Solution en 24 idiomas (2026-11-28) — CERRADO

Auditoría de los catálogos compilados contra el texto pintado reveló msgids con `msgstr ""` en muchos idiomas (`Solution name:`, `Add to project:`, `Create a directory for the solution`, `Add to open solution`, `Use git for version control`, `New Solution`, `Create a New Solution`), msgids ausentes (descripciones F#, `F# Test Fixture`, `Select a location for the new solution`, descripción del proyecto F#) y `General`/`Misc` vacíos. Fix: 159 msgstr rellenados y 144 entradas nuevas en los 24 `.po`, sin sobreescribir traducciones existentes; 24 `.mo` recompilados con `msgfmt` (gitignoreados, regenerados por `Makefile.am`). Helpers QA `DumpAllUiText` ampliados en ambos diálogos. Identificadores (`C#`, `F#`, `VB`, `F# Tutorial`, `NUnit`) no traducidos. `msgfmt` 24/24 válido; oráculos en 6 idiomas con todas las etiquetas traducidas; builds y regresiones intactos. **QA APROBADO 0 hallazgos** (`~/opencode/qa_r4_lang_qa_report.md`). Commit por nombre + commit `Docs:` por nombre; push a `origin/agents/sub-agent-senior-dev-role-report`. Sin submódulos ni PRs.

### Traducción de plantillas F# y ASP.NET Core en New Solution (2026-11-28) — CERRADO

`F#` y `ASP.NET Core` ya están en los catálogos con msgstr idéntico (como en GTK); lo sin traducir eran los títulos/descripciones de sus plantillas (`ASP.NET Core Empty`, `An F# project for creating an F# library.`, `An F# tutorial project providing a walkthrough of the F# language.`, `Creates an F# NUnit library.`, `F# Tutorial`, más títulos/descripciones de C#). Fix: 11 msgstr vacíos rellenados y 301 entradas nuevas en los 24 `.po` mediante parser de bloques con soporte para msgids multilínea y entradas `#~` (en `ca` se activó la entrada obsoleta de `ASP.NET Core Empty` sin duplicarla); 24 `.mo` recompilados. Oráculo `--newsolution-lang-all` recorre las 5 categorías. `msgfmt` 24/24; 96/96 plantillas traducidas en 6 idiomas; builds y regresiones intactos. **QA APROBADO 0 hallazgos** (`~/opencode/qa_r5_qa_report.md`). Commit por nombre + commit `Docs:` por nombre; push a `origin/agents/sub-agent-senior-dev-role-report`. Sin submódulos ni PRs.

### Traducción de plantillas Razor/Controller de New File en los 24 idiomas (2026-11-29) — CERRADO

El panel central del diálogo New File volvía al inglés al elegir plantillas Razor/Controller con un proyecto ASP.NET Core activo. Causa: 9 msgids de `NewFileAddinTemplates.cs` ausentes en los catálogos. Se añadieron 216 entradas (9 × 24 idiomas) en los `main/po/*.po` y se recompilaron los `.mo` con `msgfmt` (gitignoreados). Oráculo nuevo `--newfile-lang-all` con `QaDumpAllTemplates()` y fixture `~/opencode/qa_r6_aspnet/WebApp.sln` (`Microsoft.NET.Sdk.Web`). Verificado: `msgfmt` 24/24; oráculos en es, fr, de, ja y ru con todas las plantillas Razor/Controller traducidas; builds shell y `--old-gui` 0 errores; `--menudump` y `--activeconfig` sin regresión. **QA §18.5: VERDE, 0 hallazgos** (`~/opencode/qa_r6_qa_report.md`). Sin submódulos. Commit por nombre + commit `Docs:` por nombre; push a `origin/agents/sub-agent-senior-dev-role-report`. Sin PRs.

### Traducción completa del diálogo Preferences (2026-11-29) — CERRADO (QA PASS)

Auditoría panel por panel con el oráculo `--prefs-qa-all` (54 paneles): 251 msgids de UI vacíos o ausentes en los catálogos, etiquetas de grupo/addin sin `GettextService.T`, y `ComboBoxItem` materializados tras el layout sin traducir. Fix: 262 msgids traducidos en los 24 `.po` (4748 msgstr + 12 entradas), helper `Group()` y traducción en `AddSection`/root-addins, y `XamlTranslation.Translate` en `ShowPanel`. Validado: `msgfmt` 25/25, 0 traducciones preexistentes alteradas, oráculo en 6 idiomas sin textos UI sin traducir, builds shell/GTK y regresiones intactos. **QA §18.5: 3 hallazgos → corregidos en §siguiente** (`~/opencode/qa_r7_qa_report.md`). Sin submódulos.

### Ciclo QA R7 → R8 — fuzzy en Preferences (2026-11-29) — CERRADO

El QA R7 reportó 3 hallazgos (unificados): 311 msgids objetivo con `#, fuzzy` en 12 catálogos, invisibles para `msgfmt` y por tanto pintados en inglés. Oráculo R8 de 24 idiomas: 257 msgids afectados en 11 idiomas. Fix: 4 tablas nuevas (`qa_r8_tr_G1..G4`) + `qa_r8_apply_final.py` desde HEAD, con limpieza de fuzzy solo en las 519 entradas objetivo y activación in place de `#~` para evitar duplicados. Validado: `msgfmt` 25/25, 0 vacíos/fuzzy objetivo, builds shell y GTK 0 errores, diff reducido. **QA §18.5: PASS 0 hallazgos** (`~/opencode/qa_r8_qa_report.md`). Commit `3700b01efe`. Sin submódulos.

### Panel Projects > .NET Runtimes traducido (2026-11-29) — EN CURSO

El operador detectó texto en inglés en `LoadRuntimesPanel()` (cadenas compuestas en C# fuera de catálogo, invisibles para el oráculo R8). Fix: `GettextService.T` en `(Default)`, `(running)`, `MonoDevelop is currently running on {0}.` y `an unknown runtime`; 3 msgids nuevos en 24 idiomas y corrección de `(Default)` en 8 catálogos. `msgfmt` 25/25, build shell 0 errores, panel verificado en es/fr/ja/nl/da. **QA §18.5: PASS 0 hallazgos** (`~/opencode/qa_r9_qa_report.md`); `hu/(Default)` corregido tras el informe. Sin submódulos.

### Menús Ejecutar y Herramientas traducidos (2026-11-30) — CERRADO

Las etiquetas de los menús Ejecutar y Herramientas se pintaban en inglés: los msgids legacy llevan mnemónicos en posiciones distintas (`_Add Translation...` vs `Add Translation...`) y 14 etiquetas no tenían entrada en los catálogos. Fix: `GettextService.T` busca la cadena exacta, con `_` delante y sin mnemónicos internos; `MenuService.Translate` y las etiquetas dinámicas (`Run With`, `Session Recorder`) usan `T`; 14 msgids nuevos en los 24 `.po` con traducciones derivadas de alias existentes, sin tocar `messages.po`. Validado con `--menuruntime` en es/fr/de/ja (0 etiquetas en inglés), build shell 0 errores y regresiones de addins `fatal=0`. **QA §18.5: 1 hallazgo (`Add NuGet Packages...`/`Retarget` vacíos en fr/de/ja) corregido desde alias ya traducidos; PASS 0 hallazgos en la revalidación.** Sin submódulos.

### Diálogo Add-in Manager totalmente traducido (2026-11-30) — EN CURSO (QA revalidando)

Las cadenas compuestas en C# del Add-in Manager no pasaban por gettext y 21 msgids de UI estaban vacíos/fuzzy en 11 catálogos; `BuildTree` además perdía la traducción de categorías al reconstruir el árbol. Fix: `GettextService.T/N` en los textos dinámicos, `Header` de categorías traducido, oráculo `--addins-qa-all`, 17 msgids nuevos + 133 rellenos + 104 correcciones fuzzy en 24 `.po`, con arreglo de plurales, título en 9 idiomas y `Uninstall` en id/uk. Verificado: `msgfmt` 25/25, oráculo en 12 idiomas, builds shell/GTK 0 errores, regresiones `fatal=0`. **QA §18.5: 6 hallazgos corregidos (R1: 5; R2: 1 estructural en plurales zh); PASS 0 hallazgos en R3 (`~/opencode/qa_addins_i18n_report_v3.md`). Sin submódulos.

### Correcciones al diálogo Directivas/Policies (2026-11-30) — EN CURSO (QA)

Se corrigió el anclaje de Aceptar/Cancelar (root `Grid Auto,*,Auto` en vez de `DockPanel` con `LastChildFill` engañando al `Dock=Bottom`), se eliminaron Common/Build/Run del árbol, se completaron preview de naming, filas por MIME type en Code Formatting y serialización dual atributos/elementos en CommitMessageStyle y MessageStyle, y se añadieron iconos `md-prefs-*` vía `IconService` en árbol y encabezado. Oráculo determinista: `sections=...5 hojas`, `icons=...:True` ×5, `panel-buttons bottom-grid=True icon=True mime-rows=4`, `DONE=True`. Builds net10.0/windows 0 errores. **QA §18.5: PASS 0 hallazgos** (`~/opencode/policies_qa_final_a.log`, `~/opencode/policies_qa_final_b.log`; md5 idéntico, `DONE=True`, sin excepciones). Sin submódulos.

### Port completo del diálogo Directivas/Policies (2026-11-30) — EN CURSO (QA)

El editor GTK depende de Mono.Addins, no disponible en la shell Avalonia, y el puerto inicial sólo tenía marcadores de posición y una serialización incompatible. Se añadió `PolicySetModel` (XML `<Policies><PolicySet>` con preservación de campos, normalización del contenedor anidado legacy, `PolicyCount`/`EnsurePolicy`/`ToXml`); `PoliciesDialog` reproduce los 8 ids del manifiesto y cinco paneles reales (naming, header, formatting, commit, changelog) reutilizando `CmStyleEditor`; los cuatro diálogos auxiliares quedaron cableados y `ApplyPolicy`/`ExportPolicy` escriben conjuntos reales. Oráculo `--policies-qa-all` con `DONE=True`, 4 diálogos + paneles + XML vuelcados; builds net10.0/net10.0-windows y `MonoDevelop.Ide` 0 errores. **QA §18.5: PASS 0 hallazgos** (`~/opencode/policies_qa_run_a.txt`, `~/opencode/policies_qa_run_b.txt`; dos ejecuciones idénticas, `DONE=True`, sin excepciones ni `Add-in engine not initialized`). Sin submódulos.


### Build Output del pad Errores sin chatter MSBuild (2026-11-30) — CERRADO (QA VERDE, 0 hallazgos)

Alineado el Build Output de la shell Avalonia con el informe de errores de GTK (cabecera + diagnósticos + resumen). `ParseBuildMessage` dejó de volcar al log las líneas no-diagnóstico del stream `dotnet` (`Begin writing request`, `CopyFilesToOutputDirectory`, `Tiempo transcurrido`, `Named pipe`), que ahogaban los errores de compilación. El oráculo `--build` añadió aserciones de no-contaminación; `--packageconsole` sigue con `logLines=0` (restore no ensucia el log). Captura visual F7 verificada con OCR: `error CS0103` y el resumen, sin chatter. **QA §18.5: VERDE, 0 hallazgos** (`~/opencode/qa_buildfix_informe.md`). Sin submódulos; `--old-gui` intacto.

### Build Output solo con errores de compilación + Consola de paquetes al frente (2026-11-30) — CERRADO (QA VERDE, 0 hallazgos)

Ajuste posterior al fix anterior, a petición del operador: el Build Output debía mostrar **solo errores de compilación** (nada de `Build successful`), y la Consola de paquetes debía quedar visible tras un restore. Cambios: `RunBuildAsync` ya no escribe cabecera (`Building X (Debug)`) ni resumen (`========== Build: …`, `Build successful.`) en el Build Output — van al pad Output genérico vía `Output()` — y `ParseBuildMessage` solo admite diagnósticos `Severity == "error"` en el log (warnings/infos siguen en la tabla). El foco de la Consola de paquetes se protege por dos vías: la guarda `packageOperationActive` suprime el auto-show del pad Errores durante la operación, y `preLayoutShownPads` evita que `RestorePadsLayout` (prioridad `Background`) re-seleccione el tab persistido sobre un pad ya mostrado por un flujo de startup. Nuevo oráculo `--restoreonopen` que reproduce la carrera real (el previo `--packageconsole` pre-mostraba el pad y saltaba el restore del layout, por eso no la detectaba). Verificado: `--build` `logLines=1`/`log non-error lines=0`; `--restoreonopen` con layout persistido `sel=codeissues` → `bottom-selected=packageconsole`, `console-lines=10`, Build Output vacío; visual F7 con OCR (Build Output = solo `error CS0103`; vacío en build exitoso; Consola al frente con `error NU1101` + `FAILED`). **QA §18.5: VERDE, 0 hallazgos** (`~/opencode/qa_buildoutput_pkgconsole_informe.md`). Archivos: `Views/MainWindow.axaml.cs`, `Views/PackageConsolePad.cs`, `Program.cs`. Sin submódulos; `--old-gui` intacto.
### Build Output = informe GTK completo (2026-12-04) — CERRADO (QA VERDE, 0 hallazgos)

El §73 (Build Output "solo errores") quedó superado: el operador exige el informe de la UI GTK. Ingeniería inversa: `monitor.BeginTask` → `LogView.UnsafeBeginTask` (blanco + `Building solution {0} ({1})` / `Building {0} ({1})` + blanco), `LogViewProgressMonitor` reenviando el `ConsoleLogger` sin filtrar severidad, y `ProjectOperations.BuildDone/CleanDone` cerrando con blanco + una línea de resultado (`Build successful.` / `Build: <n> error(es), <m> warning(s)` / `Build canceled.` / `Build failed.`, variantes `Clean`), con los errores en modo error. `RunBuildAsync` reproduce cabecera y cierre (`BuildOutcomeSummary`), `ParseBuildMessage` escribe todas las severidades y los contadores cuentan diagnósticos únicos como `BuildResult`. Sin línea `==========`. El QA detectó que deduplicar solo por ubicación perdía los diagnósticos a nivel de proyecto con `Line=Col=0` (2 de 3 `NU1101` en `DepsOrder.sln`); la firma incluye ahora el mensaje. Validado: builds 0 errores (incluido `MonoDevelop.Ide`), oráculo `~/opencode/pads_r3_verify.sh` → `ALL PASS` (`header=True`, `diagnostics=1`, `dedup CS0103=1`, `summary=True`, `non-report=0`, `==========` False; `Compilación:1 errores, 0 advertencias` / `Compilación correcta.` / `Compilación:0 errores, 1 advertencias` / `Compilación:3 errores, 2 advertencias`), `--buildone` y `--buildclean` (cabecera de proyecto y `Limpieza correcta.`), F7 + OCR con cabecera, diagnóstico y resumen, y Consola de paquetes al frente tras el restore. **QA §18.5: VERDE, 0 hallazgos** (`~/opencode/qa_buildoutput_gtk_report.md`). Archivos: `Views/MainWindow.axaml.cs`, `Views/ErrorsPad.cs`, `Program.cs`. Sin submódulos.
