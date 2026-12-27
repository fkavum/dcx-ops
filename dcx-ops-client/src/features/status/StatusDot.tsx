import type { StatusState } from './api'
import { stateColors, stateLabels } from './states'

/** Filled, half, crossed or empty, so that the state does not depend on seeing the colour. */
export function StatusDot({ state, checking, label }: { state: StatusState; checking?: boolean; label?: string }) {
  const color = `var(--mantine-color-${stateColors[state]}-6)`
  return (
    <svg className={checking ? 'status-dot checking' : 'status-dot'} width="12" height="12" viewBox="0 0 12 12" role="img" aria-label={label ?? stateLabels[state]}>
      <circle cx="6" cy="6" r="4.5" fill={state === 'online' || state === 'offline' ? color : 'none'} stroke={color} strokeWidth="1.5" />
      {state === 'degraded' && <path d="M6 1.5a4.5 4.5 0 0 1 0 9z" fill={color} />}
      {state === 'offline' && <path d="M4.2 4.2l3.6 3.6M7.8 4.2l-3.6 3.6" stroke="#fff" strokeWidth="1.4" />}
    </svg>
  )
}
