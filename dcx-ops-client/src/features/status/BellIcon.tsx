export type BellState = 'on' | 'off' | 'muted'

const colors: Record<BellState, string> = { on: 'var(--mantine-color-blue-text)', off: 'var(--mantine-color-dimmed)', muted: 'var(--mantine-color-orange-text)' }

/** Filled, an outline, or crossed out, so that the state does not depend on seeing the colour. */
export function BellIcon({ state }: { state: BellState }) {
  return (
    <svg width="15" height="15" viewBox="0 0 16 16" aria-hidden fill="none" stroke={colors[state]} strokeWidth="1.3" strokeLinejoin="round" strokeLinecap="round" opacity={state === 'off' ? 0.7 : 1}>
      <path d="M8 1.8c-2.6 0-4 1.9-4 4.2 0 3.4-1.4 4.2-1.4 5.4h10.8c0-1.2-1.4-2-1.4-5.4 0-2.3-1.4-4.2-4-4.2z" fill={state === 'on' ? colors.on : 'none'} />
      <path d="M6.5 13.4a1.6 1.6 0 0 0 3 0" />
      {state === 'muted' && <path d="M2 2l12 12" strokeWidth="1.7" />}
    </svg>
  )
}
