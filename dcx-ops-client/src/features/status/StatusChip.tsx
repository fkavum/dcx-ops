import { Popover, UnstyledButton } from '@mantine/core'
import type { StatusEntry } from './api'
import { stateLabels, worstState } from './states'
import { StatusDot } from './StatusDot'
import { StatusTable } from './StatusTable'

/** The worst state of a few items, with the items themselves behind a click. */
export function StatusChip({ label, text, entries }: { label: string; text: string; entries: StatusEntry[] }) {
  const state = worstState(entries)
  return (
    <Popover width={820} position="bottom-start" shadow="md" withinPortal>
      <Popover.Target>
        <UnstyledButton className="status-chip" aria-label={`${label}: ${stateLabels[state]}, ${text} online`}>
          <StatusDot state={state} checking={entries.some(({ checking }) => checking)} />
          {text}
        </UnstyledButton>
      </Popover.Target>
      <Popover.Dropdown p={0} maw="calc(100vw - 16px)" mah="60vh" style={{ overflow: 'auto' }}>
        <StatusTable entries={entries} inPopover />
      </Popover.Dropdown>
    </Popover>
  )
}
