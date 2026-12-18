import { ChangeDetectorRef, Component, DestroyRef, ElementRef, EventEmitter, Input, Output, ViewChild, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormsModule } from '@angular/forms';
import { finalize, timeout } from 'rxjs';
import { Departamento, CambioManagerDepartamentos } from '../../../../models/departamento.model';
import { DepartamentosService } from '../../../../services/departamentos.service';
import { SearchClearDirective } from '../../../../shared/directives/search-clear.directive';
import { SearchHighlightComponent } from '../../../../shared/components/search-highlight/search-highlight.component';

interface ManagerResumen {
  clave: string;
  nombre: string;
  iniciales: string;
  aCargo: Departamento[];
  reportes: Departamento[];
  responsablesConReportes: number;
}

type VistaManagers = 'todos' | 'responsables' | 'reportes';

@Component({
  selector: 'app-managers-departamentos',
  standalone: true,
  imports: [SearchClearDirective, FormsModule, SearchHighlightComponent],
  templateUrl: './managers-departamentos.component.html',
  styleUrl: './managers-departamentos.component.css',
})
export class ManagersDepartamentosComponent {
  @Input() cargando = false;
  @Input() error = '';
  @Input() bloqueado = false;
  @Output() actualizar = new EventEmitter<void>();
  @Output() editarDepartamento = new EventEmitter<Departamento>();
  @Output() managerActualizado = new EventEmitter<CambioManagerDepartamentos>();
  @ViewChild('editorManager', { static: true }) editorManager!: ElementRef<HTMLDialogElement>;
  private readonly deps = inject(DepartamentosService);
  private readonly cd = inject(ChangeDetectorRef);
  private readonly destroyRef = inject(DestroyRef);
  managerEditado: ManagerResumen | null = null;
  departamentosEdicion: Departamento[] = [];
  seleccionados = new Set<number>();
  nuevoNombre = '';
  guardandoManager = false;
  errorManager = '';
  modoManager: 'editar' | 'eliminar' = 'editar';
  confirmarRetiro = false;

  managers: ManagerResumen[] = [];
  managersFiltrados: ManagerResumen[] = [];
  sinResponsable: Departamento[] = [];
  departamentosConResponsable = 0;
  busqueda = '';
  vista: VistaManagers = 'todos';
  pagina = 1;
  porPagina = 12;
  managerAbierto: string | null = null;

  alternarManager(manager: ManagerResumen): void {
    this.managerAbierto = this.managerAbierto === manager.clave ? null : manager.clave;
  }

  @Input() set departamentos(value: Departamento[]) {
    const departamentos = [...new Map((value ?? []).map(d => [d.Id, d])).values()];
    const grupos = new Map<string, ManagerResumen>();
    const grupo = (nombre: string): ManagerResumen | null => {
      const limpio = this.limpiar(nombre);
      if (!limpio) return null;
      const clave = limpio.toLocaleUpperCase('es');
      let manager = grupos.get(clave);
      if (!manager) {
        manager = { clave, nombre: limpio, iniciales: limpio.split(' ').slice(0, 2).map(p => p[0]).join('').toLocaleUpperCase('es'), aCargo: [], reportes: [], responsablesConReportes: 0 };
        grupos.set(clave, manager);
      }
      return manager;
    };

    // Responsibility is the catalog reference; reports are employee associations.
    // A department appears only once per card when both relationships exist.
    const departamentosConResponsable = new Set<number>();
    for (const departamento of departamentos) {
      const responsable = grupo(departamento.Manager_Asignado);
      if (responsable) {
        responsable.aCargo.push(departamento);
        departamentosConResponsable.add(departamento.Id);
      }
      const vistos = new Set<string>();
      for (const nombre of departamento.Managers_Empleados ?? []) {
        const manager = grupo(nombre);
        if (manager && !vistos.has(manager.clave)) {
          if (manager.clave === responsable?.clave) manager.responsablesConReportes++;
          else manager.reportes.push(departamento);
          vistos.add(manager.clave);
        }
      }
    }
    const ordenarDepartamento = (a: Departamento, b: Departamento) => a.Nombre_Departamento.localeCompare(b.Nombre_Departamento, 'es', { sensitivity: 'base' }) || a.Id - b.Id;
    this.managers = [...grupos.values()].sort((a, b) => a.nombre.localeCompare(b.nombre, 'es', { sensitivity: 'base' }));
    for (const manager of this.managers) {
      manager.aCargo.sort(ordenarDepartamento);
      manager.reportes.sort(ordenarDepartamento);
    }
    this.sinResponsable = departamentos.filter(d => !departamentosConResponsable.has(d.Id)).sort(ordenarDepartamento);
    this.departamentosConResponsable = departamentosConResponsable.size;
    this.filtrar(false);
  }

  private limpiar(value: string | null | undefined): string {
    return (value ?? '').trim().replace(/\s+/g, ' ');
  }

  private textoBusqueda(value: string): string {
    return this.limpiar(value).normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLocaleLowerCase('es');
  }

  buscar(event: Event): void {
    this.busqueda = (event.target as HTMLInputElement).value;
    this.filtrar();
  }

  cambiarVista(vista: VistaManagers): void {
    this.vista = vista;
    this.filtrar();
  }

