import { CommonModule } from '@angular/common';
import { Component, OnDestroy, OnInit, ChangeDetectorRef, NgZone } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Subscription, finalize, timeout } from 'rxjs';
import { Usuario } from '../../../../models/usuario.model';
import { AvisoEvento, AvisoEventoRequest } from '../../../../models/aviso-evento.model';
import { ConfiguracionService, RuntimeFolderBrowser, RuntimeSettings } from '../../../../services/configuracion.service';
import { AvisosEventosService } from '../../../../services/avisos-eventos.service';
import { DepartamentosService } from '../../../../services/departamentos.service';
import { ProyectosService } from '../../../../services/proyectos.service';
import { TiposEquipoService } from '../../../../services/tipos_equipo.service';
import { UsuarioService } from '../../../../services/usuario.service';
import { UsuariosComponent } from '../usuarios/usuarios.component';
import { CatalogosComponent } from '../catalogos/catalogos.component';
import { HistorialAppleIdComponent } from '../Historial_AppleID/historial-apple-id.component';
import { AlertComponent } from '../../../../shared/components/alert/alert.component';

import { NgIconComponent, provideIcons } from '@ng-icons/core';
import {
  phosphorUsersThreeBold as remixGroupFill,
  phosphorSquaresFourBold as remixDashboardLine,
  phosphorPhoneCallBold,
} from '@ng-icons/phosphor-icons/bold';


interface ConfigModule {
  title: string;
  description: string;
  icon: string;
  accent: 'blue' | 'green' | 'purple';
  count: number;
  items: string[];
  action: string;
  route: string;
  target: 'usuarios' | 'catalogos' | 'telefonos' | 'configuracion' | 'avisos';
}

@Component({
  selector: 'app-configuracion',
  standalone: true,
  viewProviders: [provideIcons({remixDashboardLine, remixGroupFill, phosphorPhoneCallBold})],
  templateUrl: './configuracion.component.html',
  styleUrl: './configuracion.component.css',
  imports: [CommonModule, FormsModule, UsuariosComponent, CatalogosComponent, HistorialAppleIdComponent, AlertComponent, NgIconComponent],
})
export class ConfiguracionComponent implements OnInit, OnDestroy {
  usuariosCount = 0;
  tiposCount = 0;
  departamentosCount = 0;
  proyectosCount = 0;
  totalCatalogos = 0;
  errorCarga = '';
  errorRuntime = '';
  mensajeRuntime = '';
  guardadoOk = false;
  cargandoRuntime = false;
  guardandoRuntime = false;
  smtpServer = '';
  smtpPort = 587;
  smtpUseTls = true;
  smtpUsername = '';
  smtpPassword = '';
  mailDefaultSender = '';
  ccEmailsText = '';
  signatureFolder = '';
  passwordConfigured = false;
  passwordReturnedForTesting = false;
  mostrarPassword = false;
  exploradorAbierto = false;
  cargandoCarpetas = false;
  errorCarpetas = '';
  exploradorCarpetas?: RuntimeFolderBrowser;
  guardandoCarpeta = false;
  errorGuardarCarpeta = '';
  mensajeGuardarCarpeta = '';
  avisos: AvisoEvento[] = [];
  cargandoAvisos = false;
  guardandoAviso = false;
  errorAvisos = '';
  mensajeAvisos = '';
  avisoEnEdicionId: string | null = null;
  avisoNombre = '';
  avisoDescripcion = '';
  private configuracionCargada = false;
  private solicitudRuntime?: Subscription;
  activeModule: 'usuarios' | 'catalogos' | 'telefonos' | 'configuracion' | 'avisos' = 'usuarios';

  modules: ConfigModule[] = [];

  catalogos = [
    { nombre: 'Tipos de equipo', detalle: 'Clasificación de activos', color: 'cyan' },
    { nombre: 'Departamentos', detalle: 'Áreas y responsables', color: 'mint' },
    { nombre: 'Proyectos', detalle: 'Proyectos activos', color: 'blue' },
  ];

