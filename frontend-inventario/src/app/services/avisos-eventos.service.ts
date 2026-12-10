import { Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { AvisoEvento, AvisoEventoRequest, AvisoEventoResponse } from '../models/aviso-evento.model';

@Injectable({ providedIn: 'root' })
export class AvisosEventosService {
  private readonly apiUrl = '/api/avisos-eventos';

  constructor(private readonly http: HttpClient) {}

  obtenerActivos(): Observable<AvisoEventoResponse<AvisoEvento[]>> {
    return this.http.get<AvisoEventoResponse<AvisoEvento[]>>(`${this.apiUrl}/activos`);
  }

  obtenerTodos(): Observable<AvisoEventoResponse<AvisoEvento[]>> {
    return this.http.get<AvisoEventoResponse<AvisoEvento[]>>(this.apiUrl);
  }

  crear(aviso: AvisoEventoRequest): Observable<AvisoEventoResponse<AvisoEvento>> {
    return this.http.post<AvisoEventoResponse<AvisoEvento>>(this.apiUrl, aviso);
  }

  actualizar(id: string, aviso: AvisoEventoRequest): Observable<AvisoEventoResponse<AvisoEvento>> {
    return this.http.put<AvisoEventoResponse<AvisoEvento>>(`${this.apiUrl}/${encodeURIComponent(id)}`, aviso);
  }

  cambiarEstado(id: string, activo: boolean): Observable<AvisoEventoResponse<AvisoEvento>> {
    return this.http.put<AvisoEventoResponse<AvisoEvento>>(`${this.apiUrl}/${encodeURIComponent(id)}/estado`, { activo });
  }

  eliminar(id: string): Observable<AvisoEventoResponse<null>> {
    return this.http.delete<AvisoEventoResponse<null>>(`${this.apiUrl}/${encodeURIComponent(id)}`);
  }
}
