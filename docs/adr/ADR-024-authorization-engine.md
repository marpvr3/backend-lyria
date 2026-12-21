# ADR-024: Motor de autorización basado en permisos con alcance

## Estado

Aceptado como **decisión de diseño** (2026-12-14). **Implementación: pendiente.** Ninguna de las piezas descritas como "futuras" existe hoy en el código. El estado real de cada elemento se resume en [Estado de implementación](#estado-de-implementación).

Enmienda parcialmente [ADR-012](ADR-012-scoped-role-assignments.md), [ADR-021](ADR-021-public-catalog-query-endpoints.md) y [ADR-022](ADR-022-entity-audit-fields.md).

## Contexto

La Fase 8 se difirió en ADR-012 y ADR-021. Mientras tanto, la autenticación móvil (JWT + refresh tokens) quedó implementada, y también los endpoints administrativos de usuarios, roles, asignaciones, restricciones, catálogos, establecimientos y sedes. De los 82 endpoints de la API, **solo dos declaran `[Authorize]`** (`GET /api/v1/users/me` y `GET /api/v1/users/me/restrictions`). Los endpoints administrativos son hoy accesibles de forma anónima, lo que contradice `non-functional-requirements.md` (ningún endpoint sensible anónimo).

Hechos verificados en el código al momento de esta decisión:

- El JWT lleva solo `sub` y `jti` (15 min). `ICurrentUser` lee `sub`.
- `AddAuthorization()` no define políticas ni `FallbackPolicy`; una prueba de arquitectura prohíbe `FallbackPolicy`.
- Existen `User`, `Role` y `UserRole` (alcance Global/Establishment/Branch). **No existen** `Permission` ni `RolePermission`, ni datos sembrados.
- `UserRole` no registra quién otorgó ni quién finalizó una asignación.
- `UserRole.Activate()` solo comprueba `IsActive`; no considera `EndedAtUtc`.

## Decisión

### 1. Permisos evaluados en el backend (alternativa B)

La autorización se decide en el backend a partir de **permisos**, no de nombres de rol.

- El JWT **no incorpora** roles ni permisos. Se conservan `sub`, `jti` e `ICurrentUser`.
- **No se usan nombres de rol** como mecanismo de autorización (`Roles=`, `IsInRole`, comparaciones por `Role.Name`).
- **No se define `FallbackPolicy`.** Cada endpoint declara su protección o su carácter público documentado.
- **No hay caché de permisos entre peticiones** en la primera versión. Se admite una lectura por petición, compartida dentro de ella (servicio *Scoped*).
- Ningún identificador de administrador se configura en `appsettings.json`.

### 2. Modelo

Se conservan `User`, `Role` y `UserRole` (el término `RoleAssignment` de los documentos conceptuales equivale a `UserRole` en el código). Se incorporan `Permission` y `RolePermission`.

- `Permission`: catálogo cerrado, con **código único** `area:accion` e identificador estable. Se administra únicamente mediante **migraciones controladas**; no hay sincronización al arrancar.
- `RolePermission`: asociación Rol ↔ Permiso (clave compuesta, sin duplicados).
- **El alcance vive solo en `UserRole`** (Global / Establishment / Branch). `Permission` no lleva alcance; el catálogo declara en código qué alcances admite cada permiso.
- `Role.Name` no se modifica ni se le agrega unicidad.
- `UserRole` se amplía con `GrantedByUserId`, `EndedByUserId` y `Origin` (ver [diseño](../architecture/authorization-design.md#6-auditoría-de-asignaciones)). `NULL` significa "sin información verificable" y **no** se atribuye al sistema.

### 3. Dos capas de comprobación

1. **Gate (Api):** política de ASP.NET Core por código de permiso (`PermissionRequirement` + `AuthorizationHandler`). Decide si el usuario posee el permiso en un alcance válido para ese permiso.
2. **Behavior / handler (Application):** valida el recurso concreto (¿el alcance cubre este establecimiento o sede?, ¿el usuario es el propietario?). Se apoya en `IPermissionEvaluator` (abstracción en Application, implementación en Infrastructure).

La evaluación es una función pura sobre (concesiones vigentes, permiso, objetivo), verificable sin base de datos.

### 4. Reglas de alcance

- Un permiso **solo Global** (administrativo) exige una concesión **Global**. No basta con que el código exista en cualquier alcance.
- Una concesión Global cubre todo; Establishment cubre ese establecimiento y sus sedes; Branch cubre solo esa sede.
- Una asignación solo es válida si `Activo = 1`, `FechaFinalizacion IS NULL`, el rol está activo y el usuario está `Active`.

### 5. Fallos de autorización

| Resultado | HTTP | Cuándo |
|---|---:|---|
| No autenticado o credencial inválida | 401 | Sin token válido, o cuenta no activa en recursos propios |
| Sin permiso, propiedad o alcance | 403 | Usuario autenticado sin autorización suficiente |
| Fallo de infraestructura al evaluar | 500 | La evaluación no pudo completarse |

Ante cualquier fallo del evaluador **no se ejecuta la operación** (falla cerrada). Las respuestas usan `ProblemDetails` y los mecanismos existentes (`ErrorType.Unauthorized`, `ErrorType.Forbidden`, `ErrorType.Failure` y `ResultExtensions`); no revelan detalles internos.

### 6. Guardas de seguridad (transaccionales)

Se detallan en el [documento de diseño](../architecture/authorization-design.md#7-guardas-contra-escalamiento-de-privilegios). Resumen:

- Sin autoasignación, autoactivación ni ampliación de los propios privilegios.
- Solo se otorgan permisos que el actor posee con cobertura del alcance destino; se validan **todos** los permisos efectivos del rol.
- Modificar un rol no puede ampliar indirectamente los privilegios de quien lo modifica.
- El rol predeterminado del registro móvil **no puede contener permisos privilegiados**; se comprueba al registrar, al asignar y al modificar permisos o asignaciones, no solo al arrancar.
- **Protección del último administrador efectivo**, con transacción y serialización mediante `sp_getapplock` (preferente para SQL Server, **pendiente de validación real**).

### 7. Administrador efectivo

Mínimo técnico: **un** administrador efectivo global. Recomendación operativa: al menos **dos**. Definición inicial: usuario `Active` con una asignación Global vigente de un rol activo cuya unión de permisos incluya `admin:manage-users`, `admin:manage-roles` y `admin:assign-roles`.

### 8. Rol base del usuario móvil

El rol base **puede carecer de permisos** en `RolePermission`, porque las operaciones propias (`profiles:*`) se resuelven por **identidad autenticada, cuenta activa y propiedad**, no por asignación. Esto exceptúa la regla "un rol debe tener al menos un permiso para ser asignable" (ver `aggregate-boundaries.md`).

### 9. Auditoría de seguridad (`EventosSeguridad`)

Se aprueba conceptualmente una tabla **append-only** `EventosSeguridad` (no implementada). Diferencia éxito, denegación y fallo de infraestructura, y define cómo no perder los rechazos por el rollback. Ver [diseño](../architecture/authorization-design.md#8-auditoría-de-seguridad-eventosseguridad).

### 10. Seguridad de cuentas

Se aprueban conceptualmente (sin implementar): cambio de contraseña propio con contraseña actual, restablecimiento seguro con entidad independiente, cambio de correo con nueva verificación, revocación de refresh tokens, y la prohibición de que un administrador fije la contraseña de otro usuario como operación ordinaria. Ver [diseño](../architecture/authorization-design.md#10-seguridad-de-cuentas-y-vigencia-de-access-tokens).

## Alternativas descartadas

- **Roles y permisos dentro del JWT:** quedarían obsoletos hasta 15 minutos tras un cambio y ensanchan el token.
- **Autorización por nombre de rol:** `Role.Name` no es único ni estable; contradice el requisito de permisos explícitos.
- **Alcance en el permiso:** contradice ADR-012 y duplicaría permisos por alcance.
- **Sincronización del catálogo al arrancar:** habilita cambios no revisados del catálogo en producción.
- **Caché de permisos entre peticiones:** introduce ventanas de revocación; se reevaluará con mediciones.
- **`FallbackPolicy`:** prohibida por una prueba de arquitectura vigente; cada endpoint declara su protección.

## Consecuencias

- Cada petición protegida realiza una lectura de concesiones (estimación de diseño; **sin mediciones**; se medirá en la entrega 10).
- Los clientes deben enviar el access token y tratar 401/403 en operaciones administrativas.
- Las guardas del último administrador serializan unas pocas operaciones poco frecuentes.
- La corrección de la concurrencia **no puede demostrarse con SQLite**; exige pruebas contra SQL Server real.

## Estado de implementación

| Elemento | Estado |
|---|---|
| JWT con `sub`/`jti`, `ICurrentUser`, refresh tokens, `[Authorize]` en `/me` y `/me/restrictions` | **Implementado** |
| `User`, `Role`, `UserRole` y sus endpoints (sin autorización) | **Implementado**, sin protección |
| `Permission`, `RolePermission`, catálogo de códigos y clasificación, `SecurityEvent`, `UserRole` ampliada (`GrantedByUserId`, `EndedByUserId`, `Origin`) y corrección de `Activate()` | **Implementado en dominio y mapeo EF** (entrega 3, sin motor de autorización). Los permisos base no se siembran en `Permisos` |
| Migración `AddAuthorizationPermissions` (tablas `Permisos`, `RolPermisos`, `EventosSeguridad`, columnas e índice de `UsuarioRoles`) | **Incorporada al repositorio** (2026-12-14) y validada de forma automatizada en una copia aislada. **No aplicada** a ninguna base de datos. **Validación real en SQL Server pendiente** (índice único filtrado y concurrencia) |
| Gate (`PermissionAuthorizationHandler`), `AuthorizationBehavior`, `IPermissionEvaluator`, consulta de permisos efectivos, políticas por permiso | **Implementado (entrega 4, 2026-12-14)** y validado de forma automatizada. **No aplicado a ningún endpoint**: ninguna política protege todavía un controlador |
| Guardas contra el escalamiento, protección del último administrador (`sp_getapplock`), protección del rol móvil, coordinación transaccional (`IAdministrativeWriter`) y procedimiento de aprovisionamiento | **Implementado (entrega 5, 2026-12-14)** y probado con SQLite y dobles. **No conectado a ningún endpoint.** El procedimiento está **preparado y sin ejecutar** ([operations](../operations/initial-admin-provisioning.md)). **Validación real en SQL Server pendiente** (bloqueo, concurrencia) |
| Protección de endpoints | **Niveles 1 y 2 implementados (entregas 6 y 7, 2026-12-14)**: 47 endpoints protegidos, 18 contenidos (3 operaciones de cuenta y 15 lecturas sin clasificar) y 15 públicos (uno, `GET /restrictions`, con datos limitados). **Pendiente**: aprobar los permisos de lectura, validar con SQL Server real y la entrega 8 |
| `EventosSeguridad` | Entidad, mapeo y **escritor implementados** (entrega 5): éxitos en la transacción de la operación; denegaciones y fallos con conexión independiente tras el rollback. Los 401 no se registran. Sin correlación (`NULL`) |
| Cuenta `Active` exigida en `/users/me` y `/users/me/restrictions` | **Implementado (entrega 8.1)**: 401 si la cuenta no está activa |
| Versión de seguridad (`sv`), invalidación de access tokens y revocación masiva de refresh tokens al suspender o eliminar | **Implementado (entrega 8.2.1)**; migración incorporada (no aplicada; el `Down` no es una estrategia de rollback, ver §10.7), concurrencia en SQL Server real pendiente ([account-security-design.md §10](../architecture/account-security-design.md)) |
| Cambio de contraseña propio (`PATCH /users/me/password`) | **Implementado (entrega 8.2.2)**; sin migración; concurrencia en SQL Server real pendiente ([account-security-design.md §11](../architecture/account-security-design.md)) |
| Recuperación y restablecimiento de contraseña (`POST /auth/password-reset/request` y `/confirm`, anónimos) | **Implementado (entrega 8.2.4)** con la entidad `RestablecimientosContrasena`; la migración `AddPasswordResetRequests` está **incorporada al repositorio (cierre) y NO aplicada a ninguna base**; misma guarda de cuenta, invalidador de sesiones y orden de bloqueo que el resto; concurrencia en SQL Server real pendiente ([account-security-design.md §13](../architecture/account-security-design.md)) |
| Cambio seguro de correo propio (`POST /users/me/email-change/request` y `/confirm`) | **Implementado (entrega 8.2.3)** con la entidad `CambiosCorreo`; la migración `AddEmailChangeRequests` está **incorporada al repositorio (cierre 8.2.3) y NO aplicada a ninguna base**; despliegue, reversión y revisión de seguridad en [account-security-design.md §12](../architecture/account-security-design.md); concurrencia en SQL Server real pendiente |
| Restablecimiento de contraseña, cambio de correo seguro | **Diseñado, no implementado** (entregas posteriores) |
| Contención temporal | **Pendiente**; no se aplicará sin autorización expresa |

## Referencias

- [Diseño de autorización](../architecture/authorization-design.md)
- [Matriz de endpoints](../architecture/authorization-endpoint-matrix.md)
- [ADR-011](ADR-011-identity-and-user-profile.md), [ADR-012](ADR-012-scoped-role-assignments.md), [ADR-020](ADR-020-database-naming-and-ef-conventions.md), [ADR-021](ADR-021-public-catalog-query-endpoints.md), [ADR-022](ADR-022-entity-audit-fields.md)
- [Actores y permisos](../product/actors-and-permissions.md)
