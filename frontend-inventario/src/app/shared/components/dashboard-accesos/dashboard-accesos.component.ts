import { ChangeDetectorRef, Component, DestroyRef, ElementRef, EventEmitter, Output, ViewChild, inject, OnInit } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { DashboardOperacion, DashboardOperacionComponent } from './dashboard-operacion.component';
import { ReporteColumnasComponent } from '../reporte-columnas/reporte-columnas.component';
import { AlertComponent } from '../alert/alert.component';
import { SearchClearDirective } from '../../directives/search-clear.directive';
import { FormsModule } from '@angular/forms';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { finalize, timeout, Subscription } from 'rxjs';
type ReportKind = 'scrap' | 'donaciones' | 'produccion' | 'ventas';
interface Shortcut { reporte?: ReportKind; icon: string; id: string; label: string; description: string; path: string; params: Record<string, string>; }
interface Response { success: boolean; data: { accesos: string[]; version: string }; error?: string; }
@Component({selector:'app-dashboard-accesos', standalone:true, imports:[FormsModule, ReporteColumnasComponent, DashboardOperacionComponent, AlertComponent, SearchClearDirective], templateUrl:'./dashboard-accesos.component.html', styleUrl:'./dashboard-accesos.component.css'})
export class DashboardAccesosComponent implements OnInit {
  @Output() movimientoGuardado = new EventEmitter<void>();
  operacion?: DashboardOperacion;
  private disparador?: HTMLElement;
  readonly catalogo: Shortcut[] = [
  {
    "id": "crear-empleado",
    "label": "Crear empleado",
    "description": "Abrir formulario de alta",
    "path": "/empleados",
    "params": {
      "accion": "crear"
    },
    "icon": "M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2 M9 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8 M20 8v6 M17 11h6"
  },
  {
    "id": "editar-empleado",
    "label": "Editar empleado",
    "description": "Buscar y abrir la edición",
    "path": "/empleados",
    "params": {
      "accion": "editar"
    },
    "icon": "M16 21H3v-2a4 4 0 0 1 4-4h3 M9 11a4 4 0 1 0 0-8 4 4 0 0 0 0 8 M15 16l5-5 3 3-5 5-4 1z"
  },
  {
    "id": "crear-equipo",
    "label": "Crear equipo",
    "description": "Abrir formulario de alta",
    "path": "/equipos",
    "params": {
      "accion": "crear"
    },
    "icon": "M3 3h18v12H3z M8 21h8 M12 15v6 M9 9h6 M12 6v6"
  },
  {
    "id": "editar-equipo",
    "label": "Editar equipo",
    "description": "Buscar y abrir la edición",
    "path": "/equipos",
    "params": {
      "accion": "editar"
    },
    "icon": "M3 3h18v12H3z M8 21h5 M12 15v6 M16 21l5-5 2 2-5 5"
  },
  {
    "id": "reasignar-equipo",
    "label": "Reasignar equipo",
    "description": "Elegir equipo y nuevo titular",
    "path": "/equipos",
    "params": {
      "accion": "reasignar"
    },
    "icon": "M3 5h18v10H3z M4 20h16 M17 17l3 3-3 3"
  },
  {
    "id": "stock-equipo",
    "label": "Regresar a stock",
    "description": "Elegir equipo y confirmar devolución",
    "path": "/equipos",
    "params": {
      "accion": "stock"
    },
    "icon": "M3 7l9-5 9 5v13H3z M8 13h8 M11 10l-3 3 3 3"
  },
  {
    "id": "crear-linea",
    "label": "Crear línea",
    "description": "Abrir formulario de alta",
    "path": "/lineas",
    "params": {
      "accion": "crear"
    },
    "icon": "M7 2h10v20H7z M10 6h4 M12 4v4 M11 19h2"
  },
  {
    "id": "editar-linea",
    "label": "Editar línea",
    "description": "Buscar y abrir la edición",
    "path": "/lineas",
    "params": {
      "accion": "editar"
    },
    "icon": "M7 2h10v12 M7 2v20h6 M15 19l5-5 3 3-5 5-4 1z"
  },
  {
    "id": "cambio-linea",
    "label": "Cambio de línea",
    "description": "Abrir transferencia entre equipos",
    "path": "/lineas",
    "params": {
      "accion": "cambio"
    },
    "icon": "M4 7h16 M16 3l4 4-4 4 M20 17H4 M8 13l-4 4 4 4"
  },
  {
    "id": "cartas",
    "label": "Gestionar cartas",
    "description": "Buscar y abrir la gestión de una carta",
    "path": "/cartas-responsivas",
    "params": {},
    "icon": "M6 2h8l5 5v15H6z M14 2v6h5 M9 12h7 M9 16h7"
  },
  {
    "id": "cartas-enviar",
    "label": "Cartas sin enviar",
    "description": "Abrir una carta pendiente de envío",
    "path": "/cartas-responsivas",
    "params": {
      "estado": "SIN_ENVIAR"
    },
    "icon": "M2 3l20 9-20 9 4-9z M6 12h16"
  },
  {
    "id": "cartas-firmar",
    "label": "Cartas por firmar",
    "description": "Abrir una carta pendiente de firma",
    "path": "/cartas-responsivas",
    "params": {
      "estado": "ENVIADO"
    },
    "icon": "M6 2h8l5 5v15H6z M14 2v6h5 M9 15l3 3 5-6"
  },
  {
    "id": "reporte-scrap",
    "label": "Reporte de Scrap",
    "description": "Elegir orden y columnas del reporte",
    "path": "",
    "params": {},
    "icon": "M6 2h9l4 4v16H6z M10 10l5 7 M15 10l-5 7",
    "reporte": "scrap"
  },
  {
    "id": "reporte-donaciones",
    "label": "Reporte de donaciones",
    "description": "Elegir orden y columnas del reporte",
    "path": "",
    "params": {},
    "icon": "M6 2h9l4 4v16H6z M12 18l-4-4a2 2 0 0 1 4-2 2 2 0 0 1 4 2z",
    "reporte": "donaciones"
  },
  {
    "id": "reporte-produccion",
    "label": "Reporte de producción",
    "description": "Elegir orden y columnas del reporte",
    "path": "",
    "params": {},
    "icon": "M6 2h9l4 4v16H6z M9 18v-6l3 2 3-2v6z",
    "reporte": "produccion"
  },
  {
    "id": "reporte-ventas",
    "label": "Reporte de ventas",
    "description": "Elegir orden y columnas del reporte",
    "path": "",
    "params": {},
    "icon": "M6 2h9l4 4v16H6z M15 11h-4a2 2 0 0 0 0 4h2a2 2 0 0 1 0 4H9 M12 9v12",
    "reporte": "ventas"
  }
];
  private readonly http = inject(HttpClient);
  private readonly destroyRef = inject(DestroyRef);
  private readonly cd = inject(ChangeDetectorRef);
  @ViewChild('editor', {static:true}) editor!: ElementRef<HTMLDialogElement>;
  private accesosAnteriores: string[] = [];
  mensaje = '';
  ids: string[] = []; borrador: string[] = []; version = ''; busqueda = ''; error = ''; guardando = false; cargando = false; disponible = false;
  get accesos() { return this.ids.map(id => this.catalogo.find(c => c.id === id)).filter((c): c is Shortcut => !!c); }
  get opciones() { const q = this.busqueda.trim().toLocaleLowerCase(); return this.catalogo.filter(c => (c.label + ' ' + c.description).toLocaleLowerCase().includes(q)); }
  ngOnInit(): void { this.cargar(); }