  limpiarFiltros(): void {
    this.busqueda = '';
    this.vista = 'todos';
    this.filtrar();
  }

  cambiarCantidad(event: Event): void {
    const cantidad = Number((event.target as HTMLSelectElement).value);
    if (![12, 24, 48].includes(cantidad)) return;
    this.porPagina = cantidad;
    this.pagina = 1;
    this.managerAbierto = null;
  }

  cambiarPagina(delta: number): void {
    this.pagina = Math.max(1, Math.min(this.totalPaginas, this.pagina + delta));
    this.managerAbierto = null;
  }

  private filtrar(reiniciar = true): void {
    const palabras = this.textoBusqueda(this.busqueda).split(' ').filter(Boolean);
    this.managersFiltrados = this.managers.filter(manager => {
      if (this.vista === 'responsables' && manager.aCargo.length === 0) return false;
      if (this.vista === 'reportes' && manager.reportes.length + manager.responsablesConReportes === 0) return false;
      const texto = this.textoBusqueda([manager.nombre, ...manager.aCargo.map(d => d.Nombre_Departamento), ...manager.reportes.map(d => d.Nombre_Departamento)].join(' '));
      return palabras.every(palabra => texto.includes(palabra));
    });
    this.pagina = reiniciar ? 1 : Math.max(1, Math.min(this.pagina, this.totalPaginas));
    if (reiniciar || !this.managersFiltrados.some(manager => manager.clave === this.managerAbierto)) this.managerAbierto = null;
  }

  get totalPaginas(): number {
    return Math.max(1, Math.ceil(this.managersFiltrados.length / this.porPagina));
  }

  get visibles(): ManagerResumen[] {
    return this.managersFiltrados.slice((this.pagina - 1) * this.porPagina, this.pagina * this.porPagina);
  }

  abrirEdicion(manager: ManagerResumen, modo: 'editar' | 'eliminar' = 'editar'): void {
    if (this.bloqueado || this.cargando || this.guardandoManager) return;
    this.managerEditado = manager;
    this.modoManager = modo;
    this.confirmarRetiro = false;
    this.departamentosEdicion = [...new Map([...manager.aCargo, ...manager.reportes].map(d => [d.Id, d])).values()]
      .sort((a, b) => a.Nombre_Departamento.localeCompare(b.Nombre_Departamento, 'es'));
    this.seleccionados = new Set<number>();
    this.nuevoNombre = manager.nombre;
    this.errorManager = '';
    this.cd.detectChanges();
    this.editorManager.nativeElement.showModal();
  }

  cerrarEdicion(): void {
    if (this.guardandoManager) return;
    this.editorManager.nativeElement.close();
    this.managerEditado = null;
    this.errorManager = '';
  }

  get todosSeleccionados(): boolean {
    return this.departamentosEdicion.length > 0 && this.seleccionados.size === this.departamentosEdicion.length;
  }

  seleccionarTodos(): void {
    if (this.guardandoManager) return;
    this.seleccionados = this.todosSeleccionados ? new Set<number>() : new Set(this.departamentosEdicion.map(d => d.Id));
    this.confirmarRetiro = false;
  }

  seleccionarDepartamento(id: number): void {
    if (this.guardandoManager) return;
    const selection = new Set(this.seleccionados);
    if (selection.has(id)) selection.delete(id); else selection.add(id);
    this.seleccionados = selection;
    this.confirmarRetiro = false;
  }

  esResponsable(departamento: Departamento): boolean {
    return this.limpiar(departamento.Manager_Asignado).toLocaleUpperCase('es') === this.managerEditado?.clave;
  }

  get puedeGuardarManager(): boolean {
    const name = this.limpiar(this.nuevoNombre);
    return !this.bloqueado && !this.guardandoManager && !!this.managerEditado && this.seleccionados.size > 0
      && (this.modoManager === 'eliminar' ? this.confirmarRetiro
        : name.length > 0 && name.length <= 50 && name !== this.managerEditado.nombre);
  }

  guardarManager(): void {
    if (!this.puedeGuardarManager || !this.managerEditado) return;
    this.guardandoManager = true;
    this.errorManager = '';
    const operacion = this.modoManager === 'eliminar'
      ? this.deps.eliminarManager(this.managerEditado.nombre, [...this.seleccionados], this.confirmarRetiro)
      : this.deps.cambiarNombreManager(this.managerEditado.nombre, this.limpiar(this.nuevoNombre), [...this.seleccionados]);
    operacion
      .pipe(timeout(60000), takeUntilDestroyed(this.destroyRef), finalize(() => {
        this.guardandoManager = false;
        this.cd.markForCheck();
      })).subscribe({
        next: respuesta => {
          if (!respuesta.success || !respuesta.data) { this.errorManager = respuesta.error ?? 'No se confirmó el cambio de manager.'; return; }
          this.editorManager.nativeElement.close();
          this.managerEditado = null;
          this.managerActualizado.emit(respuesta.data);
        },
        error: error => {
          this.errorManager = error.error?.error ?? 'No se pudo confirmar el cambio. Cierra esta ventana y actualiza el catálogo antes de volver a guardarlo.';
        }
      });
  }
}
