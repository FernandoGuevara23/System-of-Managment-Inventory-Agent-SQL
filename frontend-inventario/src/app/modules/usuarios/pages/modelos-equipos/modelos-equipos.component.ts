import { ChangeDetectorRef, Component, DOCUMENT, ElementRef, inject, OnDestroy, OnInit, ViewChild } from '@angular/core';
import { CommonModule, Location } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Subscription, timeout } from 'rxjs';
import { EquipoInventarioModelo, ModeloInventarioResumen, ResumenModelosInventario, TipoInventarioResumen } from '../../../../models/equipos.model';
import { ModelosEquiposService } from '../../../../services/modelos_equipos.service';
import { SearchClearDirective } from '../../../../shared/directives/search-clear.directive';

interface GrupoModelosPagina {
  tipo: TipoInventarioResumen;
  modelos: ModeloInventarioResumen[];
  totalModelos: number;
}

@Component({
  selector: 'app-modelos-equipos',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink, SearchClearDirective],
  templateUrl: './modelos-equipos.component.html',
  styleUrl: './modelos-equipos.css'
})
export class ModelosEquiposComponent implements OnInit, OnDestroy {
  @ViewChild('detalleModelo', { static: true }) private ventana!: ElementRef<HTMLDialogElement>;
  @ViewChild('resultadosModelos') private resultados?: ElementRef<HTMLElement>;
  datosDashboard: ResumenModelosInventario | null = null;
  error = '';
  cargando = true;
  busqueda = '';
  tipoSeleccionado = '';
  paginaModelos = 1;
  modelosPorPagina = 24;
  gruposPagina: GrupoModelosPagina[] = [];
  totalModelosFiltrados = 0;
  totalEquiposFiltrados = 0;
  modeloActivo: { tipo: TipoInventarioResumen; modelo: ModeloInventarioResumen } | null = null;
  equiposPorModelo: Record<string, EquipoInventarioModelo[]> = {};
  modelosCargando = new Set<string>();
  erroresPorModelo: Record<string, string> = {};
  busquedaEquipo = '';
  equiposFiltrados: EquipoInventarioModelo[] = [];
  paginaEquipos = 1;
  equiposPorPagina = 24;
  copiadoHostname = '';
  copiandoHostname = '';
  avisoCopia = '';
  errorCopia = false;
  private readonly documento = inject(DOCUMENT);
  private avisoCopiaTimer?: ReturnType<typeof setTimeout>;
  private destruido = false;
  private solicitudes = new Subscription();
  private modeloAlVolver: string | null;

  constructor(private modelosEquiposService: ModelosEquiposService, private changeDetectorRef: ChangeDetectorRef,
    private route: ActivatedRoute, private router: Router, private location: Location) {
    const params = route.snapshot.queryParamMap;
    this.busqueda = params.get('q') ?? '';
    this.tipoSeleccionado = params.get('tipo') ?? '';
    const pagina = Number(params.get('pagina'));
    this.paginaModelos = Number.isSafeInteger(pagina) && pagina > 0 ? pagina : 1;
    const cantidad = Number(params.get('cantidad'));
    this.modelosPorPagina = [12, 24, 48].includes(cantidad) ? cantidad : 24;
    this.modeloAlVolver = params.get('modelo');
  }

  ngOnInit(): void { this.cargarResumen(); }
  ngOnDestroy(): void {
    this.destruido = true;
    clearTimeout(this.avisoCopiaTimer);
    this.solicitudes.unsubscribe();
    if (this.ventana.nativeElement.open) this.ventana.nativeElement.close();
  }

  cargarResumen(): void {
    this.solicitudes.unsubscribe();
    this.solicitudes = new Subscription();
    this.cerrarModelo();
    this.cargando = true;
    this.error = '';
    this.datosDashboard = null;
    this.gruposPagina = [];
    this.modelosCargando.clear();
    this.equiposPorModelo = {};
    this.erroresPorModelo = {};
    this.solicitudes.add(this.modelosEquiposService.obtenerResumenInventario().pipe(timeout(60000)).subscribe({
      next: respuesta => {
        if (respuesta.success && respuesta.data) {
          this.datosDashboard = respuesta.data;
          if (!respuesta.data.tipos.some(t => t.clave === this.tipoSeleccionado)) this.tipoSeleccionado = '';
          this.aplicarFiltros(false);
          if (this.modeloAlVolver) {
            for (const tipo of respuesta.data.tipos) {
              const modelo = tipo.modelos.find(m => m.clave === this.modeloAlVolver);
              if (modelo) { this.abrirModelo(tipo, modelo); break; }
            }
            this.modeloAlVolver = null;
          }
        } else this.error = 'No se pudo cargar el recuento del inventario.';
        this.cargando = false;
        this.changeDetectorRef.markForCheck();
      },
      error: respuesta => {
        this.error = respuesta?.error?.error ?? 'No se pudo cargar el recuento del inventario. Intenta actualizarlo.';
        this.cargando = false;
        this.changeDetectorRef.markForCheck();
      }
    }));
  }

