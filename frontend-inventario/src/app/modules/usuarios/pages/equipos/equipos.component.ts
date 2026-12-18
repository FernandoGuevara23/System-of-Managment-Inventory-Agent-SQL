import { CartaResumenPersonasComponent } from '../../../../shared/components/carta-resumen-personas/carta-resumen-personas.component';
import { ChangeDetectorRef, Component, inject, DestroyRef, EventEmitter, Input, OnInit, Output, ViewChild } from '@angular/core';
import { CommonModule, Location } from '@angular/common';
import { FormBuilder, FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { debounceTime, finalize, map } from 'rxjs';
import { EmpleadosService } from '../../../../services/empleados.service';
import { EquiposService } from '../../../../services/equipos.service';
import { TiposEquipoService } from '../../../../services/tipos_equipo.service';
import { Empleado } from '../../../../models/empleados.model';
import { CAMPOS_TEXTO_EQUIPO, Equipo } from '../../../../models/equipos.model';
import { MovimientoEquipo } from '../../../../models/equipos.model';
import { TipoEquipo } from '../../../../models/tipos_equipo.models';
import { ProyectosService } from '../../../../services/proyectos.service';
import { Proyecto } from '../../../../models/proyecto.model';
import { AlertComponent } from '../../../../shared/components/alert/alert.component';
import type { AlertType } from '../../../../shared/components/alert/alert.component';
import { ReasignarEquipoComponent } from '../reasignar-equipo/reasignar-equipo.component';
import { ScrapService } from '../../../../services/scrap.service';
import { DonacionesService } from '../../../../services/donaciones.service';
import { ProduccionService } from '../../../../services/produccion.service';
import { VentasService } from '../../../../services/ventas.service';
import { CartaGeneracionComponent } from '../cartas/carta-generacion.component';
import { CartaResponsiva, CartaTipo } from '../../../../models/cartas.model';
import { CartaResponsivaService } from '../../../../services/cartas.service';
import { DialogService } from '../../../../shared/services/dialog.service';

import { NgIconComponent, provideIcons } from '@ng-icons/core';
import { aspectsEdit } from '@ng-icons/ux-aspects';
import { remixImageUploadLine, remixUserSharedLine, remixArrowGoBackLine } from '@ng-icons/remixicon';
import { fluentPeopleEditFilled } from '@ng-icons/fluent-ui/filled';
import { phosphorArrowsLeftRightBold } from '@ng-icons/phosphor-icons/bold';
import { fluentPersonEdit } from '@ng-icons/fluent-ui';
import { phosphorGiftDuotone, phosphorDeviceMobileDuotone  } from '@ng-icons/phosphor-icons/duotone';
import { lucideRecycle, lucideUsers } from '@ng-icons/lucide';
import { lucideShoppingBag  } from '@ng-icons/lucide';
import { aspectsDashboard } from '@ng-icons/ux-aspects';
import { tablerDevicesPlus } from '@ng-icons/tabler-icons';
import { phosphorMicrosoftExcelLogoLight } from '@ng-icons/phosphor-icons/light';
import { SearchClearDirective } from '../../../../shared/directives/search-clear.directive';
import { EquiposImportacionComponent } from '../../../../shared/components/equipos-importacion/equipos-importacion.component';
import { SearchHighlightComponent } from '../../../../shared/components/search-highlight/search-highlight.component';

const remixGroupFill = lucideUsers;
const remixRecycleLine = lucideRecycle;
@Component({
  selector: 'app-equipos',
  host: { '[class.dashboard-action]': '!!accionDashboard' },
  standalone: true,
  imports: [CartaResumenPersonasComponent, CommonModule, ReactiveFormsModule, AlertComponent, ReasignarEquipoComponent, CartaGeneracionComponent, NgIconComponent, SearchClearDirective, EquiposImportacionComponent, SearchHighlightComponent],
  templateUrl: './equipos.component.html',
  viewProviders: [provideIcons({ lucideRecycle, lucideShoppingBag, aspectsDashboard, phosphorArrowsLeftRightBold, aspectsEdit, fluentPeopleEditFilled, fluentPersonEdit, phosphorGiftDuotone, tablerDevicesPlus, phosphorMicrosoftExcelLogoLight, remixUserSharedLine, remixArrowGoBackLine })],
  styleUrls: ['./equipos.component.css', '../../../../shared/styles/dashboard-action.css']
})
export class EquiposComponent implements OnInit {
  @Input() accionDashboard = '';
  @Input() registroDashboard = '';
  @Output() guardadoDashboard = new EventEmitter<string>();
  @Output() cancelarDashboard = new EventEmitter<void>();
  @ViewChild(ReasignarEquipoComponent) reasignacionDashboard?: ReasignarEquipoComponent;
  @ViewChild(EquiposImportacionComponent) importacionExcel?: EquiposImportacionComponent;
  cargandoDashboard = false;
  guardandoEquipo = false;
  get ocupadoDashboard(): boolean { return this.guardandoEquipo || this.guardandoEdicionEquipo || this.devolviendoStock || this.prestandoEquipo || !!this.reasignacionDashboard?.guardando; }
  private destinoAcceso = inject(ActivatedRoute).snapshot.queryParamMap.get('target');
  accionAcceso = inject(ActivatedRoute).snapshot.queryParamMap.get('accion') ?? '';

  private readonly camposTextoMayusculas = new Set<string>(CAMPOS_TEXTO_EQUIPO);
  vistaEquipos: 'todos' | 'disponibles' | 'asignados' | 'prestados' | 'proyectos' = 'todos';
  empleados: Empleado[] = [];
  fotosEmpleadoNoDisponibles = new Set<number>();
  tiposEquipo: TipoEquipo[] = [];
  equipos: Equipo[] = [];
  paginaActual = 1;
  readonly equiposPorPagina = 100;
  totalEquipos = 0;
  totalPaginas = 0;
  cargandoEquipos = false;
  equiposCargados = false;
  conteosEquipos = { registros: 0, total: 0, disponibles: 0, asignados: 0, prestados: 0, con_proyecto: 0 };
  ultimoMovimiento: MovimientoEquipo | null = null;
  proyectos: Proyecto[] = [];
  departamentos: { Id: number; Nombre_Departamento: string; Manager_Asignado: string }[] = [];
  categoriaSeleccionada = '';
  error = '';
  mensaje = '';
  tipoMensaje: AlertType = 'success';
  mostrarFormulario = false;
  equipoParaReasignar: Equipo | null = null;
  equipoSeleccionado: Equipo | null = null;
  mostrarModalPrestamo = false;
  prestandoEquipo = false;
  payrollPrestamoControl = new FormControl<number | null>(null);
  busquedaPrestamoControl = new FormControl('', { nonNullable: true });
  errorPrestamo = '';
  tipoCartaModal: CartaTipo | null = null;
  verificandoCartaActiva = false;
  filtroCarta: 'TODOS' | 'INDIVIDUAL' | 'COMPARTIDA' | 'SIN_ENVIAR' = 'TODOS';
  cartasResponsivas: CartaResponsiva[] = [];
  cargandoCartas = true;
  errorCartas = '';
  private cartasRecientesPorEquipo = new Map<string, CartaResponsiva>();
  private equiposRequestId = 0;
  private cartasRequestId = 0;
  editandoEquipo = false;
  historialEquipo: MovimientoEquipo[] = [];
  cargandoTrace = false;
  guardandoEdicionEquipo = false;
  pestanaEquipo: 'detalle' | 'trace' = 'detalle';
  busquedaEquiposControl = new FormControl('');
  empleadoBusquedaControl = new FormControl('', { nonNullable: true });
  selectorEmpleadosAbierto = false;
  cargandoExcel = false;
  descargandoPlantilla = false;


  equipoForm;
  equipoEditForm;

  constructor(
    private formBuilder: FormBuilder,
    private empleadosService: EmpleadosService,
    private equiposService: EquiposService,
    private tiposEquipoService: TiposEquipoService,
    private changeDetectorRef: ChangeDetectorRef,
    private readonly destroyRef: DestroyRef,
    private location: Location,
    private proyectosService: ProyectosService,
    private router: Router,
    private scrapService: ScrapService,
    private donacionesService: DonacionesService,
    private produccionService: ProduccionService,
    private ventasService: VentasService,
    private readonly cartasService: CartaResponsivaService,
    private readonly dialogs: DialogService
  
  ) {
    this.equipoForm = this.formBuilder.group({
      Service_Tag: ['', Validators.required],
      Hostname: ['', Validators.maxLength(50)],
      MAC: [''],
      Payroll: [null as number | null],
      Tipo_Equipo: ['', Validators.required],
      Marca: ['', Validators.required],
      Modelo: ['', Validators.required],
      IMEI: [''],
      MQ_Asset: [''],
      Accesorios: [''],
      Location: [''],
      Comments: [''],
      Proyecto: ['']
    });
    this.equipoForm.controls.Tipo_Equipo.valueChanges.subscribe((tipo) => {
      if (this.esTipoTelefono(tipo)) {
        this.equipoForm.controls.Hostname.setValue('');
      } else {
        this.equipoForm.controls.IMEI.setValue('');
      }
    });
    this.equipoEditForm = this.formBuilder.group({
      Tipo_Equipo: ['', Validators.required],
      Apple_ID: [''],
      Password_apple: [''],
      Hostname: ['', Validators.maxLength(50)],
      MAC: [''],
      Marca: ['', Validators.required],
      Modelo: ['', Validators.required],
      IMEI: [''],
      MQ_Asset: [''],
      Accesorios: [''],
      Location: [''],
      Comments: [''],
      Proyecto: ['']
    });

    this.busquedaEquiposControl.valueChanges.pipe(
      map((termino) => (termino ?? '').trim()),
      debounceTime(300),
      takeUntilDestroyed(this.destroyRef)
    ).subscribe(() => this.cargarEquipos(1));
  }

  regresar(): void {
    this.location.back();
  }

  cerrarSelectorEmpleadosEnFormulario(event: MouseEvent): void {
    const target = event.target;
    if (target instanceof Element && !target.closest('.employee-picker-field')) {
      this.selectorEmpleadosAbierto = false;
    }
  }

  alternarFormulario(): void {
    if (this.ocupadoDashboard) return;
    if (this.accionDashboard) { this.cancelarDashboard.emit(); return; }
    this.mostrarFormulario = !this.mostrarFormulario;
    this.selectorEmpleadosAbierto = false;
    this.empleadoBusquedaControl.setValue('', { emitEvent: false });
    if (!this.mostrarFormulario) {
      this.equipoForm.reset();
    }
    this.changeDetectorRef.markForCheck();
  }

  panelExpandido = false;

  abrirEquipo(equipo: Equipo): void {
    this.panelExpandido = false;
    this.equipoSeleccionado = equipo;
    this.editandoEquipo = false;
    const accion = this.accionAcceso;
    this.accionAcceso = '';
    if (accion === 'editar') this.iniciarEdicionEquipo();
    if (accion === 'reasignar') this.abrirReasignacionDesdePanel();
    if (accion === 'stock') void this.regresarStock();
    this.pestanaEquipo = 'detalle';
    this.historialEquipo = [];
    this.cargandoTrace = true;
    this.equiposService.getHistorial(equipo.Service_Tag).subscribe({
      next: (respuesta) => {
        this.historialEquipo = respuesta.data ?? [];
        this.cargandoTrace = false;
        this.changeDetectorRef.detectChanges();
      },
      error: () => {
        this.historialEquipo = [];
        this.cargandoTrace = false;
        this.changeDetectorRef.detectChanges();
      }
    });
  }

  abrirDetalleEquipo(equipo: Equipo): void {
    if (this.accionDashboard) return;
    void this.router.navigate(['/equipos', equipo.Service_Tag]);
  }

    cerrarEquipo(): void {
      if (this.accionDashboard) { if (!this.ocupadoDashboard) this.cancelarDashboard.emit(); return; }
      this.equipoSeleccionado = null;
      this.editandoEquipo = false;
  }

  abrirEmpleadoDesdePanel(equipo: Equipo): void {
    if (equipo.Empleado?.Payroll) {
      void this.router.navigate(['/empleados', equipo.Empleado.Payroll]);
    }
  }

  abrirCartaDesdePanel(tipo: CartaTipo): void {
    const equipo = this.equipoSeleccionado;
    if (this.verificandoCartaActiva) {
      return;
    }
    if (!equipo || !equipo.Payroll || !equipo.Empleado) {
      this.error = 'Asigna el equipo a un empleado antes de generar una carta.';
      return;
    }
    if (equipo.Estado?.trim().toLocaleLowerCase() === 'inactivo') {
      this.error = 'No se puede generar una carta para un equipo inactivo.';
      return;
    }
    this.error = '';
    this.verificandoCartaActiva = true;
    this.cartasService.buscarCartaActiva(equipo.Service_Tag).subscribe({
      next: (respuesta) => {
        this.verificandoCartaActiva = false;
        if (!respuesta.success) {
          this.error = respuesta.error ?? 'No se pudo verificar si el equipo ya tiene una carta activa.';
        } else if (respuesta.data) {
          this.error = this.mensajeCartaActiva(respuesta.data);
        } else if (this.equipoSeleccionado?.Service_Tag === equipo.Service_Tag) {
          this.tipoCartaModal = tipo;
        }
        this.changeDetectorRef.markForCheck();
      },
      error: (respuesta) => {
        this.verificandoCartaActiva = false;
        this.error = respuesta?.error?.error ?? 'No se pudo verificar si el equipo ya tiene una carta activa.';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  private mensajeCartaActiva(carta: CartaResponsiva): string {
    const estado = carta.estado === 'SIN_ENVIAR' ? 'sin enviar'
      : carta.estado === 'ENVIADO' ? 'enviada'
        : 'firmada';
    return `El equipo ya tiene la carta ${carta.id} ${estado}. Solo puede existir una carta activa por equipo. Cierra la carta actual antes de generar otra.`;
  }

  cerrarModalCarta(): void {
    this.tipoCartaModal = null;
    this.changeDetectorRef.markForCheck();
  }

  private actualizarHistorialEquipo(errorMessage: string): void {
    if (!this.equipoSeleccionado) {
      return;
    }
    this.equiposService.getHistorial(this.equipoSeleccionado.Service_Tag).subscribe({
      next: (respuesta) => {
        this.historialEquipo = respuesta.data ?? [];
        this.changeDetectorRef.markForCheck();
      },
      error: () => {
        this.error = errorMessage;
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  cartaGenerada(carta: CartaResponsiva): void {
    this.actualizarCartaEnListado(carta);
    this.tipoMensaje = 'success';
    this.mensaje = `Carta generada correctamente: ${carta.nombre_archivo ?? 'PDF'}.`;
    this.error = '';
    this.actualizarHistorialEquipo('La carta se generó, pero no se pudo actualizar el historial del equipo.');
    this.changeDetectorRef.markForCheck();
  }

  cartaEnviada(carta: CartaResponsiva): void {
    this.actualizarCartaEnListado(carta);
    this.tipoMensaje = 'success';
    this.mensaje = carta.seguimiento_individual ? 'Seguimiento de participantes actualizado.' : `Carta enviada por correo correctamente: ${carta.nombre_archivo ?? 'PDF'}.`;
    this.error = '';
    this.actualizarHistorialEquipo('La carta se envió, pero no se pudo actualizar el historial del equipo.');
    this.changeDetectorRef.markForCheck();
  }

  private actualizarCartaEnListado(carta: CartaResponsiva): void {
    this.cartasRequestId++;
    this.cartasResponsivas = [
      carta,
      ...this.cartasResponsivas.filter((existente) => existente.id !== carta.id)
    ].sort((a, b) => b.id - a.id);
    this.indexarCartasRecientes(this.cartasResponsivas);
    this.errorCartas = '';
    this.cargandoCartas = false;
  }

  devolviendoStock = false;
  puedeRegresarStock(equipo: Equipo): boolean {
    return equipo.Payroll != null && !['inactivo', 'scrap', 'donacion', 'donación', 'donado', 'reciclado', 'produccion', 'producción', 'venta', 'ventas'].includes((equipo.Estado ?? '').trim().toLowerCase());
  }
  esPrestado(equipo: Equipo): boolean { return (equipo.Estado ?? '').trim().toLowerCase() === 'prestado'; }
  puedePrestar(equipo: Equipo): boolean {
    return equipo.Payroll == null && (equipo.Estado ?? '').trim().toLowerCase() === 'disponible';
  }
  abrirModalPrestamo(): void {
    if (!this.equipoSeleccionado || !this.puedePrestar(this.equipoSeleccionado)) return;
    this.error = '';
    this.errorPrestamo = '';
    this.payrollPrestamoControl.reset(null);
    this.busquedaPrestamoControl.reset('');
    this.mostrarModalPrestamo = true;
  }
  cerrarModalPrestamo(): void {
    if (this.prestandoEquipo) return;
    this.mostrarModalPrestamo = false;
    this.errorPrestamo = '';
    this.payrollPrestamoControl.reset(null);
    this.busquedaPrestamoControl.reset('');
  }

  empleadosPrestamoFiltrados(): Empleado[] {
    const termino = this.busquedaPrestamoControl.value.trim().toLocaleLowerCase();
    return this.empleados.filter(empleado => empleado.Estado && (!termino || [
      empleado.Payroll,
      empleado.Full_Name,
      empleado.Departament,
      empleado.Area,
      empleado.CC
    ].some(valor => String(valor ?? '').toLocaleLowerCase().includes(termino))));
  }

  seleccionarEmpleadoPrestamo(payroll: number): void {
    this.payrollPrestamoControl.setValue(payroll);
    this.errorPrestamo = '';
  }
  async prestarEquipo(): Promise<void> {
    const equipo = this.equipoSeleccionado;
    const payroll = this.payrollPrestamoControl.value;
    const empleado = this.empleados.find(item => item.Payroll === payroll && item.Estado);
    if (!equipo || !this.puedePrestar(equipo) || !empleado || this.prestandoEquipo) {
      this.errorPrestamo = 'Selecciona un empleado activo y un equipo disponible.';
      return;
    }
    this.errorPrestamo = '';
    this.prestandoEquipo = true;
    this.equiposService.prestarEquipo(equipo.Service_Tag, empleado.Payroll).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => { this.prestandoEquipo = false; this.changeDetectorRef.markForCheck(); })
    ).subscribe({
      next: respuesta => {
        if (!respuesta.success) {
          this.errorPrestamo = respuesta.error ?? 'No se pudo prestar el equipo.';
          return;
        }
        this.mostrarModalPrestamo = false;
        this.tipoMensaje = 'success';
        this.mensaje = `Préstamo registrado: equipo ${equipo.Service_Tag} prestado a ${empleado.Full_Name} (Payroll ${empleado.Payroll}).`;
        this.error = '';
        this.cargarEquipos();
        this.cargarUltimoMovimiento();
        this.equiposService.getEquipoById(equipo.Service_Tag).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
          next: detalle => {
            if (detalle.success && detalle.data) {
              this.equipoSeleccionado = detalle.data;
              this.actualizarHistorialEquipo('El préstamo se guardó, pero no se pudo actualizar el historial.');
              this.cargarCartasDeEquipo(equipo.Service_Tag);
            }
            this.changeDetectorRef.markForCheck();
          }
        });
      },
      error: respuesta => {
        this.errorPrestamo = respuesta.error?.error ?? respuesta.error?.message ?? 'No se pudo prestar el equipo.';
      }
    });
  }
  async regresarStock(): Promise<void> {
    const equipo = this.equipoSeleccionado;
    if (!equipo || this.devolviendoStock || !this.puedeRegresarStock(equipo)) return;
    const confirmed = await this.dialogs.confirm(
      `¿${this.esPrestado(equipo) ? 'Devolver' : 'Regresar'} ${equipo.Service_Tag} a stock? Se quitará la asignación del titular ${equipo.Empleado?.Full_Name ?? equipo.Payroll}. Las cartas responsivas se cerrarán, se conserva el historial.`,
      this.esPrestado(equipo) ? 'Devolver préstamo a stock' : 'Regresar equipo a Disponible', 'warning');
    if (this.destroyRef.destroyed) return;
    if (!confirmed) return;
    this.devolviendoStock = true;
    this.equiposService.regresarStock(equipo.Service_Tag, Number(equipo.Payroll)).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => { this.devolviendoStock = false; this.changeDetectorRef.markForCheck(); })
    ).subscribe({
      next: r => {
        if (!r.success) {
          this.error = r.error ?? 'No se pudo regresar el equipo a stock.';
          void this.dialogs.alert(this.error, 'No se pudo devolver el equipo', 'error'); return;
        }
        if (this.accionDashboard) {
          this.devolviendoStock = false;
          this.guardadoDashboard.emit('Equipo devuelto a stock. Las cartas abiertas se cerraron y el historial se conserva.');
          return;
        }
        this.cerrarEquipo(); this.tipoMensaje = 'success'; this.error = '';
        this.mensaje = this.esPrestado(equipo) ? 'Préstamo devuelto a stock. El equipo está Disponible y el historial se conserva.' : 'Equipo devuelto a stock. Las cartas abiertas se cerraron y el historial se conserva.';
        this.cargarEquipos(); this.cargarUltimoMovimiento(); this.cargarCartasDeEquipo(equipo.Service_Tag);
      },
      error: e => {
        this.error = e.error?.error ?? 'No se pudo regresar el equipo a stock. Actualiza para revisar su estado.';
        void this.dialogs.alert(this.error, 'No se pudo devolver el equipo', 'error');
      }
    });
  }

  abrirReasignacionDesdePanel(): void {
    this.equipoParaReasignar = this.equipoSeleccionado;
  }

  iniciarEdicionEquipo(): void {
    if (!this.equipoSeleccionado) return;
    this.equipoEditForm.reset(this.equipoSeleccionado);
    this.error = '';
    this.mensaje = '';
    this.editandoEquipo = true;
    this.changeDetectorRef.markForCheck();
  }

  cancelarEdicionEquipo(): void {
    if (this.ocupadoDashboard) return;
    if (this.accionDashboard) { this.cancelarDashboard.emit(); return; }
    if (this.equipoSeleccionado) {
      this.equipoEditForm.reset(this.equipoSeleccionado);
    }
    this.editandoEquipo = false;
    this.error = '';
    this.changeDetectorRef.markForCheck();
  }

  finalizarReasignacionDesdePanel(): void {
    if (this.accionDashboard) { this.guardadoDashboard.emit('Equipo reasignado correctamente'); return; }
    const serviceTag = this.equipoParaReasignar?.Service_Tag;
    this.equipoParaReasignar = null;
    this.cerrarEquipo();
    this.tipoMensaje = 'success';
    this.mensaje = 'Equipo reasignado correctamente';
    this.error = '';
    this.cargarEquipos();
    this.cargarUltimoMovimiento();
    if (serviceTag) this.cargarCartasDeEquipo(serviceTag);
    this.changeDetectorRef.markForCheck();
  }

  guardarEdicionEquipo(): void {
    const equipo = this.equipoSeleccionado;
    if (!equipo || this.guardandoEdicionEquipo) return;
    if (this.equipoEditForm.invalid) {
      this.equipoEditForm.markAllAsTouched();
      this.error = 'Completa los campos obligatorios.';
      this.changeDetectorRef.markForCheck();
      return;
    }

    const { Hostname, IMEI, ...camposEditables } = this.equipoEditForm.getRawValue() as Equipo;
    const datos: Equipo = {
      ...camposEditables,
      ...(this.esTelefono(equipo)
        ? { IMEI: String(IMEI ?? '').trim() }
        : { Hostname: String(Hostname ?? '').trim() })
    };
    datos.MAC = String(datos.MAC ?? '').trim();
    this.guardandoEdicionEquipo = true;
    this.error = '';
    this.equiposService.updateEquipo(equipo.Service_Tag, datos).subscribe({
      next: (respuesta) => {
        if (this.accionDashboard) {
          this.guardandoEdicionEquipo = false;
          this.changeDetectorRef.markForCheck();
          if (!respuesta.success) { this.error = respuesta.error ?? 'No se pudo guardar el equipo.'; this.changeDetectorRef.markForCheck(); return; }
          this.guardadoDashboard.emit('Equipo actualizado correctamente');
          return;
        }
        const equipoActualizado: Equipo = {
          ...equipo,
          ...datos,
          ...respuesta.data
        };
        this.equipoSeleccionado = equipoActualizado;
        this.equipos = this.equipos.map((existente) =>
          existente.Service_Tag === equipoActualizado.Service_Tag ? equipoActualizado : existente
        );
        this.cargarEquipos();
        this.cargarUltimoMovimiento();
        this.editandoEquipo = false;
        this.guardandoEdicionEquipo = false;
        this.tipoMensaje = 'success';
        this.mensaje = 'Equipo actualizado correctamente';
        this.changeDetectorRef.markForCheck();
      },
      error: (respuesta) => {
        this.guardandoEdicionEquipo = false;
        this.error = respuesta.error?.error ?? 'No se pudo actualizar el equipo';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  normalizarCamposTexto(event: Event, formulario: FormGroup): void {
    const input = event.target as HTMLInputElement | HTMLTextAreaElement;
    const campo = input.getAttribute('formControlName');
    if (!campo || !this.camposTextoMayusculas.has(campo)) return;
    const valor = input.value.toUpperCase();
    if (input.value !== valor) {
      const posicion = input.selectionStart;
      input.value = valor;
      formulario.get(campo)?.setValue(valor);
      if (posicion !== null) input.setSelectionRange(posicion, posicion);
    }
  }

  private mensajeConfirmacionDisposicion(equipo: Equipo, destino: string): string {
    const numeroTelefono = equipo.Numero_Telefono?.trim();
    if (!numeroTelefono) return `¿Enviar este equipo a ${destino}?`;
    return `El teléfono ${equipo.Service_Tag} tiene asignada la línea ${numeroTelefono}. Al enviarlo a ${destino}, saldrá del inventario y la línea dejará de estar disponible para administrarla desde Líneas; sus datos quedarán en el historial. Si la línea está activa, primero debes suspenderla. ¿Deseas continuar?`;
  }

    async enviarAScrap(): Promise<void> {
        if (!this.equipoSeleccionado || !await this.dialogs.confirm(this.mensajeConfirmacionDisposicion(this.equipoSeleccionado, 'Scrap'), 'Enviar a Scrap', 'orange')) return;
        this.scrapService.enviarEquipos([this.equipoSeleccionado.Service_Tag]).subscribe({
          next: () => {
            this.notificarMovimiento('Scrap');
          },
        error: (respuesta) => {
          this.error = respuesta.error?.error ?? 'No se pudo enviar el equipo a Scrap';
          this.changeDetectorRef.markForCheck();
  
        }
      });
    }

    async enviarADonacion(): Promise<void> {
      if (!this.equipoSeleccionado || !await this.dialogs.confirm(this.mensajeConfirmacionDisposicion(this.equipoSeleccionado, 'Donación'), 'Enviar a Donación', 'orange')) return;
      this.donacionesService.enviarEquipos([this.equipoSeleccionado.Service_Tag]).subscribe({
        next: () => {
          this.notificarMovimiento('Donación');
        },
        error: (respuesta) => {
          this.error = respuesta.error?.error ?? 'No se pudo enviar el equipo a Donación';
          this.changeDetectorRef.markForCheck();
        }
      });
  }

  async enviarAProduccion(): Promise<void> {
    if (!this.equipoSeleccionado || !await this.dialogs.confirm(this.mensajeConfirmacionDisposicion(this.equipoSeleccionado, 'Producción'), 'Enviar a Producción', 'orange')) return;
    this.produccionService.enviarEquipos([this.equipoSeleccionado.Service_Tag]).subscribe({
      next: () => {
        this.notificarMovimiento('Producción');
      },
      error: respuesta => {
        this.error = respuesta.error?.error ?? 'No se pudo enviar el equipo a Producción';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  async enviarAVentas(): Promise<void> {
    if (!this.equipoSeleccionado || !await this.dialogs.confirm(this.mensajeConfirmacionDisposicion(this.equipoSeleccionado, 'Ventas'), 'Enviar a Ventas', 'orange')) return;
    this.ventasService.enviarEquipos([this.equipoSeleccionado.Service_Tag]).subscribe({
      next: () => {
        this.notificarMovimiento('Ventas');
      },
      error: respuesta => {
        this.error = respuesta.error?.error ?? 'No se pudo enviar el equipo a Ventas';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  private notificarMovimiento(destino: 'Scrap' | 'Donación' | 'Producción' | 'Ventas'): void {
    const serviceTag = this.equipoSeleccionado?.Service_Tag;
    this.tipoMensaje = 'orange';
    this.mensaje = `Equipo enviado a ${destino} correctamente. Este equipo ya no podrá modificarse desde inventario.`;
    this.error = '';
    this.cerrarEquipo();
    this.cargarEquipos(1);
    if (serviceTag) this.cargarCartasDeEquipo(serviceTag);
    this.changeDetectorRef.markForCheck();
  }

  ngOnInit(): void {
    if (this.accionDashboard) {
      this.cargarDatos();
      if (this.accionDashboard === 'crear') this.mostrarFormulario = true;
      else {
        this.cargandoDashboard = true;
        this.equiposService.getEquipoById(this.registroDashboard).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
          next: r => {
            this.cargandoDashboard = false;
            if (r.success && r.data) {
              this.equipoSeleccionado = r.data;
              if (this.accionDashboard === 'editar') this.iniciarEdicionEquipo();
              if (this.accionDashboard === 'reasignar') this.abrirReasignacionDesdePanel();
            } else this.error = 'El equipo ya no está disponible.';
            this.changeDetectorRef.markForCheck();
          },
          error: e => { this.cargandoDashboard = false; this.error = e.error?.error ?? 'No se pudo cargar el equipo.'; this.changeDetectorRef.markForCheck(); }
        });
      }
      return;
    }
    if (this.destinoAcceso) this.equiposService.getEquipoById(this.destinoAcceso).subscribe({
      next: r => { if (r.success && r.data) this.abrirEquipo(r.data); else this.error = 'El equipo ya no está disponible.'; this.changeDetectorRef.markForCheck(); },
      error: () => { this.error = 'No se pudo abrir el equipo del acceso directo.'; this.changeDetectorRef.markForCheck(); }
    });
    if (this.accionAcceso === 'crear') this.mostrarFormulario = true;
    this.cargarDatos();
  }

  cargarDatos(): void {
    if (!this.accionDashboard) {
      this.cargarCartas();
      this.cargarUltimoMovimiento();
      this.cargarEquipos();
    }
    this.empleadosService.obtenerTodos().subscribe({
      next: (respuesta) => {
        this.empleados = respuesta.data ?? [];
        this.changeDetectorRef.markForCheck();
      },
      error: () => this.error = 'No se pudieron cargar los empleados'
    });
    this.tiposEquipoService.obtenerTodos().subscribe({
      next: (respuesta) => {
        this.tiposEquipo = respuesta.data ?? [];
        this.changeDetectorRef.markForCheck();
      },
      error: () => this.error = 'No se pudo cargar el catálogo de tipos de equipo'
    });
    this.proyectosService.obtenerTodos().subscribe({
      next: (respuesta) => {
        this.proyectos = respuesta.data ?? [];
        this.changeDetectorRef.markForCheck();
      },
      error: () => {
        this.error = 'No se pudieron cargar los proyectos';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  private cargarUltimoMovimiento(): void {
    this.equiposService.getHistorial(undefined, 1, 1).subscribe({
      next: respuesta => {
        this.ultimoMovimiento = respuesta.data?.[0] ?? null;
        this.changeDetectorRef.markForCheck();
      },
      error: () => {
        this.ultimoMovimiento = null;
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  etiquetaUltimoMovimiento(): string {
    const accion = this.ultimoMovimiento?.Accion?.trim().replace(/[_-]+/g, ' ').toLocaleLowerCase('es-MX');
    return accion ? accion.charAt(0).toLocaleUpperCase('es-MX') + accion.slice(1) : 'Sin movimientos';
  }

  private cargarEquipos(pagina = this.paginaActual): void {
    this.paginaActual = pagina;
    const requestId = ++this.equiposRequestId;
    this.cargandoEquipos = true;
    this.changeDetectorRef.markForCheck();
    this.equiposService.getEquipos({
      page: this.paginaActual,
      page_size: this.equiposPorPagina,
      q: (this.busquedaEquiposControl.value ?? '').trim(),
      view: this.vistaEquipos,
      category: this.categoriaSeleccionada,
      carta_filter: this.filtroCarta
    }).subscribe({
      next: (respuesta) => {
        if (requestId !== this.equiposRequestId) return;
        if (!respuesta.success || !respuesta.pagination || !respuesta.counts) {
          this.error = respuesta.error ?? 'La respuesta de equipos no incluye los datos de paginación.';
          this.cargandoEquipos = false;
          this.changeDetectorRef.markForCheck();
          return;
        }
        this.equipos = respuesta.data ?? [];
        this.paginaActual = respuesta.pagination.page;
        this.totalEquipos = respuesta.pagination.total;
        this.totalPaginas = respuesta.pagination.total_pages;
        this.conteosEquipos = respuesta.counts;
        this.equiposCargados = true;
        this.cargandoEquipos = false;
        this.changeDetectorRef.markForCheck();
      },
      error: (respuesta) => {
        if (requestId !== this.equiposRequestId) return;
        this.cargandoEquipos = false;
        this.error = respuesta.error?.error ?? 'No se pudieron cargar los equipos';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  cargarCartas(): void {
    const requestId = ++this.cartasRequestId;
    this.cargandoCartas = true;
    this.errorCartas = '';
    this.cartasService.resumenEquipos().subscribe({
      next: (respuesta) => {
        if (requestId !== this.cartasRequestId) return;
        if (!respuesta.success) {
          this.cartasResponsivas = [];
          this.indexarCartasRecientes(this.cartasResponsivas);
          this.errorCartas = respuesta.error ?? 'No se pudieron cargar las cartas de los equipos.';
        } else {
          this.cartasResponsivas = respuesta.data ?? [];
          this.indexarCartasRecientes(this.cartasResponsivas);
        }
        this.cargandoCartas = false;
        this.changeDetectorRef.markForCheck();
      },
      error: (respuesta) => {
        if (requestId !== this.cartasRequestId) return;
        this.cartasResponsivas = [];
        this.indexarCartasRecientes(this.cartasResponsivas);
        this.errorCartas = respuesta?.error?.error ?? 'No se pudieron cargar las cartas de los equipos.';
        this.cargandoCartas = false;
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  private cargarCartasDeEquipo(serviceTag: string): void {
    const requestId = ++this.cartasRequestId;
    this.cargandoCartas = true;
    this.errorCartas = '';
    this.cartasService.resumenEquipos(undefined, serviceTag).subscribe({
      next: (respuesta) => {
        if (requestId !== this.cartasRequestId) return;
        if (!respuesta.success) {
          this.errorCartas = respuesta.error ?? 'No se pudieron actualizar las cartas del equipo.';
        } else {
          const serviceTagNormalizado = serviceTag.trim().toLocaleUpperCase();
          const cartasDelEquipo = (respuesta.data ?? []).filter(
            (carta) => carta.service_tag.trim().toLocaleUpperCase() === serviceTagNormalizado
          );
          this.cartasResponsivas = [
            ...this.cartasResponsivas.filter(
              (carta) => carta.service_tag.trim().toLocaleUpperCase() !== serviceTagNormalizado
            ),
            ...cartasDelEquipo
          ].sort((a, b) => b.id - a.id);
          this.indexarCartasRecientes(this.cartasResponsivas);
        }
        this.cargandoCartas = false;
        this.changeDetectorRef.markForCheck();
      },
      error: (respuesta) => {
        if (requestId !== this.cartasRequestId) return;
        this.errorCartas = respuesta?.error?.error ?? 'No se pudieron actualizar las cartas del equipo.';
        this.cargandoCartas = false;
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  guardarEquipo(): void {
    if (this.guardandoEquipo) return;
    if (this.equipoForm.invalid) {
      this.equipoForm.markAllAsTouched();
      this.error = 'Completa Service Tag, tipo de equipo, marca y modelo';
      this.mensaje = '';
      this.changeDetectorRef.markForCheck();
      return;
    }

    this.error = '';
    this.mensaje = '';
    const datos = this.equipoForm.getRawValue() as Equipo;
    datos.Hostname = String(datos.Hostname ?? '').trim();
    datos.MAC = String(datos.MAC ?? '').trim();
    datos.IMEI = String(datos.IMEI ?? '').trim();
    this.guardandoEquipo = true;
    this.equiposService.createEquipo(datos).subscribe({
      next: (respuesta) => {
        this.guardandoEquipo = false;
        if (this.accionDashboard) {
          if (!respuesta.success) { this.error = respuesta.error ?? 'No se pudo crear el equipo.'; this.changeDetectorRef.markForCheck(); return; }
          this.guardadoDashboard.emit('Equipo creado correctamente');
          return;
        }
        this.tipoMensaje = 'success';
        this.mensaje = 'Equipo creado correctamente';
        this.cargarEquipos(1);
        this.finalizarGuardadoEquipo();
      },
      error: (respuesta) => {
        this.guardandoEquipo = false;
        this.error = respuesta.error?.error ?? 'No se pudo crear el equipo';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  private finalizarGuardadoEquipo(): void {
    this.equipoForm.reset();
    this.mostrarFormulario = false;
    this.cargarUltimoMovimiento();
    this.changeDetectorRef.markForCheck();
  }

  empleadoLabel(empleado: Empleado): string {
    return `${empleado.Payroll} - ${empleado.Full_Name}`;
  }

  obtenerUrlFotoEmpleado(fotoUrl?: string): string {
    if (!fotoUrl) return '';
    const rutaFoto = fotoUrl.indexOf('/api/empleados/fotos/');
    return rutaFoto >= 0 ? fotoUrl.slice(rutaFoto) : fotoUrl;
  }

  marcarFotoEmpleadoNoDisponible(payroll: number): void {
    this.fotosEmpleadoNoDisponibles.add(payroll);
    this.changeDetectorRef.markForCheck();
  }

  empleadosFiltrados(): Empleado[] {
    const termino = this.empleadoBusquedaControl.value.trim().toLocaleLowerCase();
    return this.empleados
      .filter((empleado) => empleado.Estado && (!termino
        || empleado.Full_Name.toLocaleLowerCase().includes(termino)
        || String(empleado.Payroll).includes(termino)
        || (empleado.Departament ?? '').toLocaleLowerCase().includes(termino)))
      .slice(0, 5);
  }

  buscarEmpleados(): void {
    this.selectorEmpleadosAbierto = true;
    this.equipoForm.controls.Payroll.setValue(null);
  }

  seleccionarEmpleado(empleado: Empleado): void {
    this.equipoForm.controls.Payroll.setValue(empleado.Payroll);
    this.empleadoBusquedaControl.setValue(empleado.Full_Name, { emitEvent: false });
    this.selectorEmpleadosAbierto = false;
  }

  limpiarEmpleadoSeleccionado(): void {
    this.equipoForm.controls.Payroll.setValue(null);
    this.empleadoBusquedaControl.setValue('');
    this.selectorEmpleadosAbierto = true;
  }

  passwordEnmascarada(password?: string): string {
    return password ? '••••••••' : '—';
  }

  esTelefono(equipo: Equipo): boolean {
    return equipo.Tipo_Equipo_Categoria === 'CELLPHONE';
  }

  tiposCompatiblesParaEdicion(equipo: Equipo): TipoEquipo[] {
    const tipoActual = this.tiposEquipo.find((tipo) => tipo.Nombre_Tipo_Equipo === equipo.Tipo_Equipo);
    const categoria = equipo.Tipo_Equipo_Categoria ?? tipoActual?.Categoria;
    return this.tiposEquipo.filter((tipo) => categoria
      ? tipo.Categoria === categoria
      : tipo.Nombre_Tipo_Equipo === equipo.Tipo_Equipo);
  }

  esTipoTelefonoSeleccionado(): boolean {
    return this.esTipoTelefono(this.equipoForm.controls.Tipo_Equipo.value);
  }

  esTipoTelefono(tipoEquipo: string | null | undefined): boolean {
    return this.tiposEquipo.some((tipo) => tipo.Nombre_Tipo_Equipo === tipoEquipo && tipo.Categoria === 'CELLPHONE');
  }

  equiposFiltrados(): Equipo[] {
    return this.equipos;
  }

  cambiarFiltroCarta(filtro: 'TODOS' | 'INDIVIDUAL' | 'COMPARTIDA' | 'SIN_ENVIAR'): void {
    this.filtroCarta = filtro;
    this.cargarEquipos(1);
  }

  cartaRecienteDeEquipo(serviceTag: string): CartaResponsiva | null {
    return this.cartasRecientesPorEquipo.get(serviceTag.trim().toLocaleUpperCase()) ?? null;
  }

  private indexarCartasRecientes(cartas: CartaResponsiva[]): void {
    const index = new Map<string, CartaResponsiva>();
    for (const carta of cartas) {
      const serviceTag = carta.service_tag.trim().toLocaleUpperCase();
      const reciente = index.get(serviceTag);
      if (!reciente || carta.id > reciente.id) {
        index.set(serviceTag, carta);
      }
    }
    this.cartasRecientesPorEquipo = index;
  }

  estadoCartaTexto(carta: CartaResponsiva | null): string {
    if (this.cargandoCartas) return 'Consultando...';
    if (!carta) return 'Sin carta';
    const estados: Record<CartaResponsiva['estado'], string> = {
      SIN_ENVIAR: 'Sin enviar',
      ENVIADO: 'Enviada',
      FIRMADA: 'Firmada',
      CERRADA: 'Cerrada'
    };
    return estados[carta.estado];
  }

  personasCompartidasDeCarta(carta: CartaResponsiva | null): string {
    if (!carta || carta.estado === 'CERRADA' || carta.tipo_carta !== 'COMPARTIDA') {
      return '';
    }
    return this.cartasService.coResponsablesDeCarta(carta)
      .map((persona) => persona.nombre?.trim() || `Payroll ${persona.payroll}`)
      .join(', ');
  }

  tipoCartaTexto(carta: CartaResponsiva | null): string {
    return carta?.tipo_carta === 'COMPARTIDA' && carta.estado !== 'CERRADA' && this.cartasService.coResponsablesDeCarta(carta).length > 0 ? 'Compartida' : 'Individual';
  }
  equiposFiltradosPorTipo(tipo: string): Equipo[] {
    const tipoNormalizado = this.normalizarTipo(tipo);
    return this.equiposFiltrados().filter((equipo) => this.normalizarTipo(equipo.Tipo_Equipo) === tipoNormalizado);
  }
  cambiarVista(vista: 'todos' | 'disponibles' | 'asignados' | 'prestados' | 'proyectos'): void {
    this.vistaEquipos = vista;
    this.busquedaEquiposControl.setValue('', { emitEvent: false });
    this.cargarEquipos(1);
  }

  cantidadActivos(): number {
    return this.conteosEquipos.total;
  }

  cantidadTotal(): number {
    return this.conteosEquipos.total;
  }

  cantidadDisponibles(): number {
    return this.conteosEquipos.disponibles;
  }

  cantidadAsignados(): number {
    return this.conteosEquipos.asignados;
  }

  cantidadPrestados(): number { return this.conteosEquipos.prestados; }

  cantidadInactivos(): number {
    return this.equipos.filter((equipo) => equipo.Estado?.trim().toLowerCase() === 'inactivo').length;
  }

  cantidadConProyecto(): number {
    return this.conteosEquipos.con_proyecto;
  }

  estaAsignado(equipo: Equipo): boolean {
    return equipo.Payroll !== null && equipo.Payroll !== undefined && Boolean(equipo.Empleado);
  }

  estadoVisible(equipo: Equipo): 'Asignado' | 'Disponible' | 'Inactivo' | 'Prestado' {
    if (equipo.Estado?.trim().toLowerCase() === 'inactivo') return 'Inactivo';
    if (this.esPrestado(equipo)) return 'Prestado';
    return this.estaAsignado(equipo) ? 'Asignado' : 'Disponible';
  }

  departamentoDe(equipo: Equipo): string {
    const empleado = this.empleados.find((item) => item.Payroll === equipo.Payroll);
    return empleado?.Departament ?? '';
  }

  seleccionarCategoria(categoria: string): void {
    this.categoriaSeleccionada = this.categoriaSeleccionada === categoria ? '' : categoria;
    this.cargarEquipos(1);
  }

  cambiarPagina(pagina: number): void {
    if (pagina < 1 || pagina > this.totalPaginas || this.cargandoEquipos) return;
    this.cargarEquipos(pagina);
  }

  private normalizarTipo(valor: string | null | undefined): string {
    return (valor ?? '').trim().toLocaleLowerCase('es-MX').normalize('NFD').replace(/[\u0300-\u036f]/g, '');
  }

  equiposTelefonos(): Equipo[] {
    return this.equiposFiltrados().filter((equipo) => this.esTelefono(equipo));
  }

  equiposGenerales(): Equipo[] {
    return this.equiposFiltrados().filter((equipo) => !this.esTelefono(equipo));
  }

  abrirReasignacion(equipo: Equipo): void {
    this.equipoParaReasignar = equipo;

  }

  cerrarReasignacion(): void {
    if (this.accionDashboard) { if (!this.ocupadoDashboard) this.cancelarDashboard.emit(); return; }
    this.equipoParaReasignar = null;
  }

  finalizarReasignacion(): void {
    const serviceTag = this.equipoParaReasignar?.Service_Tag;
    this.equipoParaReasignar = null;
    this.cargarEquipos();
    this.cargarUltimoMovimiento();
    if (serviceTag) this.cargarCartasDeEquipo(serviceTag);
  }

  abrirSelectorExcel(input: HTMLInputElement): void {
    if (this.cargandoExcel) return;
    const inputConPicker = input as HTMLInputElement & { showPicker?: () => void };
    if (typeof inputConPicker.showPicker === 'function') {
      inputConPicker.showPicker();
      return;
    }
    input.click();
  }

 archivoSeleccionado(event: Event): void {
    const input = event.target as HTMLInputElement;
    const archivo = input.files?.[0];

    if (!archivo) return;

    this.mensaje = '';
    this.error = '';
    input.value = '';
    this.importacionExcel?.abrir(archivo);
  }

  equiposImportados(mensaje: string): void {
    this.tipoMensaje = 'success'; this.mensaje = mensaje;
    this.cargarEquipos(1); this.cargarUltimoMovimiento();
    this.tiposEquipoService.obtenerTodos().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: respuesta => { this.tiposEquipo = respuesta.data ?? []; this.changeDetectorRef.markForCheck(); },
      error: () => { this.error = 'El lote se guardó; actualiza la página para recargar el catálogo de tipos.'; this.changeDetectorRef.markForCheck(); }
    });
  }

   descargarPlantilla(): void {
     if (this.descargandoPlantilla) return;

     this.descargandoPlantilla = true;
     this.error = '';
     this.equiposService.descargarPlantillaExcel().subscribe({
       next: (archivo) => {
         const url = window.URL.createObjectURL(archivo);
         const link = document.createElement('a');
         link.href = url;
         link.download = 'plantilla_equipos.xlsx';
         document.body.appendChild(link);
         link.click();
         document.body.removeChild(link);
         window.setTimeout(() => window.URL.revokeObjectURL(url), 1000);
         this.descargandoPlantilla = false;
         this.tipoMensaje = 'success';
         this.mensaje = 'Plantilla de equipos descargada correctamente';
         this.error = '';
         this.changeDetectorRef.markForCheck();
       },
       error: () => {
         this.error = 'No se pudo descargar la plantilla de equipos';
         this.descargandoPlantilla = false;
         this.changeDetectorRef.markForCheck();
       }
     });
   }
  //tipos = computed(() => ['Todos', ...Array.from(new Set(this.equipos.map(e => e.tipo))).sort()]);
equiposFiltradosPorCartas(): Equipo[] {
    return this.equiposFiltrados().filter((equipo) => Boolean(equipo.Trace?.trim()));
  }
}
