IF OBJECT_ID('dbo.Catalogos_Tipos_Equipo', 'U') IS NULL
BEGIN
	CREATE TABLE dbo.Catalogos_Tipos_Equipo
	(
		Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Catalogos_Tipos_Equipo PRIMARY KEY,
		Nombre_Tipo_Equipo varchar(100) NOT NULL,
		Categoria varchar(30) NOT NULL CONSTRAINT DF_Catalogos_Tipos_Equipo_Categoria DEFAULT ('EQUIPMENT')
	);
END;
GO

IF COL_LENGTH('dbo.Catalogos_Tipos_Equipo', 'Categoria') IS NULL
	ALTER TABLE dbo.Catalogos_Tipos_Equipo
		ADD Categoria varchar(30) NOT NULL
			CONSTRAINT DF_Catalogos_Tipos_Equipo_Categoria DEFAULT ('EQUIPMENT') WITH VALUES;
GO

IF EXISTS
(
	SELECT LOWER(LTRIM(RTRIM(Nombre_Tipo_Equipo)))
	FROM dbo.Catalogos_Tipos_Equipo
	GROUP BY LOWER(LTRIM(RTRIM(Nombre_Tipo_Equipo)))
	HAVING COUNT(*) > 1
)
BEGIN
	THROW 50001, 'Catalogos_Tipos_Equipo contiene nombres duplicados; corrígelos antes de aplicar esta migración.', 1;
END;

IF NOT EXISTS
(
	SELECT 1 FROM sys.indexes
	WHERE object_id = OBJECT_ID('dbo.Catalogos_Tipos_Equipo')
	  AND name = 'UQ_Catalogos_Tipos_Equipo_Nombre'
)
	CREATE UNIQUE INDEX UQ_Catalogos_Tipos_Equipo_Nombre
		ON dbo.Catalogos_Tipos_Equipo (Nombre_Tipo_Equipo);
GO

IF COL_LENGTH('dbo.Equipos', 'Tipo_Equipo_Id') IS NULL
	ALTER TABLE dbo.Equipos ADD Tipo_Equipo_Id int NULL;
GO

INSERT INTO dbo.Catalogos_Tipos_Equipo (Nombre_Tipo_Equipo, Categoria)
SELECT DISTINCT source.Nombre_Tipo_Equipo,
	CASE
		WHEN LOWER(source.Nombre_Tipo_Equipo) LIKE '%telefono%'
		  OR LOWER(source.Nombre_Tipo_Equipo) LIKE '%teléfono%'
		  OR LOWER(source.Nombre_Tipo_Equipo) LIKE '%teléfonos%'
		  OR LOWER(source.Nombre_Tipo_Equipo) LIKE '%celular%'
		  OR LOWER(source.Nombre_Tipo_Equipo) LIKE '%smartphone%'
		  OR LOWER(source.Nombre_Tipo_Equipo) LIKE '%iphone%'
		  OR LOWER(source.Nombre_Tipo_Equipo) LIKE '%cellphone%'
		THEN 'CELLPHONE'
		ELSE 'EQUIPMENT'
	END
FROM
(
	SELECT LTRIM(RTRIM(Tipo_Equipo)) AS Nombre_Tipo_Equipo
	FROM dbo.Equipos
	WHERE Tipo_Equipo IS NOT NULL AND LTRIM(RTRIM(Tipo_Equipo)) <> ''
) AS source
WHERE NOT EXISTS
(
	SELECT 1 FROM dbo.Catalogos_Tipos_Equipo AS catalog
	WHERE LOWER(LTRIM(RTRIM(catalog.Nombre_Tipo_Equipo))) = LOWER(source.Nombre_Tipo_Equipo)
);
GO

UPDATE equipment
SET equipment.Tipo_Equipo_Id = catalog.Id
FROM dbo.Equipos AS equipment
INNER JOIN dbo.Catalogos_Tipos_Equipo AS catalog
	ON LOWER(LTRIM(RTRIM(equipment.Tipo_Equipo))) = LOWER(LTRIM(RTRIM(catalog.Nombre_Tipo_Equipo)))
WHERE equipment.Tipo_Equipo IS NOT NULL
	AND (equipment.Tipo_Equipo_Id IS NULL OR equipment.Tipo_Equipo_Id <> catalog.Id);

IF EXISTS
(
	SELECT 1
	FROM dbo.Equipos AS equipment
	LEFT JOIN dbo.Catalogos_Tipos_Equipo AS catalog ON catalog.Id = equipment.Tipo_Equipo_Id
	WHERE equipment.Tipo_Equipo_Id IS NOT NULL AND catalog.Id IS NULL
)
BEGIN
	THROW 50002, 'Hay equipos con Tipo_Equipo_Id sin correspondencia en el catálogo y sin tipo de equipo que permita reconstruirla.', 1;
END;

IF NOT EXISTS
(
	SELECT 1 FROM sys.foreign_keys
	WHERE parent_object_id = OBJECT_ID('dbo.Equipos')
	  AND name = 'FK_Equipos_Catalogos_Tipos_Equipo'
)
	ALTER TABLE dbo.Equipos WITH CHECK
		ADD CONSTRAINT FK_Equipos_Catalogos_Tipos_Equipo
		FOREIGN KEY (Tipo_Equipo_Id) REFERENCES dbo.Catalogos_Tipos_Equipo (Id);

IF NOT EXISTS
(
	SELECT 1 FROM sys.indexes
	WHERE object_id = OBJECT_ID('dbo.Equipos')
	  AND name = 'IX_Equipos_Tipo_Equipo_Id'
)
	CREATE INDEX IX_Equipos_Tipo_Equipo_Id ON dbo.Equipos (Tipo_Equipo_Id);
