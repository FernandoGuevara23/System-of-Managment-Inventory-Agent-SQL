import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Empleado } from '../../../../models/empleados.model';
import { EmpleadosService } from '../../../../services/empleados.service';
import { ChangeDetectorRef, Component, DestroyRef, ElementRef, EventEmitter, Input, OnInit, Output, ViewChild, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Observable, finalize, timeout } from 'rxjs';
import { NgIconComponent, provideIcons } from '@ng-icons/core';
import { fluentDocumentPdf } from '@ng-icons/fluent-ui';
import { simpleMinutemailer } from '@ng-icons/simple-icons';
import { matMarkEmailReadFillOutline } from '@ng-icons/material-symbols/outline';
import { ApiResponse, CartaParticipante, CartaResponsiva } from '../../../../models/cartas.model';
import { CartaResponsivaService } from '../../../../services/cartas.service';
import { RevisionFirmasArchivo } from '../../../../services/cartas.service';
import { DialogService, type DialogSeverity } from '../../../../shared/services/dialog.service';
import { EmailSendingService } from '../../../../shared/services/email-sending.service';
import { SearchClearDirective } from '../../../../shared/directives/search-clear.directive';
import { AlertComponent } from '../../../../shared/components/alert/alert.component';
import { VincularPdfCarpetaComponent } from '../../../../shared/components/vincular-pdf-carpeta/vincular-pdf-carpeta.component';

type ParticipanteVista = CartaParticipante & { cicloArchivado?: number };

@Component({
  selector: 'app-carta-participantes',
  standalone: true,
  imports: [CommonModule, FormsModule, NgIconComponent, SearchClearDirective, AlertComponent, VincularPdfCarpetaComponent],
  viewProviders: [provideIcons({ fluentDocumentPdf, simpleMinutemailer, matMarkEmailReadFillOutline })],
  templateUrl: './carta-participantes.component.html',
  styleUrl: './carta-participantes.component.css'
})
export class CartaParticipantesComponent implements OnInit {
  ngOnInit(): void { queueMicrotask(() => { if (!this.destroyRef.destroyed) this.actualizar(); }); }
  @Input({ required: true }) carta!: CartaResponsiva;
  @Output() actualizada = new EventEmitter<CartaResponsiva>();
  @Output() ocupado = new EventEmitter<boolean>();
  private readonly destroyRef = inject(DestroyRef);
  procesando = false;
  accionActual = '';
  error = '';
  mensaje = '';
  tituloMensaje = 'Operación completada';
  tituloError = 'No se pudo completar la operación';
  private mensajeTimer: ReturnType<typeof setTimeout> | null = null;
  historialAbierto: string | null = null;
  mostrarAnteriores = false;
  @ViewChild('employeeDialog', { static: true }) employeeDialog!: ElementRef<HTMLDialogElement>;
  @ViewChild(VincularPdfCarpetaComponent) selectorCarpeta?: VincularPdfCarpetaComponent;
  agregandoEmpleado = false;
  cargandoEmpleados = false;
  busquedaEmpleado = '';
  errorEmpleados = '';
  empleadosDisponibles: Empleado[] = [];
  empleadoSeleccionado: Empleado | null = null;
  fotosNoDisponibles = new Set<number>();
  private readonly empleadosService = inject(EmpleadosService);

  obtenerUrlFotoEmpleado(fotoUrl?: string): string {
    if (!fotoUrl) return '';
    const rutaFoto = fotoUrl.indexOf('/api/empleados/fotos/');
    return rutaFoto >= 0 ? fotoUrl.slice(rutaFoto) : fotoUrl;
  }

  vincularPdfCarpeta(persona?: CartaParticipante): void {
    if (persona ? !this.puedeSubirFirma(persona) : !this.puedeSubirFirmaGrupal()) return;
    this.selectorCarpeta?.abrir(this.carta, persona);
  }

  carpetaVinculada(carta: CartaResponsiva): void {
    this.update(carta);
    this.mostrarMensaje('PDF vinculado desde la carpeta y firma registrada.');
  }

