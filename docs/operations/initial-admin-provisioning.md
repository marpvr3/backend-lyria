# Procedimiento: aprovisionamiento inicial del primer administrador

**Estado: preparado para revisión. No se ha ejecutado contra ninguna base de datos.** No debe ejecutarse sin autorización expresa y una ventana de mantenimiento. Script: [`provision-initial-admin.sql`](provision-initial-admin.sql). Diseño: [authorization-design.md §12](../architecture/authorization-design.md) y [ADR-024](../adr/ADR-024-authorization-engine.md).

## Por qué existe

Los endpoints administrativos exigirán permisos (entregas 6 y 7), y los permisos solo se obtienen de roles asignados. Con la base vacía de administradores nadie podría crear el primero por la API. Este procedimiento lo crea **una vez**, de forma verificable y transaccional, y no queda ningún identificador de administrador en `appsettings.json` ni en el código.

## Qué hace

Una única transacción, bajo el bloqueo `Lyria.AdminCapacity` (el mismo que usan las operaciones de la API):

1. Valida los parámetros que suministra el operador (no hay valores fijos).
2. Verifica que el usuario existe, que **`UsuarioId` y correo coinciden**, que está `Active` y que su correo está verificado.
3. Exige **cero administradores efectivos** (administrador efectivo = usuario `Active` con asignación Global vigente de un rol activo cuya unión de permisos incluye `admin:manage-users`, `admin:manage-roles` y `admin:assign-roles`).
4. Crea un **rol nuevo y dedicado** (aborta si el nombre ya existe: nunca reutiliza roles) con exactamente los tres permisos aprobados, tomados de `Permisos` por código.
5. Verifica que el rol predeterminado del registro móvil (`MobileRegistration:DefaultRoleId`, que el operador pasa como parámetro) **no tiene permisos**; si los tuviera, aborta. El rol nuevo nunca coincide con él.
6. Crea la asignación **Global** con `OrigenAsignacion = 'Provisioning'`, `OtorgadoPorUsuarioId = NULL` y registra en `EventosSeguridad` el evento `AdminProvisioned` con el operador de base de datos (`SUSER_SNAME()`).
7. Comprueba que el usuario es ahora administrador efectivo; si no, `ROLLBACK`.

## Modos

| Modo | Cuándo | Condiciones |
|---|---|---|
| `Provision` | Primer administrador | Cero administradores efectivos y ningún `AdminProvisioned` previo |
| `Recovery` | Emergencia (sin administradores efectivos) | Cero administradores efectivos y `@RecoveryReasonCode` (`NoAdministrators`, `AdminLockedOut` o `DataRepair`); queda en el evento |

Con uno o más administradores efectivos **ningún modo se ejecuta**: la administración posterior se hace por la API, con permisos y guardas.

## Pasos

1. **Precondiciones:** migraciones aplicadas (incluida `AddAuthorizationPermissions`), respaldo reciente, ventana de mantenimiento, contención activa si se autorizó, y el valor de `MobileRegistration:DefaultRoleId` a mano.
2. **Revisión:** otra persona revisa el script con los parámetros reales.
3. **Paso 1 (validación):** `@Execute = 0`. Muestra las asignaciones del usuario, el número de administradores efectivos, y un **código de confirmación** derivado de los parámetros. Siempre termina con `ROLLBACK`: no modifica nada.
4. **Paso 2 (ejecución):** `@Execute = 1`, `@ConfirmEmail` (el correo repetido) y `@ConfirmationCode` (el del paso 1). Si algún parámetro cambió, el código no coincide y aborta.
5. **Verificación:** consultar el evento `AdminProvisioned`, iniciar sesión con el usuario y comprobar que la API (cuando los endpoints estén protegidos) lo reconoce.
6. **Recomendación operativa:** crear por la API un **segundo** administrador; el mínimo técnico es uno, pero dos evita depender de una sola cuenta.

## Reversión

El script es transaccional: ante cualquier error se revierte por completo. Después de confirmado, retirar el aprovisionamiento no es una operación de la API (la protección del último administrador lo impide); requiere el modo `Recovery` o intervención manual autorizada.

## Qué NO cubre

- No se ejecutó, ni siquiera en una instancia desechable: `sp_getapplock`, la unicidad filtrada de `UX_UsuarioRoles_Vigente` y el recuento de administradores **no están validados contra SQL Server real**. Las pruebas automatizadas del repositorio comprueban el contenido del script, no su ejecución.
- No cubre cambios hechos fuera de la API (SQL directo, migraciones): la protección del último administrador solo aplica a las operaciones que pasan por el escritor administrativo.
- Los endpoints administrativos siguen anónimos hasta las entregas 6 y 7.
