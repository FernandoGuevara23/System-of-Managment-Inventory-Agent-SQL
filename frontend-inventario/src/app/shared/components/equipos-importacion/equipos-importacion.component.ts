import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ChangeDetectorRef, Component, DestroyRef, ElementRef, EventEmitter, Output, ViewChild, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subscription, finalize, timeout } from 'rxjs';
import { EquiposService, VistaPreviaEquipos, TipoImportacionEquipo, SeleccionTipoExcel, EquipoImportacion } from '../../../services/equipos.service';

@Component({
  selector: 'app-equipos-importacion', standalone: true, imports: [CommonModule, FormsModule],
  templateUrl: './equipos-importacion.component.html', styleUrl: './equipos-importacion.component.css'
})
export class EquiposImportacionComponent {
  @ViewChild('ventana', { static: true }) ventana!: ElementRef<HTMLDialogElement>;
  @Output() importado = new EventEmitter<string>();
  @Output() ocupado = new EventEmitter<boolean>();
  private service = inject(EquiposService);
  private destroy = inject(DestroyRef);
  private cd = inject(ChangeDetectorRef);
  private consulta?: Subscription;
  archivo: File | null = null;
  vista: VistaPreviaEquipos | null = null;
  analizando = false;
  confirmando = false;
  confirmado = false;
  error = '';
  mensaje = '';
  pagina = 1;
  seccion: 'equipos' | 'tipos' = 'equipos';
  busquedaEquipos = '';
  paginaEquipos = 1;
  porPaginaEquipos = 25;
  incluirPayrollInexistente = false;
  equiposFiltrados: EquipoImportacion[] = [];
  selecciones = new Map<string, number>();
  cambiosPendientes = false;
  get conflictos(): number { return this.vista?.tipos.filter(t => t.accion === 'CONFLICTO').length ?? 0; }
  get equiposPayrollInexistente(): number { return this.vista?.detalle_equipos.filter(e => e.payroll_no_encontrado).length ?? 0; }
  get paginas(): number { return Math.max(1, Math.ceil((this.vista?.tipos.length ?? 0) / 25)); }
  get tiposVisibles() { return this.vista?.tipos.slice((this.pagina - 1) * 25, this.pagina * 25) ?? []; }
  get paginasEquipos(): number { return Math.max(1, Math.ceil(this.equiposFiltrados.length / this.porPaginaEquipos)); }
  get equiposVisibles(): EquipoImportacion[] {
    return this.equiposFiltrados.slice((this.paginaEquipos - 1) * this.porPaginaEquipos, this.paginaEquipos * this.porPaginaEquipos);
  }
  filtrarEquipos(): void {
    const normalizar = (value: string) => value.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLocaleLowerCase();
    const terminos = normalizar(this.busquedaEquipos.trim()).split(/\s+/).filter(Boolean);
    this.equiposFiltrados = (this.vista?.detalle_equipos ?? []).filter(e => {
      const texto = normalizar([e.service_tag, e.hostname, e.categoria, e.tipo, e.empleado, e.payroll_excel, e.estado].join(' '));
      return terminos.every(termino => texto.includes(termino));
    });
    this.paginaEquipos = 1;
  }
  get puedeConfirmar(): boolean { return !!this.vista?.puede_confirmar && !this.cambiosPendientes && !this.analizando && !this.confirmando && !this.confirmado; }
  private resoluciones(): SeleccionTipoExcel[] { return [...this.selecciones].map(([origen, tipo_id]) => ({ origen, tipo_id })); }
  elegirTipo(tipo: TipoImportacionEquipo, id: number): void {
    if (this.analizando || this.confirmando || this.confirmado) return;
    if (id > 0) this.selecciones.set(tipo.clave, id); else this.selecciones.delete(tipo.clave);
    this.cambiosPendientes = true; this.error = ''; this.bloquear();
  }
  seleccionarOpcionPayroll(incluir: boolean): void {
    if (this.analizando || this.confirmando || this.confirmado) return;
    this.incluirPayrollInexistente = incluir;
    this.cambiosPendientes = true; this.error = ''; this.bloquear();
  }
  seleccionNoDisponible(clave: string): boolean {
    const id = this.selecciones.get(clave);
    return !!id && !this.vista?.catalogo.some(t => t.id === id);
  }
  constructor() { this.destroy.onDestroy(() => { this.consulta?.unsubscribe(); this.ventana?.nativeElement.close(); }); }
  abrir(archivo: File): void {
    if (this.confirmando) return;
    this.consulta?.unsubscribe(); this.archivo = archivo; this.confirmado = false; this.mensaje = '';
    this.selecciones.clear(); this.cambiosPendientes = false; this.vista = null;
    this.incluirPayrollInexistente = false;
    this.seccion = 'equipos'; this.busquedaEquipos = ''; this.equiposFiltrados = []; this.paginaEquipos = 1;
    if (!this.ventana.nativeElement.open) this.ventana.nativeElement.showModal();
    this.revisar();
  }
  cerrar(): void {
    if (this.confirmando) return;
    this.consulta?.unsubscribe(); this.ventana.nativeElement.close(); this.ocupado.emit(false);
  }
  revisar(): void {
    if (!this.archivo || this.confirmando || this.confirmado) return;
    this.consulta?.unsubscribe(); this.bloquear(); this.error = ''; this.pagina = 1;
    if (!/\.(xlsx|xls)$/i.test(this.archivo.name) || !this.archivo.size || this.archivo.size > 20 * 1024 * 1024) {
      this.error = 'Selecciona un Excel .xlsx o .xls con datos y de hasta 20 MB.'; return;
    }
    this.analizando = true; this.ocupado.emit(true);
    this.consulta = this.service.previsualizarExcel(this.archivo, this.resoluciones(), this.incluirPayrollInexistente).pipe(timeout(120000), takeUntilDestroyed(this.destroy),
      finalize(() => { this.analizando = false; this.ocupado.emit(false); this.cd.markForCheck(); })
    ).subscribe({
      next: response => {
        if (response.success && response.data) {
          this.vista = response.data; this.cambiosPendientes = false; this.filtrarEquipos();
          if (this.vista.puede_confirmar) this.seccion = 'equipos';
        } else this.error = response.error ?? 'No se pudo revisar el Excel.';
      },
      error: e => { this.error = e.error?.error ?? 'No se pudo completar la revisión. Inténtalo de nuevo.'; }
    });
  }
  confirmar(): void {
    if (!this.archivo || !this.puedeConfirmar) return;
    this.confirmando = true; this.error = ''; this.ocupado.emit(true);
    this.consulta = this.service.CargarExcel(this.archivo, this.resoluciones(), this.incluirPayrollInexistente).pipe(timeout(180000), takeUntilDestroyed(this.destroy),
      finalize(() => { this.confirmando = false; this.ocupado.emit(false); this.cd.markForCheck(); })
    ).subscribe({
      next: response => {
        if (!response.success || !response.confirmado) { this.bloquear(); this.error = response.error ?? 'No se confirmó la importación. Revisa nuevamente.'; return; }
        this.confirmado = true; this.mensaje = response.message ?? 'Importación completada.';
        if (response.data) { this.vista = response.data; this.filtrarEquipos(); }
        this.importado.emit(this.mensaje);
      },
      error: e => {
        if (e.error?.data) { this.vista = e.error.data; this.filtrarEquipos(); }
        this.bloquear();
        this.error = e.name === 'TimeoutError' || e.status === 0
          ? 'No se recibió la confirmación del servidor. Revisa nuevamente para comprobar qué se guardó antes de reintentar.'
          : e.error?.error ?? 'No se pudo importar. Revisa nuevamente el archivo.';
      }
    });
  }
  private bloquear(): void { if (this.vista) this.vista = { ...this.vista, puede_confirmar: false }; }
}