  constructor(
    private readonly usuarioService: UsuarioService,
    private readonly tiposEquipoService: TiposEquipoService,
    private readonly departamentosService: DepartamentosService,
    private readonly proyectosService: ProyectosService,
    private readonly configuracionService: ConfiguracionService,
    private readonly avisosEventosService: AvisosEventosService,
    private readonly changeDetectorRef: ChangeDetectorRef,
    private readonly ngZone: NgZone,
  ) {}

  get usuarioActual(): Usuario | null {
    return this.usuarioService.obtenerUsuarioActual();
  }

  abrirExploradorCarpetas(): void {
    this.exploradorAbierto = true;
    this.navegarCarpeta(this.signatureFolder || undefined);
  }

  navegarCarpeta(path?: string): void {
    this.cargandoCarpetas = true;
    this.errorCarpetas = '';
    this.exploradorCarpetas = undefined;
    this.configuracionService.explorarCarpetas(path).pipe(finalize(() => {
      this.ngZone.run(() => {
        this.cargandoCarpetas = false;
        this.changeDetectorRef.markForCheck();
      });
    })).subscribe({
      next: response => {
        this.ngZone.run(() => {
          if (response.success && response.data) this.exploradorCarpetas = response.data;
          else this.errorCarpetas = response.error ?? 'No se pudieron cargar las carpetas.';
          this.changeDetectorRef.markForCheck();
        });
      },
      error: error => {
        this.ngZone.run(() => {
          this.errorCarpetas = error.error?.error ?? 'No se pudo leer la carpeta. Verifica los permisos del servidor.';
          this.changeDetectorRef.markForCheck();
        });
      },
    });
  }

  seleccionarCarpetaConfiguracion(): void {
    if (!this.exploradorCarpetas) return;
    this.signatureFolder = this.exploradorCarpetas.current;
    this.exploradorAbierto = false;
  }

  guardarCarpetaFirmas(): void {
    if (this.guardandoCarpeta || !this.signatureFolder.trim()) return;
    this.guardandoCarpeta = true;
    this.errorGuardarCarpeta = '';
    this.mensajeGuardarCarpeta = '';
    this.configuracionService.guardarCarpetaFirmas(this.signatureFolder.trim()).pipe(finalize(() => {
      this.ngZone.run(() => {
        this.guardandoCarpeta = false;
        this.changeDetectorRef.markForCheck();
      });
    })).subscribe({
      next: response => this.ngZone.run(() => {
        if (response.success && response.data) {
          this.signatureFolder = response.data.signatureFolder;
          this.mensajeGuardarCarpeta = response.message ?? 'Carpeta de firmas guardada correctamente.';
        } else this.errorGuardarCarpeta = response.error ?? 'No se pudo guardar la carpeta.';
        this.changeDetectorRef.markForCheck();
      }),
      error: error => this.ngZone.run(() => {
        const serverMessage = error.error?.error as string | undefined;
        this.errorGuardarCarpeta = error.status === 404
          ? 'El servidor no encontró la API para guardar la carpeta. Reinicia o publica el backend actualizado.'
          : error.status === 405
            ? 'El servidor IIS rechazó el método de guardado. Verifica la configuración de IIS y publica la versión actualizada.'
            : error.status === 401 || error.status === 403
              ? 'La sesión expiró o no tienes permiso. Inicia sesión de nuevo.'
              : serverMessage && serverMessage !== 'La solicitud no pudo procesarse.'
                ? serverMessage
                : 'No se pudo guardar la carpeta en el servidor. Verifica que el backend actualizado esté en ejecución.';
        this.changeDetectorRef.markForCheck();
      }),
    });
  }

  get avisosActivosCount(): number {
    return this.avisos.filter(aviso => aviso.activo).length;
  }

