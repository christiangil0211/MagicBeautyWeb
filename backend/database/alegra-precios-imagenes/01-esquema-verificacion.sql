/*
  Alegra: precios por lista e imágenes con origen. Verificación del 01.
  Solo lee: no cambia nada. Todas las filas deben decir OK.
*/
SET NOCOUNT ON;

SELECT N'Columna ProductImages.Source (nvarchar(20), NOT NULL)' AS Chequeo,
       CASE WHEN EXISTS (
           SELECT 1 FROM sys.columns c
           JOIN sys.types t ON t.user_type_id = c.user_type_id
           WHERE c.object_id = OBJECT_ID(N'dbo.ProductImages') AND c.name = N'Source'
             AND t.name = N'nvarchar' AND c.max_length = 40 AND c.is_nullable = 0)
            THEN N'OK' ELSE N'FALLA' END AS Resultado
UNION ALL
SELECT N'Valor por defecto MANUAL',
       CASE WHEN EXISTS (
           SELECT 1 FROM sys.default_constraints d
           JOIN sys.columns c ON c.object_id = d.parent_object_id AND c.column_id = d.parent_column_id
           WHERE d.parent_object_id = OBJECT_ID(N'dbo.ProductImages') AND c.name = N'Source'
             AND d.definition = N'(N''MANUAL'')')
            THEN N'OK' ELSE N'FALLA' END
UNION ALL
SELECT N'Columna ProductImages.SourceReference (nvarchar(300), NULL)',
       CASE WHEN EXISTS (
           SELECT 1 FROM sys.columns c
           JOIN sys.types t ON t.user_type_id = c.user_type_id
           WHERE c.object_id = OBJECT_ID(N'dbo.ProductImages') AND c.name = N'SourceReference'
             AND t.name = N'nvarchar' AND c.max_length = 600 AND c.is_nullable = 1)
            THEN N'OK' ELSE N'FALLA' END
UNION ALL
SELECT N'Todas las imágenes existentes quedaron como MANUAL',
       CASE WHEN NOT EXISTS (SELECT 1 FROM dbo.ProductImages WHERE Source <> N'MANUAL')
            THEN N'OK' ELSE N'REVISAR (ya hay imágenes de Alegra: normal si el código nuevo ya corrió)' END
UNION ALL
SELECT N'Columna alegra.ProductLinks.ImageCheckedAt (datetime2, NULL)',
       CASE WHEN EXISTS (
           SELECT 1 FROM sys.columns c
           JOIN sys.types t ON t.user_type_id = c.user_type_id
           WHERE c.object_id = OBJECT_ID(N'alegra.ProductLinks') AND c.name = N'ImageCheckedAt'
             AND t.name = N'datetime2' AND c.is_nullable = 1)
            THEN N'OK' ELSE N'FALLA' END
UNION ALL
SELECT N'Migración EF dbo registrada',
       CASE WHEN EXISTS (SELECT 1 FROM [dbo].[__EFMigrationsHistory] WHERE [MigrationId] = N'20261209202213_AddProductImageSource')
            THEN N'OK' ELSE N'FALLA' END
UNION ALL
SELECT N'Migración EF alegra registrada',
       CASE WHEN EXISTS (SELECT 1 FROM [alegra].[__EFMigrationsHistory] WHERE [MigrationId] = N'20261209202158_AddAlegraImageCheckedAt')
            THEN N'OK' ELSE N'FALLA' END;
