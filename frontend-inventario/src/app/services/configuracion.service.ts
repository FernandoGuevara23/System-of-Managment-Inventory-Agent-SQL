import { Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';

export interface RuntimeSettings {
  smtpServer: string;
  smtpPort: number;
  smtpUseTls: boolean;
  smtpUsername: string;
  mailDefaultSender: string;
  ccEmails: string[];
  passwordConfigured: boolean;
  signatureFolder: string;
  smtpPasswordForTesting?: string | null;
}

export interface RuntimeSettingsResponse {
  success: boolean;
  data?: RuntimeSettings;
  message?: string;
  error?: string;
}

export interface RuntimeSettingsUpdate {
  smtpServer: string;
  smtpPort: number;
  smtpUseTls: boolean;
  smtpUsername: string;
  smtpPassword: string;
  mailDefaultSender: string;
  ccEmails: string[];
  signatureFolder: string;
}

export interface RuntimeFolderEntry {
  path: string;
  name: string;
}

export interface RuntimeFolderBrowser {
  roots: string[];
  root: string;
  current: string;
  parent: string | null;
  folders: RuntimeFolderEntry[];
}

export interface RuntimeFolderBrowserResponse {
  success: boolean;
  data?: RuntimeFolderBrowser;
  error?: string;
}

export interface RuntimeSignatureFolderResponse {
  success: boolean;
  data?: { signatureFolder: string };
  message?: string;
  error?: string;
}

@Injectable({ providedIn: 'root' })
export class ConfiguracionService {
  private readonly apiUrl = '/api/configuracion/sistema';

  constructor(private readonly http: HttpClient) { }

  obtenerConfiguracionRuntime(): Observable<RuntimeSettingsResponse> {
    return this.http.get<RuntimeSettingsResponse>(this.apiUrl);
  }

  explorarCarpetas(path?: string): Observable<RuntimeFolderBrowserResponse> {
    return this.http.get<RuntimeFolderBrowserResponse>(`${this.apiUrl}/carpetas`, {
      params: path ? { path } : {},
    });
  }

  guardarCarpetaFirmas(signatureFolder: string): Observable<RuntimeSignatureFolderResponse> {
    return this.http.post<RuntimeSignatureFolderResponse>(`${this.apiUrl}/carpeta`, { signatureFolder });
  }

  guardarConfiguracionRuntime(settings: RuntimeSettingsUpdate): Observable<RuntimeSettingsResponse> {
    return this.http.put<RuntimeSettingsResponse>(this.apiUrl, settings);
  }
}