  ngOnInit(): void {
    this.cargarDatos();
    this.cargarConfiguracionRuntime();
    this.cargarAvisos();
  }

  ngOnDestroy(): void {
    this.solicitudRuntime?.unsubscribe();
  }

  cargarConfiguracionRuntime(): void {
    this.solicitudRuntime?.unsubscribe();
    this.cargandoRuntime = true;
    this.errorRuntime = '';
    this.solicitudRuntime = this.configuracionService.obtenerConfiguracionRuntime().pipe(
      timeout(15000),
      finalize(() => {
        this.cargandoRuntime = false;
        this.changeDetectorRef.detectChanges();
      }),
    ).subscribe({
      next: response => {
        if (response.success && response.data) {
          this.aplicarConfiguracionRuntime(response.data);
          this.configuracionCargada = true;
        }
        else this.errorRuntime = response.error ?? 'No se pudo consultar la configuración de correo.';
        this.changeDetectorRef.detectChanges();
      },
      error: error => {
        this.errorRuntime = error.name === 'TimeoutError'
          ? 'El servidor no respondió al consultar la configuración. Verifica la conexión e inténtalo de nuevo.'
          : error.error?.error ?? 'No se pudo consultar la configuración de correo.';
        this.changeDetectorRef.detectChanges();
      },
    });
  }

  guardarConfiguracionRuntime(): void {
    if (this.guardandoRuntime || this.cargandoRuntime) return;
    this.guardandoRuntime = true;
    this.errorRuntime = '';
    this.mensajeRuntime = '';
    this.guardadoOk = false;

    this.solicitudRuntime = this.configuracionService.guardarConfiguracionRuntime({
      smtpServer: this.smtpServer.trim(),
      smtpPort: Number(this.smtpPort),
      smtpUseTls: this.smtpUseTls,
      smtpUsername: this.smtpUsername.trim(),
      smtpPassword: this.smtpPassword,
      mailDefaultSender: this.mailDefaultSender.trim(),
      ccEmails: this.ccEmailsText.split(/[\n,;]+/).map(email => email.trim()).filter(Boolean),
      signatureFolder: this.signatureFolder.trim(),
    }).pipe(
      timeout(15000),
      finalize(() => {
        this.guardandoRuntime = false;
        this.changeDetectorRef.detectChanges();
      }),
    ).subscribe({
      next: response => {
        if (response.success && response.data) {
          this.aplicarConfiguracionRuntime(response.data);
          if (!response.data.smtpPasswordForTesting) this.smtpPassword = '';
          this.configuracionCargada = true;
          this.mensajeRuntime = response.message ?? 'Configuración guardada correctamente.';
          this.guardadoOk = true;
        } else this.errorRuntime = response.error ?? 'No se pudo guardar la configuración.';
        this.changeDetectorRef.detectChanges();
      },
      error: error => {
        this.errorRuntime = error.name === 'TimeoutError' || error.status === 0
          ? 'El servidor no confirmó el guardado. Revisa la conexión y vuelve a intentar.'
          : error.error?.error ?? 'No se pudo guardar la configuración.';
        this.changeDetectorRef.detectChanges();
      },
    });
  }

  cancelarOperacionRuntime(): void {
    if (!this.cargandoRuntime && !this.guardandoRuntime) return;
    const estabaGuardando = this.guardandoRuntime;
    this.solicitudRuntime?.unsubscribe();
    this.solicitudRuntime = undefined;
    this.cargandoRuntime = false;
    this.guardandoRuntime = false;
    this.guardadoOk = false;
    this.mensajeRuntime = '';
    this.errorRuntime = estabaGuardando
      ? 'Se canceló la espera. El servidor pudo haber aplicado el cambio; consulta la configuración antes de reintentar.'
      : 'Se canceló la consulta de configuración.';
    this.changeDetectorRef.detectChanges();
  }

