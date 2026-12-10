import { Routes } from '@angular/router';
import { authGuard } from './guards/auth.guard';
export const routes: Routes = [
  {
    path: '',
    loadComponent: () => import('./modules/usuarios/pages/dashboard/dashboard.component').then(m => m.DashboardComponent),
    canActivate: [authGuard],
    pathMatch: 'full'
  },
  {
    path: 'login',
    loadComponent: () => import('./modules/usuarios/pages/login/login.component').then(m => m.LoginComponent)
  },
  {
    path: 'dashboard',
    loadComponent: () => import('./modules/usuarios/pages/dashboard/dashboard.component').then(m => m.DashboardComponent),
    canActivate: [authGuard]
  },
  {
    path: 'empleados',
    loadComponent: () => import('./modules/usuarios/pages/empleados/empleados.component').then(m => m.EmpleadosComponent),
    canActivate: [authGuard]
  },
  {
    path: 'empleados/:payroll',
    loadComponent: () => import('./modules/usuarios/pages/empleado-perfil/empleado-perfil.component').then(m => m.EmpleadoPerfilComponent),
    canActivate: [authGuard]
  },
  {
    path: 'equipos',
    loadComponent: () => import('./modules/usuarios/pages/equipos/equipos.component').then(m => m.EquiposComponent),
    canActivate: [authGuard]
  },
  {
    path: 'historial',
    loadComponent: () => import('./modules/usuarios/pages/historial/historial.component').then(m => m.HistorialComponent),
    canActivate: [authGuard]
  },
  { path: 'catalogos', loadComponent: () => import('./modules/usuarios/pages/catalogos/catalogos.component').then(m => m.CatalogosComponent), canActivate: [authGuard] },
  { path: 'scrap/historial', loadComponent: () => import('./modules/usuarios/pages/scrap-historial/scrap-historial.component').then(m => m.ScrapHistorialComponent), canActivate: [authGuard] },
  { path: 'scrap', loadComponent: () => import('./modules/usuarios/pages/scrap/scrap.component').then(m => m.ScrapComponent), canActivate: [authGuard] },
  { path: 'donaciones/historial', loadComponent: () => import('./modules/usuarios/pages/donaciones-historial/donaciones-historial.component').then(m => m.DonacionesHistorialComponent), canActivate: [authGuard] },
  { path: 'donaciones', loadComponent: () => import('./modules/usuarios/pages/donaciones/donaciones.component').then(m => m.DonacionesComponent), canActivate: [authGuard], pathMatch: 'full' },
  { path: 'produccion/historial', loadComponent: () => import('./modules/usuarios/pages/produccion-historial/produccion-historial.component').then(m => m.ProduccionHistorialComponent), canActivate: [authGuard] },
  { path: 'produccion', loadComponent: () => import('./modules/usuarios/pages/produccion/produccion.component').then(m => m.ProduccionComponent), canActivate: [authGuard] },
  { path: 'ventas/historial', loadComponent: () => import('./modules/usuarios/pages/ventas-historial/ventas-historial.component').then(m => m.VentasHistorialComponent), canActivate: [authGuard] },
  { path: 'ventas', loadComponent: () => import('./modules/usuarios/pages/ventas/ventas.component').then(m => m.VentasComponent), canActivate: [authGuard] },
  { path: 'lineas', loadComponent: () => import('./modules/usuarios/pages/lineas/lineas.component').then(m => m.LineasComponent), canActivate: [authGuard] },
  { path: 'modelos-equipos', loadComponent: () => import('./modules/usuarios/pages/modelos-equipos/modelos-equipos.component').then(m => m.ModelosEquiposComponent), canActivate: [authGuard] },
  { path: 'cartas-responsivas', loadComponent: () => import('./modules/usuarios/pages/cartas/cartas.component').then(m => m.CartasResponsivasComponent), canActivate: [authGuard] },
  { path: 'configuracion', loadComponent: () => import('./modules/usuarios/pages/configuracion/configuracion.component').then(m => m.ConfiguracionComponent), canActivate: [authGuard] },
  { path: 'historial-apple-id', loadComponent: () => import('./modules/usuarios/pages/Historial_AppleID/historial-apple-id.component').then(m => m.HistorialAppleIdComponent), canActivate: [authGuard] },

  {
    path: 'equipos/:serviceTag',
    loadComponent: () => import('./modules/usuarios/pages/equipo-detalles/equipo-detalles.component').then(m => m.EquipoDetallesComponent),
    canActivate: [authGuard]
  }
];
