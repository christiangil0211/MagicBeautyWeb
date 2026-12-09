/*
  Alegra: precios por lista e imágenes con origen. 01: ESQUEMA. Se ejecuta
  ANTES de publicar el código.

  - dbo.ProductImages: agrega Source (nvarchar(20), NOT NULL, DEFAULT 'MANUAL')
    y SourceReference (nvarchar(300), NULL). Todas las imágenes existentes
    quedan como MANUAL: la sincronización con Alegra nunca las reemplaza.
  - alegra.ProductLinks: agrega ImageCheckedAt (datetime2, NULL).
  - No borra ni renombra nada. El código que hoy está en producción sigue
    funcionando después de ejecutarlo (inserta imágenes sin Source y toma el
    valor por defecto).
  - Idempotente: revisa el esquema real antes de cada paso.
  - Registra las migraciones EF 20261209202213_AddProductImageSource (dbo) y
    20261209202158_AddAlegraImageCheckedAt (alegra).

  Después: ejecuta 01-esquema-verificacion.sql. Si todo sale OK, se puede publicar.
*/
SET XACT_ABORT ON;
GO

BEGIN TRANSACTION;

-- 1) Origen de cada imagen de producto.
IF NOT EXISTS (
    SELECT 1 FROM sys.columns
    WHERE object_id = OBJECT_ID(N'dbo.ProductImages') AND name = N'Source')
    ALTER TABLE [dbo].[ProductImages]
        ADD [Source] nvarchar(20) NOT NULL
        CONSTRAINT [DF_ProductImages_Source] DEFAULT N'MANUAL';

IF NOT EXISTS (
    SELECT 1 FROM sys.columns
    WHERE object_id = OBJECT_ID(N'dbo.ProductImages') AND name = N'SourceReference')
    ALTER TABLE [dbo].[ProductImages]
        ADD [SourceReference] nvarchar(300) NULL;

IF NOT EXISTS (SELECT 1 FROM [dbo].[__EFMigrationsHistory] WHERE [MigrationId] = N'20261209202213_AddProductImageSource')
    INSERT INTO [dbo].[__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261209202213_AddProductImageSource', N'10.0.8');

-- 2) Fecha de la última revisión de la foto de Alegra (esquema de la integración).
IF NOT EXISTS (
    SELECT 1 FROM sys.columns
    WHERE object_id = OBJECT_ID(N'alegra.ProductLinks') AND name = N'ImageCheckedAt')
    ALTER TABLE [alegra].[ProductLinks]
        ADD [ImageCheckedAt] datetime2 NULL;

IF NOT EXISTS (SELECT 1 FROM [alegra].[__EFMigrationsHistory] WHERE [MigrationId] = N'20261209202158_AddAlegraImageCheckedAt')
    INSERT INTO [alegra].[__EFMigrationsHistory] ([MigrationId], [ProductVersion])
    VALUES (N'20261209202158_AddAlegraImageCheckedAt', N'10.0.8');

COMMIT;
GO
