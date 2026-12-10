import { Directive, DoCheck, ElementRef, OnDestroy, OnInit, Renderer2, inject } from '@angular/core';

@Directive({
  selector: 'input[type="search"][appSearchClear]',
  standalone: true
})
export class SearchClearDirective implements OnInit, DoCheck, OnDestroy {
  private readonly input = inject(ElementRef<HTMLInputElement>).nativeElement;
  private readonly renderer = inject(Renderer2);
  private readonly listeners: (() => void)[] = [];
  private clearButton?: HTMLButtonElement;
  private previousValue = '';

  ngOnInit(): void {
    const parent = this.renderer.parentNode(this.input);
    if (!parent) return;

    const wrapper = this.renderer.createElement('span');
    this.renderer.addClass(wrapper, 'search-clear-wrapper');
    this.renderer.insertBefore(parent, wrapper, this.input);
    this.renderer.removeChild(parent, this.input);
    this.renderer.appendChild(wrapper, this.input);

    const button = this.renderer.createElement('button') as HTMLButtonElement;
    this.renderer.setAttribute(button, 'type', 'button');
    this.renderer.setAttribute(button, 'aria-label', 'Limpiar búsqueda');
    this.renderer.setAttribute(button, 'title', 'Limpiar búsqueda');
    this.renderer.addClass(button, 'search-clear-button');
    this.renderer.setAttribute(button, 'hidden', '');
    this.renderer.appendChild(button, this.renderer.createText('×'));
    this.renderer.appendChild(wrapper, button);
    this.clearButton = button;
    this.actualizarBoton();

    this.listeners.push(this.renderer.listen(this.input, 'input', () => this.actualizarBoton()));
    this.listeners.push(this.renderer.listen(button, 'click', (event: Event) => {
      event.preventDefault();
      event.stopPropagation();
      if (!this.input.value) return;
      this.input.value = '';
      this.input.dispatchEvent(new Event('input', { bubbles: true }));
      this.input.focus();
      this.actualizarBoton();
    }));
  }

  ngDoCheck(): void {
    if (this.input.value !== this.previousValue) this.actualizarBoton();
  }

  ngOnDestroy(): void {
    this.listeners.forEach(removeListener => removeListener());
  }

  private actualizarBoton(): void {
    if (!this.clearButton) return;
    this.previousValue = this.input.value;
    if (this.previousValue) this.renderer.removeAttribute(this.clearButton, 'hidden');
    else this.renderer.setAttribute(this.clearButton, 'hidden', '');
  }
}