  private aplicarConfiguracionRuntime(settings: RuntimeSettings): void {
    this.smtpServer = settings.smtpServer;
    this.smtpPort = settings.smtpPort;
    this.smtpUseTls = settings.smtpUseTls;
    this.smtpUsername = settings.smtpUsername;
    this.mailDefaultSender = settings.mailDefaultSender;
    this.ccEmailsText = settings.ccEmails.join('\n');
    this.signatureFolder = settings.signatureFolder;
    this.passwordConfigured = settings.passwordConfigured;
    this.passwordReturnedForTesting = settings.smtpPasswordForTesting !== undefined && settings.smtpPasswordForTesting !== null;
    this.smtpPassword = settings.smtpPasswordForTesting ?? '';
   
  }

  seleccionarModulo(modulo: 'usuarios' | 'catalogos' | 'telefonos' | 'configuracion' | 'avisos'): void {
    this.activeModule = modulo;
    if (modulo === 'avisos') this.cargarAvisos();
  }

  cargarAvisos(): void {
    this.cargandoAvisos = true;
    this.errorAvisos = '';
    this.avisosEventosService.obtenerTodos().pipe(finalize(() => {
      this.cargandoAvisos = false;
      this.changeDetectorRef.detectChanges();
    })).subscribe({
      next: response => {
        if (response.success && response.data) {
          this.avisos = response.data;
          this.actualizarModulos();
        } else this.errorAvisos = response.error ?? 'No se pudieron cargar los avisos.';
      },
      error: error => {
        this.errorAvisos = error.error?.error ?? 'No se pudieron cargar los avisos. Verifica la conexión e inténtalo de nuevo.';
      },
    });
  }

  guardarAviso(): void {
    if (this.guardandoAviso || !this.avisoNombre.trim() || !this.avisoDescripcion.trim()) return;
    this.guardandoAviso = true;
    this.errorAvisos = '';
    this.mensajeAvisos = '';
    const request: AvisoEventoRequest = {
      nombre: this.avisoNombre.trim(),
      descripcion: this.avisoDescripcion.trim(),
    };
    const operacion = this.avisoEnEdicionId
      ? this.avisosEventosService.actualizar(this.avisoEnEdicionId, request)
      : this.avisosEventosService.crear(request);
    operacion.pipe(finalize(() => {
      this.guardandoAviso = false;
      this.changeDetectorRef.detectChanges();
    })).subscribe({
      next: response => {
        if (response.success && response.data) {
          this.mensajeAvisos = this.avisoEnEdicionId ? 'Aviso actualizado.' : 'Aviso creado y publicado en el login.';
          this.limpiarFormularioAviso();
          this.cargarAvisos();
        } else this.errorAvisos = response.error ?? 'No se pudo guardar el aviso.';
      },
      error: error => {
        this.errorAvisos = error.error?.error ?? 'No se pudo guardar el aviso.';
      },
    });
  }

  editarAviso(aviso: AvisoEvento): void {
    this.avisoEnEdicionId = aviso.id;
    this.avisoNombre = aviso.nombre;
    this.avisoDescripcion = aviso.descripcion;
    this.mensajeAvisos = '';
    this.errorAvisos = '';
  }

  limpiarFormularioAviso(): void {
    this.avisoEnEdicionId = null;
    this.avisoNombre = '';
    this.avisoDescripcion = '';
  }

  cambiarEstadoAviso(aviso: AvisoEvento): void {
    this.errorAvisos = '';
    this.avisosEventosService.cambiarEstado(aviso.id, !aviso.activo).subscribe({
      next: response => {
        if (response.success) {
          this.mensajeAvisos = response.data?.activo ? 'Aviso activado y visible en el login.' : 'Aviso desactivado; ya no aparece en el login.';
          this.cargarAvisos();
        } else this.errorAvisos = response.error ?? 'No se pudo cambiar el estado del aviso.';
      },
      error: error => this.errorAvisos = error.error?.error ?? 'No se pudo cambiar el estado del aviso.',
    });
  }

