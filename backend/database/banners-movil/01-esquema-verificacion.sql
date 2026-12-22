/*
  Imagen para celular de los banners del inicio. Verificación del 01. Solo lee:
  no cambia nada. Todas las filas deben decir OK.
*/
SET NOCOUNT ON;

SELECT N'Columna HomeBanners.MobileImageUrl (nvarchar(500), NULL)' AS Chequeo,
       CASE WHEN EXISTS (
           SELECT 1 FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
           WHERE c.object_id = OBJECT_ID(N'dbo.HomeBanners') AND c.name = N'MobileImageUrl'
             AND t.name = N'nvarchar' AND c.max_length = 1000 AND c.is_nullable = 1)
            THEN N'OK' ELSE N'FALLA' END AS Resultado
UNION ALL
SELECT N'Columnas MobileImageWidth/MobileImageHeight (int, NOT NULL)',
       CASE WHEN (SELECT COUNT(*) FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
                  WHERE c.object_id = OBJECT_ID(N'dbo.HomeBanners') AND c.name IN (N'MobileImageWidth', N'MobileImageHeight')
                    AND t.name = N'int' AND c.is_nullable = 0) = 2
            THEN N'OK' ELSE N'FALLA' END
UNION ALL
SELECT N'Migración EF registrada',
       CASE WHEN EXISTS (SELECT 1 FROM [dbo].[__EFMigrationsHistory] WHERE [MigrationId] = N'20261130130218_AddHomeBannerMobileImage')
            THEN N'OK' ELSE N'FALLA' END;

-- Recién ejecutado el 01, ningún banner tiene imagen para celular.
SELECT COUNT(*) AS BannersConImagenCelular FROM dbo.HomeBanners WHERE MobileImageUrl IS NOT NULL;
