import { CommonModule, Location } from '@angular/common';
import { ChangeDetectorRef, Component, DestroyRef, EventEmitter, Input, Output, inject, OnInit } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormBuilder, FormControl, FormsModule, ReactiveFormsModule, Validators } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { EquipoTelefono, Linea, LineaPayload } from '../../../../models/linea.model';
import { MovimientoEquipo } from '../../../../models/equipos.model';
import { Empleado } from '../../../../models/empleados.model';
import { LineasImportacionComponent } from '../../../../shared/components/lineas-importacion/lineas-importacion.component';
import { LineasService } from '../../../../services/lineas.service';
import { ReportesService } from '../../../../services/reportes.service';
import { EquiposService } from '../../../../services/equipos.service';
import { EmpleadosService } from '../../../../services/empleados.service';
import { finalize, timeout } from 'rxjs'
import { NgIconComponent, provideIcons } from '@ng-icons/core';

import { phosphorPhoneCallBold } from '@ng-icons/phosphor-icons/bold';
import { AlertComponent } from '../../../../shared/components/alert/alert.component';
import type { AlertType } from '../../../../shared/components/alert/alert.component';
import { DialogService } from '../../../../shared/services/dialog.service';
import { SearchClearDirective } from '../../../../shared/directives/search-clear.directive';
import { SearchHighlightComponent } from '../../../../shared/components/search-highlight/search-highlight.component';

@Component({
  selector: 'app-lineas',
  host: { '[class.dashboard-action]': '!!accionDashboard' },
  standalone: true,
  imports: [LineasImportacionComponent, CommonModule, FormsModule, ReactiveFormsModule, AlertComponent, NgIconComponent, SearchClearDirective, SearchHighlightComponent],
  viewProviders: [provideIcons({ phosphorPhoneCallBold })],
  templateUrl: './lineas.component.html',
  styleUrls: ['./lineas.component.css', '../../../../shared/styles/dashboard-action.css']
})
export class LineasComponent implements OnInit {
  @Input() accionDashboard = '';
  @Input() registroDashboard = '';
  @Output() guardadoDashboard = new EventEmitter<string>();
  @Output() cancelarDashboard = new EventEmitter<void>();
  private readonly destroyRef = inject(DestroyRef);
  cargandoDashboard = false;
  transfiriendoDashboard = false;
  get ocupadoDashboard(): boolean { return this.guardando || this.transfiriendoDashboard; }
  private destinoAcceso = inject(ActivatedRoute).snapshot.queryParamMap.get('target');
  accionAcceso = inject(ActivatedRoute).snapshot.queryParamMap.get('accion') ?? '';

  paginaActual = 1;
  readonly lineasPorPagina = 100;
  readonly avisoEquipoFueraInventario = 'El equipo asociado no está disponible en inventario. Puedes editar los datos de la línea, pero para vincularla o asignar el equipo debe estar disponible en inventario.';
  lineas: Linea[] = [];
  busquedaControl = new FormControl('');
  estadoFiltro: 'Todas' | 'Activa' | 'Suspendida' | 'Sin equipo' = 'Todas';
  mostrarFormulario = false;
  editando: Linea | null = null;
  cargando = false;
  guardando = false;
  generandoReporte = false;
  formatoCalculo: 'pdf' | 'excel' | null = null;
  error = '';
  mensaje = '';
  tipoMensaje: AlertType = 'success';
  busquedaServiceTag = '';
  equiposTelefonoCatalogo: EquipoTelefono[] = [];
  equiposTelefono: EquipoTelefono[] = [];
  buscandoEquipos = false;
  errorBusquedaEquipos = '';
  mostrarCambio = false;
  terminoOrigen = '';
  lineasOrigen: Linea[] = [];
  lineaOrigen: Linea | null = null;
  errorBusquedaOrigen = '';
  terminoDestino = '';
  equiposDestino: EquipoTelefono[] = [];
  equipoDestino: EquipoTelefono | null = null;
  lineaSeleccionada: Linea | null = null;
  fotosEmpleadoNoDisponibles = new Set<number>();
  pestanaLinea: 'detalle' | 'trace' = 'detalle';
  editandoEnSlide = false;
  historialLinea: MovimientoEquipo[] = [];
  cargandoTrace = false;
  mostrarAsignacion = false;
  empleados: Empleado[] = [];
  busquedaEmpleado = '';
  empleadoSeleccionado: number | null = null;
  equipoSeleccionadoParaVincular: EquipoTelefono | null = null;
  asignando = false;
  buscandoCambio = false;

