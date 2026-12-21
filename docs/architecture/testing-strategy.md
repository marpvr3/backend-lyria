# Estrategia de pruebas — Lyria

## Framework

- **xUnit v3** como framework de pruebas.
- **Microsoft Testing Platform (MTP)** como runner.
- **ArchUnitNET** para pruebas arquitectónicas.

## Tipos de pruebas

### Pruebas unitarias de Domain (`Lyria.Domain.UnitTests`)

- Validan la lógica de negocio pura.
- Sin dependencias de infraestructura.
- Prueban entidades, value objects, eventos de dominio y excepciones.

### Pruebas unitarias de Application (`Lyria.Application.UnitTests`)

- Validan los casos de uso y la lógica de aplicación.
- Pueden usar mocks para las abstracciones de infraestructura.
- Referencia Domain para crear objetos de prueba.

### Pruebas de integración de Infrastructure (`Lyria.Infrastructure.IntegrationTests`)

- Validan la integración con sistemas externos (base de datos, servicios).
- Prueban repositorios, DbContext y configuraciones de EF Core.
- Pueden requerir una instancia de SQL Server o contenedor.

### Pruebas funcionales de API (`Lyria.Api.FunctionalTests`)

- Validan el comportamiento de los endpoints HTTP.
- Usan `WebApplicationFactory` para crear un servidor en memoria.
- Prueban el pipeline completo: routing, serialización, respuestas.

### Pruebas arquitectónicas (`Lyria.ArchitectureTests`)

- Validan las reglas de dependencia entre capas.
- Verifican convenciones de código (ubicación de controllers, etc.).
- Usan ArchUnitNET con la API fluida.
- Se ejecutan en cada build.

## Convenciones

- Los nombres de los métodos de prueba usan el formato `MetodoOCondicion_Escenario_ResultadoEsperado`.
- No se crean pruebas vacías que siempre pasen.
- Las pruebas deben ser deterministas y repetibles.

## Ejecución

```bash
# Todas las pruebas
dotnet test Lyria.slnx --configuration Release

# Un proyecto específico
dotnet test tests/Lyria.ArchitectureTests --configuration Release

# Con filtro
dotnet test Lyria.slnx --filter "FullyQualifiedName~ArchitectureTests"
```

## Pruebas de autorización (diseño, Fase 8)

Estrategia aprobada el 2026-12-14 ([ADR-024](../adr/ADR-024-authorization-engine.md)). **Implementada en la entrega 4** para el motor (reglas puras, evaluador, consulta, Gate, Behavior, políticas y arquitectura) y **en la entrega 5** para las guardas, el último administrador, el rol móvil, la coordinación y la auditoría (con SQLite y dobles; la prueba del bloqueo real es **pendiente**); **en las entregas 6 y 7** para la protección de los 82 endpoints (matrices HTTP de los 21 y los 47 endpoints, propiedad, alcance Global/Establishment/Branch con el evaluador real sobre SQLite y pruebas de arquitectura); **pendiente** la validación con SQL Server real. La concurrencia exige SQL Server real y no está validada.

- **Función de evaluación pura:** matriz de alcances (Global, Establishment, Branch) y de permisos "Solo Global", sin base de datos, en `Lyria.Application.UnitTests`.
- **Evaluador y consultas:** pruebas de integración con SQLite para la lógica relacional (asignación vigente, rol activo, usuario activo).
- **Funcionales:** 401, 403 y éxito por endpoint protegido; cuenta suspendida; rutas propias con propiedad ajena.
- **Arquitectura:** se conservan sin debilitar `Authorization_HasNoGlobalFallbackPolicy` y `Authentication_DoesNotUseRolesToIdentifyTheUser`. Se agregarán (al finalizar la transición) reglas de que todo controlador declara autorización explícita o carácter público documentado, que no hay `Roles=` ni `IsInRole`, y que todo writer que reduce capacidad administrativa usa la guarda común.
- **Concurrencia del último administrador:** **SQLite no es evidencia válida** (no tiene `sp_getapplock` ni concurrencia equivalente). La corrección debe demostrarse con pruebas contra **SQL Server real**, en un entorno de pruebas autorizado. Hasta entonces la protección se considera **no validada**.
- **Auditoría:** el registro de denegaciones tras rollback y el comportamiento ante fallo del propio registro.

**Recuperación de cobertura (entrega 8.1).** Las lecturas administrativas contenidas ya no pueden probarse por HTTP (responden 401/403). Su contrato de negocio (campos serializados, códigos de error, paginación y filtros, validación de identificadores vacíos) se conserva con `ControllerInvoker` (pruebas funcionales): invoca la acción del controlador con el pipeline y los manejadores reales y los dobles de persistencia, retirando únicamente `AuthorizationBehavior`. Esas pruebas **no** prueban autorización (la prueban las matrices HTTP) ni el enlace de rutas o cadena de consulta del framework, que quedan sin cobertura mientras los endpoints estén contenidos.
