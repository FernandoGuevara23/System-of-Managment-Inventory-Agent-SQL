import { ChangeDetectorRef, Component, DestroyRef, ElementRef, ViewChild, effect, inject, untracked } from '@angular/core';
import { CommonModule } from '@angular/common';
import { DomSanitizer, SafeResourceUrl } from '@angular/platform-browser';
import { NavigationStart, Router } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subscription, finalize, timeout } from 'rxjs';
import { ContextoPdfUsuario, PdfUsuarioService, SolicitudPdfUsuario } from '../../../services/pdf-usuario.service';

@Component({
  selector: 'app-pdf-usuario', standalone: true, imports: [CommonModule],
  templateUrl: './pdf-usuario.component.html', styleUrl: './pdf-usuario.component.css'
})
export class PdfUsuarioComponent {
  readonly service = inject(PdfUsuarioService);
  private readonly cd = inject(ChangeDetectorRef);
  private readonly destroy = inject(DestroyRef);
  private readonly sanitizer = inject(DomSanitizer);
  private readonly router = inject(Router);
  @ViewChild('ventana', { static: true }) ventana!: ElementRef<HTMLDialogElement>;
  @ViewChild('entrada', { static: true }) entrada!: ElementRef<HTMLInputElement>;
  solicitud: SolicitudPdfUsuario | null = null;
  contexto: ContextoPdfUsuario | null = null;
  archivo: File | null = null;
  vistaPrevia: SafeResourceUrl | null = null;
  cargando = false;
  validando = false;
  guardando = false;
  error = '';
  aviso = '';
  private objectUrl: string | null = null;
  private consulta?: Subscription;
  private seleccion = 0;
  readonly ruta = '\\\\172.23.45.3\\departments\\IT-IR\\1020_IT_Acceptance_Letter\\ACC Signed';

  constructor() {
    effect(() => {
      const request = this.service.solicitud();
      untracked(() => {
        this.limpiar(); this.solicitud = request;
        if (!request) { this.ventana?.nativeElement.close(); this.cd.markForCheck(); return; }
        this.ventana.nativeElement.showModal();
        if (request.contexto) {
          this.contexto = request.contexto;
          if (request.archivoInicial) void this.cargarArchivo(request.archivoInicial);
        }
        else {
          if (request.archivoInicial) void this.cargarArchivo(request.archivoInicial);
          this.cargar(request);
        }
        this.cd.markForCheck();
      });
    });
    this.router.events.pipe(takeUntilDestroyed(this.destroy)).subscribe(event => {
      if (event instanceof NavigationStart) this.service.cerrar();
    });
    this.destroy.onDestroy(() => { this.limpiar(); this.service.cerrar(); });
  }

  get soloConsulta(): boolean { return !!this.solicitud?.consulta || (!!this.contexto && !this.contexto.puedeConfirmar); }
  get ocupado(): boolean { return this.cargando || this.validando || this.guardando; }

  private cargar(request: SolicitudPdfUsuario): void {
    this.cargando = true;
    this.consulta = this.service.contexto(request.id, request.payroll, request.ciclo)
      .pipe(timeout(15000), takeUntilDestroyed(this.destroy), finalize(() => { this.cargando = false; this.cd.markForCheck(); }))
      .subscribe({ next: result => {
        if (result.success && result.data) {
          this.contexto = result.data;
        }
        else this.error = result.error ?? 'No se pudo consultar la carta.';
      }, error: error => { this.error = error.error?.error ?? 'No se pudo consultar la carta. Cierra e inténtalo nuevamente.'; } });
  }

  elegir(): void {
    if (this.ocupado || !this.contexto) return;
    this.entrada.nativeElement.value = '';
    // A native picker opened synchronously by the click works over HTTP.
    this.entrada.nativeElement.click();
  }

  async seleccionar(event: Event): Promise<void> {
    const file = (event.target as HTMLInputElement).files?.[0];
    if (!file || this.guardando) return;
    await this.cargarArchivo(file);
  }

  private async cargarArchivo(file: File): Promise<void> {
    const selection = ++this.seleccion;
    this.liberarPdf(); this.error = ''; this.aviso = '';
    if (!/\.pdf$/i.test(file.name) || file.size < 10 || file.size > 250 * 1024 * 1024) {
      this.error = 'Selecciona un PDF con contenido, de hasta 250 MB.'; this.cd.markForCheck(); return;
    }
    this.archivo = file;
    this.validando = true;
    try {
      const [header, tail] = await Promise.all([file.slice(0, 5).text(), file.slice(Math.max(0, file.size - 2048)).text()]);
      if (selection !== this.seleccion || this.destroy.destroyed) return;
      if (header !== '%PDF-' || !tail.includes('%%EOF')) throw new Error('El archivo no parece un PDF completo. Selecciona el documento correcto.');
      this.objectUrl = URL.createObjectURL(file.slice(0, file.size, 'application/pdf'));
      this.vistaPrevia = this.sanitizer.bypassSecurityTrustResourceUrl(this.objectUrl);
      if (this.contexto?.referencia && file.name !== this.contexto.referencia.nombre)
        this.aviso = this.soloConsulta ? 'El nombre difiere del registrado. Revisa el contenido; esta consulta no cambia la referencia ni la firma.'
          : 'El nombre difiere del registrado. Al confirmar se conservará la referencia anterior en el historial.';
    } catch (error) {
      if (selection === this.seleccion) {
        this.archivo = null;
        this.error = error instanceof Error ? error.message : 'No se pudo leer el PDF desde tu computadora.';
      }
    } finally {
      if (selection === this.seleccion) { this.validando = false; this.cd.markForCheck(); }
    }
  }

  guardar(): void {
    if (this.ocupado || this.soloConsulta || !this.archivo || !this.contexto) return;
    this.guardando = true; this.error = '';
    this.consulta = this.service.confirmar(this.contexto, this.archivo)
      .pipe(timeout(30000), takeUntilDestroyed(this.destroy), finalize(() => { this.guardando = false; this.cd.markForCheck(); }))
      .subscribe({ next: result => {
        if (result.success && result.data) this.service.cerrar(result.data);
        else this.error = result.error ?? 'Movimiento no realizado.';
      }, error: error => {
        this.error = error.error?.error ?? 'No se pudo confirmar el movimiento. Cierra y actualiza la carta antes de intentarlo otra vez.';
      } });
  }

  cerrar(): void { if (!this.guardando) this.service.cerrar(); }
  private liberarPdf(): void {
    if (this.objectUrl) URL.revokeObjectURL(this.objectUrl);
    this.objectUrl = null; this.vistaPrevia = null; this.archivo = null;
  }
  private limpiar(): void {
    this.consulta?.unsubscribe(); ++this.seleccion; this.liberarPdf();
    this.contexto = null; this.cargando = false; this.validando = false;
    this.guardando = false; this.error = ''; this.aviso = '';
    if (this.entrada) this.entrada.nativeElement.value = '';
  }
}
