import { CartaResumenPersonasComponent } from '../../../../shared/components/carta-resumen-personas/carta-resumen-personas.component';
import { ChangeDetectorRef, Component, DestroyRef, inject, OnInit } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, Router } from '@angular/router';
import { Location } from '@angular/common';
import { FormBuilder, FormGroup, FormsModule, ReactiveFormsModule, Validators } from '@angular/forms';
import { EmpleadosService } from '../../../../services/empleados.service';
import { EquiposService } from '../../../../services/equipos.service';
import { DepartamentosService } from '../../../../services/departamentos.service';
import { Departamento } from '../../../../models/departamento.model';
import { Empleado, EquipoAsignado } from '../../../../models/empleados.model';
import { optimizeEmployeePhoto } from '../../../../shared/utils/employee-photo';
import { Equipo } from '../../../../models/equipos.model';
import { ReasignarEquipoComponent } from '../reasignar-equipo/reasignar-equipo.component';
import { ReportesService } from '../../../../services/reportes.service';
import { CartaResponsivaService } from '../../../../services/cartas.service';
import { CartaEstado, CartaResponsiva, EquipoCompartidoCarta, PersonaCarta } from '../../../../models/cartas.model';
import { CartaGeneracionComponent } from '../cartas/carta-generacion.component';
import { NgIconComponent, provideIcons } from '@ng-icons/core';
import { aspectsEdit } from '@ng-icons/ux-aspects';
import { remixImageUploadLine } from '@ng-icons/remixicon';
import { fluentPeopleEditFilled  } from '@ng-icons/fluent-ui/filled';
import { fluentPersonEdit,fluentDocumentPdf } from '@ng-icons/fluent-ui';
import {lucideArrowLeft as remixArrowLeftLine} from '@ng-icons/lucide';
import { phosphorArrowsLeftRightBold } from '@ng-icons/phosphor-icons/bold';
import { AlertComponent } from '../../../../shared/components/alert/alert.component';
import type { AlertType } from '../../../../shared/components/alert/alert.component';
import { DialogService } from '../../../../shared/services/dialog.service';
@Component({
  selector: 'app-empleado-perfil',
  standalone: true,
  imports: [CartaResumenPersonasComponent, CommonModule, ReactiveFormsModule, FormsModule, AlertComponent, ReasignarEquipoComponent, CartaGeneracionComponent, NgIconComponent],
  templateUrl: './empleado-perfil.component.html',
  viewProviders: [provideIcons({ remixImageUploadLine,fluentDocumentPdf, aspectsEdit, phosphorArrowsLeftRightBold, fluentPeopleEditFilled, fluentPersonEdit, remixArrowLeftLine })],
  styleUrls: ['./empleado-perfil.component.css']
})
export class EmpleadoPerfilComponent implements OnInit {
  private readonly destroyRef = inject(DestroyRef);
  private readonly departamentosService = inject(DepartamentosService);
  private readonly equiposService = inject(EquiposService);
  private readonly dialogs = inject(DialogService);
  departamentos: Departamento[] = [];
  empleado: Empleado | null = null;
  cargando = true;
  error = '';
  mensaje = '';
  tipoMensaje: AlertType = 'success';
  editando = false;
  guardandoEdicion = false;
  edicionForm!: FormGroup;
  fotoSeleccionada: File | null = null;
  vistaPreviaFoto = '';
  equipoParaReasignar: Equipo | null = null;
  equiposParaReasignar: EquipoAsignado[] = [];
  devolviendoPrestamos = new Set<string>();

  mostrarModalCarta = false;
  tipoCartaModal: 'INDIVIDUAL' | 'COMPARTIDA' | null = null;
  equipoInicialCarta: EquipoAsignado | null = null;
  estadoCartaPorEquipo = new Map<string, CartaEstado>();
  cartasResponsivas: CartaResponsiva[] = [];
  cargandoEstadosCartas = true;
  errorCargaEstadosCartas = false;