  cargar(): void {
    this.cargando = true; this.error = ''; this.disponible = false;
    this.http.get<Response>('/api/dashboard/accesos').pipe(timeout(10000), takeUntilDestroyed(this.destroyRef), finalize(() => { this.cargando = false; this.cd.markForCheck(); })).subscribe({
      next: r => { if (r.success && r.data) { this.aplicarPreferencias(r.data); this.disponible = true; if (this.editor.nativeElement.open) this.borrador = [...this.ids]; } else this.error = r.error ?? 'No se pudo cargar la configuración.'; },
      error: e => { this.error = e.error?.error ?? 'No se pudieron cargar tus accesos.'; }
    });
  }
  abrir(): void { this.mensaje = ''; this.borrador = [...this.ids]; this.busqueda = ''; if (this.disponible) this.error = ''; this.editor.nativeElement.showModal(); this.cd.markForCheck(); }
  cerrar(): void { if (!this.guardando) this.editor.nativeElement.close(); }
  cambiar(id: string): void { this.borrador = this.borrador.includes(id) ? this.borrador.filter(x => x !== id) : [...this.borrador, id]; this.cd.markForCheck(); }
  nombre(id: string): string { return this.catalogo.find(c => c.id === id)?.label ?? id; }
  mover(index: number, delta: number): void { const next = index + delta; if (next < 0 || next >= this.borrador.length) return; const list = [...this.borrador]; [list[index], list[next]] = [list[next], list[index]]; this.borrador = list; this.cd.markForCheck(); }
  guardar(): void {
    if (this.guardando || !this.disponible || this.cargando) return;
    this.guardando = true; this.error = ''; this.mensaje = '';
    this.http.put<Response>('/api/dashboard/accesos', { accesos:[...this.borrador, ...this.accesosAnteriores], version:this.version }).pipe(timeout(10000), takeUntilDestroyed(this.destroyRef), finalize(() => { this.guardando = false; this.cd.markForCheck(); })).subscribe({
      next: r => { if (r.success && r.data) { this.aplicarPreferencias(r.data); this.mensaje = 'Accesos se guardaron correctamente.'; this.editor.nativeElement.close(); } else this.error = r.error ?? 'No se pudieron guardar los accesos.'; },
      error: e => { this.error = e.error?.error ?? 'No se pudo confirmar el guardado. Cierra y recarga tus accesos antes de intentarlo nuevamente.'; }
    });
  }
  private aplicarPreferencias(data: Response['data']): void {
    this.ids = data.accesos.filter(id => this.catalogo.some(c => c.id === id));
    this.accesosAnteriores = data.accesos.filter(id => !this.catalogo.some(c => c.id === id));
    this.version = data.version;
  }
  recargarEditor(): void { this.cargar(); }
  @ViewChild('selector', {static:true}) selector!: ElementRef<HTMLDialogElement>;
  @ViewChild(ReporteColumnasComponent, {static:true}) reporte!: ReporteColumnasComponent;
  tipoReporte: ReportKind = 'scrap'; idsReporte: number[] = []; ordenReporte = 0;
  seleccion?: Shortcut;
  termino = ''; buscando = false; errorBusqueda = '';
  resultados: {id:string; nombre:string; detalle:string; ids?:number[]}[] = [];
  private consulta?: Subscription;
  ejecutar(acceso: Shortcut): void {
    if (this.operacion) return;
    this.disparador = document.activeElement instanceof HTMLElement ? document.activeElement : undefined;
    if (acceso.params['accion'] === 'crear' || acceso.params['accion'] === 'cambio') {
      this.abrirOperacion(acceso); return;
    }
    this.seleccion = acceso; this.termino = ''; this.resultados = []; this.errorBusqueda = '';
    this.selector.nativeElement.showModal(); this.buscar();
  }
  cerrarSelector(): void { this.consulta?.unsubscribe(); this.selector.nativeElement.close(); }
  buscar(): void {
    this.consulta?.unsubscribe();
    const a = this.seleccion; if (!a) return;
    this.buscando = true; this.errorBusqueda = ''; this.resultados = [];
    const q = this.termino.trim().slice(0,100);
    const empleado = a.path === '/empleados', linea = a.path === '/lineas', carta = a.path === '/cartas-responsivas';
    const url = a.reporte ? `/api/reportes/${a.reporte}` : empleado ? '/api/empleados/' : linea ? '/api/lineas/buscar' : carta ? '/api/cartas' : '/api/equipos/';
    const params: Record<string,string> = empleado || a.reporte ? {} : linea ? {termino:q} : {q,page:'1',page_size:'25'};
    if (carta && a.params['estado']) params['estado'] = a.params['estado'];
    if (a.id === 'stock-equipo') params['view'] = 'asignados';
    this.consulta = this.http.get<{success:boolean;data:Record<string,unknown>[];error?:string}>(url,{params})
      .pipe(timeout(10000),takeUntilDestroyed(this.destroyRef),finalize(() => {this.buscando=false;this.cd.markForCheck();}))
      .subscribe({next:r => {
        if (!r.success) {this.errorBusqueda = r.error ?? 'No se pudieron consultar los registros.';return;}
        if (a.reporte) {
          this.resultados = (r.data ?? []).filter(x => {
            const equipos = Array.isArray(x['Equipos']) ? x['Equipos'] : [];
            return [x['Orden_Id'],x['Fecha'],x['Usuario'],x['Comentario'],...equipos.flatMap(e => [e.Service_Tag,e.Nombre_Empleado_Anterior,e.Payroll_Anterior])].join(' ').toLocaleLowerCase().includes(q.toLocaleLowerCase());
          }).map(x => ({id:String(x['Orden_Id']),nombre:`Orden #${x['Orden_Id']}`,detalle:`${x['Fecha'] ?? ''} · ${x['Total_Equipos'] ?? 0} equipos · ${x['Usuario'] ?? ''}`,ids:Array.isArray(x['ids']) ? x['ids'].filter((id):id is number => Number.isInteger(id) && id > 0) : []}))
            .filter(x => x.ids.length).sort((x,y) => Number(y.id)-Number(x.id)).slice(0,25);
          return;
        }
        this.resultados = (r.data ?? []).map(x => ({
          id:String(empleado ? x['Payroll'] : carta ? x['id'] : x['Service_Tag']),
          nombre:String(empleado ? x['Full_Name'] : linea ? x['Numero_Telefono'] ?? x['Service_Tag'] : carta ? x['nombre_archivo'] ?? x['service_tag'] : x['Hostname'] || x['Service_Tag']),
          detalle:empleado ? `Nómina: ${x['Payroll']} · ${x['User_Name'] ?? ''}` : carta ? `${x['nombre_titular'] ?? ''} · ${x['estado'] ?? ''}` : `${x['Service_Tag']} · ${x['Marca'] ?? ''} ${x['Modelo'] ?? ''}`
        })).filter(x => !empleado || (x.nombre+' '+x.detalle).toLocaleLowerCase().includes(q.toLocaleLowerCase())).slice(0,25);
      },error:e => {this.errorBusqueda = e.error?.error ?? 'No se pudo completar la búsqueda. Intenta nuevamente.';}});
  }
  elegir(id:string): void {
    const a = this.seleccion; if (!a) return;
    if (a.reporte) {
      const resultado = this.resultados.find(r => r.id === id);
      if (!resultado?.ids?.length) return;
      this.tipoReporte = a.reporte; this.idsReporte = resultado.ids; this.ordenReporte = Number(id);
      this.cerrarSelector(); this.cd.detectChanges(); this.reporte.abrir(); return;
    }
    this.cerrarSelector();
    this.abrirOperacion(a, id);
  }
  private abrirOperacion(acceso: Shortcut, registro = ''): void {
    const modulo = acceso.path === '/empleados' ? 'empleados' : acceso.path === '/equipos' ? 'equipos'
      : acceso.path === '/lineas' ? 'lineas' : 'cartas';
    this.mensaje = '';
    this.operacion = { titulo: acceso.label, modulo, accion: acceso.params['accion'] ?? '', registro };
    this.cd.markForCheck();
  }
  cerrarOperacion(): void {
    this.operacion = undefined;
    this.cd.markForCheck();
    queueMicrotask(() => { if (this.disparador?.isConnected) this.disparador.focus(); });
  }
  operacionGuardada(mensaje: string): void {
    this.mensaje = mensaje;
    this.cerrarOperacion();
    this.movimientoGuardado.emit();
  }
}
