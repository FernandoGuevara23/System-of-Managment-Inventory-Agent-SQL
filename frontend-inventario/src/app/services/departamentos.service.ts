import { Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, Subject, map, tap } from 'rxjs';
import { Departamento, CambioManagerDepartamentos } from '../models/departamento.model';
import { ApiResponse } from '../models/empleados.model';

@Injectable({
  providedIn: 'root'
})
export class DepartamentosService {
  private readonly ordenNombre = new Intl.Collator('es', { sensitivity: 'base', numeric: true });
  private readonly cambios = new Subject<void>();
  readonly cambios$ = this.cambios.asObservable();

  constructor(private http: HttpClient) {}

  obtenerTodos(): Observable<ApiResponse<Departamento[]>> {
    return this.http.get<ApiResponse<Departamento[]>>(
      '/api/departamentos/'
    ).pipe(map(respuesta => ({
      ...respuesta,
      data: [...(respuesta.data ?? [])].sort((a, b) =>
        this.ordenNombre.compare(a.Nombre_Departamento.trim(), b.Nombre_Departamento.trim()) || a.Id - b.Id)
    })));
  }

  crear(datos: Partial<Departamento>): Observable<ApiResponse<Departamento>> {
    return this.http.post<ApiResponse<Departamento>>('/api/departamentos/', datos).pipe(
      tap(respuesta => { if (respuesta.success) this.cambios.next(); })
    );
  }
  actualizar(id: number, datos: Partial<Departamento>): Observable<ApiResponse<Departamento>> {
    // Also prevent global renames if this frontend reaches a previous backend.
    return this.http.put<ApiResponse<Departamento>>(`/api/departamentos/${id}`, { ...datos, Corregir_Nombre_Manager: false }).pipe(
      tap(respuesta => { if (respuesta.success) this.cambios.next(); })
    );
  }
  eliminar(id: number): Observable<ApiResponse<void>> {
    return this.http.delete<ApiResponse<void>>(`/api/departamentos/${id}`).pipe(
      tap(respuesta => { if (respuesta.success) this.cambios.next(); })
    );
  }
  cambiarNombreManager(anterior: string, nuevo: string, departamentos: number[]): Observable<ApiResponse<CambioManagerDepartamentos>> {
    return this.http.put<ApiResponse<CambioManagerDepartamentos>>('/api/departamentos/manager', {
      Manager_Anterior: anterior, Manager_Nuevo: nuevo, Departamento_Ids: departamentos
    }).pipe(tap(respuesta => { if (respuesta.success) this.cambios.next(); }));
  }
  eliminarManager(manager: string, departamentos: number[], confirmar: boolean): Observable<ApiResponse<CambioManagerDepartamentos>> {
    return this.http.post<ApiResponse<CambioManagerDepartamentos>>('/api/departamentos/manager/eliminar', {
      Manager_Anterior: manager, Departamento_Ids: departamentos, Confirmar: confirmar
    }).pipe(tap(respuesta => { if (respuesta.success) this.cambios.next(); }));
  }
}
