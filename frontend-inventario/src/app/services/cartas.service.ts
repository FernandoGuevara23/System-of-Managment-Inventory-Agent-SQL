import { NotificacionesService } from './notificaciones.service';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, signal } from '@angular/core';
import { map, Observable, tap, timeout } from 'rxjs';
import {
  ApiResponse,
  CartaResponsiva,
  CartaResponsivaFilters,
  EquipoCompartidoCarta,
  PersonaCarta
} from '../models/cartas.model';
import { Empleado, EquipoAsignado } from '../models/empleados.model';
import { Equipo } from '../models/equipos.model';
import { DialogService } from '../shared/services/dialog.service';
import { PdfUsuarioService } from './pdf-usuario.service';

export interface RevisionFirmasArchivo {
  enabled: boolean; running: boolean; checkedAt: string | null; message: string; signed: number; issues: string[]; added: string[];
}
export interface CarpetaFirmasArchivo {
  folder: string; enabled: boolean; maxFileBytes: number;
}
export interface OpcionesCargaDirecta {
  enabled: boolean; maxFileBytes: number;
}
export interface DestinoFirmaArchivo { relativePath: string; name: string; }
export interface OpcionesDestinoFirmaArchivo {
  root: string; current: string; parent: string | null; enabled: boolean; maxFileBytes: number; folders: DestinoFirmaArchivo[];
}
export interface FolderConnection {
  connected: boolean; folder: string; message: string;
}
export interface PdfCarpeta {
  id: string; name: string; size: number; modifiedAt: string;
}
export interface PaginaPdfCarpeta {
  items: PdfCarpeta[]; total: number; page: number; pageSize: number;
  updatedAt: string | null; refreshing: boolean; error: string | null;
}

@Injectable({
  providedIn: 'root'
})
export class CartaResponsivaService {
  private readonly apiUrl = '/api/cartas';
  private readonly compartidosActualizados = signal<Record<number, PersonaCarta[]>>({});
  private readonly retirosConocidos = signal<Record<number, string[]>>({});

  constructor(
    private readonly http: HttpClient,
    private readonly dialogs: DialogService,
    private readonly notificaciones: NotificacionesService,
    private readonly pdfUsuario: PdfUsuarioService
  ) {}

  private actualizarNotificaciones<T>(request: Observable<T>): Observable<T> {

    return request.pipe(tap({
      next: () => this.notificaciones.actualizar(),
      error: () => this.notificaciones.actualizar()
    }));
  }

  private recordarCompartidos(cartas: CartaResponsiva[] | undefined): void {
    if (!cartas?.length) return;
    this.compartidosActualizados.update(current => {
      const next = { ...current };
      for (const carta of cartas) {
        if (carta.co_responsables_activos) next[carta.id] = carta.co_responsables_activos;
      }
      return next;
    });
  }