  ocupadoCarpeta(value: boolean): void {
    if (value) this.accionActual = 'Vinculando PDF desde la carpeta compartida…';
    this.busy(value);
  }
  marcarFotoNoDisponible(payroll: number): void {
    this.fotosNoDisponibles.add(payroll);
    this.cd.markForCheck();
  }
  private normalizar(text: string): string {
    return text.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLocaleLowerCase();
  }
  get candidatos(): Empleado[] {
    const existentes = new Set((this.carta.participantes ?? []).filter(p => !this.esRetirado(p)).map(p => String(p.payroll)));
    existentes.add(String(this.carta.payroll_titular));
    const terms = this.normalizar(this.busquedaEmpleado.trim()).split(/\s+/).filter(Boolean);
    return this.empleadosDisponibles.filter(p => p.Estado && !existentes.has(String(p.Payroll))
      && terms.every(term => this.normalizar(`${p.Payroll} ${p.Full_Name} ${p.User_Name ?? ''} ${p.Departament ?? ''}`).includes(term))).slice(0, 50);
  }
  abrirAgregar(): void {
    if (this.procesando || this.cerrada) return;
    this.agregandoEmpleado = true; this.busquedaEmpleado = ''; this.empleadoSeleccionado = null;
    this.errorEmpleados = ''; this.cargandoEmpleados = true;
    this.cd.detectChanges();
    this.employeeDialog.nativeElement.showModal();
    this.empleadosService.obtenerTodos().pipe(timeout(15000), takeUntilDestroyed(this.destroyRef),
      finalize(() => { this.cargandoEmpleados = false; this.cd.markForCheck(); })
    ).subscribe({
      next: r => {
        if (r.success) this.empleadosDisponibles = r.data ?? [];
        else this.errorEmpleados = r.error ?? 'No se pudo cargar el catálogo de empleados.';
      },
      error: () => { this.errorEmpleados = 'No se pudieron cargar los empleados. Cierra el selector y vuelve a intentarlo.'; }
    });
  }
  cancelarAgregar(): void {
    if (this.procesando) return;
    this.employeeDialog.nativeElement.close();
    this.agregandoEmpleado = false; this.empleadoSeleccionado = null;
  }
  aceptarEmpleado(): void {
    const person = this.empleadoSeleccionado;
    if (this.procesando || this.cerrada || this.cargandoEmpleados || this.errorEmpleados || !person) return;
    this.employeeDialog.nativeElement.close();
    this.agregandoEmpleado = false; this.mostrarAnteriores = false;
    this.ejecutar(this.cartas.agregarParticipante(this.carta.id, person.Payroll),
      person.Full_Name + ' fue agregado al equipo compartido. Su carta está pendiente de envío.', false,
      'Agregando empleado al equipo compartido…', 'Empleado agregado correctamente', 'No se pudo agregar el empleado');
  }
  constructor(
    public readonly cartas: CartaResponsivaService,
    private readonly dialogs: DialogService,
    private readonly cd: ChangeDetectorRef,
    private readonly emailSending: EmailSendingService
  ) { this.destroyRef.onDestroy(() => this.detenerTemporizadorMensaje()); }
  esRetirado(persona: CartaParticipante): boolean { return !!persona.fecha_retiro || persona.estado === 'RETIRADO'; }
  get personas(): ParticipanteVista[] { return (this.carta.participantes ?? []).filter(p => !this.esRetirado(p)); }
  get anteriores(): ParticipanteVista[] {
    return (this.carta.participantes ?? []).flatMap(persona => [
      ...(this.esRetirado(persona) ? [persona] : []),
      ...(persona.ciclos_anteriores ?? []).map((anterior, index) => ({
        ...anterior, payroll: persona.payroll, cicloArchivado: index + 1,
        correo_actual: persona.correo_actual, empleado_activo: persona.empleado_activo
      }))
    ]);
  }
  clavePersona(persona: ParticipanteVista): string {
    return persona.payroll + '-' + (persona.cicloArchivado ?? 'actual');
  }
  get personasVisibles() {
    return this.mostrarAnteriores ? this.anteriores : this.personas;
  }
  get firmadas() { return this.personas.filter(p => (p.estado_individual ?? p.estado) === 'FIRMADA').length; }
  get enviadas() { return this.personas.filter(p => !!p.fecha_envio).length; }
  get pendientes() { return this.personas.filter(p => p.estado === 'SIN_ENVIAR').length; }
  get cerrada() { return this.carta.estado === 'CERRADA'; }
  esTitular(payroll: string | number | null): boolean {
    return payroll != null && String(payroll) === String(this.carta.payroll_titular);
  }
  puedeEnviarRecordatorio(persona: CartaParticipante): boolean {
    const state = persona.estado_individual ?? persona.estado;
    return !this.procesando && !this.cerrada && !this.esRetirado(persona)
      && this.carta.estado !== 'FIRMADA' && state === 'ENVIADO';
  }
  puedeSubirFirma(persona: CartaParticipante): boolean {
    return !this.procesando && !this.esRetirado(persona) && !this.cerrada
      && !!persona.fecha_envio
      && (persona.estado_individual ?? persona.estado) !== 'ENVIANDO';
  }
  puedeVincularPdf(persona: CartaParticipante): boolean {
    return !this.procesando && !this.esRetirado(persona) && !this.cerrada
      && (persona.estado_individual ?? persona.estado) !== 'ENVIANDO';
  }
  puedeSubirFirmaGrupal(): boolean {
    return !this.procesando && !this.cerrada && !!this.carta.fecha_envio;
  }
  puedeVincularPdfGrupal(): boolean {
    return !this.procesando && !this.cerrada;
  }
  firmaSubida(result: RevisionFirmasArchivo | CartaResponsiva): void {
    if ('id' in result && 'estado' in result) {
      this.update(result);
      this.mostrarMensaje('Carta firmada agregada correctamente.');
      return;
    }
    this.actualizar();
  }
  async seleccionarPdfUsuario(persona?: CartaParticipante): Promise<void> {
    if (persona ? !this.puedeSubirFirma(persona) : !this.puedeSubirFirmaGrupal()) return;
    this.accionActual = 'Revisando PDF seleccionado…'; this.busy(true);
    try {
      const updated = await this.cartas.seleccionarPdfUsuario(this.carta.id, persona?.payroll);
      if (updated && !this.destroyRef.destroyed) {
        this.update(updated); this.mostrarMensaje('Movimiento realizado. Referencia registrada sin copiar el PDF.');
      }
    } finally { if (!this.destroyRef.destroyed) this.busy(false); }
  }

