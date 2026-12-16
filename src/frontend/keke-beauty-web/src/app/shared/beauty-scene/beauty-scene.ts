import { ChangeDetectionStrategy, Component } from '@angular/core';

/** The house illustration: a woman at her dressing table. Purely decorative, drawn for a plum background. */
@Component({
  selector: 'app-beauty-scene',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { 'aria-hidden': 'true' },
  styles: `
    :host,
    svg {
      display: block;
      width: 100%;
      height: 100%;
    }
  `,
  template: `
    <svg viewBox="0 0 360 360" role="presentation">
      <defs>
        <linearGradient id="kb-mirror" x1="0" y1="0" x2="1" y2="1">
          <stop offset="0" stop-color="#f7eefa" stop-opacity="0.95" />
          <stop offset="1" stop-color="#c39ad5" stop-opacity="0.75" />
        </linearGradient>
        <linearGradient id="kb-skin" x1="0" y1="0" x2="1" y2="1">
          <stop offset="0" stop-color="#a86b4c" />
          <stop offset="1" stop-color="#6e3f2a" />
        </linearGradient>
        <linearGradient id="kb-gold" x1="0" y1="0" x2="0" y2="1">
          <stop offset="0" stop-color="#f4ead9" />
          <stop offset="1" stop-color="#c9a36a" />
        </linearGradient>
      </defs>
      <!-- halo -->
      <circle cx="180" cy="180" r="160" fill="#fff" fill-opacity="0.06" />
      <circle cx="180" cy="180" r="118" fill="#fff" fill-opacity="0.06" />
      <!-- arched mirror -->
      <path d="M96 318V160a84 84 0 0 1 168 0v158z" fill="url(#kb-gold)" />
      <path d="M108 318V162a72 72 0 0 1 144 0v156z" fill="url(#kb-mirror)" />
      <!-- woman: hair bun, profile, shoulders -->
      <circle cx="186" cy="132" r="30" fill="#2b0739" />
      <circle cx="188" cy="178" r="40" fill="#2b0739" />
      <path
        d="M170 170c0-17 12-28 26-28 13 0 22 11 22 24 0 6-2 10-1 14l7 9c2 2 0 5-3 5h-5c-1 6-3 14-12 15l-8 1 1 14h-25z"
        fill="url(#kb-skin)"
      />
      <path d="M132 318c4-42 24-70 56-70s52 28 56 70z" fill="#6a2a85" />
      <path d="M170 250c6 10 30 10 36 0v-6h-36z" fill="url(#kb-skin)" />
      <circle cx="219" cy="190" r="3.5" fill="#c9a36a" />
      <!-- vanity: nail polish and comb -->
      <rect x="64" y="318" width="232" height="10" rx="5" fill="#f4ead9" fill-opacity="0.9" />
      <rect x="252" y="286" width="22" height="32" rx="6" fill="#e05a9a" />
      <rect x="257" y="272" width="12" height="16" rx="3" fill="#2b0739" />
      <path d="M78 300h44v18H78z" fill="#f4ead9" fill-opacity="0.85" />
      <path
        d="M82 300v-10M88 300v-10M94 300v-10M100 300v-10M106 300v-10M112 300v-10M118 300v-10"
        stroke="#f4ead9"
        stroke-opacity="0.85"
        stroke-width="3"
        stroke-linecap="round"
      />
      <!-- sparkles -->
      <path d="M292 92l5 13 13 5-13 5-5 13-5-13-13-5 13-5z" fill="#f4ead9" />
      <path d="M70 120l3 8 8 3-8 3-3 8-3-8-8-3 8-3z" fill="#f4ead9" fill-opacity="0.8" />
      <path
        d="M300 220l2.5 6 6 2.5-6 2.5-2.5 6-2.5-6-6-2.5 6-2.5z"
        fill="#fff"
        fill-opacity="0.7"
      />
    </svg>
  `,
})
export class BeautyScene {}