  estadoFirmasArchivo(): Observable<ApiResponse<RevisionFirmasArchivo>> {
    return this.http.get<ApiResponse<RevisionFirmasArchivo>>(`${this.apiUrl}/firmas-archivo/estado`);
  }
  carpetaFirmasArchivo(): Observable<ApiResponse<CarpetaFirmasArchivo>> {
    return this.http.get<ApiResponse<CarpetaFirmasArchivo>>(`${this.apiUrl}/firmas-archivo/carpeta`);
  }
  opcionesCargaDirecta(): Observable<ApiResponse<OpcionesCargaDirecta>> {
    return this.http.get<ApiResponse<OpcionesCargaDirecta>>(`${this.apiUrl}/firmas-archivo/opciones-carga-directa`);
  }
  destinosFirmaArchivo(relativePath = ''): Observable<ApiResponse<OpcionesDestinoFirmaArchivo>> {
    const params = relativePath ? new HttpParams().set('folder', relativePath) : new HttpParams();
    return this.http.get<ApiResponse<OpcionesDestinoFirmaArchivo>>(`${this.apiUrl}/firmas-archivo/destinos`, { params });
  }
  probarConexionCarpeta(): Observable<ApiResponse<FolderConnection>> {
    return this.http.post<ApiResponse<FolderConnection>>(`${this.apiUrl}/firmas-archivo/probar-conexion`, {});
  }
  buscarPdfCarpeta(q: string, page: number, refresh = false): Observable<ApiResponse<PaginaPdfCarpeta>> {
    return this.http.get<ApiResponse<PaginaPdfCarpeta>>(`${this.apiUrl}/archivos-carpeta`, { params: { q, page, refresh } });
  }
  urlPdfCarpeta(id: string): string { return `${this.apiUrl}/archivos-carpeta/${encodeURIComponent(id)}/pdf`; }
  vincularPdfCarpeta(cartaId: number, archivoId: string, payroll?: string, ciclo = 1, vinculoAnterior = ''): Observable<ApiResponse<CartaResponsiva>> {
    const target = payroll === undefined ? `${this.apiUrl}/${cartaId}` : `${this.apiUrl}/${cartaId}/participantes/${encodeURIComponent(payroll)}`;
    return this.actualizarNotificaciones(this.http.post<ApiResponse<CartaResponsiva>>(`${target}/pdf-vinculado`, { archivoId, ciclo, vinculoAnterior }));
  }
  subirFirmaArchivo(archivo: File, cartaId?: number, payroll?: string): Observable<ApiResponse<{ nombre: string; revision?: RevisionFirmasArchivo; carta?: CartaResponsiva }>> {
    const form = new FormData();
    form.append('archivo', archivo, archivo.name);
    const url = cartaId === undefined ? `${this.apiUrl}/firmas-archivo/subir` : `${this.apiUrl}/firmas-archivo/${cartaId}/subir`;
    if (cartaId === undefined) form.append('confirmar', 'true');
    if (payroll !== undefined) form.append('payroll', payroll);
    return this.actualizarNotificaciones(this.http.post<ApiResponse<{ nombre: string; revision?: RevisionFirmasArchivo; carta?: CartaResponsiva }>>(url, form));
  }
  verificarFirmasArchivo(incluirExistentes = false): Observable<ApiResponse<RevisionFirmasArchivo>> {
    return this.actualizarNotificaciones(this.http.post<ApiResponse<RevisionFirmasArchivo>>(`${this.apiUrl}/firmas-archivo/verificar`, { incluir_existentes: incluirExistentes, confirmar_existentes: incluirExistentes }));
  }

  construirPayload(
    equipo: Equipo | EquipoAsignado,
    titular: Empleado,
    tipoCarta: 'INDIVIDUAL' | 'COMPARTIDA',
    companeros: Empleado[] = []
  ): Record<string, unknown> {
    const personas = tipoCarta === 'COMPARTIDA' ? companeros : [];
    const payload: Record<string, unknown> = {
      service_tag: equipo.Service_Tag,
      device_type: equipo.Tipo_Equipo,
      payroll_titular: titular.Payroll,
      nombre_titular: titular.Full_Name,
      position: titular.Position,
      department: titular.Departament,
      marca: equipo.Marca,
      modelo: equipo.Modelo,
      hardware_description: equipo.Comments || equipo.Tipo_Equipo,
      accesorios: equipo.Accesorios || '',
      tipo_carta: tipoCarta,
      notas: tipoCarta === 'COMPARTIDA'
        ? [
            'Equipo compartido con:',
            ...personas.map((persona) =>
              `- ${persona.Full_Name} (Payroll: ${persona.Payroll}) | Posición: ${persona.Position || 'No especificada'} | Departamento: ${persona.Departament || 'No especificado'}`
            )
          ].join('\n')
        : '',
      observaciones: tipoCarta === 'COMPARTIDA'
        ? `Compartida con ${personas.length} personas adicionales`
        : '',
      correo: titular.Correo ?? null,
      co_responsables: personas.map((persona) => ({
        payroll: persona.Payroll,
        nombre: persona.Full_Name,
        correo: persona.Correo ?? null,
        position: persona.Position,
        department: persona.Departament
      }))
    };

    if (personas.length) {
      payload['payroll_secundario'] = personas[0].Payroll;
      payload['nombre_secundario'] = personas[0].Full_Name;
      payload['correo_secundario'] = personas[0].Correo ?? null;
    }

    return payload;
  }