  eliminarAviso(aviso: AvisoEvento): void {
    this.errorAvisos = '';
    this.avisosEventosService.eliminar(aviso.id).subscribe({
      next: response => {
        if (response.success) {
          if (this.avisoEnEdicionId === aviso.id) this.limpiarFormularioAviso();
          this.mensajeAvisos = 'Aviso eliminado.';
          this.cargarAvisos();
        } else this.errorAvisos = response.error ?? 'No se pudo eliminar el aviso.';
      },
      error: error => this.errorAvisos = error.error?.error ?? 'No se pudo eliminar el aviso.',
    });
  }

  cargarDatos(): void {
    this.usuarioService.obtenerTodos().subscribe({
      next: (respuesta) => {
        this.usuariosCount = respuesta.data?.length ?? 0;
        this.actualizarModulos();
      },
      error: () => {
        this.errorCarga = 'No se pudieron cargar los datos de configuración. Verifica la conexión e inténtalo de nuevo.';
      },
    });

    this.tiposEquipoService.obtenerTodos().subscribe({
      next: (respuesta) => {
        this.tiposCount = respuesta.data?.length ?? 0;
        this.actualizarModulos();
      },
      error: () => {
        this.errorCarga = 'No se pudieron cargar los datos de configuración. Verifica la conexión e inténtalo de nuevo.';
      },
    });

    this.departamentosService.obtenerTodos().subscribe({
      next: (respuesta) => {
        this.departamentosCount = respuesta.data?.length ?? 0;
        this.actualizarModulos();
      },
      error: () => {
        this.errorCarga = 'No se pudieron cargar los datos de configuración. Verifica la conexión e inténtalo de nuevo.';
      },
    });

    this.proyectosService.obtenerTodos().subscribe({
      next: (respuesta) => {
        this.proyectosCount = respuesta.data?.length ?? 0;
        this.actualizarModulos();
      },
      error: () => {
        this.errorCarga = 'No se pudieron cargar los datos de configuración. Verifica la conexión e inténtalo de nuevo.';
      },
    });
  }

  private actualizarModulos(): void {
    this.totalCatalogos = this.tiposCount + this.departamentosCount + this.proyectosCount;

    this.modules = [
      {
        title: 'Usuarios',
        description: 'Administración del perfil del administrador y acceso al sistema.',
        icon: 'remixGroupFill',
        accent: 'blue',
        count: this.usuariosCount,
        items: [],
        action: 'Administrar usuarios',
        route: '/empleados',
        target: 'usuarios',
      },
      {
        title: 'Catálogos',
        description: 'Mantenimientos base del inventario y las áreas operativas.',
        icon: 'remixDashboardLine',
        accent: 'green',
        count: this.totalCatalogos,
        items: [],
        action: 'Gestionar catálogos',
        route: '/catalogos',
        target: 'catalogos',
      },
      {
        title: 'Teléfonos',
        description: 'Consulta centralizada de teléfonos actuales e históricos.',
        icon: 'phosphorPhoneCallBold',
        accent: 'purple',
        count: 0,
        items: [],
        action: 'Ver teléfonos',
        route: '/historial-apple-id',
        target: 'telefonos',
      },
      {
        title: 'Avisos de eventos',
        description: 'Publica novedades para el resto del equipo en la pantalla de acceso.',
        icon: 'remixDashboardLine',
        accent: 'green',
        count: this.avisos.filter(aviso => aviso.activo).length,
        items: [],
        action: 'Administrar avisos',
        route: '/configuracion',
        target: 'avisos',
      },
      {
        title: 'Correo y cartas',
        description: 'Credenciales SMTP y carpeta de entrada de PDFs firmados.',
        icon: 'remixDashboardLine',
        accent: 'blue',
        count: 0,
        items: [],
        action: 'Editar configuración',
        route: '/configuracion',
        target: 'configuracion',
      },
    ];
  }
}
