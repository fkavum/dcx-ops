import { Badge, Group, UnstyledButton } from '@mantine/core'
import type { ReactNode } from 'react'

interface CollapsibleGroupProps {
  title: ReactNode
  /** How many things are in it. */
  count: number
  /** Next to the count; stays visible when closed, so say here how the group is. */
  state?: ReactNode
  actions?: ReactNode
  opened: boolean
  onToggle: () => void
  children: ReactNode
}

/** One part of a list, with a bar that opens and closes it. Put several into a <Panel flush>. */
export function CollapsibleGroup({ title, count, state, actions, opened, onToggle, children }: CollapsibleGroupProps) {
  return (
    <section className="collapsible-group">
      <div className="collapsible-group-bar">
        <UnstyledButton className="collapsible-group-toggle" aria-expanded={opened} onClick={onToggle}>
          <svg width="10" height="10" viewBox="0 0 10 10" fill="none" stroke="currentColor" strokeWidth="1.5" aria-hidden>
            <path d={opened ? 'M1.5 3.5L5 7l3.5-3.5' : 'M3.5 1.5L7 5 3.5 8.5'} />
          </svg>
          {title}
          <Badge color="gray">{count}</Badge>
          {state}
        </UnstyledButton>
        <Group gap="xs">{actions}</Group>
      </div>
      {opened && <div className="collapsible-group-body">{children}</div>}
    </section>
  )
}
