import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { SearchClearDirective } from './search-clear.directive';

@Component({
  standalone: true,
  imports: [SearchClearDirective],
  template: '<input type="search" appSearchClear>'
})
class SearchClearHostComponent {}

describe('SearchClearDirective', () => {
  it('shows the clear button for a value and clears the input on click', async () => {
    await TestBed.configureTestingModule({ imports: [SearchClearHostComponent] }).compileComponents();
    const fixture = TestBed.createComponent(SearchClearHostComponent);
    fixture.detectChanges();

    const input = fixture.nativeElement.querySelector('input') as HTMLInputElement;
    const button = fixture.nativeElement.querySelector('button') as HTMLButtonElement;
    const inputHandler = vi.fn();
    input.addEventListener('input', inputHandler);

    expect(button.hidden).toBe(true);
    input.value = 'buscar';
    input.dispatchEvent(new Event('input', { bubbles: true }));
    expect(button.hidden).toBe(false);

    button.click();

    expect(input.value).toBe('');
    expect(button.hidden).toBe(true);
    expect(inputHandler).toHaveBeenCalledTimes(2);
    fixture.destroy();
  });
});
