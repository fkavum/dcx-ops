import { Button, Group, Select, Text } from '@mantine/core'
import { useLocalStorage } from '@mantine/hooks'
import type { ReactNode } from 'react'
import { Link } from 'react-router-dom'
import type { AppConfig, ProjectConfig } from '../../api/types'
import { EmptyState } from '../../components/EmptyState'
import { ErrorNote } from '../../components/ErrorNote'
import { Page } from '../../components/Page'
import { PaneGrid } from '../../components/PaneGrid'
import { Panel } from '../../components/Panel'
import { useLogGroups } from './api'
import { EnvironmentTag } from '../../components/EnvironmentTag'
import { LogPane } from './LogPane'
import { describe, findSource, refKey, useOpenLogs, type LogRef } from './selection'
import { SourceGroups } from './SourceGroups'

interface LogBoardProps {
  config: AppConfig
  /** Whose sources can be picked right now; panes of other projects stay open. */
  project: ProjectConfig
  /** Name under which the open panes are remembered. */
  scope: string
  projectPicker?: ReactNode
}

/** Pick log sources, see them side by side. */
export function LogBoard({ config, project, scope, projectPicker }: LogBoardProps) {
  const [stored, setOpen] = useOpenLogs(scope)
  const [lines, setLines] = useLocalStorage({ key: 'dcx-ops.logs.lines', defaultValue: '200', getInitialValueInEffect: false })

  const hasSources = project.services.some(({ environments }) => environments.some(({ logSources }) => logSources.length > 0))

  // The config may have changed since.
  const open = stored.filter((ref) => findSource(config, ref))
  const isOpen = (ref: LogRef) => open.some((other) => refKey(other) === refKey(ref))
  const close = (ref: LogRef) => setOpen(open.filter((other) => refKey(other) !== refKey(ref)))
  const groups = useLogGroups()
  const groupsOf = (id: string) => groups.data?.find((entry) => entry.project === id)?.groups ?? []
  const groupOf = (ref: LogRef) => groupsOf(ref.project).find(({ name }) => name.toLowerCase() === ref.environment.toLowerCase())

  return (
    <Page
      fill
      title="Logs"
      actions={
        <>
          <Text c="dimmed" fz="xs">
            History
          </Text>
          <Select
            aria-label="Lines of history"
            w={120}
            allowDeselect={false}
            data={['50', '200', '1000', '5000', '20000'].map((value) => ({ value, label: `${value} lines` }))}
            value={lines}
            onChange={(value) => value && setLines(value)}
          />
          <Button variant="default" disabled={open.length === 0} onClick={() => setOpen([])}>
            Close all
          </Button>
          <Button component={Link} to={`/projects/${project.id}/logs/edit`} variant="default">
            Edit sources
          </Button>
        </>
      }
    >
      <ErrorNote error={groups.error} />
      <div style={{ flexShrink: 0 }}>
        <Panel flush title="Sources" hint="Click to open or close" actions={projectPicker}>
          <SourceGroups
            key={project.id}
            config={config}
            project={project}
            groups={groupsOf(project.id)}
            isOpen={isOpen}
            onOpen={(refs) => setOpen([...open, ...refs])}
            onClose={close}
          />
        </Panel>
      </div>
      {open.length === 0 ? (
        hasSources ? (
          <EmptyState title="No log open">Pick one or more sources above. They stay picked until you close them.</EmptyState>
        ) : (
          <EmptyState title="No log sources yet">
            A log source is the output of a container, or a log file that a service writes, on this PC or on a server. Once it is added, one click follows it live, next to others.
            <Group justify="center" mt="sm">
              <Button component={Link} to={`/projects/${project.id}/logs/edit?add=local`}>
                Add the first log source
              </Button>
            </Group>
          </EmptyState>
        )
      ) : (
        <PaneGrid>
          {open.map((ref) => {
            const { project: owner, place, source } = findSource(config, ref)!
            const group = groupOf(ref)
            return (
              <LogPane
                key={refKey(ref)}
                source={ref}
                lines={Number(lines)}
                title={`${scope === owner.id ? '' : `${owner.name} `}${ref.service} · ${source.name}`}
                tag={group && <EnvironmentTag name={group.name} look={group} />}
                hint={describe(source, place, group?.host)}
                onClose={() => close(ref)}
              />
            )
          })}
        </PaneGrid>
      )}
    </Page>
  )
}
