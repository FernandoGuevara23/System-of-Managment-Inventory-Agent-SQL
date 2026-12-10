import { ChangeDetectorRef, Component, DestroyRef, ElementRef, Input, ViewChild, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { finalize, timeout } from 'rxjs';
import { ReportesService } from '../../../services/reportes.service';

@Component({
  selector: 'app-reporte-columnas', standalone: true,
  templateUrl: './reporte-columnas.component.html', styleUrl: './reporte-columnas.component.css'
})
export class ReporteColumnasComponent {
  @Input({ required: true }) tipo!: 'scrap' | 'donaciones' | 'produccion' | 'ventas';
  @Input({ required: true }) ids: number[] = [];
  @Input() orden = 0;
  @Input() mostrarBoton = true;
  @ViewChild('selector', { static: true }) selector!: ElementRef<HTMLDialogElement>;
  private readonly reportes = inject(ReportesService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly cd = inject(ChangeDetectorRef);
  readonly campos = [
    { key: 'Service_Tag', label: 'Service Tag' }, { key: 'Hostname', label: 'Hostname' },
    { key: 'IMEI', label: 'IMEI' }, { key: 'MAC', label: 'MAC' },
    { key: 'Nombre_Empleado_Anterior', label: 'Empleado anterior' }, { key: 'Payroll_Anterior', label: 'Payroll anterior' },
    { key: 'Marca', label: 'Marca' }, { key: 'Modelo', label: 'Modelo' }, { key: 'Numero_Telefono', label: 'Número de teléfono' }
  ];
  seleccion = new Set(this.campos.map(c => c.key));
  generando = false;
  error = '';
  abrir(): void { this.error = ''; this.selector.nativeElement.showModal(); }
  cerrar(): void { if (!this.generando) this.selector.nativeElement.close(); }
  cambiar(key: string, event: Event): void {
    const next = new Set(this.seleccion);
    if ((event.target as HTMLInputElement).checked) next.add(key); else next.delete(key);
    this.seleccion = next;
  }
  limpiar(): void { this.seleccion = new Set<string>(); }
  todas(): void { this.seleccion = new Set(this.campos.map(c => c.key)); }
  descargar(): void {
    if (this.generando || !this.seleccion.size || !this.ids.length) return;
    this.generando = true; this.error = '';
    const fields = this.campos.filter(c => this.seleccion.has(c.key)).map(c => c.key);
    this.reportes.descargarHistorial(this.tipo, this.ids, fields).pipe(
      timeout(90000), takeUntilDestroyed(this.destroyRef),
      finalize(() => { this.generando = false; if (!this.destroyRef.destroyed) this.cd.markForCheck(); })
    ).subscribe({
      next: blob => {
        const url = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = url; link.download = `reporte_${this.tipo}_orden_${this.orden}.pdf`;
        link.click(); setTimeout(() => URL.revokeObjectURL(url), 1000);
        this.selector.nativeElement.close();
      },
      error: async response => {
        let message = 'No se pudo generar el PDF. Vuelve a intentarlo.';
        if (response.error instanceof Blob) {
          try { message = JSON.parse(await response.error.text()).error || message; } catch { }
        } else if (response.error?.error) message = response.error.error;
        if (!this.destroyRef.destroyed) { this.error = message; this.cd.markForCheck(); }
      }
    });
  }
}