  obtenerUrlFotoEmpleado(fotoUrl?: string | null): string {
    if (!fotoUrl) return '';
    const rutaFoto = fotoUrl.indexOf('/api/empleados/fotos/');
    return rutaFoto >= 0 ? fotoUrl.slice(rutaFoto) : fotoUrl;
  }

  marcarFotoEmpleadoNoDisponible(payroll: number | null): void {
    if (payroll === null) return;
    this.fotosEmpleadoNoDisponibles.add(payroll);
    this.changeDetectorRef.markForCheck();
  }

  lineaForm;

  constructor(
    private formBuilder: FormBuilder,
    private lineasService: LineasService,
    private reportesService: ReportesService,
    private equiposService: EquiposService,
    private empleadosService: EmpleadosService,
    private changeDetectorRef: ChangeDetectorRef,
    private readonly dialogs: DialogService,
    private location: Location,
    private router: Router
  ) {
    this.lineaForm = this.formBuilder.nonNullable.group({
      Service_Tag: ['', [Validators.required, Validators.maxLength(50)]],
      Numero_Telefono: ['', [Validators.required, Validators.minLength(10), Validators.maxLength(10), Validators.pattern(/^[0-9]{10}$/)]],
      Account: ['', [Validators.required, Validators.maxLength(100), Validators.pattern(/^[0-9]+$/)]],
      Total_cuenta: [null as number | null, [
        Validators.required,
        Validators.min(0),
        Validators.max(9999999999.99),
        Validators.pattern(/^\d+(\.\d{1,2})?$/)
      ]],
      Estado: ['Activa' as 'Activa' | 'Suspendida', Validators.required]
    });
  }

