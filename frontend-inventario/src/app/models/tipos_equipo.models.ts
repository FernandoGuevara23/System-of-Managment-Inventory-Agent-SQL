export interface TipoEquipo {
  Id: number;
  Nombre_Tipo_Equipo: string;
  Categoria: 'EQUIPMENT' | 'CELLPHONE';
  Mostrar_En_Modelos?: boolean;
}
