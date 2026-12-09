/*
  Alegra: precios por lista e imágenes con origen. REVERSIÓN del 01. Solo si
  hay que volver atrás.

  Quita ProductImages.Source, ProductImages.SourceReference y
  alegra.ProductLinks.ImageCheckedAt, y los registros de las migraciones. Se
  pierde qué imágenes vinieron de Alegra (las imágenes en sí se conservan).
  Antes hay que volver a publicar la versión anterior del API: el código nuevo
  usa las columnas.
*/
SET XACT_ABORT ON;
GO

BEGIN TRANSACTION;

DECLARE @constraint sysname = (
    SELECT d.name FROM sys.default_constraints d
    JOIN sys.columns c ON c.object_id = d.parent_object_id AND c.column_id = d.parent_column_id
    WHERE d.parent_object_id = OBJECT_ID(N'dbo.ProductImages') AND c.name = N'Source');

IF @constraint IS NOT NULL
    EXEC (N'ALTER TABLE [dbo].[ProductImages] DROP CONSTRAINT [' + @constraint + N']');

IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.ProductImages') AND name = N'Source')
    ALTER TABLE [dbo].[ProductImages] DROP COLUMN [Source];

IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.ProductImages') AND name = N'SourceReference')
    ALTER TABLE [dbo].[ProductImages] DROP COLUMN [SourceReference];

DELETE FROM [dbo].[__EFMigrationsHistory] WHERE [MigrationId] = N'20261209202213_AddProductImageSource';

IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'alegra.ProductLinks') AND name = N'ImageCheckedAt')
    ALTER TABLE [alegra].[ProductLinks] DROP COLUMN [ImageCheckedAt];

DELETE FROM [alegra].[__EFMigrationsHistory] WHERE [MigrationId] = N'20261209202158_AddAlegraImageCheckedAt';

COMMIT;
GO
