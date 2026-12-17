# Beta 1.1.6 — Estabilización visual

**Versión:** `1.1.6-beta` (`1.1.6.0`)
**Estado:** en estabilización; todavía no declarada estable ni lista para distribución general.

## Alcance de esta actualización

- Inicio distribuye sus cuatro tarjetas de estado en dos columnas en ventanas normales y cuatro en ventanas amplias.
- El estado de salud SMART del Dashboard muestra el detalle disponible en vez de una barra fija que podía interpretarse como porcentaje medido.
- Los distintivos SMART de Discos y espacio reflejan con colores distintos los estados sin datos, correcto y requiere revisión.
- Metadatos de ensamblado, manifiesto y documentación alineados a `1.1.6`.

## Validación automatizada

- La ejecución previa de la suite pasó 62/62; en la verificación más reciente, 61/62 pasan y `MainWindow_AllSections_RenderWithoutBindingErrors` falla al cargar Gestión de procesos con `NullReferenceException` en `DeferredAppResourceReference.GetValue` durante `UpdateLayout`. Es un bloqueo pendiente, no una prueba superada.
- `dotnet build .\WPC-SutilBox.sln -c Release --no-restore -v:q`: 0 errores.
- NuGet produjo `NU1900` porque no pudo consultar `https://api.nuget.org/v3/index.json` para la auditoría de vulnerabilidades.

## Pendiente antes de una versión estable

- Identificar y corregir el fallo de render de Gestión de procesos y pasar la suite completa.
- Recorrer manualmente los módulos en Windows y comprobar visualmente estados cargando, vacíos, parciales y errores con datos reales.
- Revisar permisos y confirmaciones de las acciones que modifican el sistema; no se consideran validadas solo porque compilen o aparezcan en la UI.
- Repetir la verificación de dependencias cuando el servicio de NuGet esté disponible.
- Generar y comprobar un paquete Release actualizado después de cerrar esos puntos.

La automatización de render WPF no sustituye la verificación interactiva en hardware real. Por ello, esta beta sirve para continuar estabilización/pruebas, no como anuncio de que el producto está listo para distribución general.
