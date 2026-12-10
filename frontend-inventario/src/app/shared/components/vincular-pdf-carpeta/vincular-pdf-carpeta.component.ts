import { CommonModule } from '@angular/common';
import { ChangeDetectorRef, Component, DestroyRef, ElementRef, EventEmitter, Output, ViewChild, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subscription, finalize, timeout } from 'rxjs';
import { CartaParticipante, CartaResponsiva } from '../../../models/cartas.model';
import { CartaResponsivaService, PaginaPdfCarpeta, PdfCarpeta } from '../../../services/cartas.service';
import { SearchClearDirective } from '../../directives/search-clear.directive';

@Component({
  selector: 'app-vincular-pdf-carpeta', standalone: true,
  imports: [CommonModule, SearchClearDirective],
  templateUrl: './vincular-pdf-carpeta.component.html', styleUrl: './vincular-pdf-carpeta.component.css'
})
export class VincularPdfCarpetaComponent {
  @ViewChild('ventana', { static: true }) ventana!: ElementRef<HTMLDialogElement>;
  @ViewChild('buscador') buscador?: ElementRef<HTMLInputElement>;
  @Output() vinculado = new EventEmitter<CartaResponsiva>();
  @Output() ocupado = new EventEmitter<boolean>();
  private readonly service = inject(CartaResponsivaService);
  private readonly destroy = inject(DestroyRef);
  private readonly cd = inject(ChangeDetectorRef);
  private consulta?: Subscription;
  private timer?: ReturnType<typeof setTimeout>;
  private cartaId = 0;
  private payroll?: string;
  private ciclo = 1;
  private vinculoAnterior = '';
  abierto = false;
  destinatario = '';
  equipo = '';
  archivoActual = '';
  busqueda = '';
  pagina = 1;
  resultado: PaginaPdfCarpeta | null = null;
  seleccionado: PdfCarpeta | null = null;
  cargando = false;
  guardando = false;
  error = '';

  constructor() { this.destroy.onDestroy(() => { this.detenerConsulta(); this.ventana?.nativeElement.close(); }); }

  abrir(carta: CartaResponsiva, persona?: CartaParticipante): void {
    if (this.guardando || this.abierto) return;
    this.cartaId = carta.id; this.payroll = persona?.payroll; this.ciclo = persona?.ciclo ?? 1;
    const vinculo = persona ? persona.pdf_vinculado : carta.pdf_vinculado;
    this.vinculoAnterior = vinculo?.id ?? ''; this.archivoActual = vinculo?.nombre ?? '';
    this.destinatario = `${persona?.nombre ?? carta.nombre_titular} · Nómina ${persona?.payroll ?? carta.payroll_titular}`;
    this.equipo = `${carta.hostname || carta.datos_json?.['numero_telefono'] || carta.service_tag} · Service Tag ${carta.service_tag}`;
    this.busqueda = ''; this.pagina = 1; this.resultado = null; this.seleccionado = null;
    this.error = ''; this.abierto = true;
    this.cd.detectChanges(); this.ventana.nativeElement.showModal(); this.buscador?.nativeElement.focus();
    this.ocupado.emit(true); this.cargar();
  }

  cerrar(): void {
    if (this.guardando) return;
    this.detenerConsulta(); this.abierto = false; this.ventana.nativeElement.close(); this.ocupado.emit(false);
  }

  private detenerConsulta(): void { this.consulta?.unsubscribe(); if (this.timer) clearTimeout(this.timer); this.timer = undefined; }

  buscar(event: Event): void {
    this.busqueda = (event.target as HTMLInputElement).value; this.pagina = 1;
    this.seleccionado = null; this.detenerConsulta();
    this.timer = setTimeout(() => this.cargar(), 350);
  }

  cargar(refresh = false): void {
    if (!this.abierto || this.guardando) return;
    this.detenerConsulta(); this.cargando = true; this.error = '';
    this.consulta = this.service.buscarPdfCarpeta(this.busqueda, this.pagina, refresh).pipe(
      timeout(20000), takeUntilDestroyed(this.destroy), finalize(() => { this.cargando = false; this.cd.markForCheck(); })
    ).subscribe({
      next: response => {
        if (!response.success || !response.data) { this.error = response.error ?? 'No se pudo consultar la carpeta.'; return; }
        this.resultado = response.data; this.pagina = response.data.page;
        if (response.data.refreshing) this.timer = setTimeout(() => this.cargar(), 2000);
      },
      error: e => { this.error = e.error?.error ?? 'No se pudo consultar la carpeta. Puedes actualizar el listado.'; }
    });
  }

  actualizar(): void { this.seleccionado = null; this.cargar(true); }
  get paginas(): number { return Math.max(1, Math.ceil((this.resultado?.total ?? 0) / 25)); }
  cambiarPagina(delta: number): void {
    this.pagina = Math.max(1, Math.min(this.paginas, this.pagina + delta));
    this.seleccionado = null; this.cargar();
  }
  seleccionar(file: PdfCarpeta): void { if (this.guardando) return; this.seleccionado = file; }
  ver(file: PdfCarpeta): void {
    const ventana = window.open(this.service.urlPdfCarpeta(file.id), '_blank');
    if (ventana) ventana.opener = null;
    else this.error = 'Permite las ventanas emergentes para abrir el PDF y revisarlo.';
  }
  tamano(bytes: number): string { return bytes < 1024 * 1024 ? `${Math.ceil(bytes / 1024)} KB` : `${(bytes / 1024 / 1024).toFixed(1)} MB`; }

  guardar(): void {
    if (this.guardando || !this.seleccionado) return;
    this.detenerConsulta(); this.guardando = true; this.error = '';
    this.service.vincularPdfCarpeta(this.cartaId, this.seleccionado.id, this.payroll, this.ciclo, this.vinculoAnterior).pipe(
      timeout(60000), takeUntilDestroyed(this.destroy), finalize(() => { this.guardando = false; this.cd.markForCheck(); })
    ).subscribe({
      next: response => {
        if (!response.success || !response.data) { this.error = response.error ?? 'No se confirmó el vínculo.'; return; }
        this.guardando = false; this.cerrar(); this.vinculado.emit(response.data);
      },
      error: e => { this.error = e.error?.error ?? 'No se pudo confirmar el vínculo. Actualiza la carta antes de volver a intentarlo.'; }
    });
  }
}