  listar(filtros: CartaResponsivaFilters = {}): Observable<ApiResponse<CartaResponsiva[]>> {
    let params = new HttpParams();

    if (filtros.service_tag) params = params.set('service_tag', filtros.service_tag);
    if (filtros.payroll) params = params.set('payroll', filtros.payroll);
    if (filtros.estado) params = params.set('estado', filtros.estado);
    if (filtros.tipo_carta) params = params.set('tipo_carta', filtros.tipo_carta);
    if (filtros.hostname) params = params.set('hostname', filtros.hostname);
    if (filtros.q) params = params.set('q', filtros.q);
    if (filtros.page !== undefined) params = params.set('page', String(filtros.page));
    if (filtros.page_size !== undefined) params = params.set('page_size', String(filtros.page_size));

    return this.http.get<ApiResponse<CartaResponsiva[]>>(this.apiUrl, { params }).pipe(tap(r => { if (r.success) this.recordarCompartidos(r.data); }));
  }

  resumenEquipos(payroll?: number | string, serviceTag?: string): Observable<ApiResponse<CartaResponsiva[]>> {
    let params = new HttpParams();
    if (payroll !== undefined) params = params.set('payroll', String(payroll));
    if (serviceTag) params = params.set('service_tag', serviceTag);
    return this.http.get<ApiResponse<CartaResponsiva[]>>(`${this.apiUrl}/resumen-equipos`, { params }).pipe(tap(r => { if (r.success) this.recordarCompartidos(r.data); }));
  }

  buscarCartaActiva(serviceTag: string): Observable<ApiResponse<CartaResponsiva | null>> {
    return this.buscarCarta(serviceTag, true);
  }

  buscarCartaReciente(serviceTag: string): Observable<ApiResponse<CartaResponsiva | null>> {
    return this.buscarCarta(serviceTag, false);
  }

  cartaRecienteDeEquipo(cartas: CartaResponsiva[], serviceTag: string): CartaResponsiva | null {
    const serviceTagNormalizado = serviceTag.trim().toLocaleUpperCase();
    return cartas
      .filter((carta) => carta.service_tag.trim().toLocaleUpperCase() === serviceTagNormalizado)
      .reduce<CartaResponsiva | null>(
        (reciente, carta) => !reciente || carta.id > reciente.id ? carta : reciente,
        null
      );
  }

  private buscarCarta(
    serviceTag: string,
    soloActiva: boolean
  ): Observable<ApiResponse<CartaResponsiva | null>> {
    const serviceTagNormalizado = serviceTag.trim().toLocaleUpperCase();
    return this.listar({ service_tag: serviceTag }).pipe(
      map((respuesta) => ({
        ...respuesta,
        data: (respuesta.data ?? []).find((carta) =>
          carta.service_tag.trim().toLocaleUpperCase() === serviceTagNormalizado
          && (!soloActiva || this.esCartaActiva(carta))
        ) ?? null
      }))
    );
  }

  equiposCompartidosDeEmpleado(
    cartas: CartaResponsiva[],
    payroll: number | string
  ): EquipoCompartidoCarta[] {
    const payrollBuscado = String(payroll).trim();
    const equiposCompartidos: EquipoCompartidoCarta[] = [];
    const serviceTags = new Set<string>();

    for (const carta of cartas) {
      if (!this.esCartaCompartidaActiva(carta)) {
        continue;
      }

      const datos = carta.datos_json;
      const coResponsables = this.coResponsablesDeCarta(carta);

      const esCompartido = coResponsables.some(
        (persona) => String(persona.payroll ?? '').trim() === payrollBuscado
      );
      const serviceTag = carta.service_tag.trim().toLocaleUpperCase();
      if (!esCompartido || serviceTags.has(serviceTag)) {
        continue;
      }

      serviceTags.add(serviceTag);
      const brandModel = datos?.brand_model
        || `${datos?.marca ?? ''} ${datos?.modelo ?? ''}`.trim();
      equiposCompartidos.push({
        id: carta.id,
        service_tag: carta.service_tag,
        device_type: carta.device_type,
        brand_model: brandModel || carta.device_type,
        payroll_titular: carta.payroll_titular,
        nombre_titular: carta.nombre_titular,
        estado: carta.estado,
        compartido_con: coResponsables
      });
    }

    return equiposCompartidos;
  }

