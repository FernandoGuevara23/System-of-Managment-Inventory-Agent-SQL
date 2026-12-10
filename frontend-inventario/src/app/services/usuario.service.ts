import { Injectable, inject } from '@angular/core';
import { InactividadService } from './inactividad.service';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { catchError, tap, timeout } from 'rxjs/operators';
import { throwError } from 'rxjs';
import { Usuario, LoginRequest, ApiResponse } from '../models/usuario.model';

@Injectable({
  providedIn: 'root'
})
export class UsuarioService {
  private readonly inactividad = inject(InactividadService);
  private apiUrl = '/api/usuarios';
  private usuarioActual: Usuario | null = null;

  constructor(private http: HttpClient) {}

  
  login(credenciales: LoginRequest): Observable<ApiResponse<Usuario>> {
    return this.http.post<ApiResponse<Usuario>>(`${this.apiUrl}/login`, credenciales)
      .pipe(
        timeout(5000),
        tap(respuesta => {
          this.usuarioActual = respuesta.success ? respuesta.data ?? null : null;
          if (this.usuarioActual) this.inactividad.iniciar(true, () => this.usuarioActual = null);
        })
      );
  }

  validarSesion(): Observable<ApiResponse<Usuario>> {
    return this.http.get<ApiResponse<Usuario>>(`${this.apiUrl}/session`).pipe(
      timeout(5000),
      tap(respuesta => {
        this.usuarioActual = respuesta.success ? respuesta.data ?? null : null;
        if (this.usuarioActual) this.inactividad.iniciar(false, () => this.usuarioActual = null);
      }),
      catchError(error => {
        this.usuarioActual = null;
        this.inactividad.detener();
        return throwError(() => error);
      })
    );
  }

  obtenerUsuarioActual(): Usuario | null {
    return this.usuarioActual;
  }

  logout(): Observable<ApiResponse<null>> {
    return this.http.post<ApiResponse<null>>(`${this.apiUrl}/logout`, {}).pipe(
      timeout(5000),
      tap(respuesta => {
        if (respuesta.success) { this.usuarioActual = null; this.inactividad.detener(); }
      })
    );
  }

  estaLogeado(): boolean {
    return this.usuarioActual !== null;
  }

  obtenerTodos(): Observable<ApiResponse<Usuario[]>> {
    return this.http.get<ApiResponse<Usuario[]>>(`${this.apiUrl}/`);
  }

  obtenerPorId(id: number): Observable<ApiResponse<Usuario>> {
    return this.http.get<ApiResponse<Usuario>>(`${this.apiUrl}/${id}`);
  }

  crear(usuario: Partial<Usuario>): Observable<ApiResponse<Usuario>> {
    return this.http.post<ApiResponse<Usuario>>(`${this.apiUrl}/`, {
      username: usuario.UserName,
      password: usuario.Password,
      Nombre_Completo: usuario.Nombre_Completo,
    });
  }

  cambiarMiContraseña(nuevaContraseña: string): Observable<ApiResponse<Usuario>> {
    const usuario = this.usuarioActual;
    if (!usuario) return throwError(() => new Error('No hay un usuario autenticado'));
    return this.http.put<ApiResponse<Usuario>>(
      `${this.apiUrl}/${usuario.Id}/cambiar-contraseña`,
      { nuevaContraseña },
    );
  }

  cambiarMiNombreCompleto(nombreCompleto: string): Observable<ApiResponse<Usuario>> {
    const usuario = this.usuarioActual;
    if (!usuario) return throwError(() => new Error('No hay un usuario autenticado'));
    return this.http.put<ApiResponse<Usuario>>(
      `${this.apiUrl}/${usuario.Id}/cambiar-nombre`,
      { nombreCompleto },
    ).pipe(
      tap(respuesta => {
        if (respuesta.success && respuesta.data) this.usuarioActual = respuesta.data;
      }),
    );
  }

  recuperarContrasenia(username: string): Observable<ApiResponse<string>> {
    return this.http.post<ApiResponse<string>>(`${this.apiUrl}/recuperar-contraseña`, { username });
  }
}
