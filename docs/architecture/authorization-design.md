# Diseño de autorización — Lyria (Fase 8)

> **Estado:** diseño aprobado el 2026-12-14 ([ADR-024](../adr/ADR-024-authorization-engine.md)). **Nada de lo descrito como "propuesto" o "pendiente" está implementado.** Este documento distingue cuatro categorías:
>
> - **Implementado**: existe hoy en el código.
> - **Aprobado, pendiente de implementación**: decisión cerrada; falta construirla.
> - **Pendiente de información externa**: depende del frontend, de la app móvil o de la base de datos real.
> - **Propuesto**: recomendación no aprobada todavía.

## 1. Estado actual (Implementado)

| Tema | Estado verificado en código |
|---|---|
| Autenticación | JWT Bearer; claims `sub` y `jti`; 15 min; refresh de 30 días con rotación y revalidación de cuenta `Active` |
| Identidad actual | `ICurrentUser` lee `sub` |
| Autorización | `AddAuthorization()` sin políticas ni `FallbackPolicy` (prohibida por prueba de arquitectura) |
| Endpoints con `[Authorize]` | 2 de 82: `GET /api/v1/users/me` y `GET /api/v1/users/me/restrictions` |
| Modelo | `User`, `Role`, `UserRole` (alcance Global/Establishment/Branch). Sin `Permission`, `RolePermission` ni datos sembrados |
| Auditoría de asignaciones | `UserRole` no registra otorgante ni quien finaliza |
| Defecto de dominio | `UserRole.Activate()` solo comprueba `IsActive`; una asignación finalizada podría quedar activa y finalizada a la vez |
| Contraseña | `PATCH /users/{userId}/password` sin autenticación, sin contraseña actual, sin revocación de sesiones |
| Correo | `User.ChangeEmail` no reinicia `IsEmailVerified` (contradice la regla 70 de `domain-rules.md`) |