  estado(persona: CartaParticipante): string {
    const labels: Record<string, string> = { RETIRADO: 'Retirado', SIN_ENVIAR: 'Sin enviar', ENVIANDO: 'Envío por verificar', ENVIADO: 'Enviada', FIRMADA: 'Firmada', CERRADA: 'Cancelada', ERROR_ENVIO: 'Revisar envío' };
    return labels[persona.estado] ?? persona.estado;
  }
  iniciales(nombre: string): string {
    return nombre.trim().split(/\s+/).slice(0, 2).map(n => n[0] ?? '').join('').toUpperCase();
  }
  alternarHistorial(persona: ParticipanteVista): void {
    const clave = this.clavePersona(persona);
    this.historialAbierto = this.historialAbierto === clave ? null : clave;
    this.cd.markForCheck();
  }
  historial(persona: CartaParticipante) { return [...(persona.historial ?? [])].reverse(); }
  accionHistorial(accion: string): string {
    const labels: Record<string, string> = {
      PARTICIPANTE_AGREGADO: 'Agregado al equipo compartido', SEGUIMIENTO_INDIVIDUAL: 'Inicio del seguimiento por persona',
      PARTICIPANTE_RETIRADO: 'Retirado del equipo compartido', INICIO_ENVIO: 'Envío iniciado', ENVIADO: 'Correo enviado', ERROR_ENVIO: 'No se pudo confirmar el envío',
      ERROR_PDF: 'No se pudo generar el PDF', CORREO_INVALIDO: 'Correo del empleado pendiente de corregir',
      PDF_FIRMADO_ADJUNTADO: 'Carta firmada agregada', FIRMA_POR_ARCHIVO: 'Carta firmada agregada',
      CARTA_AGREGADA_CARPETA: 'Carta firmada agregada', FIRMA_REGISTRADA: 'Firma registrada', CARTA_PDF_VINCULADO: 'PDF vinculado desde carpeta',
      CARTA_PDF_USUARIO_CONFIRMADO: 'PDF firmado confirmado desde el Explorador'
    };
    return labels[accion] ?? accion;
  }
  esFirmaArchivoHistorial(evento: CartaParticipante['historial'][number]): boolean {
    return ['PDF_FIRMADO_ADJUNTADO', 'FIRMA_POR_ARCHIVO', 'CARTA_AGREGADA_CARPETA'].includes(evento.accion);
  }
  usuarioHistorial(evento: CartaParticipante['historial'][number], persona: CartaParticipante): string {
    if (evento.usuario && evento.usuario !== 'Sistema') return evento.usuario;
    if (this.esFirmaArchivoHistorial(evento)) {
      const metadata = (persona as CartaParticipante & { firma_archivo?: { archivo_asociado_por?: string } }).firma_archivo;
      const actor = metadata?.archivo_asociado_por;
      if (typeof actor === 'string' && actor.trim() && actor !== 'Sistema') return actor.trim();
    }
    return evento.usuario || 'Sistema';
  }
  detalleHistorial(evento: CartaParticipante['historial'][number], persona: CartaParticipante): string {
    if (!this.esFirmaArchivoHistorial(evento)) return evento.detalle ?? '';
    const detalle = evento.detalle ?? '';
    if (detalle.startsWith('Carta firmada ·')) return detalle;
    const filename = detalle.match(/nómina\s+[^:]+:\s*(.+?)(?:\s*·\s*SHA256:|$)/i)?.[1]
      ?? detalle.split(/\s*·\s*SHA256:/i)[0].trim();
    return filename.includes('Carta firmada') ? filename : `Carta firmada · Nómina ${persona.payroll} · ${filename.trim().replace(/\.$/, '')}.`;
  }
  private busy(value: boolean) { this.procesando = value; this.ocupado.emit(value); this.cd.markForCheck(); }
  private update(carta?: CartaResponsiva | null) {
    if (carta) { this.carta = carta; this.actualizada.emit(carta); }
  }
  cerrarMensaje(): void {
    this.mensaje = '';
    this.detenerTemporizadorMensaje();
    this.cd.markForCheck();
  }
  private mostrarMensaje(message: string): void {
    this.mensaje = message;
    this.detenerTemporizadorMensaje();
    if (message) {
      this.mensajeTimer = setTimeout(() => {
        this.mensaje = '';
        this.mensajeTimer = null;
        this.cd.markForCheck();
      }, 6000);
    }
  }
  private detenerTemporizadorMensaje(): void {
    if (this.mensajeTimer) clearTimeout(this.mensajeTimer);
    this.mensajeTimer = null;
  }
  actualizar(): void {
    if (this.procesando) return;
    this.error = ''; this.accionActual = 'Actualizando la entrega…'; this.busy(true);
    this.cartas.detalleParticipantes(this.carta.id).pipe(
      timeout(15000), takeUntilDestroyed(this.destroyRef), finalize(() => this.busy(false))
    ).subscribe({
      next: r => { if (r.success && r.data) this.update(r.data); else this.error = r.error ?? 'No se pudo actualizar la entrega.'; },
      error: e => { this.error = e.error?.error ?? 'No se pudo actualizar la entrega. Vuelve a intentarlo.'; }
    });
  }
  private recuperarEstado(): void {
    this.cartas.detalleParticipantes(this.carta.id).pipe(
      timeout(15000), takeUntilDestroyed(this.destroyRef), finalize(() => this.busy(false))
    ).subscribe({
      next: r => { this.update(r.data); },
      error: () => { this.error += ' No se pudo consultar el estado actualizado; usa Actualizar antes de reenviar.'; }
    });
  }
  private ejecutar(
    request: Observable<ApiResponse<CartaResponsiva> & { resultados?: { payroll: string; success: boolean; error?: string }[] }>,
    message: string, envio = false, actividad = 'Registrando la firma…',
    tituloSuccess = 'Operación completada', tituloFailure = 'No se pudo completar la operación'
  ): void {
    this.error = ''; this.cerrarMensaje();
    this.tituloMensaje = tituloSuccess;
    this.tituloError = tituloFailure;
    this.accionActual = envio ? 'Enviando las cartas. Espera a que termine la operación…' : actividad;
    this.busy(true);

    if (envio) this.emailSending.begin();
    request.pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => {
        if (envio) this.emailSending.end();
        if (this.destroyRef.destroyed) this.busy(false);
      })
    ).subscribe({
      next: r => {
        if (!r.success || !r.data) {
          this.tituloError = tituloFailure;
          this.error = r.error ?? 'El servidor no confirmó la operación. Actualiza el estado antes de repetirla.';
          this.recuperarEstado();
          return;
        }
        this.update(r.data);
        const failed = r.resultados?.filter(p => !p.success) ?? [];
        this.error = failed.map(p => 'Nómina ' + p.payroll + ': ' + p.error).join(' | ');
        this.mostrarMensaje(r.resultados ? r.resultados.filter(p => p.success).length + ' correos enviados. Revisa el estado de cada persona.' : message);
        this.busy(false);
      },
      error: e => {
        this.tituloError = tituloFailure;
        this.error = e.status === 401 ? 'Tu sesión terminó. Inicia sesión nuevamente.'
          : e.error?.error ?? 'No se pudo confirmar la operación. Verifica el estado antes de reenviar.';
        this.cd.markForCheck();
        if (e.status === 401) this.busy(false);
        else this.recuperarEstado();
      }
    });
  }
  private async confirmar(message: string, title: string, severity: DialogSeverity = 'warning'): Promise<boolean> {
    this.accionActual = 'Esperando confirmación…'; this.busy(true);
    try { return await this.dialogs.confirm(message, title, severity); }
    finally { if (!this.destroyRef.destroyed) this.busy(false); }
  }
  enviar(persona: CartaParticipante): void {
    if (this.procesando || this.cerrada || this.carta.estado === 'FIRMADA' || this.esRetirado(persona) || persona.estado === 'FIRMADA') return;
    const reenvio = !!persona.fecha_envio;
    this.ejecutar(this.cartas.enviarParticipante(this.carta.id, persona.payroll, reenvio), 'Carta enviada a ' + persona.nombre + '.', true);
  }
  enviarRecordatorio(persona: CartaParticipante): void {
    if (!this.puedeEnviarRecordatorio(persona)) return;
    this.ejecutar(this.cartas.enviarRecordatorioFirma(this.carta.id, persona.payroll),
      'Recordatorio de firma enviado a ' + persona.nombre + '.', true,
      'Enviando recordatorio de firma…', 'Recordatorio enviado', 'No se pudo enviar el recordatorio');
  }
  enviarRecordatorioLegacy(persona: { payroll: string | number | null; nombre: string | null }): void {
    if (this.procesando || this.cerrada || this.carta.estado !== 'ENVIADO' || persona.payroll == null) return;
    this.ejecutar(this.cartas.enviarRecordatorioFirma(this.carta.id, persona.payroll),
      'Recordatorio de firma enviado a ' + (persona.nombre ?? 'la persona') + '.', true,
      'Enviando recordatorio de firma…', 'Recordatorio enviado', 'No se pudo enviar el recordatorio');
  }
  enviarPendientes(): void {
    if (this.procesando || this.cerrada || this.carta.estado === 'FIRMADA' || !this.pendientes) return;
    this.ejecutar(this.cartas.enviarPendientes(this.carta.id), '', true);
  }
  async firmar(persona: CartaParticipante): Promise<void> {
    if (this.procesando || this.cerrada || this.esRetirado(persona) || persona.estado !== 'ENVIADO') return;
    const confirmed = await this.confirmar('¿Confirmas que recibiste la carta firmada de ' + persona.nombre + '? Las firmas de las demás personas no cambiarán.', 'Registrar firma');
    if (!confirmed || this.destroyRef.destroyed || this.procesando) return;
    this.ejecutar(this.cartas.firmarParticipante(this.carta.id, persona.payroll), 'Firma registrada para ' + persona.nombre + '.');
  }

  async retirar(persona: CartaParticipante): Promise<void> {
    if (this.procesando || this.cerrada || this.esRetirado(persona)) return;
    if (persona.rol === 'TITULAR' || String(persona.payroll) === String(this.carta.payroll_titular)) {
      this.error = 'El titular solo puede cambiar mediante la reasignación del equipo.';
      return;
    }
    const firmada = (persona.estado_individual ?? persona.estado) === 'FIRMADA';
    const conservacion = firmada
      ? persona.pdf_firmado_disponible
        ? 'El PDF firmado archivado y el registro de firma se conservarán en Participantes anteriores.'
        : 'Se conservarán el estado y la fecha de firma; actualmente no hay un PDF firmado archivado.'
      : 'Sus documentos e historial se conservarán en Participantes anteriores.';
    this.accionActual = 'Esperando el motivo de retiro…'; this.busy(true);
    let motivo: string | null = null;
    try {
      motivo = await this.dialogs.prompt(
        'Retirar a ' + persona.nombre + ' de la carta. ' + conservacion + ' Escribe el motivo.',
        'Retirar de la carta responsiva ', 'Motivo del retiro', 'warning');
    } finally { if (!this.destroyRef.destroyed) this.busy(false); }
    if (!motivo || this.destroyRef.destroyed || this.procesando) return;
    if (motivo.trim().length > 500) {
      this.error = 'El motivo no puede exceder 500 caracteres.';
      this.cd.markForCheck();
      return;
    }
    this.ejecutar(this.cartas.retirarParticipante(this.carta.id, persona.payroll, motivo.trim()),
      persona.nombre + ' fue retirado. ' + conservacion, false, 'Retirando participante…');
  }

  motivoAcciones(persona: CartaParticipante): string {
    if (this.cerrada) return '';
    if (this.esRetirado(persona)) return '';
    if (persona.estado === 'FIRMADA') return 'Firma registrada';
    if (persona.estado === 'SIN_ENVIAR') return '';
    if (persona.estado === 'ERROR_ENVIO' || persona.estado === 'ENVIANDO') return ' Hubo un error en el envio de la carta';
    return '';
  }
  enviarGrupal(): void {
    if (this.procesando || this.cerrada || this.carta.estado === 'FIRMADA' || this.carta.seguimiento_individual) return;
    const reenvio = !!this.carta.fecha_envio;
    this.ejecutar(this.cartas.enviarCarta(this.carta.id, reenvio), 'Carta enviada correctamente.', true);
  }
  cerrarCarta(): void {
    if (this.procesando || this.cerrada) return;
    this.ejecutar(this.cartas.cerrarCarta(this.carta.id),
      'La carta se cerró. El equipo continúa asignado al titular; se quitaron sus accesos compartidos.',
      false, 'Cerrando carta…', 'Carta cerrada', 'No se pudo cerrar la carta');
  }
  async firmarGrupal(): Promise<void> {
    if (this.procesando || this.cerrada || this.carta.estado !== 'ENVIADO' || this.carta.seguimiento_individual) return;
    const confirmed = await this.confirmar('¿Confirmas que recibiste la carta firmada?', 'Registrar firma');
    if (!confirmed || this.destroyRef.destroyed || this.procesando) return;
    this.ejecutar(this.cartas.marcarFirmada(this.carta.id), 'Firma registrada correctamente.');
  }
}
