import { AfterViewInit, ChangeDetectorRef, Component, DestroyRef, ElementRef, EventEmitter, Input, OnInit, Output, ViewChild, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { timeout } from 'rxjs';
import { EmpleadosComponent } from '../../../modules/usuarios/pages/empleados/empleados.component';
import { EquiposComponent } from '../../../modules/usuarios/pages/equipos/equipos.component';
import { LineasComponent } from '../../../modules/usuarios/pages/lineas/lineas.component';
import { CartaParticipantesComponent } from '../../../modules/usuarios/pages/cartas/carta-participantes.component';
import { CartaResponsiva } from '../../../models/cartas.model';
import { CartaResponsivaService } from '../../../services/cartas.service';
import { DialogService } from '../../services/dialog.service';
import { DialogHostComponent } from '../dialog-host/dialog-host.component';
import { EmailSendingComponent } from '../email-sending/email-sending.component';

export interface DashboardOperacion {
  titulo: string;
  modulo: 'empleados' | 'equipos' | 'lineas' | 'cartas';
  accion: string;
  registro: string;
}

@Component({
  selector: 'app-dashboard-operacion', standalone: true,
  imports: [EmpleadosComponent, EquiposComponent, LineasComponent, CartaParticipantesComponent, DialogHostComponent, EmailSendingComponent],
  // Confirmations must be descendants of the native modal; the global host is inert.
  providers: [DialogService],
  templateUrl: './dashboard-operacion.component.html',
  styleUrl: './dashboard-operacion.component.css'
})
export class DashboardOperacionComponent implements OnInit, AfterViewInit {
  @Input({ required: true }) operacion!: DashboardOperacion;
  @Output() cerrado = new EventEmitter<void>();
  @Output() guardado = new EventEmitter<string>();
  @Output() actualizado = new EventEmitter<void>();
  @ViewChild('ventana', { static: true }) ventana!: ElementRef<HTMLDialogElement>;
  @ViewChild(EmpleadosComponent) empleados?: EmpleadosComponent;
  @ViewChild(EquiposComponent) equipos?: EquiposComponent;
  @ViewChild(LineasComponent) lineas?: LineasComponent;
  readonly dialogs = inject(DialogService);
  private readonly cartas = inject(CartaResponsivaService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly cd = inject(ChangeDetectorRef);
  carta: CartaResponsiva | null = null;
  cargando = false;
  error = '';
  cartaOcupada = false;
  ventanaLista = false;
  private cerrando = false;
  get ocupado(): boolean {
    return !!(this.empleados?.ocupadoDashboard || this.equipos?.ocupadoDashboard || this.lineas?.ocupadoDashboard || this.cartaOcupada);
  }
  get textoGuardar(): string {
    if (this.ocupado) return 'Guardando…';
    switch (this.operacion.accion) {
      case 'reasignar': return 'Confirmar reasignación';
      case 'stock': return 'Regresar a stock';
      case 'cambio': return 'Transferir línea';
      case 'editar': return 'Guardar cambios';
      default: return 'Guardar';
    }
  }
  get puedeGuardar(): boolean {
    if (!this.ventanaLista || this.ocupado || this.dialogs.currentDialog()) return false;
    switch (this.operacion.modulo) {
      case 'empleados':
        return !!this.empleados && !this.empleados.cargandoDashboard
          && (this.operacion.accion === 'crear' ? this.empleados.mostrarFormulario : this.empleados.editandoEmpleado);
      case 'equipos': {
        const equipos = this.equipos;
        if (!equipos || equipos.cargandoDashboard) return false;
        if (this.operacion.accion === 'stock') return !!equipos.equipoSeleccionado && equipos.puedeRegresarStock(equipos.equipoSeleccionado);
        if (this.operacion.accion === 'reasignar') {
          const reasignacion = equipos.reasignacionDashboard;
          return !!reasignacion && !reasignacion.cargando && !reasignacion.cargandoCarta
            && !reasignacion.errorCargaCarta && reasignacion.empleadoSeleccionado !== null
            && !!reasignacion.equipoSeleccionado;
        }
        return this.operacion.accion === 'crear' ? equipos.mostrarFormulario : equipos.editandoEquipo;
      }
      case 'lineas': {
        const lineas = this.lineas;
        if (!lineas || lineas.cargandoDashboard) return false;
        if (this.operacion.accion === 'cambio') return !!lineas.lineaOrigen && !!lineas.equipoDestino
          && !lineas.equipoDestino.Tiene_Datos_Linea && lineas.equipoDestino.Service_Tag !== lineas.lineaOrigen.Service_Tag
          && !lineas.buscandoCambio && !lineas.buscandoEquipos;
        return this.operacion.accion === 'crear' ? lineas.mostrarFormulario
          : lineas.editandoEnSlide && !!lineas.lineaSeleccionada?.Equipo_En_Inventario;
      }
      default: return false;
    }
  }
  guardarMovimiento(): void {
    if (!this.puedeGuardar) return;
    switch (this.operacion.modulo) {
      case 'empleados':
        if (this.operacion.accion === 'crear') this.empleados?.guardarEmpleado();
        if (this.operacion.accion === 'editar') this.empleados?.guardarEdicionEmpleado();
        break;
      case 'equipos':
        if (this.operacion.accion === 'crear') this.equipos?.guardarEquipo();
        if (this.operacion.accion === 'editar') this.equipos?.guardarEdicionEquipo();
        if (this.operacion.accion === 'reasignar') void this.equipos?.reasignacionDashboard?.guardar();
        if (this.operacion.accion === 'stock') void this.equipos?.regresarStock();
        break;
      case 'lineas':
        if (this.operacion.accion === 'crear' || this.operacion.accion === 'editar') this.lineas?.guardar();
        if (this.operacion.accion === 'cambio') this.lineas?.cambiarLinea();
        break;
    }
  }
  ngOnInit(): void { if (this.operacion.modulo === 'cartas') this.cargarCarta(); }
  ngAfterViewInit(): void {
    this.ventana.nativeElement.showModal();
    queueMicrotask(() => {
      if (this.destroyRef.destroyed) return;
      this.ventanaLista = true;
      this.cd.markForCheck();
    });
  }
  cargarCarta(): void {
    this.cargando = true; this.error = '';
    this.cartas.detalleParticipantes(Number(this.operacion.registro)).pipe(timeout(15000), takeUntilDestroyed(this.destroyRef)).subscribe({
      next: r => { this.cargando = false; if (r.success && r.data) this.carta = r.data; else this.error = r.error ?? 'No se pudo abrir la carta.'; this.cd.markForCheck(); },
      error: e => { this.cargando = false; this.error = e.error?.error ?? 'No se pudo cargar la carta. Intenta nuevamente.'; this.cd.markForCheck(); }
    });
  }
  actualizarCarta(carta: CartaResponsiva): void { this.carta = carta; this.actualizado.emit(); }
  completar(mensaje: string): void {
    this.ventana.nativeElement.close();
    this.guardado.emit(mensaje);
  }
  async cerrar(): Promise<void> {
    if (this.ocupado || this.cerrando || this.dialogs.currentDialog()) return;
    const cambios = this.empleados?.empleadoForm.dirty || this.empleados?.edicionEmpleadoForm.dirty
      || this.equipos?.equipoForm.dirty || this.equipos?.equipoEditForm.dirty || this.lineas?.lineaForm.dirty
      || !!this.lineas?.lineaOrigen || !!this.equipos?.reasignacionDashboard?.empleadoSeleccionado;
    this.cerrando = true;
    if (cambios && !await this.dialogs.confirm('Hay cambios sin guardar. ¿Quieres cerrar esta ventana?', 'Cerrar formulario', 'warning')) {
      this.cerrando = false; this.cd.markForCheck(); return;
    }
    if (this.destroyRef.destroyed) return;
    this.ventana.nativeElement.close();
    this.cerrado.emit();
  }
  escape(event: Event): void {
    if (this.dialogs.currentDialog()) {
      event.preventDefault(); event.stopPropagation(); this.dialogs.close(null);
    }
  }
}
