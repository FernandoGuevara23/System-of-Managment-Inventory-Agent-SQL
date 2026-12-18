import { CartaParticipantesComponent } from './carta-participantes.component';
import { CommonModule } from '@angular/common';
import { ChangeDetectorRef, Component, ElementRef, OnDestroy, OnInit, ViewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { Subscription, finalize, timeout } from 'rxjs';
import { CartaResponsiva, CartaEstado, CartaTipo, PersonaCarta } from '../../../../models/cartas.model';
import { CartaResponsivaService, RevisionFirmasArchivo } from '../../../../services/cartas.service';
import { AlertComponent } from '../../../../shared/components/alert/alert.component';
import { SubirCartaFirmadaComponent } from '../../../../shared/components/subir-carta-firmada/subir-carta-firmada.component';
import { DialogService } from '../../../../shared/services/dialog.service';
import { EmailSendingService } from '../../../../shared/services/email-sending.service';
import { SearchClearDirective } from '../../../../shared/directives/search-clear.directive';
import { DomSanitizer, SafeResourceUrl } from '@angular/platform-browser';


@Component({
  selector: 'app-cartas-responsivas',
  standalone: true,
  imports: [CommonModule, FormsModule, AlertComponent, CartaParticipantesComponent, SubirCartaFirmadaComponent, SearchClearDirective],
  templateUrl: './cartas.component.html',
  styleUrl: './cartas.component.css'
})
export class CartasResponsivasComponent implements OnInit, OnDestroy {
  @ViewChild(CartaParticipantesComponent) detalleParticipantes?: CartaParticipantesComponent;
  @ViewChild('revisionDialog', { static: true }) private revisionDialog!: ElementRef<HTMLDialogElement>;
  private cargaSubscription?: Subscription;
  private aperturaSubscription?: Subscription;
  entregaSeleccionada: CartaResponsiva | null = null;
  entregaOcupada = false;
  revisionFirmas: RevisionFirmasArchivo | null = null;
  verificandoFirmas = false;
  revisionServidorHabilitada = false;
  private opcionesFirmaSubscription?: Subscription;
  private revisionSubscription?: Subscription;
  private destruido = false;

  // <--- MODIFICACIÓN: Variables para almacenar la URL segura del PDF local y su nombre
  pdfLocalUrl: SafeResourceUrl | null = null;
  pdfLocalNombre = '';
  // ------------------------------------------------------------------------------------

  get tituloRevisionFirmas(): string {
    const signed = this.revisionFirmas?.signed ?? 0;
    if (signed > 0) return signed === 1 ? 'Carta actualizada' : 'Cartas actualizadas';
    return '';
  }

  verificarFirmasAhora(): void {
    if (!this.revisionServidorHabilitada || this.verificandoFirmas || this.entregaOcupada) return;
    this.verificandoFirmas = true;
    this.revisionFirmas = null;
    this.error = ''; this.mensaje = '';
    this.changeDetectorRef.detectChanges();
    this.revisionSubscription = this.cartasService.verificarFirmasArchivo(true).pipe(
      timeout(120000),
      finalize(() => {
        this.verificandoFirmas = false;
        if (!this.destruido) this.changeDetectorRef.detectChanges();
      })
    ).subscribe({
      next: r => {
        if (!r.success || !r.data) {
          this.error = r.error ?? 'No se recibió el resultado de la revisión.';
          return;
        }
        this.mostrarRevision(r.data);
        if (!r.data.running) {
          this.cargarCartas();
          this.detalleParticipantes?.actualizar();
        }
      },
      error: e => { this.error = e.error?.error ?? 'No se pudo completar la revisión de la carpeta.'; }
    });
  }

  firmaSubida(resultado: unknown): void {
    this.error = ''; this.mensaje = '';
    if (resultado && typeof resultado === 'object' && 'id' in resultado) {
      this.actualizarEntrega(resultado as CartaResponsiva);
      this.mensaje = 'Carta firmada agregada correctamente.';
      this.cargarCartas();
      this.changeDetectorRef.markForCheck();
      return;
    }
    this.mostrarRevision(resultado as RevisionFirmasArchivo);
    this.cargarCartas();
    this.detalleParticipantes?.actualizar();
    this.changeDetectorRef.markForCheck();
  }

  private mostrarRevision(revision: RevisionFirmasArchivo): void {
    if (revision.signed <= 0) {
      this.revisionFirmas = null;
      return;
    }
    this.revisionFirmas = revision;
    this.changeDetectorRef.detectChanges();
    if (!this.revisionDialog.nativeElement.open) this.revisionDialog.nativeElement.showModal();
  }

  cerrarRevision(): void {
    if (this.revisionDialog.nativeElement.open) this.revisionDialog.nativeElement.close();
  }

  cerrarRevisionDesdeFondo(event: MouseEvent): void {
    if (event.target === this.revisionDialog.nativeElement) this.cerrarRevision();
  }

  actualizarEntrega(carta: CartaResponsiva): void {
    this.entregaSeleccionada = carta;
    this.cartas = this.cartas.map(c => c.id === carta.id ? { ...c, ...carta } : c);
    this.changeDetectorRef.markForCheck();
  }

  progresoEntrega(carta: CartaResponsiva): string {
    const personas = (carta.participantes ?? []).filter(p => !p.fecha_retiro && p.estado !== 'RETIRADO');
    return personas.filter(p => (p.estado_individual ?? p.estado) === 'FIRMADA').length + ' de ' + personas.length + ' firmadas';
  }

  cartas: CartaResponsiva[] = [];
  cargando = true;
  cargandoCartaId: number | null = null;
  error = '';
  mensaje = '';

  termino = '';
  filtroEstado: CartaEstado | '' = '';
  filtroTipo: CartaTipo | '' = '';
  totalCartas = 0;
  paginaActual = 1;
  readonly cartasPorPagina = 100;
  totalPaginas = 0;

  estados: CartaEstado[] = ['SIN_ENVIAR', 'ENVIADO', 'FIRMADA', 'CERRADA'];
  private queryParamsSubscription?: Subscription;

  constructor(
    private readonly cartasService: CartaResponsivaService,
    private readonly changeDetectorRef: ChangeDetectorRef,
    private readonly route: ActivatedRoute,
    private readonly router: Router,
    private readonly dialogs: DialogService,
    private readonly emailSendingService: EmailSendingService,
    private readonly sanitizer: DomSanitizer // <--- MODIFICACIÓN: Inyectamos DomSanitizer
  ) { }

  ngOnInit(): void {
    this.opcionesFirmaSubscription = this.cartasService.estadoFirmasArchivo().pipe(timeout(10000)).subscribe({
      next: result => { this.revisionServidorHabilitada = result.success && result.data?.enabled === true; this.changeDetectorRef.markForCheck(); },
      error: () => { this.revisionServidorHabilitada = false; }
    });
    this.queryParamsSubscription = this.route.queryParamMap.subscribe((params) => {
      this.aperturaSubscription?.unsubscribe();
      this.entregaSeleccionada = null;
      const estado = params.get('estado') ?? '';
      this.paginaActual = 1;
      if (estado === '' || this.estados.includes(estado as CartaEstado)) {
        this.filtroEstado = estado as CartaEstado | '';
        this.cargarCartas();
      }
      const cartaId = params.get('carta');
      if (cartaId) {
        if (!/^[1-9]\d*$/.test(cartaId) || !Number.isSafeInteger(Number(cartaId))) {
          this.error = 'La notificación no contiene una carta válida.';
          return;
        }
        this.aperturaSubscription = this.cartasService.detalleParticipantes(Number(cartaId)).pipe(timeout(15000)).subscribe({
          next: r => {
            if (!r.success || !r.data) this.error = r.error ?? 'La carta de la notificación ya no está disponible.';
            else {
              this.entregaSeleccionada = r.data;
            }
            this.changeDetectorRef.detectChanges();
          },
          error: e => {
            this.error = e.error?.error ?? 'No se pudo abrir la carta de la notificación. Vuelve a intentarlo.';
            this.changeDetectorRef.detectChanges();
          }
        });
      }
    });
  }

  cerrarEntrega(): void {
    if (this.entregaOcupada) return;
    this.entregaSeleccionada = null;
    if (this.route.snapshot.queryParamMap.has('carta')) {
      void this.router.navigate([], { relativeTo: this.route, queryParams: { carta: null, payroll: null }, queryParamsHandling: 'merge', replaceUrl: true });
    }
  }

  ngOnDestroy(): void {
    this.destruido = true;
    this.opcionesFirmaSubscription?.unsubscribe();
    this.queryParamsSubscription?.unsubscribe();
    this.aperturaSubscription?.unsubscribe();
    this.cargaSubscription?.unsubscribe();
    this.revisionSubscription?.unsubscribe();
  }

  cargarCartas(): void {
    this.cargaSubscription?.unsubscribe();
    this.cargando = true;
    this.error = '';

    this.cargaSubscription = this.cartasService.listar({
      q: this.termino.trim(),
      estado: this.filtroEstado,
      tipo_carta: this.filtroTipo,
      page: this.paginaActual,
      page_size: this.cartasPorPagina
    }).subscribe({
      next: (respuesta) => {
        if (!respuesta.success) {
          this.cartas = [];
          this.totalCartas = 0;
          this.error = respuesta.error ?? 'El servidor no pudo cargar las cartas responsivas.';
          this.cargando = false;
          this.changeDetectorRef.detectChanges();
          return;
        }

        this.cartas = (Array.isArray(respuesta.data) ? respuesta.data : []).map((carta) => ({
          ...carta,
          nombre_archivo: this.nombreArchivo(carta)
        }));
        this.totalCartas = respuesta.pagination?.total ?? this.cartas.length;
        this.totalPaginas = respuesta.pagination?.total_pages ?? 1;
        this.cargando = false;
        this.changeDetectorRef.detectChanges();
      },
      error: (respuesta) => {
        this.cartas = [];
        this.totalCartas = 0;
        this.error = respuesta?.error?.error ?? 'No se pudieron cargar las cartas responsivas.';
        this.cargando = false;
        this.changeDetectorRef.detectChanges();
      }
    });
  }

  limpiarFiltros(): void {
    this.termino = '';
    this.filtroEstado = '';
    this.filtroTipo = '';
    this.paginaActual = 1;
    this.cargarCartas();
  }

  buscar(event?: Event): void {
    if (event?.target instanceof HTMLInputElement) this.termino = event.target.value;
    this.paginaActual = 1;
    this.cargarCartas();
  }

  actualizarFiltros(): void {
    this.paginaActual = 1;
    this.cargarCartas();
  }

  cambiarPagina(pagina: number): void {
    if (pagina < 1 || pagina > this.totalPaginas || this.cargando) return;
    this.paginaActual = pagina;
    this.cargarCartas();
  }

  cambiarTipo(tipo: CartaTipo | ''): void {
    if (this.filtroTipo === tipo) {
      return;
    }
    this.filtroTipo = tipo;
    this.actualizarFiltros();
  }

  get cartasFiltradas(): CartaResponsiva[] {
    return this.cartas;
  }

  get inicioRangoCartas(): number {
    return this.cartas.length ? (this.paginaActual - 1) * this.cartasPorPagina + 1 : 0;
  }

  get finRangoCartas(): number {
    return (this.paginaActual - 1) * this.cartasPorPagina + this.cartas.length;
  }

  numeroCarta(indicePagina: number): number {
    return Math.max(0, this.totalCartas - (this.paginaActual - 1) * this.cartasPorPagina - indicePagina);
  }

  private nombreArchivo(carta: CartaResponsiva): string {
    if (carta.nombre_archivo?.trim()) return carta.nombre_archivo.trim();

    const type = carta.device_type.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
    const phone = ['telefono', 'celular', 'smartphone', 'iphone', 'cellphone', 'cell phone', 'movil'].some((value) => type.includes(value));
    const identifier = (phone ? carta.device_type.trim() : carta.hostname?.trim()) || carta.service_tag || (phone ? 'Telefono' : 'Hostname');
    const payroll = String(carta.payroll_titular ?? '').trim() || 'Payroll';
    const owner = carta.nombre_titular?.trim() || 'Propietario';
    const safeName = `${payroll}_${owner}_${identifier}`
      .replace(/[<>:"/\\|?*\x00-\x1f]/g, '_')
      .replace(/^[ .]+|[ .]+$/g, '');

    return `${safeName || 'carta'}.pdf`;
  }

  enviarCorreo(carta: CartaResponsiva): void {
    const reenviar = carta.estado === 'ENVIADO';
    this.error = '';
    this.mensaje = '';
    this.enviarCorreoRequest(carta, reenviar);
  }

  private enviarCorreoRequest(carta: CartaResponsiva, confirmarReenvio: boolean): void {
    this.cargandoCartaId = carta.id;
    this.emailSendingService.begin();
    this.cartasService.enviarCarta(carta.id, confirmarReenvio).subscribe({
      next: (respuesta) => {
        this.emailSendingService.end();
        if (!respuesta.success) {
          this.error = respuesta.error ?? 'El servidor no pudo enviar la carta.';
          this.cargandoCartaId = null;
          this.changeDetectorRef.markForCheck();
          return;
        }
        this.mensaje = respuesta.message ?? 'Correo enviado correctamente.';
        this.cargandoCartaId = null;
        this.cargarCartas();
        this.changeDetectorRef.markForCheck();
      },
      error: (respuesta) => {
        this.emailSendingService.end();
        if (respuesta?.error?.code === 'REQUIERE_CONFIRMACION_REENVIO' && !confirmarReenvio) {
          this.cargandoCartaId = null;
          this.enviarCorreoRequest(carta, true);
          return;
        }
        this.error = respuesta?.error?.error ?? 'No se pudo enviar la carta.';
        this.cargandoCartaId = null;
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  verCartaHistorica(carta: CartaResponsiva): void { this.cartasService.verPdf(carta.id, undefined, true); }

  verCarta(carta: CartaResponsiva): void {
    this.cartasService.verPdf(carta.id, undefined, false, undefined, undefined, !!carta.pdf_usuario);
  }

  // <--- MODIFICACIÓN: Métodos para abrir y cerrar el PDF local dentro de la vista
  verCartaLocal(carta: CartaResponsiva): void {
    const archivo = carta.nombre_archivo || this.nombreArchivo(carta);
    this.pdfLocalNombre = archivo;
    // Cambia '5000' por el puerto HTTP real de tu backend .NET
    const url = `http://localhost:5013/cartas/${encodeURIComponent(archivo)}`;
    this.pdfLocalUrl = this.sanitizer.bypassSecurityTrustResourceUrl(url);
    this.changeDetectorRef.markForCheck();
  }

  cerrarCartaLocal(): void {
    this.pdfLocalUrl = null;
    this.pdfLocalNombre = '';
    this.changeDetectorRef.markForCheck();
  }
  // ----------------------------------------------------------------------------

  async marcarFirmada(carta: CartaResponsiva): Promise<void> {
    if (!await this.dialogs.confirm(`¿Confirmas que la carta ${carta.id} ya fue firmada?`)) {
      return;
    }
    this.error = '';
    this.mensaje = '';
    this.cargandoCartaId = carta.id;
    this.cartasService.marcarFirmada(carta.id).subscribe({
      next: (respuesta) => {
        if (!respuesta.success) {
          this.error = respuesta.error ?? 'El servidor no pudo actualizar el estado de la carta.';
          this.cargandoCartaId = null;
          this.changeDetectorRef.markForCheck();
          return;
        }
        this.mensaje = 'Carta marcada como firmada correctamente.';
        this.cargandoCartaId = null;
        this.cargarCartas();
        this.changeDetectorRef.markForCheck();
      },
      error: (respuesta) => {
        this.error = respuesta?.error?.error ?? 'No se pudo marcar como firmada.';
        this.cargandoCartaId = null;
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  badgeClase(estado: CartaEstado): string {
    switch (estado) {
      case 'SIN_ENVIAR':
        return 'badge badge-danger';
      case 'ENVIADO':
        return 'badge badge-warning';
      case 'FIRMADA':
        return 'badge badge-success';
      case 'CERRADA':
        return 'badge badge-secondary';
      default:
        return 'badge';
    }
  }

  textoEstado(estado: CartaEstado): string {
    const mapa: Record<CartaEstado, string> = {
      SIN_ENVIAR: 'Sin Enviar',
      ENVIADO: 'Enviado',
      FIRMADA: 'Firmada',
      CERRADA: 'Cancelada'
    };
    return mapa[estado] ?? estado;
  }

  coResponsables(carta: CartaResponsiva): PersonaCarta[] {
    return this.cartasService.coResponsablesDeCarta(carta);
  }

  verPerfil(payroll: string | number): void {

  }
}
