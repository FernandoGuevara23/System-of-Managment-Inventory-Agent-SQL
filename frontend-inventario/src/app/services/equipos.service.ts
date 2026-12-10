import { Injectable } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable, tap } from 'rxjs';
import { NotificacionesService } from './notificaciones.service';
import { CAMPOS_TEXTO_EQUIPO, Equipo, ApiResponse, EquiposQuery, EquiposResponse, MovimientoEquipo } from '../models/equipos.model';

export interface SeleccionTipoExcel { origen: string; tipo_id: number; }
export interface TipoImportacionEquipo {
  clave: string; tipo: string; categoria_excel: string; categoria_catalogo: string | null; cantidad: number; filas: number[];
  accion: 'NUEVO' | 'EXISTENTE' | 'CONFLICTO' | 'SELECCIONADO'; detalle: string;
  seleccion_id: number | null; tipo_destino: string | null; categoria_destino: string | null;
}
export interface EquipoImportacion {
  fila: number; clave_tipo: string; service_tag: string | null; hostname: string | null;
  categoria: string; tipo: string; payroll: number | null; payroll_excel: string | null;
  empleado: string | null; estado: 'Asignado' | 'Disponible' | 'Inactivo' | 'Reasignado' | 'Por revisar' | 'Omitido';
  validado: boolean; observacion: string | null; existente: boolean; payroll_no_encontrado: boolean; omitido: boolean;
}
export interface VistaPreviaEquipos {
  equipos: number; nuevos_tipos: number; puede_confirmar: boolean; errores: string[]; advertencias: string[];
  tipos: TipoImportacionEquipo[];
  catalogo: { id: number; nombre: string; categoria: string }[];
  detalle_equipos: EquipoImportacion[];
}
export interface RespuestaImportacionEquipos { success: boolean; data?: VistaPreviaEquipos; confirmado?: boolean; message?: string; error?: string; }

function normalizarTextosEquipo(equipo: Equipo): Equipo {
  const normalizado = { ...equipo };
  for (const campo of CAMPOS_TEXTO_EQUIPO) {
    const valor = normalizado[campo];
    if (typeof valor === 'string') normalizado[campo] = valor.trim().toUpperCase();
  }
  return normalizado;
}

@Injectable({
  providedIn: 'root'
})
export class EquiposService {
  private apiUrl = '/api/equipos';

  constructor(private http: HttpClient, private notificaciones: NotificacionesService) { }

  getEquipos(query?: EquiposQuery): Observable<EquiposResponse> {
    let params = new HttpParams();
    if (query) {
      params = params
        .set('page', String(query.page))
        .set('page_size', String(query.page_size))
        .set('view', query.view ?? 'todos')
        .set('carta_filter', query.carta_filter ?? 'TODOS');
      if (query.q) params = params.set('q', query.q);
      if (query.category) params = params.set('category', query.category);
    }
    return this.http.get<EquiposResponse>(`${this.apiUrl}/`, { params });
  }

  getUltimoServiceTag(): Observable<ApiResponse<{ Service_Tag: string | null }>> {
    return this.http.get<ApiResponse<{ Service_Tag: string | null }>>(`${this.apiUrl}/ultimo-service-tag`);
  }

  getEquipoById(id: string): Observable<ApiResponse<Equipo>> {
    return this.http.get<ApiResponse<Equipo>>(`${this.apiUrl}/${encodeURIComponent(id)}`);
  }

  createEquipo(equipo: Equipo): Observable<ApiResponse<Equipo>> {
    return this.http.post<ApiResponse<Equipo>>(`${this.apiUrl}/`, normalizarTextosEquipo(equipo));
  }

  updateEquipo(id: string, equipo: Equipo): Observable<ApiResponse<Equipo>> {
    return this.http.put<ApiResponse<Equipo>>(`${this.apiUrl}/${encodeURIComponent(id)}`, normalizarTextosEquipo(equipo));
  }

  reasignarEquipo(serviceTag: string, payroll: number): Observable<ApiResponse<Equipo>> {
    return this.http.put<ApiResponse<Equipo>>(`${this.apiUrl}/${encodeURIComponent(serviceTag)}/reasignar`, {
      Payroll: payroll
    });
  }

  prestarEquipo(serviceTag: string, payroll: number): Observable<ApiResponse<Equipo>> {
    return this.http.put<ApiResponse<Equipo>>(`${this.apiUrl}/${encodeURIComponent(serviceTag)}/prestar`, { Payroll: payroll });
  }

  regresarStock(serviceTag: string, payrollTitular: number): Observable<ApiResponse<Equipo>> {
    return this.http.put<ApiResponse<Equipo>>(`${this.apiUrl}/${encodeURIComponent(serviceTag)}/regresar-stock`, {
      payroll_titular: payrollTitular, confirmar_cierre: true
    }).pipe(tap(r => { if (r.success) this.notificaciones.actualizar(); }));
  }

  activarEquipo(serviceTag: string): Observable<ApiResponse<Equipo>> {
    return this.http.put<ApiResponse<Equipo>>(`${this.apiUrl}/${encodeURIComponent(serviceTag)}/activar`, {});
  }

  getHistorial(serviceTag?: string, page = 1, pageSize = 1000, q = '', module = ''): Observable<ApiResponse<MovimientoEquipo[]>> {
    const url = serviceTag === undefined
      ? `${this.apiUrl}/historial`
      : `${this.apiUrl}/${encodeURIComponent(serviceTag)}/historial`;
    let params = new HttpParams().set('page', page).set('page_size', pageSize);
    if (q) params = params.set('q', q);
    if (module && module !== 'Todos') params = params.set('module', module);
    return this.http.get<ApiResponse<MovimientoEquipo[]>>(url, { params });
  }

  exportarHistorial(): Observable<Blob> {
    return this.http.get(`${this.apiUrl}/historial/exportar`, { responseType: 'blob' });
  }

  deleteEquipo(id: string): Observable<ApiResponse<void>> {
    return this.http.delete<ApiResponse<void>>(`${this.apiUrl}/${encodeURIComponent(id)}`);
  }
  previsualizarExcel(archivo: File, resoluciones: SeleccionTipoExcel[] = [], incluirPayrollInexistente = false): Observable<RespuestaImportacionEquipos> {
    const formData = new FormData();
    formData.append('archivo', archivo);
    formData.append('resoluciones', JSON.stringify(resoluciones));
    formData.append('incluirPayrollInexistente', String(incluirPayrollInexistente));
    return this.http.post<RespuestaImportacionEquipos>(`${this.apiUrl}/cargar-excel/preview`, formData);
  }
  CargarExcel(archivo: File, resoluciones: SeleccionTipoExcel[] = [], incluirPayrollInexistente = false): Observable<RespuestaImportacionEquipos> {
    const formData = new FormData();
    formData.append('archivo', archivo);
    formData.append('confirmar', 'true');
    formData.append('resoluciones', JSON.stringify(resoluciones));
    formData.append('incluirPayrollInexistente', String(incluirPayrollInexistente));
    return this.http.post<RespuestaImportacionEquipos>(`${this.apiUrl}/cargar-excel`, formData);
  }

  descargarPlantillaExcel(): Observable<Blob> {
    return this.http.get(`${this.apiUrl}/plantilla-excel`, {
      responseType: 'blob'
    });
  }
  
}