  ngOnInit(): void {
    if (this.accionDashboard) {
      this.cargarEquiposTelefono();
      if (this.accionDashboard === 'crear') this.abrirCrear();
      else if (this.accionDashboard === 'cambio') this.abrirCambioLinea();
      else {
        this.cargandoDashboard = true;
        this.lineasService.buscarLineas(this.registroDashboard).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
          next: r => {
            this.cargandoDashboard = false;
            const linea = r.success ? r.data?.find(l => l.Service_Tag === this.registroDashboard) : undefined;
            if (linea) this.abrirEditar(linea);
            else this.error = 'La línea ya no está disponible.';
            this.changeDetectorRef.markForCheck();
          },
          error: e => { this.cargandoDashboard = false; this.error = e.error?.error ?? 'No se pudo cargar la línea.'; this.changeDetectorRef.markForCheck(); }
        });
      }
      return;
    }
    this.cargarLineas();
    this.cargarEquiposTelefono();
    if (this.accionAcceso === 'crear') this.abrirCrear();
    if (this.accionAcceso === 'cambio') this.abrirCambioLinea();
  }

  get busqueda(): string {
    return this.busquedaControl.value ?? '';
  }

  get totalPaginasLineas(): number {
    return Math.max(1, Math.ceil(this.lineasFiltradas().length / this.lineasPorPagina));
  }

  get inicioPaginaLineas(): number {
    return this.lineasFiltradas().length ? (this.paginaActual - 1) * this.lineasPorPagina + 1 : 0;
  }

  get finPaginaLineas(): number {
    return Math.min(this.paginaActual * this.lineasPorPagina, this.lineasFiltradas().length);
  }

  get hayPaginaAnterior(): boolean {
    return this.paginaActual > 1;
  }

  get hayPaginaSiguiente(): boolean {
    return this.paginaActual < this.totalPaginasLineas;
  }

  reiniciarPagina(): void {
    this.paginaActual = 1;
  }

  cambiarEstadoFiltro(estado: 'Todas' | 'Activa' | 'Suspendida' | 'Sin equipo'): void {
    this.estadoFiltro = estado;
    this.paginaActual = 1;
  }

  cambiarPagina(pagina: number): void {
    this.paginaActual = Math.min(Math.max(1, pagina), this.totalPaginasLineas);
  }

  lineasPaginadas(): Linea[] {
    const inicio = (this.paginaActual - 1) * this.lineasPorPagina;
    return this.lineasFiltradas().slice(inicio, inicio + this.lineasPorPagina);
  }

  regresar(): void {
    this.location.back();
  }

  private sincronizarLineaSeleccionada(): void {
    if (!this.lineaSeleccionada) {
      return;
    }

    const lineaActual = this.lineas.find((linea) => linea.Service_Tag === this.lineaSeleccionada?.Service_Tag);
    if (!lineaActual) {
      return;
    }

    this.lineaSeleccionada = { ...lineaActual };
    if (this.editandoEnSlide) {
      this.lineaForm.reset({
        Service_Tag: this.lineaSeleccionada.Service_Tag,
        Numero_Telefono: this.lineaSeleccionada.Numero_Telefono ?? '',
        Account: this.lineaSeleccionada.Account ?? '',
        Total_cuenta: this.lineaSeleccionada.Total_cuenta,
        Estado: this.lineaSeleccionada.Estado_Linea
      });
    }
  }

  cargarLineas(): void {
    this.cargando = true;
    this.error = '';
    this.lineasService.obtenerTodas().subscribe({
      next: (respuesta) => {
        this.lineas = respuesta.data ?? [];
        this.paginaActual = 1;
        if (this.destinoAcceso) {
          const destino = this.lineas.find(x => String(x.Service_Tag) === this.destinoAcceso);
          this.destinoAcceso = null;
          if (destino) this.abrirLinea(destino);
          else this.error = 'El registro del acceso directo ya no está disponible.';
        }
        this.completarMarcaModeloLineas();
        this.sincronizarLineaSeleccionada();
        this.cargando = false;
        this.changeDetectorRef.markForCheck();
      },
      error: (respuesta) => {
        this.error = respuesta.error?.error ?? 'No se pudieron cargar las líneas telefónicas';
        this.cargando = false;
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  lineasFiltradas(): Linea[] {
    const texto = this.busqueda.trim().toLowerCase();
    return this.lineas.filter((linea) => {
      const coincideBusqueda = !texto || [
        linea.Service_Tag,
        linea.Numero_Telefono,
        linea.Account,
        linea.Estado,
        linea.Marca,
        linea.Modelo,
        linea.Usuario,
        linea.Payroll,
        linea.CC
      ].some((valor) => String(valor ?? '').toLowerCase().includes(texto));

      return coincideBusqueda &&
        (this.estadoFiltro === 'Todas' || linea.Estado === this.estadoFiltro);
    });
  }

  resumenImportes() {
    const filtrando = this.estadoFiltro !== 'Todas' || this.busqueda.trim().length > 0;
    const filtradas = filtrando ? this.lineasFiltradas() : this.lineas;
    const general = this.sumarImportes(this.lineas);
    return {
      general,
      filtradas: filtrando ? this.sumarImportes(filtradas) : general,
      cantidadFiltradas: filtradas.length,
      filtrando
    };
  }

  private sumarImportes(lineas: Linea[]): { total: number; sinImporte: number } {
    let centavos = 0;
    let sinImporte = 0;
    for (const linea of lineas) {
      const importe = linea.Total_cuenta;
      if (importe === null || !Number.isFinite(importe)) {
        sinImporte++;
      } else {
        centavos += Math.round(importe * 100);
      }
    }
    return { total: centavos / 100, sinImporte };
  }

  equipoElegido(): EquipoTelefono | undefined {
    return this.equiposTelefonoCatalogo.find(e => e.Service_Tag === this.lineaForm.controls.Service_Tag.value);
  }

  abrirCrear(): void {
    this.editando = null;
    this.busquedaServiceTag = '';
    this.equiposTelefono = [];
    this.lineaForm.reset({
      Service_Tag: '',
      Numero_Telefono: '',
      Account: '',
      Total_cuenta: null,
      Estado: 'Activa'
    });
    this.buscarEquiposTelefono();
    this.mostrarFormulario = true;
    this.error = '';
  }

  abrirEditar(linea: Linea): void {
    this.editando = linea;
    this.lineaSeleccionada = linea;
    this.editandoEnSlide = true;
    this.pestanaLinea = 'detalle';
    this.busquedaServiceTag = '';
    this.equiposTelefono = [];
    this.lineaForm.reset({
      Service_Tag: linea.Service_Tag,
      Numero_Telefono: linea.Numero_Telefono ?? '',
      Account: linea.Account ?? '',
      Total_cuenta: linea.Total_cuenta,
      Estado: linea.Estado_Linea === 'Suspendida' ? 'Suspendida' : 'Activa'
    });
    this.mostrarFormulario = false;
    this.error = '';
    this.changeDetectorRef.markForCheck();
  }

  abrirLinea(linea: Linea): void {
    if (this.accionAcceso === 'editar') { this.accionAcceso = ''; this.abrirEditar(linea); return; }
    this.lineaSeleccionada = linea;
    this.pestanaLinea = 'detalle';
    this.editandoEnSlide = false;
    this.historialLinea = [];
    this.cargandoTrace = false;
    this.cargarTraceLinea(linea.Service_Tag);
  }

  private cargarTraceLinea(serviceTag: string): void {
    this.cargandoTrace = true;
    this.equiposService.getHistorial(serviceTag).subscribe({
      next: (respuesta) => {
        this.historialLinea = respuesta.data ?? [];
        this.cargandoTrace = false;
        this.changeDetectorRef.markForCheck();
      },
      error: () => {
        this.historialLinea = [];
        this.cargandoTrace = false;
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  cerrarLinea(): void {
    if (this.accionDashboard) { if (!this.ocupadoDashboard) this.cancelarDashboard.emit(); return; }
    this.lineaSeleccionada = null;
    this.editandoEnSlide = false;
    this.mostrarAsignacion = false;
  }

  abrirEmpleadoDesdeLinea(linea: Linea): void {
    if (linea.Payroll !== null && linea.Payroll !== undefined) {
      void this.router.navigate(['/empleados', linea.Payroll]);
    }
  }

  abrirAsignacion(): void {
    if (!this.lineaSeleccionada) return;
    this.error = '';
    this.busquedaEmpleado = '';
    this.empleadoSeleccionado = null;
    this.equipoSeleccionadoParaVincular = null;
    this.mostrarAsignacion = true;
    this.changeDetectorRef.markForCheck();
    if (!this.lineaSeleccionada.Equipo_En_Inventario) return;

    this.empleadosService.obtenerTodos().subscribe({
      next: (respuesta) => {
        this.empleados = (respuesta.data ?? []).filter(
          (empleado) => empleado.Estado && empleado.CC !== null &&
            empleado.CC !== undefined && empleado.Payroll !== this.lineaSeleccionada?.Payroll
        );
        this.changeDetectorRef.markForCheck();
      },
      error: (respuesta) => {
        this.error = respuesta.error?.error ?? 'No se pudieron cargar los empleados';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  cerrarAsignacion(): void {
    this.mostrarAsignacion = false;
    this.empleadoSeleccionado = null;
    this.equipoSeleccionadoParaVincular = null;
  }

  equiposParaVincular(): EquipoTelefono[] {
    const termino = this.busquedaEmpleado.trim().toLowerCase();
    return this.equiposTelefonoCatalogo.filter((equipo) => {
      if (!equipo.Puede_Registrar_Linea || equipo.Tiene_Datos_Linea) return false;
      return !termino || [equipo.Service_Tag, equipo.Marca, equipo.Modelo, equipo.Usuario, equipo.Payroll, equipo.CC]
        .some((valor) => String(valor ?? '').toLowerCase().includes(termino));
    }).slice(0, 20);
  }

  seleccionarEquipoParaVincular(equipo: EquipoTelefono): void {
    if (!equipo.Puede_Registrar_Linea || equipo.Tiene_Datos_Linea) return;
    this.equipoSeleccionadoParaVincular = equipo;
  }

  vincularLinea(): void {
    const linea = this.lineaSeleccionada;
    const equipo = this.equipoSeleccionadoParaVincular;
    if (!linea || !equipo || linea.Equipo_En_Inventario || !equipo.Puede_Registrar_Linea || equipo.Tiene_Datos_Linea) return;

    this.asignando = true;
    this.error = '';
    this.lineasService.actualizar(linea.Service_Tag, {
      Service_Tag: equipo.Service_Tag,
      Numero_Telefono: linea.Numero_Telefono ?? '',
      Account: linea.Account ?? '',
      Total_cuenta: linea.Total_cuenta,
      Estado: linea.Estado_Linea
    }).pipe(finalize(() => {
      this.asignando = false;
      this.changeDetectorRef.markForCheck();
    })).subscribe({
      next: (respuesta) => {
        if (respuesta.data) {
          this.lineas = [...this.lineas.filter((actual) => actual.Service_Tag !== linea.Service_Tag), respuesta.data];
          this.lineaSeleccionada = respuesta.data;
        }
        this.mensaje = 'Línea vinculada al equipo correctamente';
        this.tipoMensaje = 'success';
        this.cerrarAsignacion();
        this.cargarLineas();
        this.cargarEquiposTelefono();
      },
      error: (respuesta) => {
        this.error = respuesta.error?.error ?? 'No se pudo vincular la línea al equipo';
      }
    });
  }

  empleadosParaAsignar(): Empleado[] {
    const termino = this.busquedaEmpleado.trim().toLowerCase();
    const empleadosDisponibles = this.empleados.filter(
      (empleado) => empleado.Payroll !== this.lineaSeleccionada?.Payroll
    );

    if (!termino) return empleadosDisponibles;
    return empleadosDisponibles.filter((empleado) => [
      empleado.Payroll,
      empleado.Full_Name,
      empleado.Departament,
      empleado.Area,
      empleado.CC
    ].some((valor) => String(valor ?? '').toLowerCase().includes(termino)));
  }

  seleccionarEmpleado(payroll: number): void {
    this.empleadoSeleccionado = payroll;
  }

  asignarLinea(): void {
    if (!this.lineaSeleccionada || this.empleadoSeleccionado === null) return;
    if (!this.lineaSeleccionada.Equipo_En_Inventario) {
      this.error = this.avisoEquipoFueraInventario;
      this.cerrarAsignacion();
      return;
    }
    if (this.empleadoSeleccionado === this.lineaSeleccionada.Payroll) {
      this.error = 'La línea ya está asignada a ese empleado';
      return;
    }
    this.asignando = true;
    this.equiposService.reasignarEquipo(this.lineaSeleccionada.Service_Tag, this.empleadoSeleccionado).pipe(
      timeout(15000),
      finalize(() => {
        this.asignando = false;
        this.changeDetectorRef.markForCheck();
      })
    ).subscribe({
      next: () => {
        const payroll = this.empleadoSeleccionado!;
        const empleado = this.empleados.find((actual) => actual.Payroll === payroll);
        this.lineas = this.lineas.map((linea) => linea.Service_Tag === this.lineaSeleccionada?.Service_Tag
          ? { ...linea, Payroll: payroll, Usuario: empleado?.Full_Name ?? null }
          : linea
        );
        this.sincronizarLineaSeleccionada();
        this.mensaje = 'Línea asignada correctamente';
        this.tipoMensaje = 'info';
        this.error = '';
        this.cerrarAsignacion();
        this.cargarLineas();
        this.changeDetectorRef.markForCheck();
      },
      error: (respuesta) => {
        this.error = respuesta.name === 'TimeoutError'
          ? 'La asignación tardó demasiado. Actualiza las líneas para confirmar el resultado.'
          : respuesta.error?.error ?? 'No se pudo asignar la línea';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  cancelarEdicionEnSlide(): void {
    if (this.accionDashboard) { if (!this.ocupadoDashboard) this.cancelarDashboard.emit(); return; }
    this.editandoEnSlide = false;
    this.editando = null;
  }

  cerrarFormulario(): void {
    if (this.guardando) return;
    if (this.accionDashboard) { this.cancelarDashboard.emit(); return; }
    this.mostrarFormulario = false;
    this.editando = null;
    this.lineaForm.reset({
      Service_Tag: '',
      Numero_Telefono: '',
      Account: '',
      Total_cuenta: null,
      Estado: 'Activa'
    });
    this.busquedaServiceTag = '';
    this.equiposTelefono = [];
    this.errorBusquedaEquipos = '';
  }

  actualizarBusquedaEquiposTelefono(): void {
    this.errorBusquedaEquipos = '';
    if (this.lineaForm.controls.Service_Tag.value !== this.busquedaServiceTag.trim()) {
      this.lineaForm.controls.Service_Tag.setValue('');
    }
    this.buscarEquiposTelefono();
  }

  cargarEquiposTelefono(): void {
    this.buscandoEquipos = true;
    this.lineasService.obtenerEquiposTelefonoDisponibles().pipe(
      finalize(() => {
        this.buscandoEquipos = false;
        this.buscarEquiposTelefono();
        this.buscarDestino();
        this.changeDetectorRef.markForCheck();
      })
    ).subscribe({
      next: (respuesta) => {
        this.equiposTelefonoCatalogo = respuesta.data ?? [];
        this.completarMarcaModeloLineas();
        this.buscarEquiposTelefono();
      },
      error: (respuesta) => {
        this.errorBusquedaEquipos = respuesta.error?.error ?? 'No se pudieron cargar los equipos telefónicos.';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  private completarMarcaModeloLineas(): void {
    if (this.lineas.length === 0 || this.equiposTelefonoCatalogo.length === 0) {
      return;
    }

    const equiposPorServiceTag = new Map(
      this.equiposTelefonoCatalogo.map((equipo) => [equipo.Service_Tag, equipo])
    );

    this.lineas = this.lineas.map((linea) => {
      const equipo = equiposPorServiceTag.get(linea.Service_Tag);
      return equipo
        ? { ...linea, Marca: linea.Marca || equipo.Marca, Modelo: linea.Modelo || equipo.Modelo }
        : linea;
    });
    this.sincronizarLineaSeleccionada();
  }

  buscarEquiposTelefono(): void {
    const termino = this.busquedaServiceTag.trim();
    if (termino.length < 2) {
      this.equiposTelefono = [];
      return;
    }

    this.equiposTelefono = this.equiposTelefonoCatalogo.filter((equipo) => {
      const coincideBusqueda = [
        equipo.Service_Tag,
        equipo.Marca,
        equipo.Modelo,
        equipo.Tipo_Equipo,
        equipo.Usuario,
        equipo.Payroll,
        equipo.CC
      ].some((valor) => String(valor ?? '').toLowerCase().includes(termino.toLowerCase()));
      return coincideBusqueda;
    }).slice(0, 20);
  }

  seleccionarEquipoTelefono(equipo: EquipoTelefono): void {
    if (!equipo.Puede_Registrar_Linea || (!!this.editando && equipo.Tiene_Datos_Linea)) return;
    this.busquedaServiceTag = equipo.Service_Tag;
    this.lineaForm.controls.Service_Tag.setValue(equipo.Service_Tag);
    this.lineaForm.controls.Service_Tag.markAsDirty();
    this.equiposTelefono = [];
  }

  guardar(): void {
    if (this.guardando) return;
    if (this.lineaForm.invalid) {
      this.lineaForm.markAllAsTouched();
      this.error = 'Completa los campos obligatorios para guardar la línea.';
      this.mensaje = '';
      return;
    }
    this.changeDetectorRef.markForCheck();
    this.guardando = true;
    this.error = '';
    const valores = this.lineaForm.getRawValue();
    const payload: LineaPayload = {
      Numero_Telefono: valores.Numero_Telefono.trim(),
      Account: valores.Account.trim(),
      Total_cuenta: valores.Total_cuenta
    };
    if (this.editando) {
      payload.Estado = valores.Estado;
      if (!this.editando.Equipo_En_Inventario && !this.editandoEnSlide) {
        payload.Service_Tag = valores.Service_Tag.trim();
      }
    }

    const peticion = this.editando
      ? this.lineasService.actualizar(this.editando.Service_Tag, payload)
      : this.lineasService.crear({ ...payload, Service_Tag: valores.Service_Tag.trim() });

    peticion.subscribe({
      next: (respuesta) => {
        if (this.accionDashboard) {
          this.guardando = false;
          if (!respuesta.success) { this.error = respuesta.error ?? 'No se pudo guardar la línea.'; this.changeDetectorRef.markForCheck(); return; }
          this.guardadoDashboard.emit(this.editando ? 'Línea actualizada correctamente' : 'Línea registrada correctamente');
          return;
        }
        const estabaEditando = this.editando !== null;
        const serviceTagAnterior = this.editando?.Service_Tag;
        this.tipoMensaje = 'success';
        this.mensaje = estabaEditando ? 'Línea actualizada correctamente' : 'Línea registrada correctamente';
        this.guardando = false;
        if (respuesta.data) {
          this.lineas = estabaEditando
            ? [
                ...this.lineas.filter((linea) => linea.Service_Tag !== serviceTagAnterior),
                respuesta.data
              ]
            : [...this.lineas, respuesta.data];
          if (estabaEditando && this.lineaSeleccionada?.Service_Tag === serviceTagAnterior) {
            this.lineaSeleccionada = respuesta.data;
            this.historialLinea = [];
          }
        } else {
          this.cargarLineas();
        }
        this.cargarEquiposTelefono();
        if (this.editandoEnSlide) {
          this.lineaSeleccionada = respuesta.data ?? this.lineaSeleccionada;
          this.editandoEnSlide = false;
          this.editando = null;
        } else {
          this.cerrarFormulario();
        }
        this.changeDetectorRef.markForCheck();
      },
      error: (respuesta) => {
        this.error = respuesta.error?.error ?? 'No se pudo guardar la línea';
        this.guardando = false;
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  async eliminar(linea: Linea): Promise<void> {
    const confirmado = await this.dialogs.confirm(
      `¿Eliminar la línea ${linea.Numero_Telefono} de la cuenta ${linea.Account}?`,
      'Eliminar línea',
      'error'
    );
    if (!confirmado) return;

    this.error = '';
    this.lineasService.eliminar(linea.Service_Tag).subscribe({
      next: () => {
        this.lineas = this.lineas.filter((actual) => actual.Service_Tag !== linea.Service_Tag);
        this.tipoMensaje = 'warning';
        this.mensaje = 'Línea eliminada correctamente';
        this.cargarEquiposTelefono();
        this.changeDetectorRef.markForCheck();
      },
      error: (respuesta) => {
        this.error = respuesta.error?.error ?? 'No se pudo eliminar la línea';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  descargarExcel(): void {
    this.limpiarAvisos();
    this.lineasService.exportar().subscribe({
      next: (archivo) => {
        const url = URL.createObjectURL(archivo);
        const enlace = document.createElement('a');
        enlace.href = url;
        enlace.download = 'lineas_telefonicas.xlsx';
        enlace.click();
        URL.revokeObjectURL(url);
        this.tipoMensaje = 'success';
        this.mensaje = 'Archivo Excel descargado correctamente';
        this.changeDetectorRef.markForCheck();
      },
      error: () => {
        this.error = 'No se pudo exportar el archivo de líneas';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  importacionCompletada(): void {
    this.cargarLineas();
    this.cargarEquiposTelefono();
  }

  private manejarErrorReporte(error: any, mensajeFallback: string): void {
    if (error?.error && typeof error.error === 'string') {
      this.error = error.error;
      return;
    }

    if (error?.error instanceof Blob) {
      error.error.text().then((texto: string) => {
        try {
          const parsed = JSON.parse(texto);
          this.error = parsed?.error ?? mensajeFallback;
        } catch {
          this.error = mensajeFallback;
        }
        this.changeDetectorRef.markForCheck();
      }).catch(() => {
        this.error = mensajeFallback;
        this.changeDetectorRef.markForCheck();
      });
      return;
    }

    this.error = error?.error?.error ?? mensajeFallback;
  }

  descargarReporteLineas(): void {
    this.generandoReporte = true;
    this.limpiarAvisos();
    this.reportesService.descargarReporteLineas().pipe(finalize(() => {
      this.generandoReporte = false;
      this.changeDetectorRef.markForCheck();
    })).subscribe({
      next: (archivo) => {
        const url = URL.createObjectURL(archivo);
        const enlace = document.createElement('a');
        enlace.href = url;
        enlace.download = 'reporte_lineas.pdf';
        enlace.click();
        URL.revokeObjectURL(url);
        this.mensaje = 'Reporte PDF descargado correctamente';
        this.tipoMensaje = 'success';
      },
      error: (error) => {
        this.manejarErrorReporte(error, 'No se pudo generar el reporte PDF de líneas');
      }
    });
  }
  reporteLineasPorCC(): void {
    this.generandoReporte = true;
    this.limpiarAvisos();
    this.reportesService.descargarLineasPorCC().pipe(finalize(() => {
      this.generandoReporte = false;
      this.changeDetectorRef.markForCheck();
    })).subscribe({
      next: (archivo) => {
        const url = URL.createObjectURL(archivo);
        const enlace = document.createElement('a');
        enlace.href = url;
        enlace.download = 'lineas_por_cc.pdf';
        enlace.click();
        URL.revokeObjectURL(url);
        this.mensaje = 'Reporte PDF por CC descargado correctamente';
        this.tipoMensaje = 'success';
      },
      error: (error) => {
        this.manejarErrorReporte(error, 'No se pudo generar el reporte PDF por CC');
      }
    });
  }
  reporteLineasPorCC_HC(formato: 'pdf' | 'excel' = 'pdf'): void {
    if (this.generandoReporte) return;
    this.generandoReporte = true;
    this.formatoCalculo = formato;
    this.limpiarAvisos();
    const descarga = formato === 'excel'
      ? this.reportesService.descargarLineasPorCC_HC_Excel()
      : this.reportesService.descargarLineasPorCC_HC();
    descarga.pipe(timeout(90000), takeUntilDestroyed(this.destroyRef), finalize(() => {
      this.generandoReporte = false;
      this.formatoCalculo = null;
      this.changeDetectorRef.markForCheck();
    })).subscribe({
      next: (archivo) => {
        const url = URL.createObjectURL(archivo);
        const enlace = document.createElement('a');
        enlace.href = url;
        enlace.download = formato === 'excel' ? 'calculo_lineas_por_cc_hc.xlsx' : 'lineas_por_cc_hc.pdf';
        enlace.click();
        setTimeout(() => URL.revokeObjectURL(url), 1000);
        this.mensaje = `Cálculo de líneas en ${formato === 'excel' ? 'Excel' : 'PDF'} descargado, incluyendo las líneas sin CC`;
        this.tipoMensaje = 'success';
      },
      error: (error) => {
        this.manejarErrorReporte(error, `No se pudo generar el cálculo de líneas en ${formato === 'excel' ? 'Excel' : 'PDF'}`);
      }
    });
  }

  limpiarAvisos(): void {
    this.mensaje = '';
    this.error = '';
  }

  abrirCambioLinea(): void {
    this.mostrarCambio = true;
    this.terminoOrigen = '';
    this.lineasOrigen = [];
    this.lineaOrigen = null;
    this.terminoDestino = '';
    this.equiposDestino = [];
    this.equipoDestino = null;
    this.errorBusquedaOrigen = '';
    this.buscarDestino();
    this.buscarCambio();
    this.limpiarAvisos();
    if (!this.buscandoEquipos) {
      this.cargarEquiposTelefono();
    }
  }

  cerrarCambioLinea(): void {
    if (this.accionDashboard) { if (!this.ocupadoDashboard) this.cancelarDashboard.emit(); return; }
    this.mostrarCambio = false;
    this.lineaOrigen = null;
    this.equipoDestino = null;
  }

  actualizarBusquedaCambio(): void {
    this.lineaOrigen = null;
    this.buscarCambio();
  }

  buscarCambio(): void {
    const termino = this.terminoOrigen.trim().toLowerCase();
    this.errorBusquedaOrigen = '';
    if (termino.length < 2) {
      this.lineasOrigen = [];
      this.buscandoCambio = false;
      return;
    }

    this.lineasOrigen = this.lineas.filter((linea) => !termino || [
      linea.Service_Tag,
      linea.Numero_Telefono,
      linea.Account,
      linea.Estado,
      linea.Marca,
      linea.Modelo,
      linea.Usuario,
      linea.Payroll
    ].some((valor) => String(valor ?? '').toLowerCase().includes(termino))).slice(0, 20);
    this.buscandoCambio = false;
    this.changeDetectorRef.markForCheck();
  }

  seleccionarLineaOrigen(linea: Linea): void {
    this.lineaOrigen = linea;
    this.terminoOrigen = `${linea.Service_Tag} · ${linea.Numero_Telefono}`;
    this.lineasOrigen = [];
    this.buscarDestino();
  }

  actualizarBusquedaDestino(): void {
    this.equipoDestino = null;
    this.buscarDestino();
  }

  buscarDestino(): void {
    const termino = this.terminoDestino.trim().toLowerCase();
    if (termino.length < 2) {
      this.equiposDestino = [];
      return;
    }

    this.equiposDestino = this.equiposTelefonoCatalogo.filter((equipo) =>
      [
        equipo.Service_Tag,
        equipo.Marca,
        equipo.Modelo,
        equipo.Tipo_Equipo,
        equipo.Usuario,
        equipo.Payroll,
        equipo.CC
      ].some((valor) => String(valor ?? '').toLowerCase().includes(termino))
    ).slice(0, 20);
  }

  seleccionarEquipoDestino(equipo: EquipoTelefono): void {
    if (
      !equipo.Puede_Registrar_Linea ||
      equipo.Tiene_Datos_Linea ||
      equipo.Service_Tag === this.lineaOrigen?.Service_Tag
    ) {
      return;
    }
    this.equipoDestino = equipo;
    this.terminoDestino = equipo.Service_Tag;
    this.equiposDestino = [];
  }

  cambiarLinea(): void {
    if (this.transfiriendoDashboard) return;
    if (!this.lineaOrigen || !this.equipoDestino) {
      this.error = 'Selecciona la línea origen y el equipo destino';
      return;
    }
    if (this.lineaOrigen.Service_Tag === this.equipoDestino.Service_Tag) {
      this.error = 'No puedes transferir la línea al mismo equipo';
      return;
    }
    if (this.equipoDestino.Tiene_Datos_Linea) {
      this.error = 'El equipo destino ya tiene una línea telefónica asociada';
      return;
    }

    this.buscandoCambio = true;
    this.error = '';
    this.transfiriendoDashboard = true;
    this.lineasService.transferirLinea({
      Service_Tag_Origen: this.lineaOrigen.Service_Tag,
      Service_Tag_Destino: this.equipoDestino.Service_Tag
    }).subscribe({
      next: (respuesta) => {
        this.transfiriendoDashboard = false;
        if (this.accionDashboard) {
          this.buscandoCambio = false;
          if (!respuesta.success) { this.error = respuesta.error ?? 'No se pudo transferir la línea.'; this.changeDetectorRef.markForCheck(); return; }
          this.guardadoDashboard.emit('Información telefónica transferida; las asignaciones de los equipos no cambiaron.');
          return;
        }
        this.mensaje = 'Información telefónica transferida; las asignaciones de los equipos no cambiaron.';
        this.tipoMensaje = 'warning';
        this.buscandoCambio = false;
        this.cerrarCambioLinea();
        this.cargarLineas();
        this.cargarEquiposTelefono();
      },
      error: (respuesta) => {
        this.transfiriendoDashboard = false;
        this.error = respuesta.error?.error ?? 'No se pudo transferir la línea';
        this.buscandoCambio = false;
        this.changeDetectorRef.markForCheck();
      }
    });
  }
  ObtenerTotalLineas():number{
      return this.lineas.length;
  }
   private Esnumerotelefono(numero: string): boolean {
    const regex = /^\d{10}$/;
    return regex.test(numero);
  }
}
