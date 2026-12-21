# Migración `AddImageStorageMetadata`

**Estado: INCORPORADA al proyecto, NO APLICADA a ninguna base de datos.**

- Migración: `src/Lyria.Infrastructure/Persistence/Migrations/20261221021117_AddImageStorageMetadata.cs`
  (con su `.Designer.cs`) y `LyriaDbContextModelSnapshot.cs` actualizado. Las 21 migraciones anteriores no se tocaron.
- `dotnet ef migrations has-pending-model-changes` termina con código 0: *«No changes have been made to the model since
  the last migration»*.
- Scripts SQL equivalentes, generados por EF, para revisión o aplicación manual:
  [`docs/operations/migration-scripts/`](../operations/migration-scripts/) (`.up.sql` y `.down.sql`).

## Cambios (aditivos)

| Tabla | Cambio | Tipo | Justificación |
|---|---|---|---|
| `ImagenesSede` | `ClaveAlmacenamiento` | `varchar(300) NULL` | `StorageKey` de ADR-014: identidad del archivo en el almacenamiento. Nula en imágenes por URL externa, que siguen funcionando |
| `ImagenesSede` | `TipoMime` | `varchar(100) NULL` | `MimeType` de ADR-014: tipo detectado por el servidor al cargar. Nulo en URL externas |
| `Establecimientos` | `LogoClaveAlmacenamiento` | `varchar(300) NULL` | Permite saber qué logo es un archivo propio (para la limpieza futura) sin interpretar la URL |
| `ImagenesSede` | índice `UX_ImagenesSede_ClaveAlmacenamiento` | único, filtrado `WHERE [ClaveAlmacenamiento] IS NOT NULL` | Dos imágenes no pueden compartir archivo. El filtro permite muchas filas sin clave (todas las existentes) |

- Todas las columnas son **nulas y sin valor predeterminado**: no se reescribe ni se bloquea ninguna fila existente, no
  hay migración de datos y las URL externas se conservan intactas.
- No se elimina ni modifica ninguna columna ni índice existente.
- No se crea un índice único de «una principal por sede» (ver ADR-025): rompería el cambio de principal.

## SQL Up

```sql
BEGIN TRANSACTION;
ALTER TABLE [ImagenesSede] ADD [ClaveAlmacenamiento] varchar(300) NULL;

ALTER TABLE [ImagenesSede] ADD [TipoMime] varchar(100) NULL;

ALTER TABLE [Establecimientos] ADD [LogoClaveAlmacenamiento] varchar(300) NULL;

CREATE UNIQUE INDEX [UX_ImagenesSede_ClaveAlmacenamiento] ON [ImagenesSede] ([ClaveAlmacenamiento]) WHERE [ClaveAlmacenamiento] IS NOT NULL;

INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
VALUES (N'20261221021117_AddImageStorageMetadata', N'10.0.9');

COMMIT;
GO
```

## SQL Down

El script completo está en `docs/operations/migration-scripts/AddImageStorageMetadata.down.sql`. Resumen: elimina el
índice, las tres columnas (y sus restricciones por defecto, si las hubiera) y borra la fila de `__EFMigrationsHistory`.

El *Down* **destruye** las claves y tipos MIME guardados (los archivos y las URL permanecen). Solo es seguro antes de
que se hayan cargado imágenes; después, revertir deja archivos en disco sin referencia en la base.

## Cómo aplicarla (lo decides tú)

Esta entrega **no aplicó** la migración. Opciones:

1. **EF, base local de desarrollo:** `dotnet ef database update --project src/Lyria.Infrastructure --startup-project src/Lyria.Api`.
2. **Arranque automático:** con `Database:ApplyMigrationsOnStartup=true` la API la aplica sola al iniciar.
   ⚠️ Tu `appsettings.json` **local** tiene ese valor en `true`: **ejecutar el backend localmente con esa configuración
   aplicará esta migración (y cualquier otra pendiente) a la base que apunte tu cadena de conexión.** Las guardas de
   arquitectura exigen que el valor **versionado** sea `false`; no lo cambies en el repositorio.
3. **Script SQL** (`.up.sql`) revisado y ejecutado a mano, recomendado para IIS/producción, con respaldo previo.

## Orden de despliegue

1. Aplicar la migración (con respaldo de la base). Es rápida: solo agrega columnas nulas.
2. Definir `ImageStorage:*` y dar permiso de modificación a la cuenta del *application pool* sobre el directorio
   (ver [`image-storage-setup.md`](../operations/image-storage-setup.md)).
3. Desplegar la API.

**No invertir 1 y 3.** El modelo del código incluye las columnas nuevas; con el código desplegado y la migración sin
aplicar, EF las incluye en cada consulta de imágenes y de establecimientos (incluido el catálogo público) y fallan con
«nombre de columna no válido».

## Comprobación posterior

```sql
-- Las imágenes anteriores no tienen clave; las cargadas, sí, junto con su tipo MIME.
SELECT COUNT(*) AS Anteriores FROM ImagenesSede WHERE ClaveAlmacenamiento IS NULL;
SELECT COUNT(*) AS PorCarga    FROM ImagenesSede WHERE ClaveAlmacenamiento IS NOT NULL AND TipoMime IS NOT NULL;
```
