import { ChangeDetectorRef, Component, ElementRef, OnInit, ViewChild } from '@angular/core';
import { CommonModule, Location } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { FormBuilder, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { TiposEquipoService } from '../../../../services/tipos_equipo.service';
import { DepartamentosService } from '../../../../services/departamentos.service';
import { ProyectosService } from '../../../../services/proyectos.service';
import { TipoEquipo } from '../../../../models/tipos_equipo.models';
import { Departamento, CambioManagerDepartamentos } from '../../../../models/departamento.model';
import { Proyecto } from '../../../../models/proyecto.model';
import { AlertComponent } from '../../../../shared/components/alert/alert.component';
import type { AlertType } from '../../../../shared/components/alert/alert.component';
import { DialogService } from '../../../../shared/services/dialog.service';
import { ManagersDepartamentosComponent } from './managers-departamentos.component';
import { SearchClearDirective } from '../../../../shared/directives/search-clear.directive';
import { SearchHighlightComponent } from '../../../../shared/components/search-highlight/search-highlight.component';

@Component({
  selector: 'app-catalogos',
  standalone: true,
  imports: [CommonModule, ReactiveFormsModule, AlertComponent, ManagersDepartamentosComponent, SearchClearDirective, SearchHighlightComponent],
  templateUrl: './catalogos.component.html',
  styleUrl: './catalogos.component.css',
})
export class CatalogosComponent implements OnInit {
  tiposEquipo: TipoEquipo[] = [];
  departamentos: Departamento[] = [];
  proyectos: Proyecto[] = [];
  tipoForm!: FormGroup;
  proyectoForm!: FormGroup;
  departamentoForm!: FormGroup;
  editando: { tipo?: TipoEquipo; proyecto?: Proyecto; departamento?: Departamento } = {};
  mensaje = '';
  tipoMensaje: AlertType = 'success';
  error = '';
  tiposVisibilidadEnCambio = new Set<number>();
  cargandoDepartamentos = false;
  errorDepartamentos = '';
  guardandoDepartamento = false;
  eliminandoDepartamento = false;
  mensajeDepartamento = '';
  errorDepartamento = '';
  private cargaDepartamentosId = 0;
  vistaCatalogo: 'managers' | 'departamentos' | 'tipos' | 'proyectos' = 'managers';
  tipoEditorAuxiliar: 'tipos' | 'proyectos' | null = null;
  guardandoAuxiliar = false;
  errorAuxiliar = '';
  busquedaAuxiliar = '';
  paginaAuxiliar = 1;
  busquedaDepartamento = '';
  paginaDepartamento = 1;
  readonly departamentosPorPagina = 12;
  @ViewChild('editorDepartamento', { static: true }) editorDepartamento!: ElementRef<HTMLDialogElement>;
  @ViewChild('nombreDepartamento') nombreDepartamento?: ElementRef<HTMLInputElement>;
  @ViewChild('editorAuxiliar', { static: true }) editorAuxiliar!: ElementRef<HTMLDialogElement>;
  @ViewChild('nombreAuxiliar') nombreAuxiliar?: ElementRef<HTMLInputElement>;

  constructor(
    private fb: FormBuilder,
    private tipos: TiposEquipoService,
    private deps: DepartamentosService,
    private proys: ProyectosService,
    private readonly dialogs: DialogService,
    private location: Location,
    private cd: ChangeDetectorRef,
  ) {
    this.tipoForm = this.fb.group({ nombre: ['', Validators.required], categoria: ['EQUIPMENT', Validators.required] });
    this.proyectoForm = this.fb.group({ nombre: ['', Validators.required] });
    this.departamentoForm = this.fb.group({ nombre: ['', [Validators.required, Validators.maxLength(100)]], manager: ['', Validators.maxLength(50)] });
  }

  ngOnInit(): void {
    this.cargar();
  }

  regresar(): void {
    this.location.back();
  }

  cargar(): void {
    this.tipos.obtenerTodos().subscribe((r) => {
      this.tiposEquipo = [...(r.data ?? [])].sort((a, b) => a.Nombre_Tipo_Equipo.localeCompare(b.Nombre_Tipo_Equipo, 'es', { sensitivity: 'base' }));
      this.paginaAuxiliar = Math.min(this.paginaAuxiliar, this.paginasAuxiliar);
      this.cd.markForCheck();
    }, () => {
      this.error = 'No se pudieron cargar los tipos de equipo';
      this.cd.markForCheck();
    });
    this.cargarDepartamentos();
    this.proys.obtenerTodos().subscribe((r) => {
      this.proyectos = [...(r.data ?? [])].sort((a, b) => a.Nombre_Proyecto.localeCompare(b.Nombre_Proyecto, 'es', { sensitivity: 'base' }));
      this.paginaAuxiliar = Math.min(this.paginaAuxiliar, this.paginasAuxiliar);
      this.cd.markForCheck();
    }, () => {
      this.error = 'No se pudieron cargar los proyectos';
      this.cd.markForCheck();
    });
  }

  cambiarVisibilidadModelos(id: number): void {
    const tipo = this.tiposEquipo.find(t => t.Id === id);
    if (!tipo || tipo.Categoria === 'CELLPHONE' || this.tiposVisibilidadEnCambio.has(id)) return;
    const mostrar = !tipo.Mostrar_En_Modelos;
    this.tiposVisibilidadEnCambio.add(id);
    this.tipos.cambiarVisibilidadModelos(id, mostrar).subscribe({
      next: respuesta => {
        this.tiposVisibilidadEnCambio.delete(id);
        if (!respuesta.success || !respuesta.data) {
          this.error = respuesta.error ?? 'No se pudo actualizar la visibilidad del tipo.';
          this.cd.markForCheck();
          return;
        }
        this.tiposEquipo = this.tiposEquipo.map(item => item.Id === id
          ? { ...item, Mostrar_En_Modelos: respuesta.data!.Mostrar_En_Modelos }
          : item);
        this.mensaje = respuesta.data.Mostrar_En_Modelos
          ? `${tipo.Nombre_Tipo_Equipo} ahora aparece en Modelos.`
          : `${tipo.Nombre_Tipo_Equipo} ya no aparece en Modelos.`;
        this.tipoMensaje = 'success';
        this.error = '';
        this.cd.markForCheck();
      },
      error: (error: HttpErrorResponse) => {
        this.tiposVisibilidadEnCambio.delete(id);
        this.error = error.error?.error ?? 'No se pudo actualizar la visibilidad del tipo.';
        this.cd.markForCheck();
      }
    });
  }

  cargarDepartamentos(): void {
    const cargaId = ++this.cargaDepartamentosId;
    this.cargandoDepartamentos = true;
    this.errorDepartamentos = '';
    this.deps.obtenerTodos().subscribe({
      next: (r) => {
        if (cargaId !== this.cargaDepartamentosId) return;
        this.departamentos = r.data ?? [];
        this.paginaDepartamento = Math.min(this.paginaDepartamento, this.paginasDepartamento);
        this.cargandoDepartamentos = false;
        this.cd.markForCheck();
      },
      error: () => {
        if (cargaId !== this.cargaDepartamentosId) return;
        this.errorDepartamentos = 'No se pudieron cargar los managers y departamentos.';
        this.cargandoDepartamentos = false;
        this.cd.markForCheck();
      },
    });
  }

  guardarTipo(): void {
    if (this.guardandoAuxiliar) return;
    const n = this.tipoForm.value.nombre?.trim();
    const categoria = this.tipoForm.value.categoria;
    if (!n) {
      this.errorAuxiliar = 'Escribe el nombre del tipo de equipo.';
      return;
    }
    const tipoEditado = this.editando.tipo;
    const op = tipoEditado ? this.tipos.actualizar(tipoEditado.Id, n, categoria) : this.tipos.crear(n, categoria);
    this.guardandoAuxiliar = true;
    this.errorAuxiliar = '';
    op.subscribe({
      next: respuesta => {
        this.guardandoAuxiliar = false;
        if (!respuesta.success) { this.errorAuxiliar = respuesta.error ?? 'No se pudo guardar el tipo.'; this.cd.markForCheck(); return; }
        this.tipoMensaje = tipoEditado ? 'warning' : 'success';
        this.cd.markForCheck();
        this.mensaje = 'Tipo guardado; los equipos existentes conservan su asignación con el nombre actualizado';
        this.error = '';
        this.tipoForm.reset({ nombre: '', categoria: 'EQUIPMENT' });
        this.editando.tipo = undefined;
        this.cerrarAuxiliar();
        this.cargar();
      },
      error: (error: HttpErrorResponse) => this.errorGuardadoAuxiliar(error, 'No se pudo guardar el tipo de equipo'),
    });
  }

  guardarProyecto(): void {
    if (this.guardandoAuxiliar) return;
    const n = this.proyectoForm.value.nombre?.trim();
    if (!n) {
      this.errorAuxiliar = 'Escribe el nombre del proyecto.';
      return;
    }
    const proyectoEditado = this.editando.proyecto;
    const op = proyectoEditado ? this.proys.actualizar(proyectoEditado.Id, n) : this.proys.crear(n);
    this.guardandoAuxiliar = true;
    this.errorAuxiliar = '';
    op.subscribe({
      next: respuesta => {
        this.guardandoAuxiliar = false;
        if (!respuesta.success) { this.errorAuxiliar = respuesta.error ?? 'No se pudo guardar el proyecto.'; this.cd.markForCheck(); return; }
        this.tipoMensaje = proyectoEditado ? 'warning' : 'success';
        this.cd.markForCheck();
        this.mensaje = 'Proyecto guardado; los equipos asignados conservan la relación actualizada';
        this.error = '';
        this.proyectoForm.reset();
        this.editando.proyecto = undefined;
        this.cerrarAuxiliar();
        this.cargar();
      },
      error: (error: HttpErrorResponse) => this.errorGuardadoAuxiliar(error, 'No se pudo guardar el proyecto'),
    });
  }

  guardarDepartamento(): void {
    if (this.guardandoDepartamento || this.eliminandoDepartamento) return;
    this.errorDepartamento = '';
    this.mensajeDepartamento = '';
    const v = this.departamentoForm.getRawValue();
    if (!v.nombre?.trim()) {
      this.errorDepartamento = 'Completa el nombre del departamento.';
      this.departamentoForm.markAllAsTouched();
      return;
    }
    if (this.departamentoForm.invalid) {
      this.errorDepartamento = 'El departamento admite hasta 100 caracteres y la referencia de manager hasta 50.';
      this.departamentoForm.markAllAsTouched();
      return;
    }
    const departamentoEditado = this.editando.departamento;
    const datos = {
      Nombre_Departamento: v.nombre.trim(), Manager_Asignado: (v.manager ?? '').trim()
    };
    this.guardandoDepartamento = true;

    ++this.cargaDepartamentosId;
    this.cargandoDepartamentos = false;
    const op = departamentoEditado ? this.deps.actualizar(departamentoEditado.Id, datos) : this.deps.crear(datos);
    op.subscribe({
      next: (respuesta) => {
        this.guardandoDepartamento = false;
        if (!respuesta.success || !respuesta.data) {
          this.errorDepartamento = 'El servidor no confirmó el guardado del departamento.';
          this.cd.markForCheck();
          return;
        }
        const guardado = respuesta.data;
        const anterior = this.departamentos.find(d => d.Id === guardado.Id);
    
        this.departamentos = [...this.departamentos.filter(d => d.Id !== guardado.Id),
          { ...anterior, ...guardado, Managers_Empleados: guardado.Managers_Empleados ?? anterior?.Managers_Empleados ?? [] }]
          .sort((a, b) => a.Nombre_Departamento.localeCompare(b.Nombre_Departamento, 'es'));
        this.mensajeDepartamento = `Departamento «${guardado.Nombre_Departamento}» guardado. Responsable: ${guardado.Manager_Asignado || 'Sin asignar'}.`;
        if (guardado.Empleados_Manager_Actualizados !== undefined) {
          const cantidad = guardado.Empleados_Manager_Actualizados;
          this.mensajeDepartamento += ` Manager actualizado en ${cantidad} empleado${cantidad === 1 ? '' : 's'}.`;
        }
        this.departamentoForm.reset({ nombre: '', manager: '' });
        this.editando.departamento = undefined;
        this.editorDepartamento.nativeElement.close();
        this.cd.markForCheck();
        this.cargarDepartamentos();
      },
      error: (error: HttpErrorResponse) => {
        this.guardandoDepartamento = false;
        this.errorDepartamento = error.error?.error ?? 'No se pudo guardar el departamento. Puedes volver a intentarlo.';
        this.cd.markForCheck();
      },
    });
    this.cd.markForCheck();
  }

  editarTipo(t: TipoEquipo): void {
    if (this.guardandoAuxiliar) return;
    this.editando.tipo = t;
    this.tipoForm.setValue({ nombre: t.Nombre_Tipo_Equipo, categoria: t.Categoria });
    this.abrirAuxiliar('tipos');
  }

  nombreCategoria(tipo: TipoEquipo): string {
    return tipo.Categoria === 'CELLPHONE' ? 'Teléfonos' : 'Equipos';
  }

  editarProyecto(p: Proyecto): void {
    if (this.guardandoAuxiliar) return;
    this.editando.proyecto = p;
    this.proyectoForm.setValue({ nombre: p.Nombre_Proyecto });
    this.abrirAuxiliar('proyectos');
  }

  cambiarCatalogo(vista: typeof this.vistaCatalogo): void {
    this.vistaCatalogo = vista;
    this.busquedaAuxiliar = '';
    this.paginaAuxiliar = 1;
  }

  nuevoRegistro(): void {
    if (this.vistaCatalogo === 'managers' || this.vistaCatalogo === 'departamentos') { this.nuevoDepartamento(); return; }
    if (this.guardandoAuxiliar) return;
    this.editando.tipo = undefined;
    this.editando.proyecto = undefined;
    this.tipoForm.reset({ nombre: '', categoria: 'EQUIPMENT' });
    this.proyectoForm.reset({ nombre: '' });
    this.abrirAuxiliar(this.vistaCatalogo);
  }

  private abrirAuxiliar(tipo: 'tipos' | 'proyectos'): void {
    this.tipoEditorAuxiliar = tipo;
    this.errorAuxiliar = '';
    this.cd.detectChanges();
    if (!this.editorAuxiliar.nativeElement.open) this.editorAuxiliar.nativeElement.showModal();
    this.nombreAuxiliar?.nativeElement.focus();
  }

  cerrarAuxiliar(): void {
    if (this.guardandoAuxiliar) return;
    this.editorAuxiliar.nativeElement.close();
    this.tipoEditorAuxiliar = null;
    this.editando.tipo = undefined;
    this.editando.proyecto = undefined;
    this.errorAuxiliar = '';
  }

  guardarAuxiliar(): void {
    if (this.tipoEditorAuxiliar === 'tipos') this.guardarTipo();
    else if (this.tipoEditorAuxiliar === 'proyectos') this.guardarProyecto();
  }

  private errorGuardadoAuxiliar(error: HttpErrorResponse, mensaje: string): void {
    this.guardandoAuxiliar = false;
    this.errorAuxiliar = error.error?.error ?? mensaje;
    this.cd.markForCheck();
  }

  get registrosAuxiliares(): { id: number; nombre: string; categoria: string; visibleEnModelos: boolean; noAplicaEnModelos: boolean }[] {
    const registros = this.vistaCatalogo === 'tipos'
      ? this.tiposEquipo.map(t => ({ id: t.Id, nombre: t.Nombre_Tipo_Equipo, categoria: this.nombreCategoria(t),
        visibleEnModelos: t.Mostrar_En_Modelos ?? false, noAplicaEnModelos: t.Categoria === 'CELLPHONE' }))
      : this.proyectos.map(p => ({ id: p.Id, nombre: p.Nombre_Proyecto, categoria: '', visibleEnModelos: false, noAplicaEnModelos: false }));
    const normalizar = (value: string) => value.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLocaleLowerCase('es');
    const palabras = normalizar(this.busquedaAuxiliar).trim().split(/\s+/).filter(Boolean);
    return registros.filter(r => palabras.every(p => normalizar(`${r.nombre} ${r.categoria}`).includes(p)));
  }

  get paginasAuxiliar(): number { return Math.max(1, Math.ceil(this.registrosAuxiliares.length / 12)); }
  get registrosAuxiliaresVisibles() { return this.registrosAuxiliares.slice((this.paginaAuxiliar - 1) * 12, this.paginaAuxiliar * 12); }
  buscarAuxiliar(event: Event): void { this.busquedaAuxiliar = (event.target as HTMLInputElement).value; this.paginaAuxiliar = 1; }
  cambiarPaginaAuxiliar(delta: number): void { this.paginaAuxiliar = Math.max(1, Math.min(this.paginasAuxiliar, this.paginaAuxiliar + delta)); }

  editarAuxiliar(id: number): void {
    if (this.vistaCatalogo === 'tipos') { const tipo = this.tiposEquipo.find(t => t.Id === id); if (tipo) this.editarTipo(tipo); }
    else { const proyecto = this.proyectos.find(p => p.Id === id); if (proyecto) this.editarProyecto(proyecto); }
  }

  eliminarAuxiliar(id: number): void {
    if (this.vistaCatalogo === 'tipos') { const tipo = this.tiposEquipo.find(t => t.Id === id); if (tipo) void this.eliminarTipo(tipo); }
    else { const proyecto = this.proyectos.find(p => p.Id === id); if (proyecto) void this.eliminarProyecto(proyecto); }
  }

  editarDepartamento(d: Departamento): void {
    if (this.guardandoDepartamento || this.eliminandoDepartamento) return;
    this.editando.departamento = d;
    this.errorDepartamento = '';
    this.mensajeDepartamento = '';
    this.departamentoForm.reset({ nombre: d.Nombre_Departamento, manager: d.Manager_Asignado ?? '' });
    this.abrirEditorDepartamento();
  }

  nuevoDepartamento(): void {
    if (this.guardandoDepartamento || this.eliminandoDepartamento) return;
    this.cancelarDepartamento();
    this.abrirEditorDepartamento();
  }

  private abrirEditorDepartamento(): void {
    this.cd.detectChanges();
    if (!this.editorDepartamento.nativeElement.open) this.editorDepartamento.nativeElement.showModal();
    this.nombreDepartamento?.nativeElement.focus();
  }

  get departamentosFiltrados(): Departamento[] {
    const normalizar = (valor: string) => valor.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLocaleLowerCase('es');
    const palabras = normalizar(this.busquedaDepartamento).trim().split(/\s+/).filter(Boolean);
    return this.departamentos.filter(d => palabras.every(palabra => normalizar(`${d.Nombre_Departamento} ${d.Manager_Asignado || ''}`).includes(palabra)));
  }

  get paginasDepartamento(): number {
    return Math.max(1, Math.ceil(this.departamentosFiltrados.length / this.departamentosPorPagina));
  }

  get departamentosVisibles(): Departamento[] {
    return this.departamentosFiltrados.slice((this.paginaDepartamento - 1) * this.departamentosPorPagina, this.paginaDepartamento * this.departamentosPorPagina);
  }

  buscarDepartamento(event: Event): void {
    this.busquedaDepartamento = (event.target as HTMLInputElement).value;
    this.paginaDepartamento = 1;
  }

  cambiarPaginaDepartamento(delta: number): void {
    this.paginaDepartamento = Math.max(1, Math.min(this.paginasDepartamento, this.paginaDepartamento + delta));
  }

  cancelarDepartamento(): void {
    if (this.guardandoDepartamento || this.eliminandoDepartamento) return;
    this.editorDepartamento.nativeElement.close();
    this.editando.departamento = undefined;
    this.departamentoForm.reset({ nombre: '', manager: '' });
    this.errorDepartamento = '';
    this.mensajeDepartamento = '';
  }

  managerGuardado(resultado: CambioManagerDepartamentos): void {
    // Discard the old reference in the department editor so a later save cannot restore it.
    this.cancelarDepartamento();
    this.error = '';
    this.tipoMensaje = 'success';
    this.mensaje = resultado.Manager_Eliminado
      ? `Manager retirado: ${resultado.Departamentos_Actualizados} referencias de departamento y ${resultado.Empleados_Manager_Actualizados} empleados quedaron sin ese manager.`
      : `Manager actualizado: ${resultado.Departamentos_Actualizados} referencias de departamento y ${resultado.Empleados_Manager_Actualizados} empleados.`;
    this.cargarDepartamentos();
    this.cd.markForCheck();
  }

  async eliminarTipo(t: TipoEquipo): Promise<void> {
    if (await this.dialogs.confirm(`¿Eliminar el tipo de equipo ${t.Nombre_Tipo_Equipo}?`, 'Eliminar tipo de equipo', 'error')) {
      this.tipos.eliminar(t.Id).subscribe({
        next: () => this.cargar(),
        error: (error: HttpErrorResponse) => this.manejarError(error, 'No se pudo eliminar el tipo de equipo'),
      });
    }
  }

  async eliminarProyecto(p: Proyecto): Promise<void> {
    if (await this.dialogs.confirm(`¿Eliminar el proyecto ${p.Nombre_Proyecto}?`, 'Eliminar proyecto', 'error')) {
      this.proys.eliminar(p.Id).subscribe({
        next: () => this.cargar(),
        error: (error: HttpErrorResponse) => this.manejarError(error, 'No se pudo eliminar el proyecto'),
      });
    }
  }

  async eliminarDepartamento(d: Departamento): Promise<void> {
    if (this.guardandoDepartamento || this.eliminandoDepartamento) return;
    if (await this.dialogs.confirm(`¿Eliminar el departamento ${d.Nombre_Departamento}? Sus empleados quedarán sin departamento y sin manager, incluidos los inactivos.`, 'Eliminar departamento', 'error')) {
      this.eliminandoDepartamento = true;
      this.errorDepartamento = '';
      this.mensajeDepartamento = '';
      ++this.cargaDepartamentosId;
      this.cargandoDepartamentos = false;
      this.deps.eliminar(d.Id).subscribe({
        next: (respuesta) => {
          this.eliminandoDepartamento = false;
          if (!respuesta.success) {
            this.errorDepartamento = respuesta.error ?? 'El servidor no confirmó la eliminación del departamento.';
            this.cd.markForCheck();
            return;
          }
          this.departamentos = this.departamentos.filter(departamento => departamento.Id !== d.Id);
          if (this.editando.departamento?.Id === d.Id) this.cancelarDepartamento();
          this.mensajeDepartamento = `Departamento «${d.Nombre_Departamento}» eliminado. Sus empleados quedaron sin departamento ni manager.`;
          this.cd.markForCheck();
          this.cargarDepartamentos();
        },
        error: (error: HttpErrorResponse) => {
          this.eliminandoDepartamento = false;
          this.errorDepartamento = error.error?.error ?? 'No se pudo eliminar el departamento';
          this.cd.markForCheck();
        },
      });
      this.cd.markForCheck();
    }
  }

  private manejarError(error: HttpErrorResponse, mensajePredeterminado: string): void {
    this.error = error.error?.error ?? mensajePredeterminado;
    this.mensaje = '';
    this.cd.markForCheck();
  }
}