  personasCompartidasDeEquipo(cartas: CartaResponsiva[], serviceTag: string): PersonaCarta[] {
    const serviceTagBuscado = serviceTag.trim().toLocaleUpperCase();
    const carta = cartas.find(
      (item) => this.esCartaCompartidaActiva(item)
        && item.service_tag.trim().toLocaleUpperCase() === serviceTagBuscado
    );
    return carta ? this.coResponsablesDeCarta(carta) : [];
  }

  private esCartaCompartidaActiva(carta: CartaResponsiva): boolean {
    return carta.tipo_carta === 'COMPARTIDA'
      && this.esCartaActiva(carta);
  }

  private esCartaActiva(carta: CartaResponsiva): boolean {
    return carta.estado === 'SIN_ENVIAR'
      || carta.estado === 'ENVIADO'
      || carta.estado === 'FIRMADA';
  }

  coResponsablesDeCarta(carta: CartaResponsiva): PersonaCarta[] {
    const datos = carta.datos_json;
    let coResponsables = datos?.co_responsables;
    if (!Array.isArray(coResponsables)) {
      coResponsables = datos?.co_responsable ? [datos.co_responsable] : [];
    }
    if (!coResponsables.length && carta.payroll_secundario) {
      coResponsables = [{
        payroll: carta.payroll_secundario,
        nombre: carta.nombre_secundario ?? null
      }];
    }
    const snapshotRetirados = (datos?.['participantes_retirados'] as { payroll?: unknown }[] | undefined) ?? [];
    const participantes = carta.participantes ?? (datos?.['participantes'] as { payroll?: unknown; estado?: string; fecha_retiro?: string }[] | undefined) ?? [];
    const retirados = new Set([
      ...(this.retirosConocidos()[carta.id] ?? []),
      ...snapshotRetirados.map(p => String(p.payroll)),
      ...participantes.filter(p => p.estado === 'RETIRADO' || !!p.fecha_retiro).map(p => String(p.payroll))
    ]);
    const actuales = this.compartidosActualizados()[carta.id] ?? carta.co_responsables_activos ?? coResponsables;
    return actuales.filter(p => !retirados.has(String(p.payroll)));
  }

  enviar(payload: Partial<CartaResponsiva> & Record<string, unknown>): Observable<ApiResponse<CartaResponsiva>> {
    return this.actualizarNotificaciones(this.http.post<ApiResponse<CartaResponsiva>>(`${this.apiUrl}/enviar`, payload));
  }

  generar(payload: Partial<CartaResponsiva> & Record<string, unknown>): Observable<ApiResponse<CartaResponsiva>> {
    return this.actualizarNotificaciones(this.http.post<ApiResponse<CartaResponsiva>>(`${this.apiUrl}/generar`, payload));
  }

  enviarCarta(id: number, confirmarReenvio = false): Observable<ApiResponse<CartaResponsiva>> {
    return this.actualizarNotificaciones(this.http.post<ApiResponse<CartaResponsiva>>(`${this.apiUrl}/${id}/enviar`, {
      confirmar_reenvio: confirmarReenvio
    }));
  }

  cerrarCarta(id: number): Observable<ApiResponse<CartaResponsiva>> {
    return this.actualizarNotificaciones(this.http.post<ApiResponse<CartaResponsiva>>(`${this.apiUrl}/${id}/cerrar`, {}));
  }

  marcarFirmada(id: number): Observable<ApiResponse<CartaResponsiva>> {
    return this.actualizarNotificaciones(this.http.patch<ApiResponse<CartaResponsiva>>(`${this.apiUrl}/${id}/marcar-firmada`, {}));
  }

  detalleParticipantes(id: number): Observable<ApiResponse<CartaResponsiva>> {
    return this.http.get<ApiResponse<CartaResponsiva>>(`${this.apiUrl}/${id}/participantes`).pipe(tap(r => { if (r.success && r.data) this.recordarCompartidos([r.data]); }));
  }

  enviarParticipante(id: number, payroll: string, confirmar = false): Observable<ApiResponse<CartaResponsiva>> {
    return this.actualizarNotificaciones(this.http.post<ApiResponse<CartaResponsiva>>(`${this.apiUrl}/${id}/participantes/${encodeURIComponent(payroll)}/enviar`, { confirmar_reenvio: confirmar }));
  }

  enviarRecordatorioFirma(id: number, payroll: string | number): Observable<ApiResponse<CartaResponsiva>> {
    return this.actualizarNotificaciones(this.http.post<ApiResponse<CartaResponsiva>>(`${this.apiUrl}/${id}/participantes/${encodeURIComponent(payroll)}/recordatorio`, {}));
  }

