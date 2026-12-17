# Historial de Cambios — WPC-SutilBox

El formato sigue [Keep a Changelog](https://keepachangelog.com/es-ES/1.0.0/).
Las versiones `1.1.x-beta` de 2026 describen el código actual de WPC-SutilBox.
Las notas históricas de `release_versiones/` anteriores a la Beta 1.1.1 pertenecen a la generación WassControlSys y no describen este binario.

## [1.1.6-beta] - 2026-12-16 (Beta 1.1.6 Estabilización visual)

### Corregido
* Inicio distribuye las tarjetas de estado en dos columnas en ventanas normales y cuatro en ventanas amplias.
* La tarjeta SMART del Dashboard muestra el detalle observado en lugar de una barra fija que aparentaba un porcentaje de salud.
* El distintivo SMART de Discos y espacio diferencia estados sin datos, correcto y requiere revisión mediante colores semánticos.
* Identidad de ensamblado, manifiesto y documentación actualizada a `1.1.6-beta` / `1.1.6.0`.

### Validación y límites
* La suite Release pasó 62/62 en una ejecución previa; la verificación más reciente dio 61/62 por un fallo de render WPF al cargar Gestión de procesos (`DeferredAppResourceReference.GetValue`). No distribuir hasta resolverlo.
* NuGet reporta `NU1900` porque no pudo consultar el servicio de auditoría de vulnerabilidades en nuget.org.
* La auditoría manual completa de pantallas, permisos y estados de error en Windows sigue pendiente; esta beta no se declara estable ni lista para distribución general.

## [1.1.5-beta] - 2026-11-17 (Beta 1.1.5 Diagnóstico y consistencia)

### Añadido
* Pruebas interactivas individuales o secuenciales de teclado, mouse y pantalla, además de tono para la salida de audio predeterminada.
* Enumera dispositivos PnP adicionales y permite revisar el estado SMART expuesto por Windows.

### Corregido
* Los análisis prolongados muestran estado/progreso; el escaneo de almacenamiento reemplaza los resultados en vez de acumularlos y permite cancelar la previsualización de limpieza.
* Salud de discos, editor de perfiles, navegación de red y rutas de configuración conectados a sus vistas y datos correctos.
* Consolidadas las pantallas duplicadas de aplicaciones instaladas y Bloatware.
* Actualización de identidad del producto a `1.1.5-beta` / `1.1.5.0`.

### Límites
* La prueba de teclado/mouse no puede identificar cuál de varios dispositivos físicos produjo el evento; la prueba auditiva usa la salida predeterminada.
* La enumeración Plug and Play y SMART dependen de la información que Windows/controladores exponen. La prueba visual requiere confirmación del usuario.
* No se realizó prueba visual interactiva de la app en esta sesión; su build compiló sin errores.

## [1.1.4-beta] - 2026-10-15 (Beta 1.1.4 Perfiles de rendimiento)

### Añadido
* Confirmación explícita antes de aplicar un perfil o restaurar el estado capturado.
* Punto de restauración de Windows como prerequisito: si el servicio no está disponible o el punto no se crea, el perfil no se aplica.
* Resultado explícito (`ApplyProfileResult`) para éxito, cancelación y fallo.

### Cambiado
* El modo Equilibrado restaura únicamente el plan de energía y los servicios guardados en el snapshot.
* El snapshot se conserva si falla el plan de energía o cualquier servicio que se intenta restaurar.
* Si el plan de energía no se aplica o se cancela UAC, no continúan los ajustes de servicios ni las acciones secundarias.
* El estado visible del perfil solo cambia cuando el flujo termina con éxito.
* Los nombres de servicio duplicados se procesan una sola vez, sin distinguir mayúsculas.
* Identidad de producto sincronizada a `1.1.4-beta` / `1.1.4.0` y etiqueta del Dashboard actualizada.

### Limitaciones
* El snapshot no cubre todos los valores del Registro ni cada acción secundaria. Restaurar no es una reversión universal.
* `powercfg` se inicia elevado, pero esta versión no espera ni valida su código de salida.
* Algunos ajustes heredados (Windows Update, telemetría, indexación y throttling de red) no informan fielmente su resultado.
* La validación funcional en un Windows interactivo elevado sigue pendiente.

## [1.1.3-beta] - 2026 (Beta 1.1.3 Limpieza controlada)

### Añadido
* Previsualización cancelable de archivos temporales y borrado posterior solo de la lista confirmada.
* Resultado con archivos, bytes y fallos de acceso.

### Cambiado
* El Dashboard ya no encadena limpieza, vaciado de working sets y aplicación de perfiles.
* Papelera y caché de navegador quedan fuera de esta beta y se indican como no disponibles.

## [1.1.1-beta] - 2026-08-20 (Beta 1.1.1 Renacimiento)
### Añadido
* **Nuevo Dashboard Principal:** Tarjeta de Salud y Optimización con diagnóstico no destructivo y botón "Analizar y optimizar".
* **Monitoreo Global en Tiempo Real:** Módulos visuales modernos para CPU %, RAM %, Temperatura CPU y Batería.
* **Selector de Modos de Rendimiento:** Cards interactivas para modos Equilibrado, Gaming, Productividad y Desarrollo.
* **Centro de Actualizaciones Unificado:** Fusión de actualizaciones de aplicaciones (Winget) y parches del SO (Windows Update) en una sola vista con pestañas.
* **Confirmación de Actualización Global:** Cuadro de diálogo modal que solicita consentimiento antes de ejecutar actualizaciones masivas en Winget.

### Mejorado & Corregido
* **WingetService:** Eliminación de bloqueos infinitos en búsquedas mediante flags `--accept-source-agreements --include-unknown` y timeout de seguridad de 35s.
* **Navegación Lateral (Sidebar):** Limpieza de sub-botones redundantes bajo "Revisar mi PC", trasladando la interacción limpia al `TabControl` interno.
* **Compilación y Metadatos:** Actualización de identidad a WPC-SutilBox, manifiesto UAC v1.1.1.0 y compilación limpia con 0 advertencias y 0 errores.
* **Publicación:** Paquete **Autocontenido (Self-Contained Single-File)** para Windows x64.

---

## [1.1.0-beta] - 2026-08-20
### Cambiado
* Metamorfosis inicial del proyecto a `WPC-SutilBox` y RootNamespace `Wpc_SutilBox`.