**Consecuencia:** hoy cualquier cliente anónimo puede invocar los endpoints administrativos. Ver [contención](#13-contención-temporal-y-medidas-operativas).

## 2. Arquitectura (Aprobado)

```
Request ─► JwtBearer (sub) ─► [Authorize(Policy = "<area:accion>")]
                               │ PermissionAuthorizationHandler (Api)
                               │ └─ IPermissionEvaluator (Application) ← Infrastructure
                               ▼
                            Controller ─► Mediator ─► AuthorizationBehavior (Application)
                                                         │ alcance del recurso, propiedad
                                                         ▼
                                                      Handler ─► Writers / Read services
```

- **Gate (Api):** una política por código de permiso, generada a partir del catálogo en código.
- **Behavior (Application):** comprueba que el alcance de la concesión cubra el recurso y la propiedad. Devuelve `Error.Forbidden` (→ 403).
- **Evaluador:** una consulta por petición que une usuario (estado `Active`), asignaciones vigentes, roles activos y permisos. El resultado se comparte dentro de la petición (Scoped). **Sin caché entre peticiones.**
- **Función pura:** (concesiones, permiso, objetivo) → decisión; se prueba sin base de datos.
- **Fallos:** 401 / 403 / 500 según [ADR-024 §5](../adr/ADR-024-authorization-engine.md). Ante un fallo del evaluador no se ejecuta la operación.
- **Capas:** `Permission`, su catálogo de códigos y los tipos de alcance viven en Domain; `IPermissionEvaluator`, el Behavior y las abstracciones de writers en Application; consultas y writers en Infrastructure; política y handler de ASP.NET Core en Api.
- **No cambia:** JWT (sin roles ni permisos), `ICurrentUser`, login, refresh, logout, registro.

## 3. Modelo de datos (Aprobado; no implementado)

Convenciones de [ADR-020](../adr/ADR-020-database-naming-and-ef-conventions.md): nombres en español, `PK_`, `FK_`, `UX_`/`IX_`, Fluent API, IDs fuertemente tipados.

```
Permisos ─1:N─ RolPermisos ─N:1─ Roles ─1:N─ UsuarioRoles ─N:1─ Usuarios
                                              │ + OtorgadoPorUsuarioId  FK→Usuarios (NULL)
                                              │ + FinalizadoPorUsuarioId FK→Usuarios (NULL)
                                              │ + OrigenAsignacion      varchar(20)  (NULL)
EventosSeguridad ─N:1 (opcional)─ Usuarios
```

| Tabla | Definición |
|---|---|
| `Permisos` | `PermisoId` PK (`ValueGeneratedNever`), `Codigo varchar(100)` NOT NULL con `UX_Permisos_Codigo`, `FechaCreacion`, `FechaActualizacion` (ADR-022). Sin columna de descripción ni de actividad: no hay requisito que las justifique. La clasificación base/privilegiado y los alcances admitidos se mantienen **en código** |
| `RolPermisos` | `PK_RolPermisos (RolId, PermisoId)`; FK `ON DELETE RESTRICT`; `IX_RolPermisos_PermisoId`; `FechaCreacion` |
| `UsuarioRoles` | Se agregan las tres columnas anteriores y el índice único filtrado `UX_UsuarioRoles_Vigente` sobre (`UsuarioId`, `RolId`, `AlcanceTipo`, `EstablecimientoId`, `SedeId`) `WHERE Activo = 1 AND FechaFinalizacion IS NULL` (regla 49). **Antes de crearlo hay que comprobar que no existan duplicados** en la base real (no verificado) |
| `Roles` | **Sin cambios.** No se modifica `Role.Name` ni se agrega unicidad |

**Ciclo de vida del catálogo:** los códigos se definen como constantes en Domain y se siembran **solo mediante migraciones controladas**. Un código nunca se renombra. Un alta es migración y código en el mismo cambio. Un retiro es una migración que comprueba que ningún rol lo usa y que no pertenece al conjunto del administrador efectivo. Una prueba compara los datos sembrados con las constantes de código.

**Compatibilidad:** `RolPermisos` nace vacía; ningún rol existente cambia de comportamiento.

## 4. Catálogo de permisos

### 4.1 Catálogo definitivo propuesto (para los 82 endpoints actuales)

Formato `area:accion` (`actors-and-permissions.md`). "Alcances admitidos" es metadata en código.

| Código | Tipo | Alcances admitidos | Fuente |
|---|---|---|---|
| `admin:manage-users` | Privilegiado | **Solo Global** | Matriz de actores |
| `admin:manage-roles` | Privilegiado | **Solo Global** | Matriz de actores |
| `admin:assign-roles` | Privilegiado | **Solo Global** | Matriz de actores |
| `admin:manage-catalogs` | Privilegiado | **Solo Global** | Matriz de actores |
| `establishments:create` | Privilegiado | **Solo Global** | Matriz; decisión abierta #5 (solo Admin en MVP) |
| `establishments:change-status` | Privilegiado | **Solo Global** | **Nuevo** (ver 4.2) |
| `branches:change-status` | Privilegiado | **Solo Global** | **Nuevo** (ver 4.2) |
| `establishments:update` | Con alcance | Establishment, Global | Matriz |
| `branches:create` | Con alcance | Establishment, Global | Matriz |
| `branches:update` | Con alcance | Branch, Establishment, Global | Matriz |
| `branches:manage-hours` | Con alcance | Branch, Establishment, Global | Matriz |
| `branches:manage-services` | Con alcance | Branch, Establishment, Global | Matriz |
| `branches:manage-images` | Con alcance | Branch, Establishment, Global | Matriz |
| `branches:manage-dietary` | Con alcance | Branch, Establishment, Global | Matriz |
| `establishments:read`, `branches:read` | Lectura | **Pendiente de decisión** | Matriz (Visitor = SÍ); ver matriz de endpoints |
| `profiles:read-own`, `profiles:update-own`, `profiles:manage-dietary-needs`, `media:upload-images` | **Base** | No se asignan por rol | Matriz; ver [§11](#11-operaciones-propias-y-cuentas-no-activas) |

Los permisos **base** se resuelven por identidad autenticada, cuenta activa y propiedad. Existen en el catálogo documental pero **no se almacenan en `RolPermisos`**.

**Reservados (sin endpoints actuales; no entran en el primer catálogo):** `establishments:submit-review|approve|reject|suspend`, `branches:submit-review|approve|reject`, `reviews:*`, `favorites:manage`, `moderation:*`, `admin:view-audit`.

### 4.2 Evaluación de los códigos adicionales propuestos

Criterios: matriz de actores, requisitos funcionales (NFR de privacidad), convenciones existentes y ausencia de duplicados.

| Código propuesto | Decisión | Fundamento |
|---|---|---|
| `admin:change-user-status` | **No se adopta** | `actors-and-permissions.md` define al Administrador como quien "gestiona usuarios (consultar, activar, desactivar)", cubierto por `admin:manage-users`. Sería un duplicado equivalente. Se reevaluará si aparece un actor que consulte usuarios sin poder suspenderlos |
| `admin:read-user-roles` | **No se adopta** | Consultar las asignaciones de un usuario es parte de `admin:assign-roles` ("asignar y revocar roles"). No hay un actor de solo lectura documentado |
| `admin:read-user-restrictions` | **No se adopta** | `non-functional-requirements.md` (Privacidad → Preferencias personales): "solo el propio usuario (autenticado) debe poder acceder a sus preferencias". Un acceso administrativo lo contradice. Los endpoints `/users/{userId}/restrictions` pasan a ser **solo del propietario** |
| `admin:manage-user-restrictions` | **No se adopta** | Misma razón. Si se necesitara (soporte), requeriría enmendar el NFR de privacidad y registrar la auditoría del acceso |
| `establishments:change-status` | **Se adopta** | El endpoint `PATCH /establishments/{id}/status` activa o desactiva (`IsActive`). `establishments:suspend` pertenece al flujo de moderación (Moderador/Admin) que se implementará en la Fase 12 y no equivale a un activar/desactivar administrativo. Solo Global y solo Admin por defecto |
| `branches:change-status` | **Se adopta** | No existe `branches:suspend` ni equivalente. Mismo razonamiento; solo Global |

**Pendiente de aprobación:** la matriz de actores debe incorporar los dos códigos adoptados (se hace en `actors-and-permissions.md`). Si más adelante un Manager debe desactivar sus propias sedes, se amplía el alcance admitido de `branches:change-status` mediante una enmienda documental y una migración.

## 5. Reglas de alcance (Aprobado)

1. **Global** cubre todo recurso del tipo. **Establishment** cubre ese establecimiento y todas sus sedes. **Branch** cubre solo esa sede.
2. **Un permiso "Solo Global" exige una concesión Global.** El evaluador solo cuenta las asignaciones de alcance Global para esos permisos. No basta con que el código exista en un rol asignado a un establecimiento o sede. La política del Gate declara el requisito: `PermissionRequirement(code)` y el evaluador consulta los alcances admitidos por el catálogo.
3. Un permiso con alcance se evalúa contra el recurso: la política del Gate comprueba solo que exista alguna concesión posible; la cobertura del recurso concreto se comprueba en Application.
4. Una asignación cuenta solo si `Activo = 1`, `FechaFinalizacion IS NULL`, el rol está activo y el usuario está `Active`. Esto neutraliza el defecto de `Activate()`; la corrección del dominio forma parte de la entrega 3.
5. Una asignación Establishment o Branch que incluya permisos "Solo Global" **no los otorga**.

## 6. Auditoría de asignaciones

| Propiedad (código) | Columna | Semántica |
|---|---|---|
| `GrantedByUserId` | `OtorgadoPorUsuarioId` | Administrador autenticado que otorgó la asignación. Sigue el patrón `CreadoPorUsuarioId` de ADR-022 |
| `EndedByUserId` | `FinalizadoPorUsuarioId` | Quien ejecutó `Finalize` |
| `Origin` | `OrigenAsignacion` | `Registration`, `Administrative`, `Provisioning`; `NULL` = origen desconocido |

- **Filas históricas:** las tres columnas quedan en `NULL` ("sin información verificable"). **No** se atribuyen al sistema ni a un usuario.
- **Registro móvil nuevo:** `OtorgadoPorUsuarioId = NULL` (no hay actor) y `OrigenAsignacion = Registration`. Así se distingue de una fila histórica (todo `NULL`) sin inventar un autor.
- **Asignación administrativa:** `OtorgadoPorUsuarioId` = administrador autenticado; `Origen = Administrative`.
  - **Estado actual (entrega 3):** `Administrative` identifica el **canal** (la API de administración), no la identidad. Mientras el endpoint sea anónimo, la API crea asignaciones con `Origen = Administrative` y `OtorgadoPorUsuarioId = NULL`; eso **no** significa que las otorgó un administrador autenticado. La obligación de registrar al actor autenticado se implementa con el motor de autorización (entregas 4 a 6). No se inventan valores de `OtorgadoPorUsuarioId` ni de `FinalizadoPorUsuarioId`.
- **Aprovisionamiento:** autor `NULL`, `Origen = Provisioning`; el operador consta en `EventosSeguridad`.
- La activación/desactivación no tiene columna de autor; queda registrada en `EventosSeguridad`.

## 7. Guardas contra escalamiento de privilegios

Se evalúan **dentro de la transacción de escritura**, sobre datos leídos en ella. Cada una devuelve `Forbidden` o `Conflict` sin conceder nada.

1. **Sin autoasignación:** el actor no puede asignarse, activar ni reactivar roles propios, ni ampliar los permisos de un rol que posee.
2. **Subconjunto:** al asignar el rol R con alcance S, el actor debe poseer cada permiso efectivo de R con cobertura de S. Se validan **todos** los permisos de R, no solo el solicitado. Un rol vacío exige únicamente `admin:assign-roles`.
3. **Modificación de roles:** añadir un permiso a un rol exige poseerlo y `admin:manage-roles`. Quien posee el rol que modifica no puede ampliar el suyo. Esto cierra la ampliación indirecta.
4. **Alcance de permisos administrativos:** los permisos "Solo Global" únicamente son válidos en asignaciones Global.
5. **Rol predeterminado del registro móvil:** (a) **al registrar**, se cargan los permisos del rol configurado en `MobileRegistration:DefaultRoleId` y se rechaza el registro si alguno es privilegiado; (b) **al modificar** los permisos de ese rol se rechaza añadir un permiso privilegiado; (c) **al asignar** a otros usuarios, se rechaza un rol predeterminado que contenga permisos privilegiados. No depende de una comprobación en el arranque (que, si existe, es adicional).
6. **Falla cerrada:** si el evaluador falla, la operación no se ejecuta (500, sin detalles internos).
7. **Reactivación:** una asignación finalizada no puede reactivarse.

## 8. Auditoría de seguridad (`EventosSeguridad`)

**Aprobado conceptualmente. No existe la entidad ni la tabla.**

### 8.1 Estructura propuesta

Registro **append-only** (el login de la aplicación recibe `INSERT` y `SELECT`; `UPDATE` y `DELETE` se deniegan operativamente).

| Columna | Contenido |
|---|---|
| `EventoSeguridadId` | Identificador |
| `FechaEvento` | UTC |
| `TipoEvento` | Código estable del evento (por ejemplo `RoleAssigned`, `AssignmentFinalized`, `RolePermissionAdded`, `AdminProvisioned`) |
| `Resultado` | `Succeeded`, `Denied`, `Failed` |
| `ActorUsuarioId` | Usuario actor; `NULL` cuando no existe |
| `OperadorBaseDatos` | Identidad de base de datos del operador (procedimiento operativo); `NULL` en operaciones de API |
| `RecursoTipo`, `RecursoId` | Recurso objetivo |
| `Codigo` | Código de error o de permiso involucrado |
| `Detalle` | Información **estrictamente necesaria** y acotada para identificar la operación |
| `CorrelacionId` | Correlation ID de la petición. El NFR lo prevé, pero **no existe en el código**; la columna quedaría `NULL` hasta implementarlo |

**Nunca se almacenan** contraseñas, tokens, códigos de verificación ni secretos, ni valores de entrada completos.

### 8.2 Resultados diferenciados

| Resultado | Qué representa | Dónde se escribe |
|---|---|---|
| `Succeeded` | Operación ejecutada | **En la misma transacción** que la operación: o ambas confirman o ninguna |
| `Denied` | Una guarda o el Gate rechazó una operación de un actor autenticado | Ver 8.3 |
| `Failed` | Fallo de infraestructura que impidió evaluar o ejecutar | Mejor esfuerzo; ver 8.3 |

Los 401 (no autenticado) **no** se registran en la tabla; quedan en los logs estructurados, para evitar que un tráfico anónimo la sature.

### 8.3 Cómo no perder los rechazos por el rollback

Una guarda dentro de la transacción principal puede obligar a un rollback que descartaría el evento de rechazo. Diseño:

1. El writer ejecuta la guarda; si rechaza, hace **rollback** de la transacción principal.
2. **Después** del rollback, el writer registra el evento `Denied` con una **conexión y una transacción independientes y cortas** (contexto separado), nunca dentro de la transacción revertida.
3. Si ese registro falla, el fallo **no** altera la respuesta (403) ni se reintenta de forma indefinida: se escribe en los logs estructurados (Serilog) con el mismo contenido y se cuenta en una métrica. El rechazo de la operación prevalece sobre la auditoría.
4. Las denegaciones del Gate (antes de cualquier transacción) se registran con el mismo mecanismo, **limitadas por tasa** por actor y tipo para no habilitar la saturación de la tabla.
5. `Failed` es de mejor esfuerzo por definición: si la base de datos es la que falla, no puede garantizarse la escritura; el respaldo son los logs.

**Pendiente de decisión:** política de retención, y si `EventosSeguridad` se implementa junto con el dominio (entrega 3) o con las guardas (entrega 5).

## 9. Administrador efectivo y concurrencia

### 9.1 Definición

- **Mínimo técnico:** un administrador efectivo global. La operación que lo reduciría a cero se rechaza.
- **Recomendación operativa:** al menos **dos**. La API no lo impone; se vigila operativamente.
- **Administrador efectivo:** usuario con estado `Active`, con al menos una asignación Global vigente de un rol activo, cuya unión de permisos Global incluya `admin:manage-users`, `admin:manage-roles` y `admin:assign-roles`.

### 9.2 Mecanismos que pueden reducir la capacidad (todos pasan por la guarda)

| Mecanismo | Origen |
|---|---|
| Suspender o eliminar un usuario | `PATCH /api/v1/users/{userId}/status` |
| Desactivar un rol | `PATCH /api/v1/roles/{roleId}/active-status` |
| Finalizar una asignación | `PATCH /api/v1/users/{userId}/roles/{userRoleId}/finalize` |
| Desactivar una asignación | `PATCH /api/v1/users/{userId}/roles/{userRoleId}/active-status` |
| Quitar un permiso de un rol | Endpoint futuro de `RolPermisos` |
| Retirar un permiso del catálogo | Migración (fuera de la API) |
| Edición directa en SQL | Fuera de control; se mitiga con el procedimiento operativo |

Crear o activar asignaciones solo aumenta capacidad y no pasa por la guarda.

### 9.3 Problema y estrategia

Una consulta previa sufre *write skew*: con administradores A y B, ambos se desactivan a la vez, cada transacción ve "queda otro" y las dos confirman, dejando cero. Estrategia aprobada:

1. **Un único writer transaccional** por cada mecanismo de la lista (abstracción en Application, implementación en Infrastructure), con el patrón existente `CreateExecutionStrategy` + `BeginTransactionAsync`.
2. Dentro de la transacción, **antes de leer o escribir**, se adquiere el bloqueo de aplicación.
3. Se aplica el cambio, se **recalcula** el número de administradores efectivos en la misma transacción, y si es menor que 1 se hace rollback con `Conflict`.
4. El commit o rollback libera el bloqueo.

### 9.4 `sp_getapplock` (alternativa técnica preferente; pendiente de validación real)

| Aspecto | Diseño |
|---|---|
| Recurso | Nombre fijo y único, por ejemplo `Lyria.AdminCapacity`, compartido por **todos** los writers de 9.2 |
| Modo | `Exclusive` |
| Propietario | `@LockOwner = 'Transaction'`: requiere transacción explícita; se libera al terminar la transacción. Nunca `Session` (con conexiones agrupadas filtraría bloqueos) |
| Timeout | `@LockTimeout` finito y configurable (valor inicial por validar); nunca infinito |
| Códigos de retorno | `0` concedido; `1` concedido tras esperar; `-1` tiempo agotado; `-2` cancelado; `-3` elegido como víctima de deadlock; `-999` error de parámetro u otro. `>= 0` continúa; `-1` → `Conflict` ("operación ocupada, reintente"), la respuesta exacta queda por decidir; `-3` → reintento vía estrategia de ejecución; `-2` y `-999` → fallo de infraestructura (500) |
| Deadlocks | El bloqueo se adquiere **primero** en todos los writers, lo que fija un orden y reduce el riesgo; los deadlocks entre filas aún son posibles. El error 1205 (y el `-3`) deben tratarse como transitorios |
| Reintentos | El delegado completo (incluida la adquisición del bloqueo) se ejecuta dentro de `ExecutionStrategy`; debe ser idempotente respecto del estado externo. **Por verificar:** si la estrategia actual reintenta el error 1205 |
| Aislamiento | `READ COMMITTED` (predeterminado). El recuento posterior al bloqueo debe ver las confirmaciones previas. **No** se admite `SNAPSHOT` a nivel de transacción. Por verificar si la base de datos tiene RCSI habilitado |
| Consistencia entre writers | Una prueba de arquitectura debe garantizar que **todo** writer que reduce capacidad invoque la guarda común (por ejemplo, mediante una única abstracción obligatoria) |
| Alternativa | Una fila de control actualizada primero en la transacción: portable entre proveedores a costa de añadir esquema |

### 9.5 Límites de verificación

- **SQLite no valida esta estrategia:** no tiene bloqueos de aplicación ni concurrencia equivalente. Con SQLite solo se prueba la lógica de recuento con dobles.
- La corrección exige pruebas de concurrencia contra **SQL Server real**, que requieren autorización expresa y un entorno de pruebas. Hasta entonces la protección figura como **no validada**.
- No cubre cambios fuera de la API (SQL directo o migraciones).

## 10. Seguridad de cuentas y vigencia de access tokens

**Aprobado conceptualmente; no implementado.**

| Flujo | Diseño |
|---|---|
| Cambio de contraseña propio | Ruta propia; exige la contraseña actual (`IPasswordHasher`); revoca los refresh tokens del usuario; registra el evento; límite de intentos |
| Restablecimiento | Solicitud anónima con respuesta genérica; código de un solo uso enviado por correo (hash con clave, expiración, intentos máximos, límite de tasa, como la verificación de correo); confirmación con nueva contraseña; revoca las sesiones. **Entidad independiente** (`RestablecimientosContrasena`), no se reutiliza `UsuarioVerificacionesCorreo` |
| Restablecimiento iniciado por administrador | El administrador solo dispara el envío al propio usuario; nunca ve ni fija la contraseña |
| Cambio de correo | Exige la contraseña actual; envía un código al **nuevo** correo; se aplica al confirmar; la cuenta queda verificada con el nuevo correo; revoca sesiones; avisa al correo anterior |
| Contraseña ajena por administrador | **Prohibida como operación ordinaria.** `PATCH /users/{userId}/password` se contiene y luego se retira |

La infraestructura actual solo revoca una sesión por vez (`RevokeAsync`, `RotateAsync`); la **revocación de todas las sesiones de un usuario** es una operación nueva (entrega 8).

### 10.1 Access tokens emitidos antes de un cambio de contraseña o de estado

El access token dura 15 minutos y no se vincula a una sesión: un cambio de contraseña o de estado no lo invalida por sí solo. Análisis:

| Opción | Efecto | Costo |
|---|---|---|
| **A. Comprobar el estado de la cuenta en cada petición protegida** | Una cuenta suspendida o eliminada pierde acceso de inmediato en todo endpoint protegido. Reutiliza la lectura del usuario que ya hace el evaluador | Sin esquema nuevo. **No** cubre el cambio de contraseña |
| **B. Marca temporal de validez de tokens por usuario** (`TokensValidosDesde`) y rechazo de tokens emitidos antes | Un cambio de contraseña, de correo o una revocación invalida los access tokens anteriores | Una columna en `Usuarios`; requiere que el token incluya la hora de emisión (`iat`); **no verificado** si hoy se emite |
| **C. Lista de `jti` revocados** | Revocación puntual | Tabla y consulta por petición; más complejo |
| **D. Aceptar la ventana de 15 min** | Sin cambios | Un token robado sigue siendo válido hasta 15 minutos tras el cambio de contraseña |

**Recomendación (Propuesto):** **A** para estado de cuenta (aprobado en [§11](#11-operaciones-propias-y-cuentas-no-activas)); **B** para contraseña y correo, a decidir en la entrega 8 tras verificar la emisión de `iat`. **D** solo como mitigación transitoria documentada. No se agregan roles ni permisos al JWT.

## 11. Operaciones propias y cuentas no activas

**Reconciliación con el NFR (Aprobado):** la regla "toda acción privilegiada requiere un permiso explícito" aplica a acciones **privilegiadas**. Las operaciones sobre recursos propios se autorizan por **identidad autenticada, cuenta `Active` y propiedad**, bajo los códigos base `profiles:*`, que no se asignan ni se revocan por rol.

**Estado actual (Implementado):** `GetCurrentUserQueryHandler` solo comprueba que el usuario exista; una cuenta `Suspended` o `Deleted` con access token vigente **todavía ve su perfil** hasta 15 minutos. `GET /users/me/restrictions` devuelve una lista vacía para un usuario no activo (filtro SQL), indistinguible de un activo sin restricciones. `refresh` sí exige cuenta `Active`.

**Cambio aprobado (pendiente, entrega 8):** los endpoints protegidos de recursos propios **exigirán cuenta activa**; una cuenta suspendida o eliminada **no conserva acceso por tener un token vigente**. Respuesta: **401** genérico (`Authentication.NotAuthenticated`), sin revelar el estado, coherente con login y refresh.

**Impacto en clientes:** hoy `GET /users/me` responde 200 a una cuenta suspendida con token vigente; tras el cambio responderá 401, y `GET /users/me/restrictions` pasará de 200 con lista vacía a 401. La app móvil debe tratar 401 como fin de sesión. **Los dos endpoints se conservan sin cambios durante esta intervención**; el cambio se hará en la entrega 8 con aviso a los clientes.

## 12. Aprovisionamiento inicial del primer administrador (Aprobado como procedimiento; sin script)

Principios: no se asumen roles existentes; no se otorgan permisos a un rol compartido con usuarios móviles; nada se configura en `appsettings.json`.

**Riesgo previo:** como hoy `POST /users/{userId}/roles` es anónimo, pueden existir asignaciones no autorizadas en la base. Al dar permisos a un rol, todos sus titulares los reciben; por eso se usa **un rol nuevo con cero asignaciones**.

1. **Precondiciones:** contención activa (si se autorizó), migraciones aplicadas, respaldo reciente, ventana de mantenimiento.
2. **Entradas:** correo **y** `UsuarioId` del futuro administrador (deben coincidir), nombre del rol nuevo, conjunto inicial de permisos (los tres de 9.1).
3. **Validación de solo lectura:** el usuario existe, está `Active` y con correo verificado; el rol no existe o existe con cero asignaciones; se listan las asignaciones Global activas y los administradores efectivos actuales; si el rol coincide con el rol de registro móvil, se aborta.
4. **Confirmación explícita:** el operador repite el correo y un código mostrado por el procedimiento.
5. **Ejecución transaccional única**, con el bloqueo de 9.4: crear el rol si es nuevo; insertar `RolPermisos`; insertar la asignación Global (`Origen = Provisioning`, autor `NULL`); insertar el evento en `EventosSeguridad` con el operador de base de datos.
6. **Comprobación posterior:** el recuento de administradores efectivos debe ser ≥ 1; de lo contrario, rollback.
7. **Recuperación de emergencia:** el mismo procedimiento en modo "recuperación", permitido solo si el recuento actual es **cero**, con motivo registrado.
8. **Administración posterior:** por la API, ya con permisos y guardas.

Ubicación prevista del procedimiento: `docs/operations/`. No se genera script en esta intervención.

## 13. Contención temporal y medidas operativas

**No aplicada.** Se aplicará solo con autorización expresa, tras identificar el consumo real del frontend y de la app móvil. No se modifica IIS ni se despliega nada en esta intervención.

### 13.1 Qué se contendría

- **Nivel 1** (usuarios, restricciones, roles de usuario y roles; 21 endpoints) y **Nivel 2** (escrituras de catálogos, establecimientos y sedes; 29 endpoints): total 50. Detalle en la [matriz](authorization-endpoint-matrix.md).
- **Nivel 3 — lecturas administrativas sin clasificar (16 endpoints): no se contienen y no se declaran seguras.** Quedan expuestas hasta clasificar su consumo.
- Un simple `[Authorize]` **no** sirve como contención: cualquier usuario móvil autenticado podría invocar operaciones administrativas.

### 13.2 Qué exponen las lecturas pendientes (riesgo)

Verificado en los tipos de respuesta de Application:

| Lecturas | Información expuesta que la vista pública no incluye | Riesgo |
|---|---|---|
| `GET /establishments`, `/establishments/{id}` | `IsActive`, `IsVerified`, `VerifiedAtUtc`, `ContactEmail`, `ContactPhone`, `CreatedAtUtc`, `UpdatedAtUtc`; se indica explícitamente `IsActive`, por lo que cabe esperar registros inactivos o no publicados | Divulgación de registros no publicados y de datos de contacto; enumeración |
| `GET /establishments/{id}/branches`, `/branches/{id}` | Dirección completa, coordenadas, teléfono, WhatsApp, correo, `IsActive`, fechas de auditoría | Ídem; coordenadas de sedes inactivas |
| `/restrictions`, `/services` (lecturas) | Entradas con `IsActive = false` y fechas de auditoría | Bajo: catálogos; el catálogo activo ya es público en `/public/catalogs` |
| Imágenes, horarios, servicios y restricciones de una sede | Contenido de sedes, posiblemente inactivo | Medio-bajo; no se verificó cuáles filtran inactivos |

La clasificación definitiva queda **pendiente de información del frontend y la app móvil**.

### 13.3 Medidas operativas recomendadas (documentadas; no ejecutadas)

- Confirmar si la API es accesible desde Internet. No ejecutar entornos de desarrollo con estos endpoints expuestos a redes públicas.
- Revisar los logs de IIS en busca de llamadas anónimas a `PATCH …/password`, `…/email`, `…/status` y `POST …/roles`, y revisar con un DBA asignaciones Global inesperadas y cambios recientes de contraseña, correo o estado (solo lectura).
- Confirmar si Swagger está expuesto fuera de desarrollo (no verificado).
- Restringir el acceso de red de la API de desarrollo a orígenes de confianza.
- Opciones de contención, de menor a mayor invasividad: (B) reglas de filtrado de solicitudes en IIS, sin desplegar; (A) política en código que **siempre deniega**, con retirada ruta por ruta en las entregas 6 y 7. Recomendación: B y luego A.

## 14. Contradicciones documentales y resolución

| # | Contradicción | Resolución |
|---|---|---|
| 1 | `RoleAssignment` (docs) frente a `UserRole` (código) | Se conserva `UserRole`; se agrega la equivalencia en los documentos |
| 2 | Códigos con `.` (`conceptual-model.md`) frente a `:` (matriz de actores) | Se adopta `area:accion` |
| 3 | Alcance en el permiso (`non-functional-requirements.md`, roadmap Fase 8) frente a la asignación (ADR-012, modelo conceptual) | Alcance solo en `UserRole`; NFR y roadmap enmendados |
| 4 | "Cada operación protegida requiere un permiso" frente a recursos propios y catálogos públicos | Regla aplicable a acciones privilegiadas; recursos propios por identidad + cuenta activa + propiedad ([§11](#11-operaciones-propias-y-cuentas-no-activas)) |
| 5 | "Un rol debe tener al menos un permiso para ser asignable" frente al rol base del registro | **Excepción formal** del rol base sin permisos |
| 6 | ADR-012 exige `GrantedBy`; el código no lo tiene | Se implementa en la entrega 3 |
| 7 | ADR-021: sin escrituras de catálogos por HTTP; `EstablishmentCategoriesController` y otros las exponen | Contención pendiente; ADR-021 enmendado |
| 8 | NFR: "JWT planificado, no implementado" frente a la autenticación implementada | Texto actualizado |
| 9 | `authentication-api.md` declara anónimos los endpoints administrativos como estado esperado | Se reclasifican como **estado transitorio inseguro**, no como diseño |
| 10 | Regla 50: otorgante "en el sistema de auditoría" frente a columnas | Columnas más `EventosSeguridad` |
| 11 | ADR-012 difiere "la implementación física" a la Fase 8, pero `Role`, `UserRole` y sus endpoints ya existen sin autorización | Se aclara el estado real en ADR-012 y en el roadmap |
| 12 | Regla 70 (cambio de correo con verificación) frente a `User.ChangeEmail`, que no reinicia `IsEmailVerified` | Registrada como incumplimiento actual; se corrige en la entrega 8 |
| 13 | Regla 67 (suspendida no opera) frente a `/users/me` sin comprobar estado | Cambio aprobado en [§11](#11-operaciones-propias-y-cuentas-no-activas) |
| 14 | NFR de privacidad (solo el propio usuario accede a sus preferencias) frente a `/users/{userId}/restrictions` abierto | Los cinco endpoints pasan a ser solo del propietario |

## 15. Plan de implementación por entregas

Ninguna entrega es apta para producción si deja una operación administrativa accesible sin autorización efectiva. La entrega 2 es apta porque **niega**, no expone. Las entregas 3 y 4 son aptas porque no cambian la superficie. Las 6 y 7 retiran la contención de un nivel solo cuando su permiso real esté en vigor. Las guardas (entrega 5) preceden a la administración de roles y permisos (entrega 6).

| # | Entrega | Estado |
|---|---|---|
| 1 | Diseño y documentación aprobados | **Esta intervención** |
| 2 | Contención temporal coordinada | Pendiente; requiere autorización y análisis del consumo |
| 3 | Dominio y persistencia | **Implementada en el código (2026-12-14):** dominio, mapeo EF y migración `AddAuthorizationPermissions` incorporados y validados de forma automatizada en una copia aislada. **Migración no aplicada a ninguna base. Validación real del índice en SQL Server pendiente.** Ver [nota](#nota-entrega-3) |
| 4 | Motor de evaluación | **Implementada en el código (2026-12-14):** evaluador, consulta de permisos efectivos, Gate, `AuthorizationBehavior` y políticas por permiso, validados de forma automatizada. **Ninguna política se aplicó a un endpoint**; los endpoints administrativos siguen anónimos. Ver [nota](#nota-entrega-4) |
| 5 | Aprovisionamiento y protección administrativa | Pendiente |
| 6 | Protección de usuarios, roles y restricciones | Pendiente |
| 7 | Protección de establecimientos, sedes y catálogos | Pendiente |
| 8 | Operaciones propias y seguridad de sesiones | Pendiente |
| 9 | Integración con frontend y móvil | Pendiente |
| 10 | Validación de seguridad y despliegue | Pendiente |

### Entrega 1 — Diseño y documentación
- **Depende de:** decisiones aprobadas.
- **Aceptación:** ADR-024 y documentos actualizados; contradicciones resueltas o registradas; sin código.
- **Pruebas:** ninguna; revisión documental.
- **Riesgos:** decisiones abiertas ([§16](#16-decisiones-pendientes)).
- **Reversión:** no aplica (solo documentos).

### Entrega 2 — Contención temporal
- **Depende de:** 1; consumo real del frontend y de la móvil; autorización expresa.
- **Aceptación:** los 50 endpoints de los niveles 1 y 2 deniegan; públicos y `/me` intactos; nivel 3 expuesto y declarado.
- **Pruebas:** funcionales de 403 por endpoint; regresión de login, refresh, logout, registro, verificación, catálogo público y `/me`.
- **Riesgos:** deja inutilizable el panel si lo consume.
- **Reversión:** retirar la regla de IIS o la política; sin cambios de datos.

### Entrega 3 — Dominio y persistencia
- **Depende de:** 1.
- **Aceptación:** `Permission`, `RolePermission`, columnas de auditoría, índice de asignación vigente; defecto de `Activate()` corregido; `has-pending-model-changes` limpio; migración revisada manualmente.
- **Pruebas:** unitarias de dominio; EF/SQLite de mapeo e índices; prueba de coherencia catálogo-código.
- **Riesgos:** duplicados previos impiden el índice único (comprobar en la base real, con autorización).
- **Reversión:** migración inversa con respaldo previo.

<a id="nota-entrega-3"></a>
**Nota de la entrega 3 (2026-12-14):**
- Los permisos **base** no se siembran en `Permisos`: así el esquema impide asociarlos a un rol. Solo se siembran los 14 permisos privilegiados.
- `establishments:read` y `branches:read` no están en el catálogo (su alcance sigue pendiente de decisión).
- **Conflicto resuelto:** la prueba `RemoveCodeFromRolesMigrationTests.Snapshot_DoesNotContainRoleCodeMapping` rechazaba cualquier `HasColumnName("Codigo")` en todo el snapshot, y `Permisos.Codigo` y `EventosSeguridad.Codigo` lo introducen. Con autorización, la aserción se acotó a los bloques de la entidad `Role` (y al índice `UX_Roles_Codigo`), conservando su intención: `Role.Code` no puede reaparecer, y otras entidades pueden tener una columna `Codigo`.
- `Origen = Administrative` identifica el canal, no una identidad autenticada (ver §6).
- La migración `AddAuthorizationPermissions` está **incorporada al repositorio** y **no se ha aplicado**. El diagnóstico previo sobre `dbo.UsuarioRoles` del entorno del propietario (8 asignaciones, todas activas y Global; 0 duplicadas vigentes; 0 con `Activo = 1` y `FechaFinalizacion` no nula) no halló obstáculos para crear el índice. Esas consultas **no demuestran** el comportamiento del índice.
- **Pendiente:** ejecutar en una instancia desechable de SQL Server el índice único filtrado y su semántica con `NULL` (asignaciones Global y Establishment). SQLite no la demuestra. La concurrencia sigue sin validarse (entrega 5).
- Estado: el motor de autorización **no está implementado** (entregas 4 en adelante).
- El índice único filtrado `UX_UsuarioRoles_Vigente` solo se verificó en SQLite para asignaciones con las cinco columnas no nulas. En SQL Server los `NULL` de un índice único se consideran iguales (Global y Establishment quedan cubiertos); SQLite los trata como distintos. **No se ejecutó contra SQL Server.**

### Entrega 4 — Motor de evaluación
- **Depende de:** 3.
- **Aceptación:** Gate, Behavior y evaluador con falla cerrada; 401/403/500 correctos; "Solo Global" exige concesión Global.
- **Pruebas:** función pura (matriz de alcances); evaluador sobre SQLite; funcionales; pruebas de arquitectura (sin `Roles=`, sin `IsInRole`, sin `FallbackPolicy`).
- **Riesgos:** consulta por petición sin medir.
- **Reversión:** redespliegue anterior (aún sin endpoints enlazados).

<a id="nota-entrega-4"></a>
**Nota de la entrega 4 (2026-12-14), estado real:**
- **Implementado:** `PermissionGrantRules` y `ResourceScope` (Domain, reglas puras); `IPermissionEvaluator`, `IAuthorizedRequest`, `AccessRequirement`, `AuthorizationTarget` y `AuthorizationBehavior` (Application); `PermissionEvaluator` (Application, Scoped); `AuthorizationReadService` (Infrastructure); `PermissionRequirement`, `PermissionAuthorizationHandler`, `PermissionPolicies` y `LyriaAuthorizationMiddlewareResultHandler` (Api). Una política por cada uno de los 17 permisos del catálogo, con el código como nombre.
- **El evaluador reside en Application** y lee mediante la abstracción `IAuthorizationReadService`, implementada en Infrastructure. Esto precisa lo descrito en §2 ("implementación en Infrastructure") sin cambiar la dirección de dependencias.
- Una consulta de permisos efectivos por solicitud (una segunda, solo si no devuelve filas, para distinguir una cuenta activa sin permisos de una no activa). Las concesiones y la sede de cada recurso se reutilizan solo dentro de la solicitud; no hay caché entre solicitudes. **No se midió el rendimiento.**
- Un mensaje declara qué exige mediante `IAuthorizedRequest.AccessRequirements`; basta con satisfacer **cualquiera** de ellos (por ejemplo, propio o administrativo). Una lista vacía no autoriza nada.
- Cuenta no activa: 401 (en el Gate mediante `LyriaAuthorizationMiddlewareResultHandler`; en el Behavior mediante `Authentication.NotAuthenticated`). Sin permiso, propiedad o alcance: 403. Fallo del evaluador: 500 genérico y la operación no se ejecuta.
- El Gate de un permiso con alcance solo comprueba que exista una concesión en un alcance válido; el recurso concreto lo verifica `AuthorizationBehavior`.
- **No implementado ni aplicado:** ninguna política ni mensaje protegido se aplicó a los 82 endpoints; no hay escritor de `EventosSeguridad`, guardas, aprovisionamiento ni protección del último administrador. **Los endpoints administrativos siguen sin protección.**

### Entrega 5 — Aprovisionamiento y protección administrativa
- **Depende de:** 4.
- **Aceptación:** guardas de escalamiento; último administrador con `sp_getapplock`; rol móvil protegido; procedimiento de aprovisionamiento ensayado; `EventosSeguridad`.
- **Pruebas:** unitarias de guardas; **concurrencia contra SQL Server real (requiere autorización)**; rechazos auditados tras rollback.
- **Riesgos:** corrección de la concurrencia no demostrada hasta entonces.
- **Reversión:** rollback transaccional; procedimiento de recuperación.

<a id="nota-entrega-5"></a>
**Nota de la entrega 5 (2026-12-14), estado real:**
- **Implementado:** reglas puras `AdministratorCapacityRules` y `PrivilegeEscalationRules` (Domain); `IAdministrativeWriter` y `ISecurityEventRecorder` (Application); `AdministrativeOperationRunner`, `AdministrativeWriter`, `SqlServerAdministrativeLock` (`sp_getapplock`), `AdministratorCapacityQuery` y `SecurityEventRecorder` (Infrastructure, internos); `AccessAudit` y `SecurityEventThrottle` (Application) usados por el Gate y el Behavior. El procedimiento de aprovisionamiento está **preparado, sin ejecutar**: [`docs/operations/initial-admin-provisioning.md`](../operations/initial-admin-provisioning.md).
- **Un único camino transaccional:** las siete operaciones (asignar rol, activar/desactivar asignación, finalizar asignación, activar/desactivar rol, cambiar estado de usuario, añadir/quitar permiso de rol) pasan por `AdministrativeOperationRunner`: `ExecutionStrategy` → transacción → bloqueo `Exclusive` → lectura de las concesiones del actor **dentro** de la transacción → permiso exigido → guardas → evento de éxito en la misma transacción → commit. Una guarda que rechaza provoca rollback y **después** se registra el evento `Denied` con un contexto independiente.
- **Último administrador:** se cuenta antes del cambio y después de escribirlo (misma transacción, bajo el bloqueo); si había al menos uno y queda cero, `Conflict` (`Authorization.LastAdministrator`) y rollback. Sin administradores previos no se rechaza nada (el sistema debe poder inicializarse). Lo aplican desactivar o finalizar asignaciones, desactivar un rol, suspender o eliminar un usuario y quitar un permiso de un rol.
- **Rol móvil:** `MobileRegistrationWriter` toma un bloqueo **Shared** y comprueba, dentro de su transacción, que el rol que asigna no tiene filas en `RolPermisos`; si las tiene (o hay una operación administrativa en curso) lanza `MobileRegistrationUnavailableException` y el handler responde el mismo error genérico de configuración del rol. Las operaciones administrativas lo protegen al asignar, reactivar y añadir permisos. **No se modificó** `MobileRegistration:DefaultRoleId` ni `appsettings.json`.
- **`EventosSeguridad`:** sin correlación (`CorrelacionId = NULL`: no existe un identificador de correlación confiable). Los eventos solo se construyen con códigos y plantillas controladas (`SecurityEventDraft`); los 401 no se registran; las denegaciones del Gate y del Behavior se limitan a 5 por minuto por actor y tipo. Un fallo del escritor no altera la respuesta y se anota en logs sin la excepción ni su mensaje.
- **Decisión de implementación:** el bloqueo es compartido (`Shared`) para el registro móvil y exclusivo para las operaciones administrativas, de modo que los registros no se serializan entre sí. Con `UseSqlServer` sin `EnableRetryOnFailure`, la estrategia de ejecución **no reintenta**: el código `-3` (víctima de deadlock) se responde como "ocupado" (409), no se reintenta automáticamente.
- **No implementado ni conectado:** ningún endpoint, handler existente ni política usa `IAdministrativeWriter`; los endpoints administrativos **siguen anónimos**. No se ejecutó nada contra SQL Server: el bloqueo, la concurrencia, el índice filtrado y el procedimiento de aprovisionamiento **no están validados**.
- **Puntos de integración (entregas 6 y 7):** `AssignRoleToUserCommandHandler` → `AssignRoleAsync`; `SetUserRoleActiveStatusCommandHandler` → `SetAssignmentActiveAsync`; `FinalizeUserRoleCommandHandler` → `FinalizeAssignmentAsync`; `SetRoleActiveStatusCommandHandler` → `SetRoleActiveAsync`; `ChangeUserStatusCommandHandler` → `SetUserStatusAsync`; los endpoints futuros de `RolPermisos` → `AddRolePermissionAsync` y `RemoveRolePermissionAsync`. Cada comando debe implementar `IAuthorizedRequest` y su acción declarar la política del permiso correspondiente.

### Entrega 6 — Protección de usuarios, roles y restricciones
- **Depende de:** 5.
- **Aceptación:** nivel 1 con permisos reales; endpoints de restricciones de usuario solo del propietario; contención retirada para ese nivel.
- **Pruebas:** 401/403/éxito/alcance por endpoint.
- **Riesgos:** el panel requiere sesión y permisos.
- **Reversión:** reponer la contención.

<a id="nota-entrega-6"></a>
**Nota de la entrega 6 (2026-12-14), estado real:**
- **Protegidos (21 endpoints, nivel 1):**
  - `UsersController`: `GET /users` y `PATCH /users/{id}/status` con `admin:manage-users` (Gate, Global); `GET /users/{id}` con `[Authorize]` y el Behavior (propietario con `profiles:read-own` **o** `admin:manage-users`); `PUT /users/{id}` con `[Authorize]` y el Behavior (**solo el propietario**, `profiles:update-own`; la edición por un administrador de un perfil ajeno sigue pendiente, fila 18 «P admin»).
  - `UserRestrictionsController` (5): `[Authorize]` y el Behavior con el permiso base resuelto por identidad, cuenta activa y propiedad (`userId == sub`). **Ningún administrador accede a las restricciones de terceros.**
  - `UserRolesController` (4): `admin:assign-roles` (Gate, Global) y el Behavior. `RolesController` (5): `admin:manage-roles` (Gate, Global) y el Behavior cuando el mensaje devuelve `Result`.
- **Contenidos (3):** `POST /users`, `PATCH /users/{id}/email` y `PATCH /users/{id}/password` usan la política `Lyria.Contained` (no es un permiso del catálogo: exige autenticación y nunca se satisface; anónimo 401, autenticado 403) y sus mensajes no declaran ningún requisito, de modo que el Behavior también los deniega. Siguen así hasta decidir la creación administrativa de cuentas (fila 15) y hasta el flujo seguro de la entrega 8 (filas 19 y 20). Es una decisión de implementación que debe confirmarse.
- **Escritura única:** `AssignRoleToUser`, `SetUserRoleActiveStatus`, `FinalizeUserRole`, `SetRoleActiveStatus` y `ChangeUserStatus` solo escriben mediante `IAdministrativeWriter` (guardas, bloqueo y eventos de la entrega 5). `AssignRole` registra al actor autenticado como `GrantedByUserId`; `Finalize`, como `EndedByUserId`. Una prueba de arquitectura exige que ningún otro camino modifique usuarios, roles o asignaciones.
- **Correcciones previas:** el evento de log 1300 ya no registra el objeto `Exception` ni su mensaje, solo los tipos de la cadena y el código de base de datos; la violación de `UX_UsuarioRoles_Vigente` (y solo ella) se responde `409 UserRoles.AlreadyAssigned`; el evento de éxito forma parte de la transacción (si no puede escribirse, la operación se revierte).
- **Contratos:** rutas y cuerpos de éxito sin cambios. Cambian por seguridad los códigos de las respuestas: sin token 401; `GET/PUT` sobre un usuario ajeno y las restricciones de otro usuario responden 403 (antes 404 si el usuario no existía: ya no se revela su existencia). `GET /restrictions` y `GET /users/me*` no cambian.
- **Dependencia de migración:** las guardas y el registro móvil usan las tablas de `AddAuthorizationPermissions` (`Permisos`, `RolPermisos`, `EventosSeguridad` y columnas de `UsuarioRoles`). **La migración no se aplicó a ninguna base**: con una base sin ella, los endpoints protegidos y el registro móvil fallarían (500). Debe aplicarse antes de desplegar esta entrega. Un administrador aprovisionado ([procedimiento](../operations/initial-admin-provisioning.md), **no ejecutado**) solo hace falta para las operaciones administrativas (usuarios, roles, asignaciones, catálogos y demás nivel 2). Las operaciones propias (perfil, restricciones personales) y el registro móvil **no requieren un administrador**: sí requieren el esquema de la migración, porque la evaluación de identidad y cuenta activa lee las concesiones y el registro comprueba `RolPermisos`.
- **No protegidos al cierre de la entrega 6 (superado por la [entrega 7](#nota-entrega-7)):** establecimientos, sedes, catálogos y lecturas sin clasificar. No se validó nada contra SQL Server real: el bloqueo, la concurrencia y el índice filtrado siguen pendientes.

### Entrega 7 — Protección de establecimientos, sedes y catálogos
- **Depende de:** 6; análisis de consumidores.
- **Aceptación:** nivel 2 protegido; nivel 3 clasificado; escrituras de catálogos conforme a ADR-021 enmendado.
- **Pruebas:** alcance Branch frente a Establishment frente a Global.
- **Riesgos:** lecturas sin clasificar.
- **Reversión:** reponer la contención.

<a id="nota-entrega-7"></a>
**Nota de la entrega 7 (2026-12-14), estado real:**
- **Escrituras protegidas (29):**
  - Catálogos (9: restricciones, servicios y categorías): `admin:manage-catalogs`, solo Global.
  - Establecimientos: crear y cambiar estado, solo Global (`establishments:create`, `establishments:change-status`); modificar, `establishments:update` con cobertura del establecimiento de la ruta (Global, o Establishment sobre ese establecimiento; una asignación Branch no lo cubre).
  - Sedes: crear, `branches:create` con cobertura del establecimiento padre (una asignación a una sede no autoriza crear otras); modificar y zona horaria, `branches:update` con cobertura de la sede (Global, su establecimiento o la propia sede); cambiar estado, `branches:change-status`, solo Global.
  - Contenido de sedes (imágenes, restricciones de la sede, horarios, horarios especiales y servicios): `branches:manage-images`, `branches:manage-dietary`, `branches:manage-hours` y `branches:manage-services` con cobertura de la sede de la ruta. Las restricciones **de una sede** (`branches:manage-dietary`) son distintas de las preferencias personales del usuario (`profiles:manage-dietary-needs`, nivel 1).
  - Cada política del controlador coincide con el permiso que declara el mensaje (`IAuthorizedRequest`), y el Behavior verifica el recurso concreto (el establecimiento de una sede se resuelve dentro de la solicitud; si no existe, solo una concesión Global la cubre). Una prueba de arquitectura recorre los 47 endpoints.
- **Públicos (3, sin cambios de acceso):** `GET /establishment-categories` y `GET /establishment-categories/{id}` (ADR-021) y `GET /restrictions`.
- **`GET /restrictions` (compatibilidad con el registro):** seguía exponiendo restricciones **inactivas** a cualquier anónimo (`isActive=false` o sin filtro). Se conserva anónimo y con el mismo contrato, pero el servidor limita los datos: quien no posee `admin:manage-catalogs` Global solo recibe activas; pedir `isActive=false` devuelve una página vacía; si el evaluador falla, se ofrece la vista pública. No requirió cambiar el frontend ni el selector del registro. Sigue pendiente decidir si el registro migra a `/public/catalogs`.
- **Lecturas contenidas (15):** las lecturas administrativas sin política aprobada (filas 38, 42, 43, 52, 53, 57, 58, 61, 68, 69, 72, 73, 76, 77 y 80) usan la política `Lyria.Contained`: anónimo 401, autenticado 403, y los mensajes que devuelven `Result` no declaran requisitos. No se crearon permisos. Ningún consumo del frontend actual las usa (consume `/public/*`); el consumo de la app móvil no está verificado.
- **Decisiones pendientes (no incorporadas al catálogo ni a migraciones):**
  - `establishments:read` y `branches:read` (nomenclatura del diseño original) para las lecturas de establecimientos y sedes, y su alcance (propuesta: lectura con la misma cobertura de escritura, o pública filtrada a activos).
  - Si las lecturas de catálogo por identificador y de servicios (filas 38, 42, 43) pasan a `admin:manage-catalogs` o a públicas filtradas.
  - Qué campos administrativos (`IsActive`, `IsVerified`, correo y teléfono de contacto, auditoría) pueden salir del backend en una lectura pública.
- **Recursos hijos:** las imágenes se comprueban contra la sede de la ruta (`DoesNotBelongToBranch`, `ImageNotFromBranch` al reordenar) sin modificar nada si no pertenecen; las asignaciones de servicios y restricciones de la sede se identifican por el par (sede, recurso), de modo que un identificador ajeno no existe para esa sede. Hay pruebas del primer caso.
- **Concurrencia y bloqueos:** estas operaciones no toman el bloqueo `Lyria.AdminCapacity` (no alteran privilegios). Entre la autorización y la escritura puede cambiar el estado mutable de un recurso (por ejemplo, la sede cambia de establecimiento): hoy una sede no puede cambiar de establecimiento por la API, y no se verificó contra SQL Server real.
- **Inventario tras la entrega 7 (82 endpoints):** 15 públicos (12 de diseño + 2 lecturas de categorías + `GET /restrictions` con datos limitados), 2 propios `/me`, **47 protegidos** (18 de nivel 1 y 29 escrituras), **18 contenidos** (3 del nivel 1 y 15 lecturas). **Ninguno queda anónimo por omisión.** Esto no certifica la seguridad para producción: faltan SQL Server real, el aprovisionamiento, la entrega 8 (cuentas y sesiones) y el análisis de consumo móvil.

### Entrega 8 — Operaciones propias y seguridad de sesiones
- **Depende de:** 6.
- **Aceptación:** cambio y restablecimiento de contraseña; cambio de correo con verificación; revocación masiva de sesiones; cuenta `Active` exigida en recursos propios; decisión sobre invalidez de access tokens (§10.1).
- **Pruebas:** flujos completos; seguridad de sesiones; límites de intentos.
- **Riesgos:** cambia contratos de clientes.
- **Reversión:** mantener las rutas antiguas contenidas.

<a id="nota-entrega-8-1"></a>
**Nota de la entrega 8.1 (2026-12-15), estado real:**
- **Implementado:** `GET /users/me` y `GET /users/me/restrictions` exigen cuenta `Active` mediante el motor (`profiles:read-own` con propietario = identidad de `ICurrentUser`): 401 uniforme y sin datos para cuenta suspendida, eliminada, sin verificar, inexistente o sin identidad; 500 genérico si falla la evaluación. Contratos de éxito y rutas sin cambios. Recuperación de la cobertura funcional de las lecturas contenidas (`ControllerInvoker`, ver [testing-strategy.md](testing-strategy.md)) y corrección del evento de log 1300 ya hecha en la entrega 6.
- **Caracterizado (sin cambiar comportamiento):** claims del access token (incluido `iat`, que sí se emite con precisión de un segundo), rotación y revocación individual de refresh tokens, y que ni el cambio de contraseña ni el de correo ni suspender o eliminar un usuario revocan sesiones.
- **Diseñado, no implementado:** invalidación de access tokens (recomendación: versión de seguridad), cambio de contraseña propio, restablecimiento de contraseña, cambio seguro de correo y la persistencia asociada: [account-security-design.md](account-security-design.md). No hay cambios en el JWT, esquema, migraciones ni endpoints nuevos.
- **Sin cambios:** las 15 lecturas contenidas, las operaciones contenidas de cuenta, `GET /restrictions` público con datos limitados (si el evaluador falla se ofrece la vista pública) y el catálogo de permisos (sin `establishments:read` ni `branches:read`).

### Entrega 9 — Integración con frontend y móvil
- **Depende de:** 4 y 6.
- **Aceptación:** el panel usa JWT y trata 401/403; la móvil sin regresión.
- **Pruebas:** contrato con los clientes.
- **Riesgos:** coordinación entre equipos.
- **Reversión:** versionar o desactivar.

### Entrega 10 — Validación de seguridad y despliegue
- **Depende de:** todas.
- **Aceptación:** ningún endpoint administrativo sin autorización efectiva; mediciones de rendimiento de la consulta por petición; revisión de logs.
- **Pruebas:** suite completa, concurrencia, revisión de seguridad.
- **Riesgos:** cambio de comportamiento en producción.
- **Reversión:** plan de despliegue con retorno a la versión anterior y contención.

## 16. Decisiones pendientes

**Requieren información del frontend o de la app móvil:** qué rutas de los niveles 1, 2 y 3 consume cada cliente y si envían token; si el panel inicia sesión por `/auth/login`; si el CORS admite `Authorization` para sus orígenes; si la app móvil usa `/users/{userId}…` en lugar de `/me`.

**Requieren la base de datos real (no consultada):** roles existentes, asignaciones por rol y rol del registro móvil; asignaciones duplicadas o inesperadas; usuarios que no provienen del registro móvil; si algún usuario debe ser administrador.

**Otras:** retención de `EventosSeguridad` y momento de su implementación; respuesta exacta ante tiempo agotado del bloqueo; valor del timeout; opción B del §10.1 y verificación de `iat`; si el Manager podrá cambiar el estado de sus sedes; momento de autorizar la contención.

<a id="nota-entrega-8-2-1"></a>
**Nota de la entrega 8.2.1 (2026-12-15), estado real:** el evaluador compara el claim `sv` con `Usuarios.VersionSeguridad` en cada decisión; discrepancia → 401. Suspender o eliminar incrementa la versión y revoca todos los refresh tokens en la misma transacción administrativa. Migración `AddSecurityVersionToUsers` incorporada, no aplicada; concurrencia en SQL Server real sin validar. Detalle en [account-security-design.md §10](account-security-design.md).
