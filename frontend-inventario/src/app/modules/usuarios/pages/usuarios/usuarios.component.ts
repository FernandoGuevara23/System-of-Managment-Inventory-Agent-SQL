import { ChangeDetectorRef, Component, OnInit } from '@angular/core';
import { CommonModule } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { FormBuilder, FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { UsuarioService } from '../../../../services/usuario.service';
import { Usuario } from '../../../../models/usuario.model';
import { AlertComponent } from '../../../../shared/components/alert/alert.component';
import type { AlertType } from '../../../../shared/components/alert/alert.component';
import { DialogService } from '../../../../shared/services/dialog.service';
import { SearchHighlightComponent } from '../../../../shared/components/search-highlight/search-highlight.component';

@Component({
  selector: 'app-usuarios',
  standalone: true,
  imports: [CommonModule, ReactiveFormsModule, AlertComponent, SearchHighlightComponent],
  templateUrl: './usuarios.component.html',
  styleUrl: './usuarios.component.css',
})
export class UsuariosComponent implements OnInit {
  usuarios: Usuario[] = [];
  usuarioForm: FormGroup;
  busquedaControl = new FormControl('');
  mensaje = '';
  tipoMensaje: AlertType = 'success';
  error = '';
  mostrarFormulario = false;
  mostrarPassword = false;
  guardandoUsuario = false;
  usuarioSeleccionado: Usuario | null = null;
  usuarioEnEdicion: Usuario | null = null;
  tipoEdicionUsuario: 'nombre' | 'contrasena' | null = null;

  constructor(
    private readonly formBuilder: FormBuilder,
    private readonly usuariosService: UsuarioService,
    private readonly changeDetectorRef: ChangeDetectorRef,
    private readonly dialogs: DialogService,
  ) {
    this.usuarioForm = this.formBuilder.group({
      username: ['', [Validators.required, Validators.minLength(3), Validators.maxLength(50)]],
      full_name: ['', [Validators.required, Validators.maxLength(150)]],
      password: ['', [Validators.required, Validators.minLength(6)]],
    });
  }

  get usuarioActual(): Usuario | null {
    return this.usuariosService.obtenerUsuarioActual();
  }

  ngOnInit(): void {
    this.cargarUsuarios();
  }

  get busqueda(): string {
    return this.busquedaControl.value ?? '';
  }

  get usuariosFiltrados(): Usuario[] {
    const termino = this.busqueda.trim().toLowerCase();
    if (!termino) {
      return this.usuarios;
    }

    return this.usuarios.filter((usuario) =>
      usuario.UserName.toLowerCase().includes(termino)
      || (usuario.Nombre_Completo ?? '').toLowerCase().includes(termino)
    );
  }

  alternarFormulario(): void {
    this.mostrarFormulario = !this.mostrarFormulario;
    if (!this.mostrarFormulario) {
      this.limpiarFormulario();
      return;
    }
    this.usuarioEnEdicion = null;
    this.tipoEdicionUsuario = null;
    this.usuarioForm.enable();
    this.usuarioForm.get('password')?.setValidators([Validators.required, Validators.minLength(6)]);
    this.usuarioForm.get('password')?.updateValueAndValidity();
    this.changeDetectorRef.markForCheck();
  }

  cargarUsuarios(): void {
    this.usuariosService.obtenerTodos().subscribe({
      next: (respuesta) => {
        this.usuarios = respuesta.data ?? [];
        this.changeDetectorRef.markForCheck();
      },
      error: () => {
        this.error = 'No se pudieron cargar los usuarios';
        this.changeDetectorRef.markForCheck();
      },
    });
  }

  guardarUsuario(): void {
    if (this.guardandoUsuario) return;
    if (this.usuarioForm.invalid) {
      this.usuarioForm.markAllAsTouched();
      this.error = 'Completa los campos obligatorios del usuario';
      this.changeDetectorRef.markForCheck();
      return;
    }

    const usuario: Partial<Usuario> = {
      UserName: this.usuarioForm.value.username.trim(),
      Nombre_Completo: this.usuarioForm.value.full_name.trim(),
      Password: this.usuarioForm.value.password,
    };

    this.guardandoUsuario = true;
    this.error = '';
    this.mensaje = '';
    this.usuariosService.crear(usuario).subscribe({
      next: () => {
        this.guardandoUsuario = false;
        this.tipoMensaje = 'success';
        this.mensaje = 'Usuario guardado correctamente';
        this.usuarioForm.reset();
        this.mostrarFormulario = false;
        this.usuarioEnEdicion = null;
        this.cargarUsuarios();
        this.error = '';
        this.changeDetectorRef.markForCheck();
      },
      error: (respuesta: HttpErrorResponse) => {
        this.guardandoUsuario = false;
        const detalle = respuesta.error as { error?: string; message?: string } | null;
        this.error = detalle?.error ?? detalle?.message ?? 'No se pudo guardar el usuario';
        this.changeDetectorRef.markForCheck();
      },
    });
  }

  editarUsuario(usuario: Usuario): void {
    if (usuario.Id !== this.usuarioActual?.Id) {
      this.error = 'Solo puedes cambiar la contraseña de tu propio usuario';
      return;
    }
    this.usuarioEnEdicion = usuario;
    this.tipoEdicionUsuario = 'contrasena';
    this.mostrarFormulario = true;
    this.usuarioForm.enable();
    this.usuarioForm.get('password')?.setValidators([Validators.required, Validators.minLength(6)]);
    this.usuarioForm.reset({
      username: usuario.UserName,
      full_name: usuario.Nombre_Completo ?? '',
      password: '',
    });
    this.usuarioForm.get('username')?.disable();
    this.usuarioForm.get('full_name')?.disable();
    this.usuarioForm.get('password')?.updateValueAndValidity();
    this.error = '';
    this.mensaje = '';
  }

  editarNombre(usuario: Usuario): void {
    if (usuario.Id !== this.usuarioActual?.Id) {
      this.error = 'Solo puedes cambiar el nombre de tu propio usuario';
      return;
    }
    this.usuarioEnEdicion = usuario;
    this.tipoEdicionUsuario = 'nombre';
    this.mostrarFormulario = true;
    this.usuarioForm.enable();
    this.usuarioForm.reset({
      username: usuario.UserName,
      full_name: usuario.Nombre_Completo ?? '',
      password: '',
    });
    this.usuarioForm.get('username')?.disable();
    this.usuarioForm.get('password')?.clearValidators();
    this.usuarioForm.get('password')?.disable();
    this.usuarioForm.get('password')?.updateValueAndValidity();
    this.error = '';
    this.mensaje = '';
    this.usuarioForm.reset()
  }

  guardarEdicion(usuario: Usuario): void {
    if (this.tipoEdicionUsuario === 'nombre') {
      this.guardarNombre(usuario);
      return;
    }
    this.cambiarContrasena(usuario);
  }

  async guardarNombre(usuario: Usuario): Promise<void> {
    if (this.guardandoUsuario) return;
    if (usuario.Id !== this.usuarioActual?.Id) {
      this.error = 'Solo puedes cambiar el nombre de tu propio usuario';
      return;
    }
    if (this.usuarioForm.invalid) {
      this.usuarioForm.markAllAsTouched();
      this.error = 'Ingresa un nombre completo de hasta 150 caracteres';
      return;
    }

    const nombreCompleto = String(this.usuarioForm.get('full_name')?.value ?? '').trim();
    if (!await this.dialogs.confirm('¿Deseas actualizar el nombre de tu cuenta?', 'Confirmar acción', 'success')) return;
    this.guardandoUsuario = true;
    this.error = '';
    this.mensaje = '';
    this.usuariosService.cambiarMiNombreCompleto(nombreCompleto).subscribe({
      next: (respuesta) => {
        this.guardandoUsuario = false;
        this.limpiarFormulario();
        if (respuesta.data) {
          this.usuarios = this.usuarios.map(item => item.Id === respuesta.data!.Id ? respuesta.data! : item);
        }
        this.tipoMensaje = 'success';
        this.mensaje = 'Nombre actualizado correctamente';
        this.mostrarFormulario = false;
        this.limpiarFormulario();
    
        this.changeDetectorRef.markForCheck();
      },
      error: (respuesta: HttpErrorResponse) => {
        this.guardandoUsuario = false;
        const detalle = respuesta.error as { error?: string; message?: string } | null;
        this.error = detalle?.error ?? detalle?.message ?? 'No se pudo actualizar el nombre';
        this.changeDetectorRef.markForCheck();
      },
    });
  }

  async cambiarContrasena(usuario: Usuario): Promise<void> {
    if (this.guardandoUsuario) return;
    if (usuario.Id !== this.usuarioActual?.Id) {
      this.error = 'Solo puedes cambiar la contraseña de tu propio usuario';
      return;
    }
    if (this.usuarioForm.invalid) {
      this.usuarioForm.markAllAsTouched();
      this.error = 'Ingresa una contraseña de al menos 6 caracteres';
      return;
    }

    const password = String(this.usuarioForm.get('password')?.value ?? '');
    if (!await this.dialogs.confirm('¿Deseas cambiar la contraseña de tu usuario?', 'Confirmar acción', 'success')) return;

    this.guardandoUsuario = true;
    this.error = '';
    this.mensaje = '';
    this.usuariosService.cambiarMiContraseña(password).subscribe({
      next: () => {
        this.guardandoUsuario = false;
        this.tipoMensaje = 'success';
        this.mensaje = 'Contraseña actualizada correctamente';
        this.mostrarFormulario = false;
        this.limpiarFormulario();
        this.changeDetectorRef.markForCheck();
      },
      error: (respuesta: HttpErrorResponse) => {
        this.guardandoUsuario = false;
        const detalle = respuesta.error as { error?: string; message?: string } | null;
        this.error = detalle?.error ?? detalle?.message ?? 'No se pudo actualizar la contraseña';
        this.changeDetectorRef.markForCheck();
      },
    });
  }

cancelarFormulario(): void {
  this.mostrarFormulario = false;
  this.limpiarFormulario();
}

private limpiarFormulario(): void {
  this.usuarioEnEdicion = null;
    this.tipoEdicionUsuario = null;
  this.mostrarPassword = false;
  this.guardandoUsuario = false;
  this.usuarioForm.enable();
  this.usuarioForm.reset();
  this.usuarioForm.get('password')?.setValidators([Validators.required, Validators.minLength(6)]);
  this.usuarioForm.get('password')?.updateValueAndValidity();
}

 }