  enviarPendientes(id: number): Observable<ApiResponse<CartaResponsiva> & { resultados?: { payroll: string; success: boolean; error?: string }[] }> {
    return this.actualizarNotificaciones(this.http.post<ApiResponse<CartaResponsiva> & { resultados?: { payroll: string; success: boolean; error?: string }[] }>(`${this.apiUrl}/${id}/enviar-pendientes`, {}));
  }

  agregarParticipante(id: number, payroll: number): Observable<ApiResponse<CartaResponsiva>> {
    return this.actualizarNotificaciones(this.http.post<ApiResponse<CartaResponsiva>>(`${this.apiUrl}/${id}/participantes/${payroll}`, {}).pipe(tap(r => {
      if (r.success && r.data) this.retirosConocidos.update(current => ({ ...current, [id]: (current[id] ?? []).filter(p => p !== String(payroll)) }));
      if (r.success && r.data) this.compartidosActualizados.update(current => ({
        ...current, [id]: r.data!.co_responsables_activos ?? []
      }));
    })));
  }

  retirarParticipante(id: number, payroll: string, motivo: string): Observable<ApiResponse<CartaResponsiva>> {
    return this.actualizarNotificaciones(this.http.patch<ApiResponse<CartaResponsiva>>(`${this.apiUrl}/${id}/participantes/${encodeURIComponent(payroll)}/retirar`, { motivo }).pipe(tap(r => {
      if (r.success && r.data) this.retirosConocidos.update(current => ({
        ...current, [id]: [...new Set([...(current[id] ?? []), payroll])]
      }));
    })));
  }

  firmarParticipante(id: number, payroll: string): Observable<ApiResponse<CartaResponsiva>> {
    return this.actualizarNotificaciones(this.http.patch<ApiResponse<CartaResponsiva>>(`${this.apiUrl}/${id}/participantes/${encodeURIComponent(payroll)}/marcar-firmada`, {}));
  }

  seleccionarPdfUsuario(id: number, payroll?: string): Promise<CartaResponsiva | null> {
    return this.pdfUsuario.abrir(id, payroll);
  }

  verPdf(id: number, payroll?: string, historico = false, ciclo?: number, filename?: string | null, referenciaUsuario = false): void {
    const ventana = window.open('', '_blank');
    if (!ventana) {
      void this.dialogs.alert(
        'El navegador bloqueó la ventana del PDF. Permite las ventanas emergentes e inténtalo de nuevo.',
        'No se pudo abrir el PDF',
        'error'
      );
      return;
    }

    const pdfPath = payroll === undefined ? `${this.apiUrl}/${id}/pdf` : `${this.apiUrl}/${id}/participantes/${encodeURIComponent(payroll)}/pdf`;
    const filenamePath = filename?.trim() ? `/${encodeURIComponent(filename.trim())}` : '';
    const url = pdfPath + filenamePath;
    // Cookie authentication is same-origin. A blob URL discards Content-Disposition.
    ventana.opener = null;
    const query = new URLSearchParams();
    if (historico) query.set('historico', 'true');
    if (ciclo !== undefined) query.set('ciclo', String(ciclo));
    const destination = url + (query.size ? '?' + query.toString() : '');
    if (historico) { ventana.location.replace(destination); return; }
    this.pdfUsuario.contexto(id, payroll, ciclo).pipe(timeout(15000)).subscribe({
      next: result => {
        if (!result.success || !result.data) {
          ventana.close(); void this.dialogs.alert(result.error ?? 'No se pudo consultar el documento.', 'Ver carta', 'error'); return;
        }
        if (result.data.referencia) {
          if (result.data.archivoAnteriorDisponible) {
            if (!ventana.closed) ventana.location.replace(destination);
          } else {
            ventana.close();
            void this.pdfUsuario.abrir(id, payroll, ciclo, true, result.data);
          }
        } else if (!ventana.closed) ventana.location.replace(destination);
      },
      error: error => {
        ventana.close();
        void this.dialogs.alert(error.error?.error ?? 'No se pudo consultar la carta. Inténtalo nuevamente.', 'Ver carta', 'error');
      }
    });
  }
}
