export interface AvisoEvento {
  id: string;
  nombre: string;
  descripcion: string;
  fecha: string;
  autor: string;
  activo: boolean;
  creadoEn: string;
  actualizadoEn: string;
}

export interface AvisoEventoRequest {
  nombre: string;
  descripcion: string;
}

export interface AvisoEventoResponse<T> {
  success: boolean;
  data?: T;
  error?: string;
}
