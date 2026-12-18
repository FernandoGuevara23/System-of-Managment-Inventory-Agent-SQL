import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { SearchHighlightComponent } from './search-highlight.component';

@Component({
  standalone: true,
  imports: [SearchHighlightComponent],
  template: '<app-search-highlight [text]="text" [term]="term" />'
})
class SearchHighlightHostComponent {
  text = 'Dell Latitude DELL';
  term = 'dell';
}

describe('SearchHighlightComponent', () => {
  it('highlights literal matches without changing the displayed text', async () => {
    await TestBed.configureTestingModule({ imports: [SearchHighlightHostComponent] }).compileComponents();
    const fixture = TestBed.createComponent(SearchHighlightHostComponent);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelectorAll('mark.matched-text')).toHaveLength(2);
    expect(fixture.nativeElement.textContent).toBe('Dell Latitude DELL');

    fixture.componentInstance.term = '.*';
    fixture.componentInstance.text = 'A.*B';
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelectorAll('mark.matched-text')).toHaveLength(1);
    expect(fixture.nativeElement.querySelector('mark.matched-text').textContent).toBe('.*');
    fixture.destroy();
  });

  it('does not render matching text as HTML', async () => {
    await TestBed.configureTestingModule({ imports: [SearchHighlightHostComponent] }).compileComponents();
    const fixture = TestBed.createComponent(SearchHighlightHostComponent);
    fixture.componentInstance.text = '<img src=x onerror=alert(1)> MATCH';
    fixture.componentInstance.term = 'MATCH';
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('img')).toBeNull();
    expect(fixture.nativeElement.textContent).toBe('<img src=x onerror=alert(1)> MATCH');
    fixture.destroy();
  });
});
