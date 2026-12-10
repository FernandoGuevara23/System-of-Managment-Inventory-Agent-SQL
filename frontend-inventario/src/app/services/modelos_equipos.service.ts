import { Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { ApiResponse, EquipoModeloDetalle, ModelosEquiposDashboard, ResumenModelosInventario, EquipoInventarioModelo } from '../models/equipos.model';

@Injectable({
  providedIn: 'root'
})
export class ModelosEquiposService {
  private readonly apiUrl = '/api';

  constructor(private http: HttpClient) {}

  obtenerResumenDashboard(): Observable<ApiResponse<ModelosEquiposDashboard>> {
    return this.http.get<ApiResponse<ModelosEquiposDashboard>>(`${this.apiUrl}/equipos/dashboard`);
  }

  obtenerResumenInventario(): Observable<ApiResponse<ResumenModelosInventario>> {
    return this.http.get<ApiResponse<ResumenModelosInventario>>(`${this.apiUrl}/equipos/modelos`, {
      params: { inventario: 'true' }
    });
  }

  obtenerEquiposInventario(modelo: string, tipo: string, marca: string): Observable<ApiResponse<EquipoInventarioModelo[]>> {
    return this.http.get<ApiResponse<EquipoInventarioModelo[]>>(`${this.apiUrl}/equipos/modelos/equipos`, {
      params: { modelo, tipo, marca, inventario: 'true' }
    });
  }

  obtenerEquiposPorModelo(modelo: string): Observable<ApiResponse<EquipoModeloDetalle[]>> {
    return this.http.get<ApiResponse<EquipoModeloDetalle[]>>(
      `${this.apiUrl}/equipos/modelos/equipos`,
      { params: { modelo } }
    );
  }
}
