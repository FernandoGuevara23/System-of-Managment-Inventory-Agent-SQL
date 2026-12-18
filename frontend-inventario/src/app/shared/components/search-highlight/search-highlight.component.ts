import { Component, Input, OnChanges, SimpleChanges } from '@angular/core';

interface SearchHighlightSegment {
  text: string;
  matched: boolean;
}

@Component({
  selector: 'app-search-highlight',
  standalone: true,
  template: `
    @for (segment of segments; track $index) {
      @if (segment.matched) {
        <mark class="matched-text">{{ segment.text }}</mark>
      } @else {
        {{ segment.text }}
      }
    }
  `,
  styles: [`
    :host { display: contents; }
    .matched-text { background-color: #ffeb3b; color: #111827; border-radius: 0.15em; padding-inline: 0.08em; font-weight: 700; text-decoration: none; }
  `]
})
export class SearchHighlightComponent implements OnChanges {
  @Input() text: string | number | null | undefined = '';
  @Input() term = '';

  segments: SearchHighlightSegment[] = [];

  ngOnChanges(_changes: SimpleChanges): void {
    this.updateSegments();
  }

  private updateSegments(): void {
    const value = String(this.text ?? '');
    const term = this.term.trim();
    if (!term) {
      this.segments = [{ text: value, matched: false }];
      return;
    }

    const escapedTerm = term.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
    const matches = value.matchAll(new RegExp(escapedTerm, 'gi'));
    const segments: SearchHighlightSegment[] = [];
    let lastIndex = 0;

    for (const match of matches) {
      const index = match.index ?? 0;
      if (index > lastIndex) segments.push({ text: value.slice(lastIndex, index), matched: false });
      segments.push({ text: match[0], matched: true });
      lastIndex = index + match[0].length;
    }

    if (lastIndex < value.length || segments.length === 0) {
      segments.push({ text: value.slice(lastIndex), matched: false });
    }
    this.segments = segments;
  }
}
