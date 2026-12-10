import { TestBed } from '@angular/core/testing';
import { FormBuilder } from '@angular/forms';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { vi } from 'vitest';
import { of } from 'rxjs';
import { EmpleadosService } from './empleados.service';
import { authInterceptor } from '../interceptors/auth.interceptor';
import { EmpleadosComponent } from '../modules/usuarios/pages/empleados/empleados.component';
import { EmpleadoPerfilComponent } from '../modules/usuarios/pages/empleado-perfil/empleado-perfil.component';
import { Empleado } from '../models/empleados.model';

describe('Formularios de empleados con contrato .NET', () => {
  let http: HttpTestingController;
  let service: EmpleadosService;
  const changeDetector = { markForCheck: vi.fn() };
  const employee = { Payroll: 10, Full_Name: 'Ana', Estado: true, Correo: 'ana@demo.test', Equipos: [] } as unknown as Empleado;
  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(withInterceptors([authInterceptor])), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
    service = TestBed.inject(EmpleadosService);
  });
  afterEach(() => http.verify());
  function listComponent(): EmpleadosComponent {
    return new EmpleadosComponent(new FormBuilder(), service, { obtenerTodos: () => of({ data: [] }) } as any, changeDetector as any, {} as any, {} as any);
  }

  it('el formulario de alta envía los nombres y Estado como espera Flask', () => {
    const component = listComponent();
    component.empleadoForm.patchValue({ payroll: '10', full_name: 'Ana', departament: 'IT', cc: '100', user_name: 'ana.user', ounit: 'MX', manager: 'Independiente', correo: 'ana@demo.test', Estado: false });
    component.guardarEmpleado();
    const request = http.expectOne('/api/empleados/');
    expect(request.request.method).toBe('POST');
    expect(request.request.withCredentials).toBe(true);
    expect(request.request.headers.has('Content-Type')).toBe(false);
    const form = request.request.body as FormData;
    expect(form.get('payroll')).toBe('10');
    expect(form.get('full_name')).toBe('ANA');
    expect(form.get('cc')).toBe('100');
    expect(form.get('user_name')).toBe('ana.user');
    expect(form.get('ounit')).toBe('MX');
    expect(form.get('manager')).toBe('Independiente');
    expect(form.get('Estado')).toBe('false');
    request.flush({ success: true, data: employee });
    expect(component.error).toBe('');
    expect(component.empleados[0].Payroll).toBe(10);
  });

  it('el formulario de perfil manda solo Estado, Correo y foto', () => {
    const component = new EmpleadoPerfilComponent({} as any, {} as any, {} as any, service, new FormBuilder(), changeDetector as any, {} as any, {} as any);
    component.empleado = employee;
    component.edicionForm.patchValue({ Estado: false, Correo: 'nueva@demo.test' });
    const photo = new File(['png'], 'foto.png', { type: 'image/png' });
    component.fotoSeleccionada = photo;
    component.guardarEdicion();
    const request = http.expectOne('/api/empleados/10');
    expect(request.request.method).toBe('PUT');
    const form = request.request.body as FormData;
    expect([...form.keys()]).toEqual(['Estado', 'Correo', 'foto']);
    expect(form.get('foto')).toBe(photo);
    expect(form.get('Estado')).toBe('false');
    request.flush({ success: true, data: { ...employee, Estado: false, Foto_URL: '/api/empleados/fotos/nueva.png' } });
    expect(component.empleado?.Estado).toBe(false);
    expect(component.error).toBe('');
  });

  it('la carga desde la pantalla usa archivo y consume mensaje sin success', () => {
    const component = listComponent();
    const file = new File(['xlsx'], 'empleados.xlsx');
    component.archivoSeleccionado({ target: { files: [file], value: 'empleados.xlsx' } } as unknown as Event);
    const request = http.expectOne('/api/empleados/previsualizar-excel');
    expect(request.request.method).toBe('POST');
    expect((request.request.body as FormData).get('archivo')).toBe(file);
    request.flush({ filas: [], departamentosNuevos: ['IT'], nuevos: 1, actualizados: 0, sinCambios: 0, errores: 0 });
    http.expectNone('/api/empleados/cargar-excel');
    expect(component.vistaPreviaExcel?.nuevos).toBe(1);
    component.confirmarExcel();
    const save = http.expectOne('/api/empleados/cargar-excel');
    expect((save.request.body as FormData).get('archivo')).toBe(file);
    save.flush({ mensaje: 'Se procesaron 1 empleados correctamente.' });
    http.expectOne('/api/empleados/').flush({ success: true, data: [employee], total: 1 });
    expect(component.cargandoExcel).toBe(false);
    expect(component.mensaje).toBe('Se procesaron 1 empleados correctamente.');
  });

  it('la pantalla muestra errores de Excel con el formato heredado', () => {
    const component = listComponent();
    component.archivoSeleccionado({ target: { files: [new File(['xlsx'], 'empleados.xlsx')], value: '' } } as unknown as Event);
    http.expectOne('/api/empleados/previsualizar-excel').flush({ error: 'El departamento no existe' }, { status: 500, statusText: 'Server Error' });
    expect(component.error).toBe('El departamento no existe');
    expect(component.cargandoExcel).toBe(false);
  });

  it('impide confirmar errores y cancelar no importa el archivo', () => {
    const component = listComponent();
    component.archivoSeleccionado({ target: { files: [new File(['xlsx'], 'empleados.xlsx')], value: '' } } as unknown as Event);
    http.expectOne('/api/empleados/previsualizar-excel').flush({ filas: [], departamentosNuevos: [], nuevos: 0, actualizados: 0, sinCambios: 0, errores: 1 });
    component.confirmarExcel();
    http.expectNone('/api/empleados/cargar-excel');
    component.cancelarExcel();
    expect(component.archivoExcel).toBeNull();
    expect(component.vistaPreviaExcel).toBeNull();
  });

  it('el perfil permite cambiar User Name y manager sin cambiar el departamento', () => {
    const component = new EmpleadoPerfilComponent({} as any, {} as any, {} as any, service, new FormBuilder(), changeDetector as any, {} as any, {} as any);
    component.empleado = { ...employee, Manager: 'Anterior', User_Name: 'ana' };
    component.iniciarEdicion();
    component.edicionForm.get('User_Name')!.setValue('ana.mx');
    component.edicionForm.get('User_Name')!.markAsDirty();
    component.edicionForm.get('Manager')!.setValue('Otro manager');
    component.edicionForm.get('Manager')!.markAsDirty();
    component.guardarEdicion();
    const edit = http.expectOne('/api/empleados/10');
    expect(edit.request.body.get('User_Name')).toBe('ana.mx');
    expect(edit.request.body.get('Manager')).toBe('Otro manager');
    expect(edit.request.body.has('Departament')).toBe(false);
    edit.flush({ success: true, data: { ...employee, User_Name: 'ana.mx', Manager: 'Otro manager' } });
  });

  it('mantiene edición JSON, consulta por Payroll y DELETE', () => {
    service.actualizar(10, { Estado: false, Correo: '' }).subscribe();
    const edit = http.expectOne('/api/empleados/10');
    expect(edit.request.body).toEqual({ Estado: false, Correo: '' });
    edit.flush({ success: true, data: employee });
    service.obtenerPorId(10).subscribe(r => expect(r.data?.Payroll).toBe(10));
    http.expectOne('/api/empleados/10').flush({ success: true, data: employee });
    service.eliminar(10).subscribe();
    const remove = http.expectOne('/api/empleados/10');
    expect(remove.request.method).toBe('DELETE');
    remove.flush({ success: true, message: 'Empleado desactivado correctamente' });
  });
});