  constructor(
    private route: ActivatedRoute,
    private router: Router,
    private location: Location,
    private empleadosService: EmpleadosService,
    private formBuilder: FormBuilder,
    private changeDetectorRef: ChangeDetectorRef,
    private reportesService: ReportesService,
    private readonly cartasService: CartaResponsivaService
  ) {
    this.edicionForm = this.formBuilder.group({
      Full_Name: [{ value: '', disabled: true }],
      User_Name: [{ value: '', disabled: true }],
      Departament: [''],
      Manager: ['', Validators.maxLength(50)],
      Area: [{ value: '', disabled: true }],
      Position: [{ value: '', disabled: true }],
      OUnit: [{ value: '', disabled: true }],
      CC: [{ value: '', disabled: true }],

      Estado: [true],
      Correo: ['', Validators.email]
    });
  }

  regresar(): void {
    if (window.history.length > 1) {
      this.location.back();
    } else {
      this.router.navigate(['/empleados']);
    }
  }

  ngOnInit(): void {
    const payroll = Number(this.route.snapshot.paramMap.get('payroll'));

    if (!Number.isInteger(payroll) || payroll <= 0) {
      this.error = 'La nómina del empleado no es válida';
      this.cargando = false;
      return;
    }

    this.cargarEstadosCartas();
    this.cargarDepartamentos();
    this.cargarEmpleado(payroll);
    this.departamentosService.cambios$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => {
      this.cargarDepartamentos();
      this.cargarEmpleado(payroll);
    });
  }

  private cargarDepartamentos(): void {
    this.departamentosService.obtenerTodos().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: respuesta => {
        this.departamentos = respuesta.data ?? [];
        this.changeDetectorRef.markForCheck();
      },
      error: () => {
        this.error = 'No se pudieron cargar los departamentos.';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  cambiarDepartamento(event: Event): void {
    const nombre = (event.target as HTMLSelectElement).value;
    const departamento = this.departamentos.find(d => d.Nombre_Departamento === nombre);
    const manager = this.edicionForm.get('Manager');
    manager?.setValue(departamento?.Manager_Asignado ?? '');
    manager?.markAsDirty();
    this.changeDetectorRef.markForCheck();
  }

  private cargarEmpleado(payroll: number): void {
    this.empleadosService.obtenerPorId(payroll).pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: (respuesta) => {
        this.empleado = respuesta.data ?? null;
        if (!this.empleado) {
          this.error = 'Empleado no encontrado';
        }
        if (this.empleado && !this.editando) {
          this.edicionForm.reset({
      ...this.empleado,
            Estado: this.empleado.Estado,
            Correo: this.empleado.Correo ?? ''
          });
        } else if (this.empleado) {
          for (const campo of ['Departament', 'Manager'] as const) {
            const control = this.edicionForm.get(campo);
            if (control?.pristine) control.setValue(this.empleado[campo] ?? '');
          }
        }
        this.cargando = false;
        this.changeDetectorRef.markForCheck();
      },
      error: () => {
        this.error = 'No se pudo cargar el perfil del empleado';
        this.cargando = false;
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  private cargarEstadosCartas(): void {
    this.cartasService.resumenEquipos(this.empleado?.Payroll).subscribe({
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

  private actualizarCartaEnListado(carta: CartaResponsiva): void {
    this.cartasResponsivas = [
      carta,
      ...this.cartasResponsivas.filter((existente) => existente.id !== carta.id)
    ];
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

  iniciarEdicion(): void {
    if (!this.empleado) {
      return;
    }
    this.edicionForm.reset({
      ...this.empleado,
      Estado: this.empleado.Estado,
      Correo: this.empleado.Correo ?? ''
    });
    this.fotoSeleccionada = null;
    this.vistaPreviaFoto = this.obtenerUrlFoto(this.empleado.Foto_URL);
    this.editando = true;
  }

  cancelarEdicion(): void {
    this.editando = false;
    this.fotoSeleccionada = null;
    this.vistaPreviaFoto = '';
    this.edicionForm.reset({ Estado: true, Correo: '' });
  }

  abrirSelectorFoto(input: HTMLInputElement): void {
    if (!this.editando || this.guardandoEdicion) return;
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

  async seleccionarFoto(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const archivo = input.files?.[0];
    if (!archivo) {
      return;
    }

    try {
      this.fotoSeleccionada = await optimizeEmployeePhoto(archivo);
      this.error = '';
    } catch (error) {
      this.error = error instanceof Error ? error.message : 'No se pudo procesar la foto.';
      input.value = '';
      this.fotoSeleccionada = null;
      this.vistaPreviaFoto = this.obtenerUrlFoto(this.empleado?.Foto_URL);
      this.changeDetectorRef.markForCheck();
      return;
    }

    const lector = new FileReader();
    lector.onload = () => {
      this.vistaPreviaFoto = typeof lector.result === 'string' ? lector.result : '';
      this.changeDetectorRef.markForCheck();
    };
    lector.readAsDataURL(this.fotoSeleccionada);
  }

  normalizarNombre(event: Event): void {
    const input = event.target as HTMLInputElement;
    const nombre = input.value.toUpperCase();
    if (input.value !== nombre) {
      input.value = nombre;
      this.edicionForm.get('Full_Name')?.setValue(nombre);
    }
  }

  guardarempleado(): void {
    if (!this.empleado || this.guardandoEdicion) {
      return;
    }
    if (this.edicionForm.invalid) {
      this.edicionForm.markAllAsTouched();
      this.error = 'Revisa el formato del correo y que el manager no exceda 50 caracteres.';
      
      this.mensaje = '';
      this.changeDetectorRef.markForCheck();
      return;
    }
    const datos = new FormData();
    datos.append('Estado', String(this.edicionForm.get('Estado')?.value));
    datos.append('Correo', (this.edicionForm.get('Correo')?.value ?? '').trim());
    // Omit untouched organization fields so another catalog correction cannot
    // be undone by saving an older open profile.
    for (const campo of ['Departament', 'Manager']) {
      const control = this.edicionForm.get(campo);
      if (control?.dirty) datos.append(campo, (control.value ?? '').trim());
    }
    if (this.fotoSeleccionada) {
      datos.append('foto', this.fotoSeleccionada);
    }

    this.guardandoEdicion = true;
    this.empleadosService.actualizar(this.empleado.Payroll, datos).subscribe({
      next: (respuesta) => {
        this.guardandoEdicion = false;
        if (respuesta.data) {
          this.empleado = respuesta.data;
        }
        this.editando = false;
        this.fotoSeleccionada = null;
        this.vistaPreviaFoto = '';
        const empleadoInactivo = !this.empleado?.Estado;
        this.tipoMensaje = 'success';
        this.mensaje = empleadoInactivo
          ? 'Empleado actualizado y marcado como inactivo.'
          : 'Empleado actualizado correctamente';
        this.error = '';
        this.edicionForm.reset({
          ...this.empleado,
          Estado: this.empleado?.Estado ?? true,
          Correo: this.empleado?.Correo ?? ''
        });
        this.changeDetectorRef.markForCheck();
      },
      error: (respuesta) => {
        this.guardandoEdicion = false;
        this.error = respuesta.error?.error ?? 'No se pudo actualizar el empleado';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  obtenerUrlFoto(fotoUrl?: string): string {
    if (!fotoUrl) {
      return '';
    }

    return fotoUrl;
  }

  passwordEnmascarada(password?: string): string {
    return password ? '••••••••' : '—';
  }

  tiposDeEquipo(): string[] {
    const tipos = this.empleado?.Equipos?.map((equipo) => equipo.Tipo_Equipo) ?? [];
    return [...new Set(tipos.filter((tipo) => tipo.trim() !== ''))];
  }

  equiposPorTipo(tipo: string): EquipoAsignado[] {
    return this.empleado?.Equipos?.filter((equipo) => equipo.Tipo_Equipo === tipo) ?? [];
  }

  equiposGenerales(): EquipoAsignado[] {
    return (this.empleado?.Equipos ?? []).filter((equipo) => !this.esTelefono(equipo) && !this.esPrestado(equipo));
  }

  equiposPrestados(): EquipoAsignado[] {
    return (this.empleado?.Equipos ?? []).filter((equipo) => this.esPrestado(equipo));
  }

  esPrestado(equipo: EquipoAsignado): boolean {
    return (equipo.Estado ?? '').trim().toLowerCase() === 'prestado';
  }

  async devolverPrestamo(equipo: EquipoAsignado): Promise<void> {
    const empleado = this.empleado;
    if (!empleado || !this.esPrestado(equipo)) return;
    const confirmed = await this.dialogs.confirm(
      `¿Devolver ${equipo.Service_Tag} a stock? El equipo quedará Disponible y se cerrarán las cartas abiertas, conservando el historial y los documentos.`,
      'Devolver préstamo a stock', 'warning');
    if (this.destroyRef.destroyed || !confirmed) return;
    this.devolviendoPrestamos.add(equipo.Service_Tag);
    this.equiposService.regresarStock(equipo.Service_Tag, empleado.Payroll).pipe(
      takeUntilDestroyed(this.destroyRef)
    ).subscribe({
      next: respuesta => {
        this.devolviendoPrestamos.delete(equipo.Service_Tag);
        if (!respuesta.success) {
          this.error = respuesta.error ?? 'No se pudo devolver el equipo a stock.';
        } else {
          this.mensaje = 'Préstamo devuelto. El equipo está Disponible y se quitó de los equipos del empleado.';
          this.tipoMensaje = 'success';
          this.cargarEmpleado(empleado.Payroll);
          this.cargarEstadosCartas();
        }
        this.changeDetectorRef.markForCheck();
      },
      error: respuesta => {
        this.devolviendoPrestamos.delete(equipo.Service_Tag);
        this.error = respuesta.error?.error ?? 'No se pudo devolver el equipo a stock.';
        this.changeDetectorRef.markForCheck();
      }
    });
  }

  equiposDisponiblesCarta(): EquipoAsignado[] {
    if (this.cargandoEstadosCartas || this.errorCargaEstadosCartas) {
      return [];
    }
    return (this.empleado?.Equipos ?? []).filter((equipo) => !this.tieneCartaValida(equipo.Service_Tag));
  }

  equiposTelefono(): EquipoAsignado[] {
    return (this.empleado?.Equipos ?? []).filter((equipo) => this.esTelefono(equipo) && !this.esPrestado(equipo));
  }

  equiposCompartidosDelEmpleado(): EquipoCompartidoCarta[] {
    return this.empleado
      ? this.cartasService.equiposCompartidosDeEmpleado(this.cartasResponsivas, this.empleado.Payroll)
      : [];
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

  totalEquiposDelEmpleado(): number {
    if (!this.empleado) {
      return 0;
    }
    const serviceTags = new Set([
      ...(this.empleado.Equipos ?? []).map((equipo) => equipo.Service_Tag.trim().toLocaleUpperCase()),
      ...this.equiposCompartidosDelEmpleado().map((equipo) => equipo.service_tag.trim().toLocaleUpperCase())
    ]);
    return serviceTags.size;
  }

  abrirEquipoCompartido(serviceTag: string): void {
    void this.router.navigate(['/equipos', serviceTag], { queryParams: { compartido: 'true' } });
  }

  lineasDelEmpleado(): EquipoAsignado[] {
    return this.equiposTelefono().filter((equipo) => Boolean(equipo.Numero_Telefono || equipo.Account));
  }

  esTelefono(equipo: EquipoAsignado): boolean {
    return equipo.Tipo_Equipo_Categoria === 'CELLPHONE';
  }

  abrirReasignacion(equipo: EquipoAsignado): void {
    this.equiposParaReasignar = [];
    this.equipoParaReasignar = {
      Service_Tag: equipo.Service_Tag,
      Payroll: this.empleado?.Payroll ?? null,
      Tipo_Equipo: equipo.Tipo_Equipo,
      Marca: equipo.Marca,
      Modelo: equipo.Modelo,
      MQ_Asset: equipo.MQ_Asset,
      Location: equipo.Location,
      Comments: equipo.Comments,
      Trace: equipo.Trace,
      Estado: equipo.Estado,
      Empleado: this.empleado
        ? {
            Payroll: this.empleado.Payroll,
            Full_Name: this.empleado.Full_Name
          }
        : undefined
    };
  }

  abrirReasignacionGeneral(): void {
    this.equipoParaReasignar = null;
    this.equiposParaReasignar = (this.empleado?.Equipos ?? [])
      .filter((equipo) => Boolean(equipo.Service_Tag))
      .map((equipo) => ({
        ...equipo,
        Payroll: this.empleado?.Payroll ?? null,
        Empleado: this.empleado
          ? {
              Payroll: this.empleado.Payroll,
              Full_Name: this.empleado.Full_Name
            }
          : undefined
      }));
  }

  abrirCarta(tipo: 'INDIVIDUAL' | 'COMPARTIDA', equipo?: EquipoAsignado): void {
    if (!this.empleado) {
      return;
    }

    this.tipoCartaModal = tipo;
    const equipoDisponible = equipo && this.equiposDisponiblesCarta().some(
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

  abrirDetalleEquipo(serviceTag: string): void {
    void this.router.navigate(['/equipos', serviceTag]);
  }

  cerrarReasignacion(): void {
    this.equipoParaReasignar = null;
    this.equiposParaReasignar = [];
  }

  finalizarReasignacion(): void {
    this.equipoParaReasignar = null;
    this.equiposParaReasignar = [];
    this.mensaje = 'Equipo reasignado correctamente';
    this.tipoMensaje = 'info';
    this.error = '';
    this.ngOnInit();
  }

  esTipo(tipo: string, esperado: string): boolean {
    return tipo.toLowerCase().includes(esperado);
  }
  ReportesEquiposPorEmpleado(): void {
    if (!this.empleado) {
      return;
    }

    this.reportesService.obtenerEquiposPorEmpleado(this.empleado.Payroll).subscribe({
      next: (reporte) => {
        if (reporte.total + reporte.total_compartidos === 0) {
          this.tipoMensaje = 'info';
          this.mensaje = 'Este empleado no tiene equipos para incluir en el reporte.';
          this.changeDetectorRef.markForCheck();
          return;
        }

        this.reportesService.descargarEquiposPorEmpleado(this.empleado!.Payroll).subscribe({
          next: (archivo) => {
            const url = window.URL.createObjectURL(archivo);
            const enlace = document.createElement('a');
            enlace.href = url;
            enlace.download = 'reporte_equipos_por_empleado.pdf';
            document.body.appendChild(enlace);
            enlace.click();
            document.body.removeChild(enlace);
            window.URL.revokeObjectURL(url);
            this.tipoMensaje = 'success';
            this.mensaje = 'Reporte PDF descargado correctamente';
            this.changeDetectorRef.markForCheck();
          },
          error: () => {
            this.tipoMensaje = 'error';
            this.mensaje = 'No se pudo descargar el reporte de equipos.';
            this.changeDetectorRef.markForCheck();
          }
        });
      },
      error: () => {
        this.tipoMensaje = 'error';
        this.mensaje = 'No se pudo verificar si el empleado tiene equipos para reportar.';
        this.changeDetectorRef.markForCheck();
      }
    });
  }
        
}
