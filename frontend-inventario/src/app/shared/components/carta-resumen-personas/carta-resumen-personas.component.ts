import { Component, Input, inject } from '@angular/core';
import { CartaResponsiva } from '../../../models/cartas.model';
import { CartaResponsivaService } from '../../../services/cartas.service';

@Component({
  selector: 'app-carta-resumen-personas',
  standalone: true,
  template: `
    @if (carta; as cartaActual) {
      <span class="summary">
        <span class="owner">{{ cartaActual.estado === 'CERRADA' ? 'Titular de la carta cerrada' : 'Titular del equipo' }}:
          <strong>{{ cartaActual.nombre_titular }}</strong> · Payroll: {{ cartaActual.payroll_titular }}</span>
        @for (persona of personas; track persona.payroll) {
          <span class="person">
            <span><strong>{{ persona.nombre }}</strong><small>{{ persona.titular ? 'Titular' : 'Compartido' }} · Payroll: {{ persona.payroll }}</small></span>
            <span class="state" [class.pending]="persona.estado === 'SIN_ENVIAR'" [class.signed]="persona.estado === 'FIRMADA'"
              [class.sent]="persona.estado === 'ENVIADO'" [class.review]="persona.estado === 'ERROR_ENVIO' || persona.estado === 'ENVIANDO'">
              {{ texto(persona.estado) }}
            </span>
          </span>
        } @empty { <span class="unknown">No hay seguimiento activo de este empleado en la carta.</span> }
        @if (!cartaActual.seguimiento_individual && cartaActual.tipo_carta === 'COMPARTIDA') {
        
        }
      </span>
    }
  `,
  styles: [`
    :host { display:block; min-width:0; width:100%; }
    .summary { display:grid; grid-template-columns:repeat(auto-fit,minmax(min(100%,240px),1fr)); gap:16px; margin-top:16px; text-align:left; font-size:13px; }
    .owner { grid-column:1 / -1; padding-bottom:4px; color:#52627a; line-height:1.5; overflow-wrap:anywhere; }
    .person { display:flex; flex-wrap:wrap; justify-content:space-between; align-items:center; gap:12px; padding:16px; min-width:0; flex-direction:column; align-items:flex-start; background:#f5f7fb; border:1px solid #e1e7f0; border-radius:8px; }
    .person strong { font-size:14px; line-height:1.5; overflow-wrap:anywhere; }
    .person small { display:block; margin-top:3px; font-size:12px; color:#63738a; }
    .state { border-radius:6px; padding:4px 7px; font-size:11px; background:#e7ecf4; color:#42526b; }
    .pending { background:#fff0d1; color:#875200; }
    .signed { background:#dff3e8; color:#17643e; }
    .sent { background:#e2ebff; color:#254eb0; }
    .review { background:#ffe6e1; color:#a03628; }
    .legacy, .unknown { grid-column:1 / -1; font-size:12px; color:#63738a; line-height:1.5; }
    :host-context(html[data-theme="dark"]) .owner, :host-context(html[data-theme="dark"]) .legacy, :host-context(html[data-theme="dark"]) .unknown { color:#b7c5da; }
    :host-context(html[data-theme="dark"]) .person { background:#1d2c42; border-color:#354961; color:#e5ecf6; }
    :host-context(html[data-theme="dark"]) .person small { color:#b7c5da; }
  `]
})
export class CartaResumenPersonasComponent {
  @Input() carta: CartaResponsiva | null = null;
  @Input() payroll: number | string | null | undefined;
  private readonly cartas = inject(CartaResponsivaService);
  get personas() {
    const c = this.carta;
    if (!c) return [];
    const people = [{ payroll: c.payroll_titular, nombre: c.nombre_titular }, ...this.cartas.coResponsablesDeCarta(c)];
    return people.filter(p => this.payroll == null || String(p.payroll) === String(this.payroll)).map(p => {
      const person = c.participantes?.find(x => String(x.payroll) === String(p.payroll) && x.estado !== 'RETIRADO' && !x.fecha_retiro);
      return {
        payroll: String(p.payroll), nombre: p.nombre || 'Sin nombre', titular: String(p.payroll) === String(c.payroll_titular),
        estado: c.estado === 'CERRADA' ? 'CERRADA' : c.seguimiento_individual ? person?.estado ?? 'DESCONOCIDO' : c.estado
      };
    });
  }
  texto(estado: string): string {
    return ({ SIN_ENVIAR: 'Falta enviar su carta', ENVIADO: 'Carta enviada · falta firma', FIRMADA: 'Carta firmada',
      ENVIANDO: 'Envío por verificar', ERROR_ENVIO: 'Envío no confirmado · revisar', CERRADA: 'Carta cerrada',
      DESCONOCIDO: 'Estado individual no disponible' } as Record<string, string>)[estado] ?? estado;
  }
}