  private normalizar(value: string): string {
    return value.normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase().trim();
  }

  aplicarFiltros(reiniciarPagina = true): void {
    if (reiniciarPagina) this.paginaModelos = 1;
    const palabras = this.normalizar(this.busqueda).split(/\s+/).filter(Boolean);
    const tipos = (this.datosDashboard?.tipos ?? [])
      .filter(tipo => !this.tipoSeleccionado || tipo.clave === this.tipoSeleccionado)
      .map(tipo => ({ ...tipo, modelos: tipo.modelos.filter(modelo => {
        const texto = this.normalizar(`${tipo.tipo} ${modelo.marca} ${modelo.modelo}`);
        return palabras.every(palabra => texto.includes(palabra));
      }).sort((a, b) => `${a.marca} ${a.modelo}`.localeCompare(`${b.marca} ${b.modelo}`, 'es', { numeric: true, sensitivity: 'base' })) }))
      .filter(tipo => tipo.modelos.length > 0);
    const modelos = tipos.flatMap(tipo => tipo.modelos.map(modelo => ({ tipo, modelo })));
    this.totalModelosFiltrados = modelos.length;
    this.totalEquiposFiltrados = modelos.reduce((total, fila) => total + fila.modelo.cantidad, 0);
    this.paginaModelos = Math.max(1, Math.min(this.paginaModelos, this.totalPaginasModelos));
    const inicio = (this.paginaModelos - 1) * this.modelosPorPagina;
    const grupos = new Map<string, GrupoModelosPagina>();
    for (const fila of modelos.slice(inicio, inicio + this.modelosPorPagina)) {
      let grupo = grupos.get(fila.tipo.clave);
      if (!grupo) {
        grupo = { tipo: fila.tipo, modelos: [], totalModelos: fila.tipo.modelos.length };
        grupos.set(fila.tipo.clave, grupo);
      }
      grupo.modelos.push(fila.modelo);
    }
    this.gruposPagina = [...grupos.values()];
    this.guardarVistaEnUrl();
  }

  private guardarVistaEnUrl(): void {
    const url = this.router.createUrlTree([], { relativeTo: this.route, queryParamsHandling: 'merge', queryParams: {
      q: this.busqueda || null, tipo: this.tipoSeleccionado || null,
      orden: null,
      pagina: this.paginaModelos === 1 ? null : this.paginaModelos,
      cantidad: this.modelosPorPagina === 24 ? null : this.modelosPorPagina,
      modelo: this.modeloActivo?.modelo.clave ?? null
    } });
    this.location.replaceState(url.toString(), '', this.location.getState());
  }

  seleccionarTipo(clave: string): void { this.tipoSeleccionado = clave; this.aplicarFiltros(); }
  limpiarFiltros(): void { this.busqueda = ''; this.tipoSeleccionado = ''; this.aplicarFiltros(); }
  get totalPaginasModelos(): number { return Math.max(1, Math.ceil(this.totalModelosFiltrados / this.modelosPorPagina)); }
  get primerModelo(): number { return this.totalModelosFiltrados ? (this.paginaModelos - 1) * this.modelosPorPagina + 1 : 0; }
  get ultimoModelo(): number { return Math.min(this.paginaModelos * this.modelosPorPagina, this.totalModelosFiltrados); }
  cambiarPaginaModelos(cambio: number): void {
    this.paginaModelos = Math.max(1, Math.min(this.totalPaginasModelos, this.paginaModelos + cambio));
    this.aplicarFiltros(false);
    this.resultados?.nativeElement.scrollIntoView({ block: 'start', behavior: 'auto' });
  }

  abrirModelo(tipo: TipoInventarioResumen, modelo: ModeloInventarioResumen): void {
    this.modeloActivo = { tipo, modelo };
    this.busquedaEquipo = '';
    this.filtrarEquipos();
    if (!this.ventana.nativeElement.open) this.ventana.nativeElement.showModal();
    this.cargarEquiposModelo(tipo, modelo);
    this.guardarVistaEnUrl();
  }
  cerrarModelo(): void {
    const estabaAbierto = this.modeloActivo !== null;
    if (this.ventana.nativeElement.open) this.ventana.nativeElement.close();
    this.modeloActivo = null;
    this.equiposFiltrados = [];
    this.busquedaEquipo = '';
    if (estabaAbierto) this.guardarVistaEnUrl();
  }
  reintentarModelo(): void {
    if (!this.modeloActivo) return;
    delete this.equiposPorModelo[this.modeloActivo.modelo.clave];
    this.cargarEquiposModelo(this.modeloActivo.tipo, this.modeloActivo.modelo);
  }

