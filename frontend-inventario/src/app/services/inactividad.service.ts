import { Injectable, NgZone, OnDestroy, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Router } from '@angular/router';
import { timeout } from 'rxjs';

@Injectable({ providedIn: 'root' })
export class InactividadService implements OnDestroy {
  static readonly key = 'inventario-ultima-actividad';
  static readonly limite = 5 * 60_000;
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router, { optional: true });
  private readonly zone = inject(NgZone);
  private timer?: ReturnType<typeof setInterval>;
  private ultima = 0;
  private enviada = 0;
  private ultimoPing = 0;
  private pendiente = false;
  private cerrarLocal: () => void = () => {};
  private readonly eventos = ['pointerdown', 'pointermove', 'keydown', 'wheel', 'touchstart'];

  iniciar(nuevoLogin: boolean, cerrarLocal: () => void): void {
    this.cerrarLocal = cerrarLocal;
    if (nuevoLogin) this.guardar(Date.now());
    if (this.timer !== undefined) return;
    this.ultima = Number(localStorage.getItem(InactividadService.key)) || Date.now();
    this.enviada = this.ultima;
    this.ultimoPing = Date.now();
    this.zone.runOutsideAngular(() => {
      for (const evento of this.eventos) document.addEventListener(evento, this.actividad, { passive: true });
      document.addEventListener('visibilitychange', this.comprobar);
      window.addEventListener('focus', this.comprobar);
      window.addEventListener('storage', this.otraPestana);
      this.timer = setInterval(this.comprobar, 1000);
    });
    this.comprobar();
  }

  private guardar(fecha: number): void {
    this.ultima = fecha;
    localStorage.setItem(InactividadService.key, String(fecha));
  }

  private readonly actividad = (): void => {
    if (Date.now() - this.ultima >= InactividadService.limite) { this.expirar(); return; }
    if (document.visibilityState !== 'hidden' && Date.now() - this.ultima >= 1000) this.guardar(Date.now());
  };

  private readonly otraPestana = (event: StorageEvent): void => {
    if (event.key !== InactividadService.key) return;
    if (event.newValue === null) { this.expirar(); return; }
    this.ultima = Number(event.newValue) || this.ultima;
    this.comprobar();
  };

  private readonly comprobar = (): void => {
    if (Date.now() - this.ultima >= InactividadService.limite) { this.expirar(); return; }
    if (!this.pendiente && this.ultima > this.enviada && Date.now() - this.ultimoPing >= 60_000) {
      this.pendiente = true;
      this.ultimoPing = Date.now();
      const actividadEnviada = this.ultima;
      this.http.get('/api/usuarios/session', { withCredentials: true, headers: { 'X-User-Activity': 'true' } })
        .pipe(timeout(5000)).subscribe({
          next: () => { this.enviada = actividadEnviada; this.pendiente = false; },
          error: error => { this.pendiente = false; if (error.status === 401) this.expirar(); }
        });
    }
  };

  detener(): void {
    this.limpiar();
    localStorage.removeItem(InactividadService.key);
  }

  private expirar(): void {
    if (this.timer === undefined) return;
    this.detener();
    this.zone.run(() => {
      this.cerrarLocal();
      this.http.post('/api/usuarios/logout', {}, { withCredentials: true }).pipe(timeout(5000))
        .subscribe({ error: () => {} });
      void this.router?.navigate(['/login'], { replaceUrl: true });
    });
  }

  private limpiar(): void {
    clearInterval(this.timer);
    this.timer = undefined;
    for (const evento of this.eventos) document.removeEventListener(evento, this.actividad);
    document.removeEventListener('visibilitychange', this.comprobar);
    window.removeEventListener('focus', this.comprobar);
    window.removeEventListener('storage', this.otraPestana);
  }

  ngOnDestroy(): void { this.limpiar(); }
}
