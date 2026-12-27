import { Badge } from '@mantine/core'
import type { RunState } from '../api/types'

const colors: Record<RunState, string> = {
  queued: 'gray',
  running: 'blue',
  succeeded: 'teal',
  failed: 'red',
  cancelled: 'yellow',
  interrupted: 'orange',
}

export function StateBadge({ state, exitCode }: { state: RunState; exitCode?: number | null }) {
  return (
    <Badge color={colors[state]} tt="none">
      {state}
      {exitCode ? ` (${exitCode})` : ''}
    </Badge>
  )
}
