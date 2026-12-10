import { Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { CambioLineaPayload, EquipoTelefono, Linea, LineaApiResponse, LineaPayload } from '../models/linea.model';

export type AccionImportacionLinea = 'NUEVA' | 'ACTUALIZAR' | 'SIN_CAMBIOS' | 'CONFLICTO';
export interface FilaImportacionLinea {
  fila: number;
  account: string;
  telefono: string;
  total_archivo: number | null;
  total_anterior: number | null;
  total_nuevo: number | null;
  accion: AccionImportacionLinea;
  service_tag: string | null;
  empleado: string | null;
  payroll: number | null;
  detalle: string;
  avisos: string[];
}
export interface VistaPreviaLineas {
  success: boolean;
  message: string;
  resumen: { nuevas: number; actualizaciones: number; sin_cambios: number; conflictos: number };
  filas: FilaImportacionLinea[];
  confirmacion: string | null;
  puede_confirmar: boolean;
  confirmado: boolean;
  procesadas: number;
  origen?: { hoja: string; hojas_omitidas: number; filas_resumen_omitidas: number };
  error?: string;
}

@Injectable({
  providedIn: 'root'
})
export class LineasService {
  private readonly apiUrl = '/api/lineas';

  constructor(private http: HttpClient) { }

  obtenerTodas(): Observable<LineaApiResponse<Linea[]>> {
    return this.http.get<LineaApiResponse<Linea[]>>(`${this.apiUrl}/`);
  }

  crear(linea: LineaPayload): Observable<LineaApiResponse<Linea>> {
    return this.http.post<LineaApiResponse<Linea>>(`${this.apiUrl}/`, linea);
  }

  obtenerEquiposTelefonoDisponibles(): Observable<LineaApiResponse<EquipoTelefono[]>> {
    return this.http.get<LineaApiResponse<EquipoTelefono[]>>(`${this.apiUrl}/equipos-telefono`);
  }

  buscarLineas(termino: string): Observable<LineaApiResponse<Linea[]>> {
    return this.http.get<LineaApiResponse<Linea[]>>(`${this.apiUrl}/buscar`, { params: { termino } });
  }

  transferirLinea(payload: CambioLineaPayload): Observable<LineaApiResponse<Linea>> {
    return this.http.post<LineaApiResponse<Linea>>(`${this.apiUrl}/transferir`, payload);
  }

  actualizar(serviceTag: string, linea: LineaPayload): Observable<LineaApiResponse<Linea>> {
    return this.http.put<LineaApiResponse<Linea>>(`${this.apiUrl}/${encodeURIComponent(serviceTag)}`, linea);
  }

  eliminar(serviceTag: string): Observable<LineaApiResponse<void>> {
    return this.http.delete<LineaApiResponse<void>>(`${this.apiUrl}/${encodeURIComponent(serviceTag)}`);
  }

  exportar(): Observable<Blob> {
    return this.http.get(`${this.apiUrl}/exportar`, { responseType: 'blob' });
  }

  previsualizarExcel(archivo: File): Observable<VistaPreviaLineas> {
    const formData = new FormData();
    formData.append('archivo', archivo);
    return this.http.post<VistaPreviaLineas>(`${this.apiUrl}/previsualizar-excel`, formData);
  }

  confirmarExcel(archivo: File, confirmacion: string): Observable<VistaPreviaLineas> {
    const formData = new FormData();
    formData.append('archivo', archivo);
    formData.append('confirmacion', confirmacion);
    return this.http.post<VistaPreviaLineas>(`${this.apiUrl}/cargar-excel`, formData);
  }


}
