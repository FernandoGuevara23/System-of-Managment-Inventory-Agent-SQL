export interface Departamento {
  Id: number;
  Nombre_Departamento: string;
  Manager_Asignado: string;
  Managers_Empleados?: string[];
  Empleados_Manager_Actualizados?: number;
}

export interface CambioManagerDepartamentos {
  Manager_Eliminado?: boolean;
  Manager_Anterior: string;
  Manager_Nuevo: string;
  Departamentos_Seleccionados: number;
  Departamentos_Actualizados: number;
  Empleados_Manager_Actualizados: number;
}
