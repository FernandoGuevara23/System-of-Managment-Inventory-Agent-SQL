import { ChangeDetectorRef, Component, DestroyRef, ElementRef, EventEmitter, Input, Output, ViewChild, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subscription, finalize, timeout } from 'rxjs';
import { CarpetaFirmasArchivo, CartaResponsivaService, DestinoFirmaArchivo, FolderConnection, OpcionesDestinoFirmaArchivo, RevisionFirmasArchivo } from '../../../services/cartas.service';
import { CartaResponsiva } from '../../../models/cartas.model';
import { DialogService } from '../../services/dialog.service';

@Component({
  selector: 'app-subir-carta-firmada', standalone: true,
  templateUrl: './subir-carta-firmada.component.html', styleUrl: './subir-carta-firmada.component.css'
})
export class SubirCartaFirmadaComponent {
  private static siguienteId = 0;
  readonly idInstancia = `carta-firmada-${SubirCartaFirmadaComponent.siguienteId++}`;
  @Input() disabled = false;
  @Input() contexto = '';
  @Input() cartaId?: number;
  @Input() payroll?: string | number;
  @Output() guardado = new EventEmitter<RevisionFirmasArchivo | CartaResponsiva>();
  @ViewChild('ventana', { static: true }) ventana!: ElementRef<HTMLDialogElement>;
  @ViewChild('entrada', { static: true }) entrada!: ElementRef<HTMLInputElement>;
  private readonly cartas = inject(CartaResponsivaService);
  private readonly dialogs = inject(DialogService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly cd = inject(ChangeDetectorRef);
  private consulta?: Subscription;
  configuracion: CarpetaFirmasArchivo | null = null;
  destinos: DestinoFirmaArchivo[] = [];
  destinoSeleccionado = '';
  carpetaPadre: string | null = null;
  maxFileBytes = 0;
  archivo: File | null = null;
  cargando = false;
  probandoConexion = false;
  subiendo = false;
  error = '';

  get cargaDirecta(): boolean { return this.cartaId !== undefined; }
  get cargaHabilitada(): boolean { return !!this.configuracion?.enabled; }
  get carpetaActual(): string {
    return this.configuracion && this.destinoSeleccionado
      ? `${this.configuracion.folder}${this.configuracion.folder.endsWith('\\') ? '' : '\\'}${this.destinoSeleccionado}`
      : this.configuracion?.folder ?? '';
  }

  abrir(): void {
    if (this.disabled || this.subiendo) return;
    this.archivo = null; this.entrada.nativeElement.value = '';
    this.ventana.nativeElement.showModal();
    if (this.cargaDirecta) this.cargarDestinos(); else this.cargarCarpeta();
  }
  cargarCarpeta(): void {
    this.consulta?.unsubscribe();
    this.configuracion = null; this.destinos = []; this.maxFileBytes = 0; this.error = ''; this.cargando = true;
    this.consulta = this.cartas.carpetaFirmasArchivo().pipe(timeout(15000), takeUntilDestroyed(this.destroyRef),
      finalize(() => { this.cargando = false; this.cd.markForCheck(); })).subscribe({
      next: r => { if (r.success && r.data) { this.configuracion = r.data; this.maxFileBytes = r.data.maxFileBytes; } else this.error = r.error ?? 'No se pudo consultar la carpeta.'; },
      error: e => { this.error = e.error?.error ?? 'No se pudo consultar la carpeta configurada.'; }
    });
  }
  cargarDestinos(relativePath = ''): void {
    this.consulta?.unsubscribe();
    this.configuracion = null; this.destinos = []; this.destinoSeleccionado = relativePath; this.carpetaPadre = null; this.maxFileBytes = 0; this.error = ''; this.cargando = true;
    this.consulta = this.cartas.destinosFirmaArchivo(relativePath).pipe(timeout(30000), takeUntilDestroyed(this.destroyRef),
      finalize(() => { this.cargando = false; this.cd.markForCheck(); })).subscribe({
      next: r => {
        const options: OpcionesDestinoFirmaArchivo | undefined = r.data;
        if (r.success && options) {
          this.configuracion = { folder: options.root, enabled: options.enabled, maxFileBytes: options.maxFileBytes };
          this.destinos = options.folders;
          this.destinoSeleccionado = options.current;
          this.carpetaPadre = options.parent;
          this.maxFileBytes = options.maxFileBytes;
        } else this.error = r.error ?? 'No se pudieron consultar las carpetas destino.';
      },
      error: e => { this.error = e.error?.error ?? 'No se pudieron consultar las carpetas destino.'; }
    });
  }
  navegarDestino(relativePath: string | null): void { this.cargarDestinos(relativePath ?? ''); }
  probarConexion(): void {
    if (this.probandoConexion || this.cargando || this.subiendo || !this.configuracion) return;
    this.probandoConexion = true;
    this.consulta = this.cartas.probarConexionCarpeta().pipe(timeout(30000), takeUntilDestroyed(this.destroyRef),
      finalize(() => { this.probandoConexion = false; this.cd.markForCheck(); })).subscribe({
      next: response => {
        const resultado: FolderConnection | undefined = response.data;
        const conectado = response.success && resultado?.connected === true;
        const message = response.success && resultado
          ? `${resultado.message} Ruta probada: ${resultado.folder}`
          : response.error ?? 'No se recibió el resultado de la prueba.';
        void this.dialogs.alert(message, conectado ? 'Conexión confirmada' : 'No se pudo conectar', conectado ? 'success' : 'error');
      },
      error: e => {
        const message = e.name === 'TimeoutError'
          ? 'La prueba tardó demasiado. Revisa si el servidor responde y si tiene acceso a la carpeta compartida.'
          : e.error?.error ?? 'No se pudo comunicar con el servidor para probar la carpeta.';
        void this.dialogs.alert(message, 'Error al probar la conexión', 'error');
      }
    });
  }
  cerrar(): void {
    if (this.subiendo) return;
    this.consulta?.unsubscribe(); this.ventana.nativeElement.close();
  }
  elegirArchivo(): void {
    if (this.subiendo || this.cargando || !this.cargaHabilitada) return;
    const input = this.entrada.nativeElement;
    input.value = '';
    try {
      if (typeof input.showPicker === 'function') input.showPicker();
      else input.click();
    } catch {
      input.click();
    }
  }
  seleccionar(event: Event): void {
    this.archivo = null; this.error = '';
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    if (!file || this.maxFileBytes <= 0) return;
    if (!/\.pdf$/i.test(file.name) || file.size < 10 || file.size > this.maxFileBytes) {
      this.error = `Selecciona un PDF con contenido de hasta ${this.maxFileBytes / 1024 / 1024} MB.`;
      input.value = ''; return;
    }
    this.archivo = file;
  }
  guardar(): void {
    if (this.subiendo || this.cargando || !this.archivo || !this.cargaHabilitada) return;
    this.subiendo = true; this.error = '';
    const payroll = this.payroll === undefined ? undefined : String(this.payroll);
    this.cartas.subirFirmaArchivo(this.archivo, this.cartaId, payroll, this.cargaDirecta ? this.destinoSeleccionado : undefined).pipe(timeout(120000), takeUntilDestroyed(this.destroyRef),
      finalize(() => { this.subiendo = false; this.cd.markForCheck(); })).subscribe({
      next: r => {
        if (!r.success || !r.data) { this.error = r.error ?? 'No se recibió el resultado de la revisión.'; return; }
        this.ventana.nativeElement.close(); this.guardado.emit(r.data.carta ?? r.data.revision!);
      },
      error: e => { this.error = e.status === 413 ? 'El archivo supera el tamaño permitido por el servidor.'
        : e.error?.error ?? 'Movimiento no realizado. Revisa la conexión y vuelve a intentarlo.'; }
    });
  }
}
