import { CartaResumenPersonasComponent } from '../../../../shared/components/carta-resumen-personas/carta-resumen-personas.component';
import { ChangeDetectorRef, Component, DestroyRef, inject, ElementRef, EventEmitter, Input, OnInit, Output, ViewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { NgIconComponent, provideIcons } from '@ng-icons/core';
import { aspectsEdit } from '@ng-icons/ux-aspects';
import { remixImageUploadLine } from '@ng-icons/remixicon';
import { fluentPeopleEditFilled  } from '@ng-icons/fluent-ui/filled';
import { fluentPersonEdit } from '@ng-icons/fluent-ui';
import {
  FormBuilder,
  FormControl,
  FormGroup,
  ReactiveFormsModule,
  Validators
} from '@angular/forms';
import { phosphorArrowsLeftRightBold } from '@ng-icons/phosphor-icons/bold';
import { EmpleadosService, EmpleadosPreview } from '../../../../services/empleados.service';
import { DepartamentosService } from '../../../../services/departamentos.service';
import { Departamento } from '../../../../models/departamento.model';
import { Empleado, EquipoAsignado } from '../../../../models/empleados.model';
import { optimizeEmployeePhoto } from '../../../../shared/utils/employee-photo';
import { AlertComponent } from '../../../../shared/components/alert/alert.component';
import type { AlertType } from '../../../../shared/components/alert/alert.component';
import { ReasignarEquipoComponent } from '../reasignar-equipo/reasignar-equipo.component';
import { CartaResponsivaService } from '../../../../services/cartas.service';
import { CartaEstado, CartaResponsiva, EquipoCompartidoCarta, PersonaCarta } from '../../../../models/cartas.model';
import { CartaGeneracionComponent } from '../cartas/carta-generacion.component';
import { matPersonAddAlt1Round } from '@ng-icons/material-icons/round';
import { phosphorMicrosoftExcelLogoLight } from '@ng-icons/phosphor-icons/light';
import { SearchClearDirective } from '../../../../shared/directives/search-clear.directive';
import { SearchHighlightComponent } from '../../../../shared/components/search-highlight/search-highlight.component';
@Component({
  selector: 'app-empleados',
  host: { '[class.dashboard-action]': '!!accionDashboard' },
  standalone: true,
  imports: [CartaResumenPersonasComponent, CommonModule, ReactiveFormsModule, FormsModule, AlertComponent, ReasignarEquipoComponent, NgIconComponent, CartaGeneracionComponent, SearchClearDirective, SearchHighlightComponent],
  viewProviders: [provideIcons({ remixImageUploadLine, aspectsEdit, phosphorArrowsLeftRightBold, fluentPeopleEditFilled, fluentPersonEdit, matPersonAddAlt1Round, phosphorMicrosoftExcelLogoLight })],
  templateUrl: './empleados.component.html',
  styleUrls: ['./empleados.component.css', '../../../../shared/styles/dashboard-action.css']
})
export class EmpleadosComponent implements OnInit {
  @Input() accionDashboard = '';
  @Input() registroDashboard = '';
  @Output() guardadoDashboard = new EventEmitter<string>();
  @Output() cancelarDashboard = new EventEmitter<void>();
  cargandoDashboard = false;
  guardandoEmpleado = false;
  get ocupadoDashboard(): boolean { return this.guardandoEmpleado || this.guardandoEdicionEmpleado; }
  private readonly destroyRef = inject(DestroyRef);
  private destinoAcceso = inject(ActivatedRoute).snapshot.queryParamMap.get('target');
  accionAcceso = inject(ActivatedRoute).snapshot.queryParamMap.get('accion') ?? '';

  departamentos: Departamento[] = [];
  empleados: Empleado[] = [];
  paginaActual = 1;
  readonly empleadosPorPagina = 100;
  busquedaControl = new FormControl('');
  mensaje = '';
  tipoMensaje: AlertType = 'success';
  error = '';
  mostrarFormulario = false;
  busquedaEmpleadosControl = new FormControl('')
  cargandoExcel = false;
  vistaPreviaExcel: EmpleadosPreview | null = null;
  archivoExcel: File | null = null;
  private dialogoExcel?: HTMLDialogElement;
  @ViewChild('excelDialog') set excelDialog(ref: ElementRef<HTMLDialogElement> | undefined) {
    this.dialogoExcel = ref?.nativeElement;
    if (this.dialogoExcel && !this.dialogoExcel.open) this.dialogoExcel.showModal();
  }

  cerrarDialogoExcel(event: Event): void {
    event.preventDefault();
    this.cancelarExcel();
  }

  vistaEmpleados: 'todos' | 'activos' | 'inactivos' = 'todos';
  empleadoSeleccionado: Empleado | null = null;
  editandoEmpleado = false;
  guardandoEdicionEmpleado = false;
  edicionEmpleadoForm: FormGroup;
  fotosNoDisponibles = new Set<number>();
  equipoParaReasignar: any = null;
  equiposParaReasignar: any[] = [];
  empleadoForm!: FormGroup;

  mostrarModalCarta = false;
  tipoCartaModal: 'INDIVIDUAL' | 'COMPARTIDA' | null = null;
  equipoInicialCarta: EquipoAsignado | null = null;
  estadoCartaPorEquipo = new Map<string, CartaEstado>();
  cartasResponsivas: CartaResponsiva[] = [];
  cargandoEstadosCartas = true;
  errorCargaEstadosCartas = false;

  constructor(
    private formBuilder: FormBuilder,
    private empleadosService: EmpleadosService,
    private departamentosService: DepartamentosService,
    private changeDetectorRef: ChangeDetectorRef,
    private router: Router,
    private readonly cartasService: CartaResponsivaService
  ) {
    this.empleadoForm = this.formBuilder.group({
      payroll: ['', Validators.required],
      full_name: ['', Validators.required],
      user_name: [''],
      foto: [null],
      departament: ['', Validators.required],
      area: [''],
      position: [''],
      manager: ['', Validators.maxLength(50)],
      Estado: [true],
      cc: ['',Validators.required],
      correo: ['', Validators.email],
      ounit: [''],
    });
    this.edicionEmpleadoForm = this.formBuilder.group({
      Full_Name: ['', [Validators.required, Validators.maxLength(150)]],
      User_Name: ['', Validators.maxLength(150)],
      Departament: [''],
      Manager: ['', Validators.maxLength(50)],
      Area: ['', Validators.maxLength(50)],
      Position: ['', Validators.maxLength(100)],
      OUnit: ['', Validators.maxLength(100)],
      CC: ['', [Validators.required, Validators.min(0), Validators.pattern(/^\d+$/)]],
      Estado: [true],
      Correo: ['', [Validators.email, Validators.maxLength(100)]]
    });
    this.destroyRef.onDestroy(() => {
      this.limpiarVistaPreviaFoto();
      this.limpiarVistaPreviaFotoEdicion();
    });
  }

  alternarFormulario(): void {
    if (this.ocupadoDashboard) return;
    if (this.accionDashboard) { this.cancelarDashboard.emit(); return; }
    this.mostrarFormulario = !this.mostrarFormulario;
    if (!this.mostrarFormulario) {
      this.empleadoForm.reset({ Estado: true });
      this.limpiarVistaPreviaFoto();
    }
    this.changeDetectorRef.markForCheck();
  }

ngOnInit(): void {
  if (this.accionDashboard) {
    this.cargarDepartamentos();
    if (this.accionDashboard === 'crear') this.mostrarFormulario = true;
    else {
      this.cargandoDashboard = true;
      this.empleadosService.obtenerPorId(Number(this.registroDashboard)).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
        next: r => {
          this.cargandoDashboard = false;
          if (r.success && r.data) { this.empleadoSeleccionado = r.data; this.iniciarEdicionEmpleado(); }
          else this.error = 'El empleado ya no está disponible.';
          this.changeDetectorRef.markForCheck();
        },
        error: e => { this.cargandoDashboard = false; this.error = e.error?.error ?? 'No se pudo cargar el empleado.'; this.changeDetectorRef.markForCheck(); }
      });
    }
    return;
  }
  if (this.accionAcceso === 'crear') this.mostrarFormulario = true;
  this.cargarDepartamentos();
  this.cargarEmpleados();
  this.cargarEstadosCartas();
  this.departamentosService.cambios$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => {
    this.cargarDepartamentos();
    this.cargarEmpleados();
  });
}

  get busqueda(): string {
    return this.busquedaControl.value ?? '';
  }

  normalizarNombre(event: Event, formulario: FormGroup, campo: string): void {
    const input = event.target as HTMLInputElement;
    const nombre = input.value.toUpperCase();
    if (input.value !== nombre) input.value = nombre;
    formulario.get(campo)?.setValue(nombre);
    formulario.get(campo)?.markAsDirty();
  }

  actualizarEstadoDesdeEncabezado(event: Event): void {
    const select = event.target as HTMLSelectElement;
    this.edicionEmpleadoForm.controls['Estado'].setValue(select.value === 'true');
    this.edicionEmpleadoForm.controls['Estado'].markAsDirty();
  }

    cargarDepartamentos(): void {
    this.departamentosService.obtenerTodos().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
        next: (respuesta) => {
        this.departamentos = respuesta.data ?? [];
        this.changeDetectorRef.markForCheck();
        },
        error: () => {
        this.error = 'No se pudieron cargar los departamentos';
        this.changeDetectorRef.markForCheck();
        }
    });
    }

  cambiarDepartamento(event: Event, edicion = false): void {
    const nombre = (event.target as HTMLSelectElement).value;
    const departamento = this.departamentos.find(d => d.Nombre_Departamento === nombre);
    const manager = (edicion ? this.edicionEmpleadoForm : this.empleadoForm).get(edicion ? 'Manager' : 'manager');
    manager?.setValue(departamento?.Manager_Asignado ?? '');
    manager?.markAsDirty();
    this.changeDetectorRef.markForCheck();
  }

  private sincronizarEmpleadoSeleccionado(): void {
    if (!this.empleadoSeleccionado) {
      return;
    }

    const actualizado = this.empleados.find(
      (empleado) => empleado.Payroll === this.empleadoSeleccionado?.Payroll
    );

    if (actualizado) {
      this.empleadoSeleccionado = actualizado;
      if (this.editandoEmpleado) {
        for (const campo of ['Departament', 'Manager'] as const) {
          const control = this.edicionEmpleadoForm.get(campo);
          if (control?.pristine) control.setValue(actualizado[campo] ?? '');
        }
      }
    }
    this.changeDetectorRef.markForCheck();
  }

  private actualizarCartaEnListado(carta: CartaResponsiva): void {
    this.cartasResponsivas = [
      carta,
      ...this.cartasResponsivas.filter((existente) => existente.id !== carta.id)
    ];
  }

  cargarEmpleados(): void {
    this.empleadosService.obtenerTodos().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (respuesta) => {
        this.empleados = respuesta.data ?? [];
        this.paginaActual = 1;
        if (this.destinoAcceso) {
          const destino = this.empleados.find(x => String(x.Payroll) === this.destinoAcceso);
          this.destinoAcceso = null;
          if (destino) this.seleccionarEmpleado(destino);
          else this.error = 'El registro del acceso directo ya no está disponible.';
        }
        this.sincronizarEmpleadoSeleccionado();
        this.changeDetectorRef.markForCheck();
      },
      error: () => {
        this.error = 'No se pudieron cargar los empleados';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  private cargarEstadosCartas(): void {
    this.cartasService.resumenEquipos().subscribe({
      next: (respuesta) => {
        if (!respuesta.success) {
          this.estadoCartaPorEquipo = new Map();
          this.cartasResponsivas = [];
          this.cargandoEstadosCartas = false;
          this.errorCargaEstadosCartas = true;
          this.changeDetectorRef.markForCheck();
          return;
        }

        this.cartasResponsivas = respuesta.data ?? [];
        this.estadoCartaPorEquipo = this.estadosCartasPorEquipo(this.cartasResponsivas);
        this.cargandoEstadosCartas = false;
        this.errorCargaEstadosCartas = false;
        this.changeDetectorRef.markForCheck();
      },
      error: () => {
        this.estadoCartaPorEquipo = new Map();
        this.cartasResponsivas = [];
        this.cargandoEstadosCartas = false;
        this.errorCargaEstadosCartas = true;
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  etiquetaEstadoCarta(serviceTag: string): string {
    const estado = this.estadoCartaPorEquipo.get(this.normalizarServiceTag(serviceTag));
    if (estado === 'FIRMADA') return 'Carta firmada';
    if (estado === 'ENVIADO') return 'Carta enviada';
    if (estado === 'SIN_ENVIAR') return 'Carta sin enviar';
    if (estado === 'CERRADA') return 'Carta cerrada';
    return 'Sin carta';
  }

  claseEstadoCarta(serviceTag: string): string {
    const estado = this.estadoCartaPorEquipo.get(this.normalizarServiceTag(serviceTag));
    if (estado === 'FIRMADA') return 'carta-state-badge carta-state-badge--signed';
    if (estado === 'ENVIADO') return 'carta-state-badge carta-state-badge--sent';
    if (estado === 'SIN_ENVIAR') return 'carta-state-badge carta-state-badge--pending';
    if (estado === 'CERRADA') return 'carta-state-badge carta-state-badge--closed';
    return 'carta-state-badge carta-state-badge--none';
  }

  private estadosCartasPorEquipo(cartas: CartaResponsiva[]): Map<string, CartaEstado> {
    const estados = new Map<string, CartaEstado>();
    for (const carta of cartas) {
      const serviceTag = this.normalizarServiceTag(carta.service_tag);
      if (!estados.has(serviceTag)) {
        estados.set(serviceTag, carta.estado);
      }
    }
    return estados;
  }

  private normalizarServiceTag(serviceTag: unknown): string {
    return String(serviceTag ?? '').trim().toLocaleUpperCase();
  }

  private tieneCartaValida(serviceTag: string): boolean {
    const estado = this.estadoCartaPorEquipo.get(this.normalizarServiceTag(serviceTag));
    return estado === 'SIN_ENVIAR' || estado === 'ENVIADO' || estado === 'FIRMADA';
  }

  cambiarVista(vista: 'todos' | 'activos' | 'inactivos'): void {
    this.vistaEmpleados = vista;
    this.paginaActual = 1;
  }

  reiniciarPaginacion(): void {
    this.paginaActual = 1;
  }

  cambiarPagina(pagina: number): void {
    if (pagina < 1 || pagina > this.totalPaginasEmpleados) return;
    this.paginaActual = pagina;
  }

  get totalEmpleadosFiltrados(): number {
    return this.empleadosFiltrados().length;
  }

  get totalPaginasEmpleados(): number {
    return Math.ceil(this.totalEmpleadosFiltrados / this.empleadosPorPagina);
  }

  empleadosDePagina(): Empleado[] {
    const inicio = (this.paginaActual - 1) * this.empleadosPorPagina;
    return this.empleadosFiltrados().slice(inicio, inicio + this.empleadosPorPagina);
  }

  cantidadActivos(): number {
    return this.empleados.filter((empleado) => empleado.Estado).length;
  }

  cantidadInactivos(): number {
    return this.empleados.filter((empleado) => !empleado.Estado).length;
  }
  
  empleadosFiltrados(): Empleado[] {
    const termino = this.busqueda.trim().toLowerCase();

    return this.empleados.filter((empleado: Empleado) =>
      (this.vistaEmpleados === 'todos' ||
        (this.vistaEmpleados === 'activos' && empleado.Estado) ||
        (this.vistaEmpleados === 'inactivos' && !empleado.Estado)) &&
      [
        empleado.Full_Name,
        empleado.Payroll,
        empleado.Area,
        empleado.Departament,
        empleado.CC,
        empleado.Correo,
        empleado.User_Name
      ].some((valor) => String(valor ?? '').toLowerCase().includes(termino))
    );
  }

  seleccionarEmpleado(empleado: Empleado): void {
    this.empleadoSeleccionado = empleado;
    this.editandoEmpleado = false;
    if (this.accionAcceso === 'editar') { this.accionAcceso = ''; this.iniciarEdicionEmpleado(); }
  }

  cerrarPerfil(): void {
    if (this.ocupadoDashboard) return;
    if (this.accionDashboard) { this.cancelarDashboard.emit(); return; }
    this.empleadoSeleccionado = null;
    this.editandoEmpleado = false;
  }

  editarEmpleado(empleado: Empleado): void {
    if (this.accionDashboard) return;
    void this.router.navigate(['/empleados', empleado.Payroll]);
  }

  iniciarEdicionEmpleado(): void {
    const empleado = this.empleadoSeleccionado;
    if (!empleado) return;
    this.limpiarVistaPreviaFotoEdicion();
    this.edicionEmpleadoForm.reset({
      ...empleado,
      Estado: empleado.Estado,
      Correo: empleado.Correo ?? ''
    });
    this.error = '';
    this.mensaje = '';
    this.editandoEmpleado = true;
    this.changeDetectorRef.markForCheck();
  }

  cancelarEdicionEmpleado(): void {
    if (this.ocupadoDashboard) return;
    if (this.accionDashboard) {
      this.limpiarVistaPreviaFotoEdicion();
      this.cancelarDashboard.emit();
      return;
    }
    if (this.empleadoSeleccionado) {
      this.edicionEmpleadoForm.reset({
      ...this.empleadoSeleccionado,
        Estado: this.empleadoSeleccionado.Estado,
        Correo: this.empleadoSeleccionado.Correo ?? ''
      });
    }
    this.limpiarVistaPreviaFotoEdicion();
    this.editandoEmpleado = false;
    this.error = '';
    this.changeDetectorRef.markForCheck();
  }

  guardarEdicionEmpleado(): void {
    const empleado = this.empleadoSeleccionado;
    if (!empleado || this.guardandoEdicionEmpleado) return;
    if (this.edicionEmpleadoForm.invalid) {
      this.edicionEmpleadoForm.markAllAsTouched();
      this.error = 'Revisa que el nombre y el CC sean válidos y que el correo tenga un formato correcto.';
      this.changeDetectorRef.markForCheck();
      return;
    }

    const valores = this.edicionEmpleadoForm.getRawValue() as Pick<Empleado, 'Full_Name' | 'User_Name' | 'Departament' | 'Manager' | 'Area' | 'Position' | 'OUnit' | 'CC' | 'Estado' | 'Correo'>;
    const correo = (valores.Correo ?? '').trim();
    const datos: Partial<Empleado> = {
      Full_Name: valores.Full_Name.trim().toUpperCase(),
      User_Name: (valores.User_Name ?? '').trim(),
      ...(this.edicionEmpleadoForm.get('Departament')?.dirty ? { Departament: (valores.Departament ?? '').trim() } : {}),
      ...(this.edicionEmpleadoForm.get('Manager')?.dirty ? { Manager: (valores.Manager ?? '').trim() } : {}),
      Area: (valores.Area ?? '').trim(),
      Position: (valores.Position ?? '').trim(),
      OUnit: (valores.OUnit ?? '').trim(),
      CC: Number(valores.CC),
      Estado: valores.Estado,
      Correo: correo
    };
    let solicitud: Partial<Empleado> | FormData = datos;
    if (this.fotoEdicionArchivo) {
      const formData = new FormData();
      Object.entries(datos).forEach(([campo, valor]) => {
        if (valor !== null && valor !== undefined) formData.append(campo, String(valor));
      });
      formData.append('foto', this.fotoEdicionArchivo);
      solicitud = formData;
    }
    this.changeDetectorRef.markForCheck();
    this.guardandoEdicionEmpleado = true;
    this.error = '';
    this.empleadosService.actualizar(empleado.Payroll, solicitud).subscribe({
      next: (respuesta) => {
        if (this.accionDashboard) {
          this.guardandoEdicionEmpleado = false;
          if (!respuesta.success) { this.error = respuesta.error ?? 'No se pudo guardar el empleado.'; this.changeDetectorRef.markForCheck(); return; }
          this.limpiarVistaPreviaFotoEdicion();
          this.guardadoDashboard.emit('Empleado actualizado correctamente');
          return;
        }
        const empleadoActualizado: Empleado = {
          ...empleado,
          ...datos,
          Correo: correo || undefined,
          ...respuesta.data
        };
        this.empleadoSeleccionado = empleadoActualizado;
        this.fotosNoDisponibles.delete(empleadoActualizado.Payroll);
        this.empleados = this.empleados.map((existente) =>
          existente.Payroll === empleadoActualizado.Payroll ? empleadoActualizado : existente
        );
        this.limpiarVistaPreviaFotoEdicion();
        this.editandoEmpleado = false;
        this.guardandoEdicionEmpleado = false;
        this.tipoMensaje = 'success';
        this.mensaje = empleadoActualizado.Estado
          ? 'Empleado actualizado correctamente'
          : 'Empleado actualizado y marcado como inactivo.';
        this.changeDetectorRef.detectChanges();
      },
      error: (respuesta) => {
        this.guardandoEdicionEmpleado = false;
        this.error = respuesta.error?.error ?? 'No se pudo actualizar el empleado';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  abrirReasignacionGeneral(): void {
    if (!this.empleadoSeleccionado) {
      return;
    }
    this.equipoParaReasignar = null;
    this.equiposParaReasignar = (this.empleadoSeleccionado.Equipos ?? [])
      .filter((equipo) => Boolean(equipo.Service_Tag))
      .map((equipo) => ({
        ...equipo,
        Payroll: this.empleadoSeleccionado?.Payroll ?? null,
        Empleado: {
          Payroll: this.empleadoSeleccionado?.Payroll ?? 0,
          Full_Name: this.empleadoSeleccionado?.Full_Name ?? 'Sin asignar'
        }
      }));
  }

  cerrarReasignacion(): void {
    this.equipoParaReasignar = null;
    this.equiposParaReasignar = [];
  }

  finalizarReasignacion(): void {
    this.cerrarReasignacion();
    this.tipoMensaje = 'info';
    this.mensaje = 'Equipo reasignado correctamente';
    this.error = '';
    this.cargarEmpleados();
    this.cargarEstadosCartas();
  }

  abrirEquipo(serviceTag: string): void {
    void this.router.navigate(['/equipos', serviceTag]);
  }

  iniciales(empleado: Empleado): string {
    return empleado.Full_Name
      .split(/\s+/)
      .filter(Boolean)
      .slice(0, 2)
      .map((nombre) => nombre[0])
      .join('')
      .toUpperCase();
  }

  equiposDelEmpleado(empleado: Empleado): NonNullable<Empleado['Equipos']> {
    return empleado.Equipos ?? [];
  }

  equiposDisponiblesCarta(empleado: Empleado): EquipoAsignado[] {
    if (this.cargandoEstadosCartas || this.errorCargaEstadosCartas) {
      return [];
    }
    return this.equiposDelEmpleado(empleado).filter((equipo) =>
      !this.tieneCartaValida(equipo.Service_Tag)
    );
  }

  private esEquipoTelefono(equipo: EquipoAsignado): boolean {
    return equipo.Tipo_Equipo_Categoria === 'CELLPHONE';
  }

  lineasDelEmpleado(empleado: Empleado): NonNullable<Empleado['Equipos']> {
    return this.equiposDelEmpleado(empleado)
      .filter((equipo) => Boolean(equipo.Numero_Telefono));
  }

  abrirCarta(tipo: 'INDIVIDUAL' | 'COMPARTIDA', equipo?: EquipoAsignado): void {
    if (!this.empleadoSeleccionado) {
      return;
    }

    this.tipoCartaModal = tipo;
    const equipoDisponible = equipo && this.equiposDisponiblesCarta(this.empleadoSeleccionado).some(
      (equipoElegible) => equipoElegible.Service_Tag === equipo.Service_Tag
    );
    this.equipoInicialCarta = equipoDisponible ? equipo : null;
    this.error = '';
    this.mensaje = '';
    this.mostrarModalCarta = true;

  }

  cerrarModalCarta(): void {
    this.mostrarModalCarta = false;
    this.tipoCartaModal = null;
    this.equipoInicialCarta = null;
    this.changeDetectorRef.markForCheck();
  }

  cartaGenerada(carta: CartaResponsiva): void {
    this.actualizarCartaEnListado(carta);
    this.estadoCartaPorEquipo.set(this.normalizarServiceTag(carta.service_tag), carta.estado);
    this.tipoMensaje = 'success';
    this.mensaje = `Carta generada: ${carta.nombre_archivo ?? 'PDF'}. Puedes revisar el PDF y enviarla desde esta ventana.`;
    this.changeDetectorRef.markForCheck();
  }

  cartaEnviada(carta: CartaResponsiva): void {
    this.actualizarCartaEnListado(carta);
    this.estadoCartaPorEquipo.set(this.normalizarServiceTag(carta.service_tag), carta.estado);
    this.tipoMensaje = 'success';
    this.mensaje = carta.seguimiento_individual ? 'Seguimiento de participantes actualizado.' : `Carta enviada por correo correctamente: ${carta.nombre_archivo ?? 'PDF'}.`;
    this.changeDetectorRef.markForCheck();
  }

  fotoSeleccionada: string | null = null;
  private fotoArchivoSeleccionado: File | null = null;
  fotoEdicionPreview: string | null = null;
  fotoEdicionArchivo: File | null = null;

  private limpiarVistaPreviaFotoEdicion(): void {
    if (this.fotoEdicionPreview?.startsWith('blob:')) {
      URL.revokeObjectURL(this.fotoEdicionPreview);
    }
    this.fotoEdicionPreview = null;
    this.fotoEdicionArchivo = null;
  }

  abrirSelectorFoto(input: HTMLInputElement): void {
    if (this.guardandoEdicionEmpleado) return;
    if (typeof input.showPicker !== 'function') {
      input.click();
      return;
    }
    try {
      input.showPicker();
    } catch {
      input.click();
    }
  }

  async seleccionarFotoEdicion(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    if (!file) return;

    try {
      const optimized = await optimizeEmployeePhoto(file);
      if (this.fotoEdicionPreview?.startsWith('blob:')) URL.revokeObjectURL(this.fotoEdicionPreview);
      this.fotoEdicionArchivo = optimized;
      this.fotoEdicionPreview = URL.createObjectURL(optimized);
      this.error = '';
    } catch (error) {
      this.fotoEdicionArchivo = null;
      if (this.fotoEdicionPreview?.startsWith('blob:')) URL.revokeObjectURL(this.fotoEdicionPreview);
      this.fotoEdicionPreview = null;
      this.error = error instanceof Error ? error.message : 'No se pudo procesar la foto.';
      input.value = '';
    }
    this.changeDetectorRef.markForCheck();
  }

  private limpiarVistaPreviaFoto(): void {
    if (this.fotoSeleccionada?.startsWith('blob:')) {
      URL.revokeObjectURL(this.fotoSeleccionada);
    }
    this.fotoSeleccionada = null;
    this.fotoArchivoSeleccionado = null;
  }

  async seleccionarFoto(event: Event): Promise<void> {
    this.empleadoForm.markAsDirty();
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    if (!file) {
      this.limpiarVistaPreviaFoto();
      return;
    }

    try {
      const optimized = await optimizeEmployeePhoto(file);
      if (this.fotoSeleccionada?.startsWith('blob:')) URL.revokeObjectURL(this.fotoSeleccionada);
      this.fotoArchivoSeleccionado = optimized;
      this.fotoSeleccionada = URL.createObjectURL(optimized);
      this.error = '';
    } catch (error) {
      this.fotoArchivoSeleccionado = null;
      this.limpiarVistaPreviaFoto();
      this.error = error instanceof Error ? error.message : 'No se pudo procesar la foto.';
      input.value = '';
    }
    this.changeDetectorRef.markForCheck();
  }
  obtenerUrlFoto(fotoUrl?: string): string {
    if (!fotoUrl) {
      return '';
    }

    const rutaFoto = fotoUrl.indexOf('/api/empleados/fotos/');
    return rutaFoto >= 0 ? fotoUrl.slice(rutaFoto) : fotoUrl;
  }

  marcarFotoNoDisponible(payroll: number): void {
    this.fotosNoDisponibles.add(payroll);
  }

  guardarEmpleado(): void {
    if (this.guardandoEmpleado) return;
    if (this.empleadoForm.invalid) {
      this.empleadoForm.markAllAsTouched();
      this.error = this.empleadoForm.get('correo')?.hasError('email')
        ? 'El correo electrónico no es válido'
        : 'Completa los campos obligatorios, incluido Payroll';
      this.mensaje = '';
      this.changeDetectorRef.markForCheck();
      return;
    }

    const datos = new FormData();
    const valores = this.empleadoForm.getRawValue();
    valores.full_name = String(valores.full_name ?? '').trim().toUpperCase();

    Object.entries(valores).forEach(([campo, valor]) => {
      if (campo !== 'foto' && valor !== null && valor !== undefined) {
        datos.append(campo, String(valor));
      }
    });

    if (this.fotoArchivoSeleccionado) {
      datos.append('foto', this.fotoArchivoSeleccionado);
    }

    this.guardandoEmpleado = true;
    this.empleadosService.crear(datos).subscribe({
      next: (respuesta) => {
        this.guardandoEmpleado = false;
        if (this.accionDashboard) {
          if (!respuesta.success) { this.error = respuesta.error ?? 'No se pudo crear el empleado.'; this.changeDetectorRef.markForCheck(); return; }
          this.limpiarVistaPreviaFoto();
          this.guardadoDashboard.emit('Empleado creado correctamente');
          return;
        }
        this.tipoMensaje = 'success';
        this.mensaje = 'Empleado creado correctamente';
        this.error = '';
        if (respuesta.data) {
          this.empleados = [...this.empleados, respuesta.data];
        }
        this.empleadoForm.reset({
          payroll: '',
          full_name: '',
          foto: null,
          departament: '',
          area: '',
          position: '',
          ounit: '',
          manager: '',
          Estado: true,
          cc: '',
          correo: ''
        });
        this.limpiarVistaPreviaFoto();
        this.mostrarFormulario = false;
        this.changeDetectorRef.markForCheck();
      },
      error: (respuesta) => {
        this.guardandoEmpleado = false;
        this.error = respuesta.error?.error ?? 'No se pudo crear el empleado';
        this.mensaje = '';
        this.changeDetectorRef.markForCheck();
      }
    });
  }


  archivoSeleccionado(event: Event): void {
    const input = event.target as HTMLInputElement;
    const archivo = input.files?.[0];
    if (!archivo || this.cargandoExcel) return;
    this.archivoExcel = archivo;
    this.vistaPreviaExcel = null;
    this.cargandoExcel = true;
    this.mensaje = '';
    this.error = '';
    this.changeDetectorRef.markForCheck();
    this.empleadosService.previsualizarExcel(archivo).subscribe({
      next: (respuesta) => {
        this.vistaPreviaExcel = respuesta;
        this.cargandoExcel = false;
        input.value = '';
        this.changeDetectorRef.markForCheck();
      },
      error: (err) => {
        this.error = err.error?.error ?? 'No se pudo revisar el archivo Excel';
        this.cargandoExcel = false;
        this.archivoExcel = null;
        input.value = '';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  cancelarExcel(): void {
    if (this.cargandoExcel) return;
    this.dialogoExcel?.close();
    this.archivoExcel = null;
    this.vistaPreviaExcel = null;
  }

  get filasExcelVisibles() {
    return this.vistaPreviaExcel?.filas.filter(f => f.accion === 'Nuevo' || f.accion === 'Actualizar' || f.error) ?? [];
  }

  get cambiosExcel(): number {
    return (this.vistaPreviaExcel?.nuevos ?? 0) + (this.vistaPreviaExcel?.actualizados ?? 0) + this.cambiosDepartamentosExcel;
  }

  get cambiosDepartamentosExcel(): number {
    return (this.vistaPreviaExcel?.departamentos ?? []).filter(d => d.accion === 'Nuevo' || d.accion === 'Actualizar').length;
  }

  get referenciasPorElegirExcel(): number {
    return (this.vistaPreviaExcel?.departamentos ?? []).filter(d => d.referenciaEditable && !d.referenciaPropuesta).length;
  }

  elegirReferenciaExcel(departamento: NonNullable<EmpleadosPreview['departamentos']>[number], referencia: string): void {
    departamento.referenciaPropuesta = departamento.managers.includes(referencia) ? referencia : null;
    departamento.requiereSeleccion = !departamento.referenciaPropuesta;
    this.changeDetectorRef.markForCheck();
  }

  get bloqueoExcel(): string {
    if (!this.vistaPreviaExcel) return 'Espera a que termine la revisión del archivo.';
    if (this.vistaPreviaExcel.errores > 0) return 'Corrige las filas con errores y vuelve a seleccionar el archivo para importar.';
    if (this.referenciasPorElegirExcel > 0) return `Elige la referencia de ${this.referenciasPorElegirExcel} departamento(s) con varios managers.`;
    if (this.cambiosExcel === 0) return 'Todo está actualizado. No hay cambios de empleados ni departamentos que guardar.';
    return '';
  }

  confirmarExcel(): void {
    if (this.cargandoExcel) return;
    if (!this.archivoExcel || this.bloqueoExcel) {
      this.error = this.bloqueoExcel || 'Selecciona nuevamente el archivo.';
      this.changeDetectorRef.markForCheck();
      return;
    }
    this.cargandoExcel = true;
    this.error = '';
    const referencias = Object.fromEntries((this.vistaPreviaExcel?.departamentos ?? [])
      .filter(d => d.referenciaEditable && !!d.referenciaPropuesta)
      .map(d => [d.departamento, d.referenciaPropuesta!]));
    this.empleadosService.CargarExcel(this.archivoExcel, referencias).subscribe({
      next: (respuesta) => {
        this.tipoMensaje = 'success';
        this.mensaje = respuesta.mensaje ?? 'Empleados procesados correctamente';
        this.cargandoExcel = false;
        this.cancelarExcel();
        this.cargarEmpleados();
        this.cargarDepartamentos();
        this.changeDetectorRef.markForCheck();
      },
      error: (err) => {
        this.error = err.status === 401
          ? 'Tu sesión terminó. Inicia sesión nuevamente para importar.'
          : err.error?.error ?? 'No se pudo guardar el archivo Excel. Puedes volver a intentarlo.';
        this.cargandoExcel = false;
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  descargarPlantilla(): void {
    const url = 'assets/plantilla_empleados.xlsx';
    const link = document.createElement('a');
    link.href = url;
    link.download = 'plantilla_empleados.xlsx';
    document.body.appendChild(link);
    link.click();
    document.body.removeChild(link);
    this.tipoMensaje = 'success';
    this.mensaje = 'Plantilla de empleados descargada correctamente';
    this.error = '';
    this.changeDetectorRef.markForCheck();
  }

  mensajealerta(mensaje: string, tipo: 'exito' | 'error'): void {
    if (tipo === 'exito') {
      this.tipoMensaje = 'success';
    }
    this.mensaje = tipo === 'exito' ? mensaje : '';
    this.error = tipo === 'error' ? mensaje : '';
    this.changeDetectorRef.markForCheck();
  }

  CargarEmpleadosExcel(): void {
    const input = document.createElement('input');
    input.type = 'file';
    input.accept = '.xlsx, .xls';
    input.addEventListener('change', (event) => this.archivoSeleccionado(event));
    input.click();
  }
  ContarEquiposAsignados(empleado: Empleado): number {
    const serviceTagsAsignados = new Set(
      (empleado.Equipos ?? []).map((equipo) => this.normalizarServiceTag(equipo.Service_Tag))
    );
    const serviceTagsCompartidos = this.equiposCompartidosDeEmpleado(empleado)
      .map((equipo) => this.normalizarServiceTag(equipo.service_tag));
    return new Set([...serviceTagsAsignados, ...serviceTagsCompartidos]).size;
  }

  equiposCompartidosDeEmpleado(empleado: Empleado): EquipoCompartidoCarta[] {
    return this.cartasService.equiposCompartidosDeEmpleado(this.cartasResponsivas, empleado.Payroll);
  }

  resumenCarta(serviceTag: string): CartaResponsiva | null {
    return this.cartasService.cartaRecienteDeEquipo(this.cartasResponsivas, serviceTag);
  }

  personasCompartidasDeEquipo(serviceTag: string): PersonaCarta[] {
    return this.cartasService.personasCompartidasDeEquipo(this.cartasResponsivas, serviceTag);
  }

  nombresCompartidosDeEquipo(serviceTag: string): string {
    return this.personasCompartidasDeEquipo(serviceTag)
      .map((persona) => persona.nombre?.trim() || `Payroll ${persona.payroll}`)
      .join(', ');
  }

  abrirEquipoCompartido(serviceTag: string): void {
    void this.router.navigate(['/equipos', serviceTag], { queryParams: { compartido: 'true' } });
  }

}
