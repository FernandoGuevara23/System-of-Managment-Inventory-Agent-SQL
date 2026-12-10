import { describe, expect, it, vi } from 'vitest';
import { DashboardOperacion, DashboardOperacionComponent } from './dashboard-operacion.component';

function crearComponente(modulo: DashboardOperacion['modulo'], accion: string): DashboardOperacionComponent {
  const component = Object.create(DashboardOperacionComponent.prototype) as DashboardOperacionComponent;
  component.operacion = { titulo: 'Acceso directo', modulo, accion, registro: '' };
  Object.defineProperty(component, 'puedeGuardar', { configurable: true, get: () => true });
  return component;
}

describe('DashboardOperacionComponent', () => {
  it('delegates employee creation to the employee form', () => {
    const component = crearComponente('empleados', 'crear');
    const guardar = vi.fn();
    component.empleados = { guardarEmpleado: guardar } as any;

    component.guardarMovimiento();

    expect(guardar).toHaveBeenCalledOnce();
  });

  it('delegates employee edits to the employee form', () => {
    const component = crearComponente('empleados', 'editar');
    const guardar = vi.fn();
    component.empleados = { guardarEdicionEmpleado: guardar } as any;

    component.guardarMovimiento();

    expect(guardar).toHaveBeenCalledOnce();
  });

  it('delegates equipment creation to the equipment form', () => {
    const component = crearComponente('equipos', 'crear');
    const guardar = vi.fn();
    component.equipos = { guardarEquipo: guardar } as any;

    component.guardarMovimiento();

    expect(guardar).toHaveBeenCalledOnce();
  });

  it('delegates equipment edits to the equipment form', () => {
    const component = crearComponente('equipos', 'editar');
    const guardar = vi.fn();
    component.equipos = { guardarEdicionEquipo: guardar } as any;

    component.guardarMovimiento();

    expect(guardar).toHaveBeenCalledOnce();
  });

  it('delegates line creation and edits to the line form', () => {
    for (const accion of ['crear', 'editar']) {
      const component = crearComponente('lineas', accion);
      const guardar = vi.fn();
      component.lineas = { guardar } as any;

      component.guardarMovimiento();

      expect(guardar).toHaveBeenCalledOnce();
    }
  });

  it('does not save while the operation is not ready', () => {
    const component = crearComponente('empleados', 'crear');
    const guardar = vi.fn();
    component.empleados = { guardarEmpleado: guardar } as any;
    Object.defineProperty(component, 'puedeGuardar', { configurable: true, get: () => false });

    component.guardarMovimiento();

    expect(guardar).not.toHaveBeenCalled();
  });
});