  private cargarEquiposModelo(tipo: TipoInventarioResumen, modelo: ModeloInventarioResumen): void {
    const clave = modelo.clave;
    if (this.equiposPorModelo[clave] || this.modelosCargando.has(clave)) return;
    this.modelosCargando.add(clave);
    delete this.erroresPorModelo[clave];
    this.solicitudes.add(this.modelosEquiposService.obtenerEquiposInventario(modelo.modelo, tipo.tipo, modelo.marca)
      .pipe(timeout(60000)).subscribe({
        next: respuesta => {
          if (respuesta.success) {
            this.equiposPorModelo[clave] = respuesta.data ?? [];
            if (this.modeloActivo?.modelo.clave === clave) this.filtrarEquipos();
          } else this.erroresPorModelo[clave] = 'No se pudieron consultar los equipos de este modelo.';
          this.modelosCargando.delete(clave);
          this.changeDetectorRef.markForCheck();
        },
        error: respuesta => {
          this.erroresPorModelo[clave] = respuesta?.error?.error ?? 'No se pudieron consultar los equipos de este modelo.';
          this.modelosCargando.delete(clave);
          this.changeDetectorRef.markForCheck();
        }
      }));
  }

  filtrarEquipos(): void {
    const palabras = this.normalizar(this.busquedaEquipo).split(/\s+/).filter(Boolean);
    const clave = this.modeloActivo?.modelo.clave;
    this.equiposFiltrados = (clave ? this.equiposPorModelo[clave] ?? [] : []).filter(equipo => {
      const texto = this.normalizar([equipo.hostname, equipo.service_tag, equipo.empleado, equipo.payroll,
        equipo.estado, equipo.mac, equipo.mq_asset, equipo.ubicacion, equipo.proyecto].join(' '));
      return palabras.every(palabra => texto.includes(palabra));
    });
    this.paginaEquipos = 1;
  }
  get totalPaginasEquipos(): number { return Math.max(1, Math.ceil(this.equiposFiltrados.length / this.equiposPorPagina)); }
  get equiposVisibles(): EquipoInventarioModelo[] {
    const inicio = (this.paginaEquipos - 1) * this.equiposPorPagina;
    return this.equiposFiltrados.slice(inicio, inicio + this.equiposPorPagina);
  }
  cambiarPaginaEquipos(cambio: number): void {
    this.paginaEquipos = Math.max(1, Math.min(this.totalPaginasEquipos, this.paginaEquipos + cambio));
    this.ventana.nativeElement.querySelector('.equipment-results')?.scrollIntoView({ block: 'nearest', behavior: 'auto' });
  }

  async copiarHostname(hostname: string | null, event: Event): Promise<void> {
    event.preventDefault();
    event.stopPropagation();
    if (!hostname || this.copiandoHostname) return;
    clearTimeout(this.avisoCopiaTimer);
    this.copiadoHostname = '';
    this.avisoCopia = '';
    this.copiandoHostname = hostname;
    this.changeDetectorRef.markForCheck();
    let copiado = false;
    let timeoutId: ReturnType<typeof setTimeout> | undefined;
    const navegador = this.documento.defaultView;
    try {
      if (navegador?.isSecureContext && navegador.navigator.clipboard?.writeText) {
        await Promise.race([
          navegador.navigator.clipboard.writeText(hostname),
          new Promise<never>((_, reject) => {
            timeoutId = setTimeout(() => reject(new Error('La copia tardó demasiado.')), 3000);
          })
        ]);
        copiado = true;
      } else copiado = this.copiarTextoLocal(hostname);
    } catch {
      if (!this.destruido) copiado = this.copiarTextoLocal(hostname);
    } finally {
      if (timeoutId) clearTimeout(timeoutId);
    }
    if (this.destruido) return;
    this.copiandoHostname = '';
    this.copiadoHostname = copiado ? hostname : '';
    this.errorCopia = !copiado;
    this.avisoCopia = copiado ? 'Copiado' : 'No se pudo copiar. Selecciona el hostname y cópialo manualmente.';
    this.changeDetectorRef.markForCheck();
    this.avisoCopiaTimer = setTimeout(() => {
      this.avisoCopia = '';
      this.copiadoHostname = '';
      this.changeDetectorRef.markForCheck();
    }, copiado ? 2500 : 5000);
  }

  private copiarTextoLocal(texto: string): boolean {
    const entrada = this.documento.createElement('textarea');
    const anterior = this.documento.activeElement as HTMLElement | null;
    entrada.value = texto;
    entrada.readOnly = true;
    entrada.tabIndex = -1;
    entrada.setAttribute('aria-label', 'Hostname para copiar');
    entrada.style.cssText = 'position:fixed;left:0;top:0;width:1px;height:1px;opacity:0;pointer-events:none';
    // The input must be inside the open dialog; its background is inert.
    const contenedor = this.ventana.nativeElement.open ? this.ventana.nativeElement : this.documento.body;
    try {
      contenedor.appendChild(entrada);
      entrada.focus({ preventScroll: true });
      entrada.select();
      entrada.setSelectionRange(0, texto.length);
      return this.documento.execCommand('copy');
    } catch { return false; }
    finally {
      entrada.remove();
      if (anterior?.isConnected) anterior.focus({ preventScroll: true });
    }
  }
}