describe('Confirmación desde la ventana de importación', () => {
  let http: HttpTestingController;
  beforeEach(() => {
    TestBed.configureTestingModule({ imports: [EmpleadosComponent], providers: [provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
    vi.spyOn(EmpleadosComponent.prototype, 'ngOnInit').mockImplementation(() => {});
    // jsdom does not implement the native dialog API; emulate only open/close.
    for (const method of ['showModal', 'close']) {
      if (!(method in HTMLDialogElement.prototype)) Object.defineProperty(HTMLDialogElement.prototype, method, { configurable: true, writable: true, value() {} });
    }
    vi.spyOn(HTMLDialogElement.prototype, 'showModal').mockImplementation(function(this: HTMLDialogElement) { this.open = true; });
    vi.spyOn(HTMLDialogElement.prototype, 'close').mockImplementation(function(this: HTMLDialogElement) { this.open = false; });
  });
  afterEach(() => { http.verify(); vi.restoreAllMocks(); });

  function screen(nuevos: number, errores = 0) {
    const fixture = TestBed.createComponent(EmpleadosComponent);
    const component = fixture.componentInstance;
    component.archivoExcel = new File(['fixture'], 'empleados.xlsx');
    component.vistaPreviaExcel = {
      nuevos, actualizados: 0, sinCambios: 1, errores, departamentosNuevos: [],
      filas: [
        { fila: 2, payroll: 1, nombre: 'Empleado existente', usuario: null, departamento: null, manager: null, accion: 'Sin cambios', error: null },
        ...(nuevos ? [{ fila: 3, payroll: 2, nombre: 'Empleado nuevo', usuario: 'nuevo', departamento: 'IT', manager: 'Manager', accion: 'Nuevo', error: null }] : [])
      ]
    };
    fixture.detectChanges();
    return fixture;
  }

  it('el clic real envía una sola importación y permite reintentar un error', () => {
    const fixture = screen(1);
    const component = fixture.componentInstance;
    const file = component.archivoExcel;
    expect(fixture.nativeElement.querySelector('dialog').open).toBe(true);
    expect(fixture.nativeElement.querySelector('tbody').textContent).not.toContain('Empleado existente');
    const button = fixture.nativeElement.querySelector('[data-testid="confirmar-importacion"]') as HTMLButtonElement;
    expect(button.disabled).toBe(false);
    button.click();
    button.click();
    const request = http.expectOne('/api/empleados/cargar-excel');
    expect(request.request.body.get('archivo')).toBe(file);
    request.flush({ error: 'No se pudo guardar' }, { status: 500, statusText: 'Error' });
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('dialog').textContent).toContain('No se pudo guardar');
    expect(button.disabled).toBe(false);
    vi.spyOn(component, 'cargarEmpleados').mockImplementation(() => {});
    vi.spyOn(component, 'cargarDepartamentos').mockImplementation(() => {});
    button.click();
    http.expectOne('/api/empleados/cargar-excel').flush({ mensaje: 'Se procesaron 1 empleados correctamente.' });
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('dialog')).toBeNull();
    expect(component.mensaje).toContain('1 empleados');
  });

  it('sin cambios muestra un resultado claro y cerrar en lugar de confirmar deshabilitado', () => {
    const fixture = screen(0);
    expect(fixture.nativeElement.querySelector('[data-testid="confirmar-importacion"]')).toBeNull();
    expect(fixture.nativeElement.querySelector('dialog').textContent).toContain('Todo está actualizado');
    expect(fixture.nativeElement.querySelector('tbody')).toBeNull();
  });

  it('explica por qué no permite confirmar si existen errores', () => {
    const fixture = screen(1, 1);
    expect(fixture.nativeElement.querySelector('[data-testid="confirmar-importacion"]').disabled).toBe(true);
    expect(fixture.nativeElement.querySelector('dialog').textContent).toContain('Corrige las filas con errores');
  });
});
