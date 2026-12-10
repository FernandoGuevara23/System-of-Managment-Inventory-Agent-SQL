IF EXISTS
(
	SELECT 1 FROM sys.indexes
	WHERE object_id = OBJECT_ID(N'dbo.Equipos')
	  AND name = N'UX_Equipos_MAC_NotNull'
)
	DROP INDEX [UX_Equipos_MAC_NotNull] ON [dbo].[Equipos];
GO
