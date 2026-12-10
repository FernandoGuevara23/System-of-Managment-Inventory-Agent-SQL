import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router } from '@angular/router';
import { vi } from 'vitest';
import { InactividadService } from './inactividad.service';

describe('Cierre por inactividad', () => {
  let service: InactividadService;
  let http: HttpTestingController;
  let clear = vi.fn<() => void>();
  const navigate = vi.fn().mockResolvedValue(true);
  beforeEach(() => {
    vi.useFakeTimers();
    localStorage.removeItem(InactividadService.key);
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), { provide: Router, useValue: { navigate } }] });
    service = TestBed.inject(InactividadService);
    http = TestBed.inject(HttpTestingController);
    clear = vi.fn(); navigate.mockClear();
  });
  afterEach(() => { service.ngOnDestroy(); http.verify(); localStorage.removeItem(InactividadService.key); vi.useRealTimers(); });
  it('cierra a los cinco minutos, sin renovar por el temporizador', () => {
    service.iniciar(true, clear);
    vi.advanceTimersByTime(299_000);
    http.expectNone('/api/usuarios/session'); expect(clear).not.toHaveBeenCalled();
    vi.advanceTimersByTime(1000);
    http.expectOne('/api/usuarios/logout').flush({ success: true });
    expect(clear).toHaveBeenCalledOnce();
    expect(navigate).toHaveBeenCalledWith(['/login'], { replaceUrl: true });
  });
  it('teclado mantiene la sesión y deja de renovarla al abandonar la página', () => {
    service.iniciar(true, clear);
    vi.advanceTimersByTime(30_000);
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'a' }));
    vi.advanceTimersByTime(30_000);
    const ping = http.expectOne('/api/usuarios/session');
    expect(ping.request.headers.get('X-User-Activity')).toBe('true');
    ping.flush({ success: true });
    vi.advanceTimersByTime(269_000); expect(clear).not.toHaveBeenCalled();
    vi.advanceTimersByTime(1000); http.expectOne('/api/usuarios/logout').flush({ success: true });
    expect(clear).toHaveBeenCalledOnce();
  });
  it('volver de suspensión no reinicia una sesión ya inactiva', () => {
    service.iniciar(true, clear);
    vi.setSystemTime(Date.now() + 301_000);
    window.dispatchEvent(new Event('focus'));
    http.expectOne('/api/usuarios/logout').flush({ success: true });
    expect(clear).toHaveBeenCalledOnce();
  });
  it('restaurar la sesión no borra la inactividad anterior', () => {
    localStorage.setItem(InactividadService.key, String(Date.now() - 301_000));
    service.iniciar(false, clear);
    http.expectOne('/api/usuarios/logout').flush({ success: true });
    expect(clear).toHaveBeenCalledOnce();
  });
  it('comparte actividad entre pestañas y propaga el cierre', () => {
    service.iniciar(true, clear);
    vi.advanceTimersByTime(240_000);
    window.dispatchEvent(new StorageEvent('storage', { key: InactividadService.key, newValue: String(Date.now()) }));
    http.expectOne('/api/usuarios/session').flush({ success: true });
    vi.advanceTimersByTime(60_000); expect(clear).not.toHaveBeenCalled();
    window.dispatchEvent(new StorageEvent('storage', { key: InactividadService.key, newValue: null }));
    http.expectOne('/api/usuarios/logout').flush({ success: true });
    expect(clear).toHaveBeenCalledOnce();
  });
});
