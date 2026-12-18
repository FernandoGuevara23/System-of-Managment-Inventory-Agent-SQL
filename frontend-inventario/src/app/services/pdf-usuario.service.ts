import { Injectable, signal } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable, tap } from 'rxjs';
import { ApiResponse, CartaResponsiva, PdfUsuario } from '../models/cartas.model';
import { NotificacionesService } from './notificaciones.service';

export interface ContextoPdfUsuario {
  cartaId: number; payroll: string | null; ciclo: number; nombre: string; equipo: string;
  revision: string; puedeConfirmar: boolean; fechaFirma: string | null;
  referencia: PdfUsuario | null; archivoAnteriorDisponible: boolean;
}
export interface SolicitudPdfUsuario {
  id: number; payroll?: string; ciclo?: number; consulta: boolean; contexto?: ContextoPdfUsuario;
  archivoInicial?: File;
  resolve: (carta: CartaResponsiva | null) => void;
}

@Injectable({ providedIn: 'root' })
export class PdfUsuarioService {
  readonly solicitud = signal<SolicitudPdfUsuario | null>(null);
  private seleccionando = false;
  constructor(private readonly http: HttpClient, private readonly notificaciones: NotificacionesService) {}

  contexto(id: number, payroll?: string, ciclo?: number): Observable<ApiResponse<ContextoPdfUsuario>> {
    let params = new HttpParams();
    if (payroll !== undefined) params = params.set('payroll', payroll);
    if (ciclo !== undefined) params = params.set('ciclo', ciclo);
    return this.http.get<ApiResponse<ContextoPdfUsuario>>(`/api/cartas/${id}/pdf-usuario`, { params });
  }

  abrir(id: number, payroll?: string, ciclo?: number, consulta = false, contexto?: ContextoPdfUsuario): Promise<CartaResponsiva | null> {
    if (this.solicitud() || this.seleccionando) return Promise.resolve(null);
    // Open synchronously from the user's click, before HTTP calls or Angular effects.
    this.seleccionando = true;
    return new Promise(resolve => {
      const input = document.createElement('input');
      input.type = 'file'; input.accept = '.pdf,application/pdf';
      input.setAttribute('aria-label', 'Seleccionar PDF firmado');
      input.style.cssText = 'position:fixed;width:1px;height:1px;opacity:0;pointer-events:none';
      const host = document.activeElement?.closest('dialog[open]') ?? document.body;
      host.append(input);
      const cleanup = () => { input.remove(); this.seleccionando = false; };
      input.addEventListener('cancel', () => { cleanup(); resolve(null); }, { once: true });
      input.addEventListener('change', () => {
        const archivoInicial = input.files?.[0]; cleanup();
        if (!archivoInicial) { resolve(null); return; }
        this.solicitud.set({ id, payroll, ciclo, consulta, contexto, archivoInicial, resolve });
      }, { once: true });
      try { input.click(); }
      catch { cleanup(); resolve(null); }
    });
  }

  confirmar(contexto: ContextoPdfUsuario, archivo: File): Observable<ApiResponse<CartaResponsiva>> {
    const form = new FormData();
    form.append('payroll', contexto.payroll ?? '');
    form.append('ciclo', String(contexto.ciclo));
    form.append('revision', contexto.revision);
    form.append('nombre', archivo.name);
    form.append('tamano', String(archivo.size));
    form.append('confirmar', 'true');
    form.append('archivo', archivo, archivo.name);
    return this.http.post<ApiResponse<CartaResponsiva>>(`/api/cartas/${contexto.cartaId}/pdf-usuario`, form)
      .pipe(tap(response => { if (response.success) this.notificaciones.actualizar(); }));
  }

  cerrar(carta: CartaResponsiva | null = null): void {
    const active = this.solicitud();
    this.solicitud.set(null);
    active?.resolve(carta);
  }
}
