import { HttpClient } from '@angular/common/http';
import { Injectable } from '@angular/core';
import { Observable, Subject } from 'rxjs';
import { NotificacionesResponse } from '../models/notificaciones.model';

@Injectable({
  providedIn: 'root'
})
export class NotificacionesService {
  private readonly apiUrl = '/api/notificaciones';
  private readonly cambios = new Subject<void>();
  readonly cambios$ = this.cambios.asObservable();

  actualizar(): void { this.cambios.next(); }

  constructor(private readonly http: HttpClient) {}

  obtener(): Observable<NotificacionesResponse> {
    return this.http.get<NotificacionesResponse>(this.apiUrl);
  }

  descartar(id: string): Observable<{ success: boolean; error?: string }> {
    return this.http.delete<{ success: boolean; error?: string }>(`${this.apiUrl}/${encodeURIComponent(id)}`);
  }

  descartarTodas(): Observable<{ success: boolean; error?: string; data?: { descartadas: number } }> {
    return this.http.delete<{ success: boolean; error?: string; data?: { descartadas: number } }>(this.apiUrl);
  }
}
