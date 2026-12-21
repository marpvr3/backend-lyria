# Matriz de autorización por endpoint — Lyria (Fase 8)

> **Estado:** propuesta aprobada como diseño el 2026-12-14 ([ADR-024](../adr/ADR-024-authorization-engine.md)). **Desde la entrega 7 las filas 36 a 82 tampoco están anónimas por omisión (29 protegidas, 15 lecturas contenidas y 3 públicas deliberadas). Desde la entrega 6 (2026-12-14) las filas 15 a 35 (nivel 1: usuarios, restricciones personales, asignaciones y roles) están protegidas en el código**, con tres operaciones contenidas (filas 15, 19 y 20) y la edición de perfil ajeno por un administrador (fila 18) sin habilitar; ver la [nota de la entrega 6](authorization-design.md#nota-entrega-6). Las filas 13 y 14 conservan su `[Authorize]`. **No se certifica la seguridad para producción**: faltan la validación con SQL Server real, el aprovisionamiento, la entrega 8 (cuentas y sesiones) y la clasificación de las lecturas contenidas. Conteo verificado en los controladores: **82 endpoints**.

## Leyenda

- **Clase:** Público · Propia (recurso del propio usuario) · Admin (permiso privilegiado) · Con alcance (permiso con alcance Global/Establishment/Branch) · Lectura pendiente (sin clasificar) · Retirar.
- **Alcance:** "Global" = el permiso exige una concesión **Global** (permisos "Solo Global"). "E" = Establishment, "B" = Branch. Un alcance de recurso se cubre así: Global cubre todo; E cubre ese establecimiento y sus sedes; B solo la sede.
- **Propiedad:** `sub` = el recurso debe pertenecer al usuario del token.
- **401 / 403:** 401 sin identidad válida (o, en recursos propios tras la entrega 8, cuenta no activa); 403 sin permiso, propiedad o alcance; 500 si falla la evaluación (en todos los protegidos). "—" = no aplica.
- **Def.:** D = definido por la documentación; I = definido con inferencia; P = pendiente de información del frontend/móvil o de decisión.
- **Nivel de contención** (ver [§13](authorization-design.md#13-contención-temporal-y-medidas-operativas)): **N1** y **N2** se contendrían; **N3** (lecturas sin clasificar) **no se contienen y no se declaran seguras**; "—" no aplica.
- **Respaldo:** AP = `actors-and-permissions.md`; AUTH = `authentication-api.md`; EV = `email-verification-api.md`; MR = `mobile-registrations-api.md`; NFR = `non-functional-requirements.md`; D21 = ADR-021; OD = `open-decisions.md`; AD = ADR-024 (decisión de esta fase); — = sin respaldo documental directo.

## Públicos y propios (16)

| # | Método y ruta | Clase | Permiso | Alcance | Propiedad | Protección propuesta | 401/403 | Def. | Nivel | Respaldo |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | GET `/api/health` | Público | — | — | — | Ninguna | —/— | D | — | NFR |
| 2 | POST `/api/v1/auth/login` | Público | — | — | — | Rate limit existente | —/— | D | — | AUTH |
| 3 | POST `/api/v1/auth/refresh` | Público | — | — | — | Rate limit existente | —/— | D | — | AUTH |
| 4 | POST `/api/v1/auth/logout` | Público | — | — | — | Ninguna | —/— | D | — | AUTH |
| 5 | POST `/api/v1/auth/email-verification/resend` | Público | — | — | — | Rate limit existente | —/— | D | — | EV |
| 6 | POST `/api/v1/auth/email-verification/confirm` | Público | — | — | — | Rate limit existente | —/— | D | — | EV |
| 6b | POST `/api/v1/auth/password-reset/request` | Público | — | — | — | `[AllowAnonymous]`; limitada por IP (5/900 s); límites persistidos por cuenta en silencio; respuesta 202 idéntica para cualquier correo (**implementado en la entrega 8.2.4**) | 202/400/429 | D | — | AUTH, AD |
| 6c | POST `/api/v1/auth/password-reset/confirm` | Público | — | — | — | `[AllowAnonymous]`; limitada por IP (10/900 s); código ligado a propósito, usuario, solicitud y correo; mismo 400 para todo rechazo; invalida todas las sesiones (**implementado en la entrega 8.2.4**) | 204/400/429 | D | — | AUTH, AD |
| 7 | POST `/api/v1/mobile/registrations` | Público | — | — | — | Guarda del rol móvil (diseño §7.5) | —/— | D | — | MR, AUTH |
| 8 | GET `/api/v1/public/establishments` | Público | — | — | — | Ninguna | —/— | I | — | AP (Visitor) |
| 9 | GET `/api/v1/public/establishments/{slug}` | Público | — | — | — | Ninguna | —/— | I | — | AP (Visitor) |
| 10 | GET `/api/v1/public/branches/{branchId}` | Público | — | — | — | Ninguna | —/— | I | — | AP (Visitor) |
| 11 | GET `/api/v1/public/branches/{branchId}/open-status` | Público | — | — | — | Ninguna | —/— | I | — | AP (Visitor) |
| 12 | GET `/api/v1/public/catalogs` | Público | — | — | — | Ninguna | —/— | D | — | D21 |
| 13 | GET `/api/v1/users/me` | Propia | `profiles:read-own` (base) | — | `sub` | `[Authorize]` + comprobación de cuenta `Active` mediante el motor (**implementado en la entrega 8.1**, 401 si no está activa) | 401/— | D | — | AUTH, AP, AD |
| 14 | GET `/api/v1/users/me/restrictions` | Propia | `profiles:read-own` (base) | — | `sub` | `[Authorize]` + comprobación de cuenta `Active` mediante el motor (**implementado en la entrega 8.1**, 401 si no está activa) | 401/— | D | — | AUTH, AP, AD |
| 14b | PATCH `/api/v1/users/me/password` | Propia | `profiles:update-own` (base) | — | `sub` | `[Authorize]` + comprobación de cuenta `Active` y versión de seguridad mediante el motor en el manejador (**implementado en la entrega 8.2.2**); limitada por persona autenticada | 401/400/409/429 | D | — | AUTH, AP, AD |
| 14c | POST `/api/v1/users/me/email-change/request` | Propia | `profiles:update-own` (base) | — | `sub` | `[Authorize]` + cuenta `Active` y versión de seguridad mediante el motor en el manejador (**implementado en la entrega 8.2.3**); contraseña actual; limitada por persona autenticada y por cuenta (persistido) | 401/400/409/429/503 | D | — | AUTH, AP, AD |
| 14d | POST `/api/v1/users/me/email-change/confirm` | Propia | `profiles:update-own` (base) | — | `sub` | `[Authorize]` + cuenta `Active` y versión de seguridad mediante el motor en el manejador (**implementado en la entrega 8.2.3**); código ligado a usuario, correo nuevo y versión; limitada por persona autenticada | 401/400/409/429 | D | — | AUTH, AP, AD |
| 47 | GET `/api/v1/establishment-categories` | Público | — | — | — | Ninguna | —/— | D | — | D21 |
| 48 | GET `/api/v1/establishment-categories/{id}` | Público | — | — | — | Ninguna | —/— | D | — | D21 |

## Usuarios, restricciones de usuario, roles de usuario y roles — Nivel 1 (21)

| # | Método y ruta | Clase | Permiso | Alcance | Propiedad | Protección propuesta | 401/403 | Def. | Respaldo / observación |
|---|---|---|---|---|---|---|---|---|---|
| 15 | POST `/api/v1/users` | Admin | `admin:manage-users` | Global | — | Gate | 401/403 | P | AP. **Pendiente:** hoy recibe una contraseña; crear cuentas con contraseña fijada por un administrador contradice la prohibición de ADR-024 §10. Evaluar invitación o restablecimiento |
| 16 | GET `/api/v1/users` | Admin | `admin:manage-users` | Global | — | Gate | 401/403 | D | AP ("consultar") |
| 17 | GET `/api/v1/users/{userId}` | Propia o Admin | Propia: `profiles:read-own`; Admin: `admin:manage-users` | Global (Admin) | `userId == sub` (propia) | Gate (autenticado) + Behavior | 401/403 | I | AP |
| 18 | PUT `/api/v1/users/{userId}` | Propia o Admin | Propia: `profiles:update-own`; Admin: `admin:manage-users` | Global (Admin) | `userId == sub` (propia) | Gate + Behavior | 401/403 | I propia; P admin | AP |
| 19 | PATCH `/api/v1/users/{userId}/email` | Retirar | — | — | — | Contener y retirar; reemplazo: cambio de correo propio con verificación (entrega 8) | — | D | Regla 70 de `domain-rules.md`; AD |
| 20 | PATCH `/api/v1/users/{userId}/password` | Retirar | — | — | — | Contener y retirar; reemplazo: cambio propio y restablecimiento (entrega 8) | — | D | AD (prohibición de contraseña ajena) |
| 21 | PATCH `/api/v1/users/{userId}/status` | Admin | `admin:manage-users` | Global | — | Gate + guarda del último administrador | 401/403 | D | AP ("activar, desactivar"); no se adopta `admin:change-user-status` |
| 22 | GET `/api/v1/users/{userId}/restrictions` | Propia | `profiles:read-own` (base) | — | `userId == sub` | Behavior (propiedad) | 401/403 | I | NFR (privacidad: solo el propio usuario) |
| 23 | GET `/api/v1/users/{userId}/restrictions/{restrictionId}` | Propia | `profiles:read-own` (base) | — | `userId == sub` | Behavior | 401/403 | I | NFR (privacidad) |
| 24 | POST `/api/v1/users/{userId}/restrictions` | Propia | `profiles:manage-dietary-needs` (base) | — | `userId == sub` | Behavior | 401/403 | I | AP, NFR |
| 25 | PUT `/api/v1/users/{userId}/restrictions/{restrictionId}` | Propia | `profiles:manage-dietary-needs` (base) | — | `userId == sub` | Behavior | 401/403 | I | AP, NFR |
| 26 | DELETE `/api/v1/users/{userId}/restrictions/{restrictionId}` | Propia | `profiles:manage-dietary-needs` (base) | — | `userId == sub` | Behavior | 401/403 | I | AP, NFR |
| 27 | GET `/api/v1/users/{userId}/roles` | Admin | `admin:assign-roles` | Global | — | Gate | 401/403 | I | AP; no se adopta `admin:read-user-roles` |
| 28 | POST `/api/v1/users/{userId}/roles` | Admin | `admin:assign-roles` | Global; el actor debe cubrir el alcance destino | — | Gate + guardas de escalamiento (§7) | 401/403 | D | AP, ADR-012 |
| 29 | PATCH `/api/v1/users/{userId}/roles/{userRoleId}/active-status` | Admin | `admin:assign-roles` | Global | — | Gate + autoactivación + último administrador | 401/403 | D | AP |
| 30 | PATCH `/api/v1/users/{userId}/roles/{userRoleId}/finalize` | Admin | `admin:assign-roles` | Global | — | Gate + último administrador | 401/403 | D | AP |
| 31 | POST `/api/v1/roles` | Admin | `admin:manage-roles` | Global | — | Gate | 401/403 | D | AP |
| 32 | GET `/api/v1/roles` | Admin | `admin:manage-roles` | Global | — | Gate | 401/403 | I | AP |
| 33 | GET `/api/v1/roles/{roleId}` | Admin | `admin:manage-roles` | Global | — | Gate | 401/403 | I | AP |
| 34 | PUT `/api/v1/roles/{roleId}` | Admin | `admin:manage-roles` | Global | — | Gate + guarda del rol móvil | 401/403 | D | AP |
| 35 | PATCH `/api/v1/roles/{roleId}/active-status` | Admin | `admin:manage-roles` | Global | — | Gate + último administrador | 401/403 | D | AP |

## Catálogos y establecimientos — escrituras, Nivel 2 (29)

**Estado: protegidas en el código desde la entrega 7 (2026-12-14).** Política, mensaje y recurso coinciden (ver la [nota de la entrega 7](authorization-design.md#nota-entrega-7)).

| # | Método y ruta | Clase | Permiso | Alcance | Protección propuesta | 401/403 | Def. | Respaldo / observación |
|---|---|---|---|---|---|---|---|---|
| 36 | POST `/api/v1/restrictions` | Admin | `admin:manage-catalogs` | Global | Gate | 401/403 | I | AP ("necesidades alimentarias") |
| 39 | PUT `/api/v1/restrictions/{restrictionId}` | Admin | `admin:manage-catalogs` | Global | Gate | 401/403 | I | AP |
| 40 | PATCH `/api/v1/restrictions/{restrictionId}/status` | Admin | `admin:manage-catalogs` | Global | Gate | 401/403 | I | AP |
| 41 | POST `/api/v1/services` | Admin | `admin:manage-catalogs` | Global | Gate | 401/403 | D | AP |
| 44 | PUT `/api/v1/services/{serviceId}` | Admin | `admin:manage-catalogs` | Global | Gate | 401/403 | D | AP |
| 45 | PATCH `/api/v1/services/{serviceId}/status` | Admin | `admin:manage-catalogs` | Global | Gate | 401/403 | D | AP |
| 46 | POST `/api/v1/establishment-categories` | Admin | `admin:manage-catalogs` | Global | Gate | 401/403 | D | AP; D21 (no debía exponerse sin Identity & Access) |
| 49 | PUT `/api/v1/establishment-categories/{id}` | Admin | `admin:manage-catalogs` | Global | Gate | 401/403 | D | AP; D21 |
| 50 | PATCH `/api/v1/establishment-categories/{id}/status` | Admin | `admin:manage-catalogs` | Global | Gate | 401/403 | D | AP; D21 |
| 51 | POST `/api/v1/establishments` | Admin | `establishments:create` | Global | Gate | 401/403 | D | AP; OD #5 |
| 54 | PUT `/api/v1/establishments/{id}` | Con alcance | `establishments:update` | E(id) o Global | Gate + Behavior | 401/403 | D | AP |
| 55 | PATCH `/api/v1/establishments/{id}/status` | Admin | `establishments:change-status` | Global | Gate | 401/403 | I | Código nuevo (diseño §4.2); activa/desactiva (`IsActive`) |
| 56 | POST `/api/v1/establishments/{establishmentId}/branches` | Con alcance | `branches:create` | E(establishmentId) o Global | Gate + Behavior | 401/403 | D | AP |
| 59 | PUT `/api/v1/branches/{branchId}` | Con alcance | `branches:update` | B(id), su E o Global | Gate + Behavior | 401/403 | D | AP |
| 60 | PATCH `/api/v1/branches/{branchId}/status` | Admin | `branches:change-status` | Global | Gate | 401/403 | I | Código nuevo (diseño §4.2) |
| 61 | GET `/api/v1/branches/{branchId}/images` | Con alcance | `branches:manage-images` | B(id), su E o Global | Gate + Behavior | 401/403 | D | Antes contenida (`Lyria.Contained`). Solo imágenes activas |
| 62 | POST `/api/v1/branches/{branchId}/images` | Con alcance | `branches:manage-images` | B(id), su E o Global | Gate + Behavior | 401/403 | D | AP |
| 63 | PUT `/api/v1/branches/{branchId}/images/{imageId}` | Con alcance | `branches:manage-images` | ídem | Gate + Behavior | 401/403 | D | AP |
| 64 | PATCH `/api/v1/branches/{branchId}/images/{imageId}/primary` | Con alcance | `branches:manage-images` | ídem | Gate + Behavior | 401/403 | D | AP |
| 65 | PATCH `/api/v1/branches/{branchId}/images/{imageId}/status` | Con alcance | `branches:manage-images` | ídem | Gate + Behavior | 401/403 | D | AP |
| 66 | PUT `/api/v1/branches/{branchId}/images/order` | Con alcance | `branches:manage-images` | ídem | Gate + Behavior | 401/403 | D | AP |
| 66a | POST `/api/v1/branches/{branchId}/images/upload` | Cualquier cuenta activa | `media:upload-images` (base) | — | — | Gate | 401 | D | Carga de archivo (multipart), límite por persona (429). Principal y orden solo con `branches:manage-images`. Ver `docs/api/image-upload-api.md` |
| 66b | PUT `/api/v1/establishments/{id}/logo` | Cualquier cuenta activa | `media:upload-images` (base) | — | — | Gate | 401 | D | Carga de logotipo (multipart), límite por persona (429) |
| 67 | POST `/api/v1/branches/{branchId}/restrictions` | Con alcance | `branches:manage-dietary` | ídem | Gate + Behavior | 401/403 | I | AP |
| 70 | PUT `/api/v1/branches/{branchId}/restrictions/{restrictionId}` | Con alcance | `branches:manage-dietary` | ídem | Gate + Behavior | 401/403 | I | AP |
| 71 | PATCH `/api/v1/branches/{branchId}/restrictions/{restrictionId}/status` | Con alcance | `branches:manage-dietary` | ídem | Gate + Behavior | 401/403 | I | AP |
| 74 | PUT `/api/v1/branches/{branchId}/schedules` | Con alcance | `branches:manage-hours` | ídem | Gate + Behavior | 401/403 | D | AP |
| 75 | POST `/api/v1/branches/{branchId}/services` | Con alcance | `branches:manage-services` | ídem | Gate + Behavior | 401/403 | D | AP |
| 78 | PUT `/api/v1/branches/{branchId}/services/{serviceId}` | Con alcance | `branches:manage-services` | ídem | Gate + Behavior | 401/403 | D | AP |
| 79 | PATCH `/api/v1/branches/{branchId}/services/{serviceId}/status` | Con alcance | `branches:manage-services` | ídem | Gate + Behavior | 401/403 | D | AP |
| 81 | PUT `/api/v1/branches/{branchId}/special-schedules/{date}` | Con alcance | `branches:manage-hours` | ídem | Gate + Behavior | 401/403 | D | AP |
| 82 | PATCH `/api/v1/branches/{branchId}/time-zone` | Con alcance | `branches:update` | ídem | Gate + Behavior | 401/403 | I | AP |

## Lecturas administrativas sin clasificar — Nivel 3 (16)

**Estado (entrega 7): la clasificación sigue pendiente, pero ya no están anónimas.** 15 están **contenidas** (`Lyria.Contained`: anónimo 401, autenticado 403) hasta aprobar `establishments:read` y `branches:read` o una versión pública filtrada; `GET /restrictions` (fila 37) sigue público porque lo consume el registro, con los datos limitados por el servidor a las restricciones activas. El consumo de la app móvil no está verificado. Qué información exponen y el riesgo asociado se resumen en [§13.2](authorization-design.md#132-qué-exponen-las-lecturas-pendientes-riesgo).

| # | Método y ruta | Permiso posible | Alcance posible | Estado | Observación |
|---|---|---|---|---|---|
| 37 | GET `/api/v1/restrictions` | `admin:manage-catalogs` o pública | Global | P | `/public/catalogs` ya ofrece el catálogo activo; esta lectura añade inactivos y auditoría |
| 38 | GET `/api/v1/restrictions/{restrictionId}` | ídem | Global | P | ídem |
| 42 | GET `/api/v1/services` | `admin:manage-catalogs` o pública | Global | P | ídem |
| 43 | GET `/api/v1/services/{serviceId}` | ídem | Global | P | ídem |
| 52 | GET `/api/v1/establishments` | `establishments:read` (Visitor = SÍ) | por decidir | P | Expone `IsActive`, `IsVerified` y estado de verificación |
| 53 | GET `/api/v1/establishments/{id}` | `establishments:read` | por decidir | P | Expone además correo y teléfono de contacto y fechas de auditoría |
| 57 | GET `/api/v1/establishments/{establishmentId}/branches` | `branches:read` | por decidir | P | Dirección, coordenadas, contacto |
| 58 | GET `/api/v1/branches/{branchId}` | `branches:read` | por decidir | P | ídem; `IsActive`, auditoría |
| 68 | GET `/api/v1/branches/{branchId}/restrictions` | `branches:read` | por decidir | P | ídem |
| 69 | GET `/api/v1/branches/{branchId}/restrictions/{restrictionId}` | `branches:read` | por decidir | P | ídem |
| 72 | GET `/api/v1/branches/{branchId}/schedules` | `branches:read` | por decidir | P | ídem |
| 73 | GET `/api/v1/branches/{branchId}/schedules/today` | `branches:read` | por decidir | P | ídem |
| 76 | GET `/api/v1/branches/{branchId}/services` | `branches:read` | por decidir | P | ídem |
| 77 | GET `/api/v1/branches/{branchId}/services/{serviceId}` | `branches:read` | por decidir | P | ídem |
| 80 | GET `/api/v1/branches/{branchId}/special-schedules` | `branches:read` | por decidir | P | ídem |

## Totales

| Grupo | Endpoints |
|---|---:|
| Públicos | 16 |
| Propios `/me` | 5 |
| Nivel 1 (contención y protección administrativa) | 21 |
| Nivel 2 (escrituras) | 29 |
| Nivel 3 (lecturas pendientes) | 16 |
| **Total** | **87** |

Las cifras de «Públicos» y «Propios `/me`» incluyen las entregas posteriores a la matriz original: 8.2.2 (+1 `/me/password`), 8.2.3 (+2 `/me/email-change/*`) y 8.2.4 (+2 `/auth/password-reset/*`); el inventario real de acciones HTTP es **87**.

Distribución por controlador: Health 1, Authentication 3, EmailVerification 2, PasswordReset 2, MobileRegistrations 1, PublicBranches 2, PublicEstablishments 2, PublicFilters 1, Users 12, UserRestrictions 5, UserRoles 4, Roles 5, Restrictions 5, Services 5, EstablishmentCategories 5, Establishments 5, EstablishmentBranches 5, BranchImages 6, BranchRestrictions 5, BranchSchedules 3, BranchServices 5, BranchSpecialSchedules 3.

## Pruebas de arquitectura asociadas (objetivo)

Se conservan sin debilitar: `Authorization_HasNoGlobalFallbackPolicy`, `Authentication_DoesNotUseRolesToIdentifyTheUser` y la regla del `sub`. Se agregarán, al finalizar la transición (para no fallar durante ella): todo controlador declara autorización explícita o carácter público documentado; no hay `Roles=` ni `IsInRole`; el catálogo de código coincide con los datos sembrados; ningún permiso privilegiado en el rol móvil.
