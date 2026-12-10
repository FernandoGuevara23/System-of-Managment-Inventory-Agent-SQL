import { inject, Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { Empleado, ApiResponse } from '../models/empleados.model';

export interface EmpleadosPreview {
  filas: { fila: number; payroll: number | null; nombre: string | null; usuario: string | null; departamento: string | null; manager: string | null; accion: string; error: string | null }[];
  departamentosNuevos: string[];
  nuevos: number;
  actualizados: number;
  sinCambios: number;
  errores: number;
  departamentos?: { departamento: string; managerActual: string | null; managerPropuesto: string | null; managers: string[]; requiereSeleccion: boolean; accion: string; referenciaActual: string; referenciaPropuesta: string | null; referenciaEditable: boolean }[];
}

@Injectable({
  providedIn: 'root'
})
export class EmpleadosService {
  private apiUrl = '/api/empleados';

  constructor(private http: HttpClient) {}

  obtenerTodos(): Observable<ApiResponse<Empleado[]>> {
    return this.http.get<ApiResponse<Empleado[]>>(`${this.apiUrl}/`);
  }

  obtenerPorId(payroll: number): Observable<ApiResponse<Empleado>> {
    return this.http.get<ApiResponse<Empleado >>(`${this.apiUrl}/${payroll}`);
  }

  crear(empleado: FormData): Observable<ApiResponse<Empleado>> {
    return this.http.post<ApiResponse<Empleado>>(`${this.apiUrl}/`, empleado);
  }

  actualizar(payroll: number, datos: Partial<Empleado> | FormData): Observable<ApiResponse<Empleado>> {
    return this.http.put<ApiResponse<Empleado >>(`${this.apiUrl}/${payroll}`, datos);
  }

  eliminar(payroll: number): Observable<ApiResponse<any>> {
    return this.http.delete<ApiResponse<any>>(`${this.apiUrl}/${payroll}`);
  }
  previsualizarExcel(archivo: File): Observable<EmpleadosPreview> {
    const data = new FormData();
    data.append('archivo', archivo);
    return this.http.post<EmpleadosPreview>(`${this.apiUrl}/previsualizar-excel`, data);
  }

  CargarExcel(archivo: File, referencias: Record<string, string> = {}): Observable<any> {
    const formData = new FormData();
    formData.append('archivo', archivo);
    formData.append('managers_departamento', JSON.stringify(referencias));

    return this.http.post<any>(`${this.apiUrl}/cargar-excel`, formData);
  }
}



