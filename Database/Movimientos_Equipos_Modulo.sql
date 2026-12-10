IF OBJECT_ID('dbo.Movimientos_Equipos', 'U') IS NULL
	THROW 50002, 'No existe la tabla dbo.Movimientos_Equipos; no se agregó la columna Modulo.', 1;
GO

IF COL_LENGTH('dbo.Movimientos_Equipos', 'Modulo') IS NULL
	ALTER TABLE dbo.Movimientos_Equipos ADD Modulo varchar(20) NULL;
GO
