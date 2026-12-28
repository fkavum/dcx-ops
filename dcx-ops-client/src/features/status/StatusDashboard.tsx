import { Badge, Button, Group, Switch, Text } from '@mantine/core'
import { useState, type ReactNode } from 'react'
import { useSearchParams } from 'react-router-dom'
import { MuteControl } from '../notifications/MuteControl'
import { ErrorNote } from '../../components/ErrorNote'
import { Page } from '../../components/Page'
import { Panel } from '../../components/Panel'
import { stateOf, useAutoCheck, useCheck, useStatus, type StatusEntry } from './api'
import { IntervalSelect } from './IntervalSelect'
import { NotifyMenu } from './NotifyMenu'
import { NotifyNotes } from './NotifyNotes'
import { RoundsNote } from './RoundsNote'
import { stateColors, stateLabels, stateOrder } from './states'
import { StatusTable } from './StatusTable'

export interface StatusPanel {
  title: string
  hint?: string
  entries: StatusEntry[]
}

interface StatusDashboardProps {
  panels: StatusPanel[]
  /** Only this project is checked; default: everything. */
  project?: string
  /** Name shown in front of an item's title. */
  prefix?: (entry: StatusEntry) => string | undefined
  /** Between the counts and the panels. */
  children?: ReactNode
}

/** The Status page, of everything or of one project: counts, filter, checks, and a table per panel. */
export function StatusDashboard({ panels, project, prefix, children }: StatusDashboardProps) {
  useAutoCheck({ project })
  const status = useStatus()
  const check = useCheck()
  const [onlyProblems, setOnlyProblems] = useState(false)
  const marked = useSearchParams()[0].get('item') ?? undefined // from the list of messages
  const all = panels.flatMap(({ entries }) => entries)
  const isShown = (entry: StatusEntry) => !onlyProblems || ['offline', 'degraded'].includes(stateOf(entry))

  return (
    <Page
      title="Status"
      actions={
        <>
          <Switch label="Only problems" checked={onlyProblems} onChange={(event) => setOnlyProblems(event.currentTarget.checked)} />
          {project && <NotifyMenu entries={all} what="this project" size="xs" />}
          {project && <MuteControl project={project} />}
          <IntervalSelect />
          <Button loading={all.some(({ checking }) => checking)} onClick={() => check.mutate({ project })}>
            Check all
          </Button>
        </>
      }
    >
      <RoundsNote />
      <NotifyNotes />
      <ErrorNote error={status.error ?? check.error} />
      <Group gap="xs">
        {stateOrder.map((state) => {
          const count = all.filter((entry) => stateOf(entry) === state).length
          return (
            count > 0 && (
              <Badge key={state} color={stateColors[state]} size="lg" tt="none">
                {count} {stateLabels[state]}
              </Badge>
            )
          )
        })}
      </Group>

      {children}

      {panels.map(({ title, hint, entries }) => {
        const shown = entries.filter(isShown)
        return (
          shown.length > 0 && (
            <Panel
              key={title}
              flush
              title={title}
              hint={hint}
              actions={
                <>
                  <NotifyMenu entries={entries} what={`“${title}”`} />
                  <Button
                    variant="default"
                    size="compact-xs"
                    loading={shown.some(({ checking }) => checking)}
                    onClick={() => check.mutate({ ids: shown.map(({ item }) => item.id) })}
                  >
                    Check these
                  </Button>
                </>
              }
            >
              <StatusTable entries={shown} prefix={prefix} marked={marked} />
            </Panel>
          )
        )
      })}
      {status.data && all.length === 0 && (
        <Text c="dimmed" fz="sm">
          Nothing in the config to check.
        </Text>
      )}
      {onlyProblems && all.length > 0 && !all.some(isShown) && (
        <Text c="dimmed" fz="sm">
          Nothing is offline or degraded.
        </Text>
      )}
    </Page>
  )
}
