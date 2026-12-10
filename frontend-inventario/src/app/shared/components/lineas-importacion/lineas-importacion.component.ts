import { CommonModule } from '@angular/common';
import { ChangeDetectorRef, Component, DestroyRef, ElementRef, EventEmitter, Output, ViewChild, inject } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { finalize, Subscription, timeout } from 'rxjs';
import { AccionImportacionLinea, FilaImportacionLinea, LineasService, VistaPreviaLineas } from '../../../services/lineas.service';
import { SearchClearDirective } from '../../directives/search-clear.directive';

type Filtro = 'CAMBIOS' | AccionImportacionLinea;

@Component({
  selector: 'app-lineas-importacion',
  standalone: true,
  imports: [CommonModule, FormsModule, SearchClearDirective],
  templateUrl: './lineas-importacion.component.html',
  styleUrl: './lineas-importacion.component.css'
})
export class LineasImportacionComponent {
  @Output() importado = new EventEmitter<void>();
  @ViewChild('ventana', { static: true }) ventana!: ElementRef<HTMLDialogElement>;
  private readonly lineas = inject(LineasService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly cd = inject(ChangeDetectorRef);
  private consulta?: Subscription;
  archivo: File | null = null;
  vista: VistaPreviaLineas | null = null;
  analizando = false;
  confirmando = false;
  error = '';
  filtro: Filtro = 'CAMBIOS';
  busqueda = '';
  pagina = 1;
  readonly porPagina = 50;

  get filasFiltradas(): FilaImportacionLinea[] {
    const q = this.busqueda.trim().toLocaleLowerCase();
    return (this.vista?.filas ?? []).filter(fila =>
      (this.filtro === 'CAMBIOS' ? fila.accion !== 'SIN_CAMBIOS' : fila.accion === this.filtro) &&
      (!q || [fila.fila, fila.account, fila.telefono, fila.empleado, fila.payroll, fila.detalle]
        .join(' ').toLocaleLowerCase().includes(q)));
  }
  get paginas(): number { return Math.max(1, Math.ceil(this.filasFiltradas.length / this.porPagina)); }
  get filasVisibles(): FilaImportacionLinea[] { return this.filasFiltradas.slice((this.pagina - 1) * this.porPagina, this.pagina * this.porPagina); }
  get puedeConfirmar(): boolean {
    return !!this.archivo && !!this.vista?.confirmacion && !!this.vista?.puede_confirmar &&
      !this.vista.confirmado && this.vista.resumen.conflictos === 0 && !this.analizando && !this.confirmando;
  }

  abrir(): void {
    if (this.confirmando || this.analizando) return;
    const volverARevision = this.ventana.nativeElement.open;
    if (volverARevision) this.ventana.nativeElement.close();

    // Use the same direct picker flow as employee imports, before opening a modal.
    const input = document.createElement('input');
    input.type = 'file';
    input.accept = '.xlsx,.xls';
    input.addEventListener('change', event => this.seleccionar(event), { once: true });
    input.addEventListener('cancel', () => {
      if (volverARevision && !this.destroyRef.destroyed && !this.ventana.nativeElement.open) {
        this.ventana.nativeElement.showModal();
        this.cd.markForCheck();
      }
    }, { once: true });
    input.click();
  }
  cerrar(): void {
    if (this.confirmando) return;
    this.consulta?.unsubscribe();
    this.ventana.nativeElement.close();
  }
  seleccionar(event: Event): void {
    if (this.destroyRef.destroyed || this.confirmando || this.analizando) return;
    const input = event.target as HTMLInputElement;
    const archivo = input.files?.[0];
    if (!archivo) return;
    this.consulta?.unsubscribe();
    this.error = ''; this.vista = null; this.archivo = null;
    this.filtro = 'CAMBIOS'; this.busqueda = ''; this.pagina = 1;
    if (!this.ventana.nativeElement.open) this.ventana.nativeElement.showModal();
    this.cd.markForCheck();
    if (!/\.(xlsx|xls)$/i.test(archivo.name)) { this.error = 'Selecciona un archivo Excel .xlsx o .xls.'; return; }
    if (archivo.size === 0 || archivo.size > 20 * 1024 * 1024) {
      this.error = 'El archivo debe contener datos y pesar como máximo 20 MB.'; return;
    }
    this.archivo = archivo;
    this.previsualizar();
  }
  previsualizar(): void {
    if (!this.archivo || this.confirmando || this.analizando) return;
    this.vista = null; this.error = ''; this.analizando = true;
    this.filtro = 'CAMBIOS'; this.busqueda = ''; this.pagina = 1;
    this.consulta = this.lineas.previsualizarExcel(this.archivo).pipe(
      timeout(90000), takeUntilDestroyed(this.destroyRef),
      finalize(() => { this.analizando = false; this.cd.markForCheck(); })
    ).subscribe({
      next: vista => {
        if (!vista.success) { this.error = vista.error ?? 'No se pudo revisar el archivo.'; return; }
        this.vista = vista;
      },
      error: respuesta => {
        this.error = respuesta.error?.error ?? (respuesta.name === 'TimeoutError'
          ? 'La revisión tardó demasiado. Vuelve a generar la vista previa.'
          : 'No se pudo revisar el Excel. Comprueba el archivo e inténtalo nuevamente.');
      }
    });
  }
  confirmar(): void {
    if (!this.puedeConfirmar || !this.archivo || !this.vista?.confirmacion) return;
    const archivo = this.archivo;
    const token = this.vista.confirmacion;
    this.confirmando = true; this.error = '';
    this.consulta = this.lineas.confirmarExcel(archivo, token).pipe(
      timeout(120000), takeUntilDestroyed(this.destroyRef),
      finalize(() => { this.confirmando = false; this.cd.markForCheck(); })
    ).subscribe({
      next: resultado => {
        if (!resultado.success || !resultado.confirmado) {
          this.invalidarConfirmacion();
          this.error = resultado.error ?? 'No se pudo confirmar la importación. Actualiza la vista previa.';
          return;
        }
        this.vista = resultado; this.filtro = 'CAMBIOS'; this.busqueda = ''; this.pagina = 1;
        this.importado.emit();
      },
      error: respuesta => {
        this.invalidarConfirmacion();
        this.error = respuesta.name === 'TimeoutError' || respuesta.status === 0
          ? 'No se pudo confirmar la respuesta del servidor. Actualiza la vista previa para comprobar qué se guardó antes de volver a importar.'
          : (respuesta.error?.error ?? 'No se pudo importar. Actualiza la vista previa antes de continuar.');
      }
    });
  }
  private invalidarConfirmacion(): void {
    if (this.vista) this.vista = { ...this.vista, confirmacion: null, puede_confirmar: false };
  }
  filtrar(filtro: Filtro): void { this.filtro = filtro; this.pagina = 1; }
  buscar(): void { this.pagina = 1; }
  cambiarPagina(delta: number): void { this.pagina = Math.min(this.paginas, Math.max(1, this.pagina + delta)); }
  etiqueta(accion: AccionImportacionLinea): string {
    switch (accion) {
      case 'NUEVA': return this.vista?.confirmado ? 'Agregada' : 'Nueva';
      case 'ACTUALIZAR': return this.vista?.confirmado ? 'Actualizada' : 'Cambiar importe';
      case 'SIN_CAMBIOS': return 'Sin cambios';
      default: return 'Revisar';
    }
  }
}
