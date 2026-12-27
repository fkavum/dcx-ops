import { Badge, Button, Group, Menu, Text, Tooltip } from '@mantine/core'
import { useLocalStorage } from '@mantine/hooks'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import type { AppConfig, ProjectConfig } from '../../api/types'
import { CollapsibleGroup } from '../../components/CollapsibleGroup'
import { ConfirmDialog } from '../../components/ConfirmDialog'
import { DataTable, type Column } from '../../components/DataTable'
import { EnvironmentTag } from '../../components/EnvironmentTag'
import { sortEnvironments } from '../../components/environments'
import { Panel } from '../../components/Panel'
import { useTargetChanges, type TargetInfo } from './api'
import { TargetDialog, type TargetStart } from './TargetDialog'
import { browseUrl } from './viewer/links'

interface TargetsPanelProps {
  config: AppConfig
  /** Missing: all projects, with a column for them. */
  project?: ProjectConfig
  /** URL of the page. */
  base: string
  targets: TargetInfo[]
  onDump: (target: TargetInfo) => void
  onRestore: (target: TargetInfo) => void
}

const isSame = (a: string, b: string) => a.toLowerCase() === b.toLowerCase()

/** The targets by environment, like the logs. */
export function TargetsPanel({ config, project, base, targets, onDump, onRestore }: TargetsPanelProps) {
  const { remove } = useTargetChanges()
  const [editing, setEditing] = useState<{ name?: string; start?: TargetStart }>()
  const [removing, setRemoving] = useState<TargetInfo>()
  const [closed, setClosed] = useLocalStorage<string[]>({
    key: `dcx-ops.databases.closed-groups.${project?.id ?? 'general'}`,
    defaultValue: [],
    getInitialValueInEffect: false,
  })

  // Deployed somewhere, but no database of it is known: said here, because otherwise nobody notices.
  const missing = (project ? [project] : config.projects).flatMap(({ id, name, environments, databases }) =>
    databases.length === 0
      ? []
      : environments
          .filter((environment) => environment.deployed && !targets.some((target) => target.projects.includes(id) && isSame(target.environment, environment.name)))
          .map((environment) => ({ id, name, environment: environment.name })),
  )
  const groups = sortEnvironments([...targets.map(({ environment }) => environment), ...missing.map(({ environment }) => environment)])
  const hostOf = (environment: string) => config.hosts.find(({ name, kind }) => kind === 'remote' && isSame(name, environment))?.name

  const columns: (Column<TargetInfo> | false)[] = [
    {
      key: 'name',
      title: 'Target',
      render: (target) => (
        <>
          <Group gap={6}>
            <Text fz="sm" fw={600}>
              {target.name}
            </Text>
            {target.protected && <Badge color="orange" tt="none">restore locked</Badge>}
          </Group>
          {(target.browseProblem ?? target.problem) && (
            <Text c="orange" fz="xs">
              {target.browseProblem ?? `Dump and restore: ${target.problem}`}
            </Text>
          )}
        </>
      ),
    },
    { key: 'database', title: 'Database', width: 130, render: (target) => target.database },
    { key: 'where', title: 'Where', width: 330, render: (target) => target.where },
    !project && {
      key: 'project',
      title: 'Project',
      width: 110,
      render: (target) => target.projects.map((id) => config.projects.find((item) => item.id === id)?.name ?? id).join(', '),
    },
    {
      key: 'actions',
      width: 270,
      align: 'right',
      render: (target) => (
        <Group gap={6} justify="flex-end" wrap="nowrap">
          {target.browseProblem ? (
            <Button size="compact-xs" disabled>
              Browse
            </Button>
          ) : (
            <Button size="compact-xs" component={Link} to={browseUrl(base, target.name)} aria-label={`Browse ${target.name}`}>
              Browse
            </Button>
          )}
          <Button size="compact-xs" variant="light" disabled={!!target.problem} onClick={() => onDump(target)}>
            Dump…
          </Button>
          <Tooltip label="Locked: “Protected” is set for this target" disabled={!target.protected}>
            {/* The wrapper gets the mouse events that a disabled button does not send. */}
            <span>
              <Button size="compact-xs" variant="light" color="red" disabled={target.protected || !!target.problem} onClick={() => onRestore(target)}>
                Restore…
              </Button>
            </span>
          </Tooltip>
          <Menu position="bottom-end">
            <Menu.Target>
              <Button size="compact-xs" variant="default" aria-label={`More for ${target.name}`}>
                More
              </Button>
            </Menu.Target>
            <Menu.Dropdown>
              <Menu.Item onClick={() => setEditing({ name: target.name })}>Edit…</Menu.Item>
              <Menu.Item color="red" onClick={() => setRemoving(target)}>
                Remove…
              </Menu.Item>
            </Menu.Dropdown>
          </Menu>
        </Group>
      ),
    },
  ]

  return (
    <Panel
      flush
      title="Targets"
      hint="By environment"
      actions={
        <>
          <Button size="compact-xs" variant="default" component={Link} to={`${base}/compare`}>
            Compare…
          </Button>
          <Button size="compact-xs" onClick={() => setEditing({ start: { projects: project ? [project.id] : [] } })}>
            Add target…
          </Button>
        </>
      }
    >
      {groups.length === 0 && (
        <Text c="dimmed" fz="sm" p="sm">
          No databases here yet. Add the first one.
        </Text>
      )}
      {groups.map((group) => {
        const own = targets.filter(({ environment }) => isSame(environment, group))
        return (
          <CollapsibleGroup
            key={group}
            title={<EnvironmentTag name={group} />}
            count={own.length}
            opened={!closed.includes(group)}
            onToggle={() => setClosed(closed.includes(group) ? closed.filter((name) => name !== group) : [...closed, group])}
          >
            {own.length > 0 && <DataTable columns={columns.filter((column) => column !== false)} rows={own} rowKey={(target) => target.name} />}
            {missing
              .filter(({ environment }) => isSame(environment, group))
              .map(({ id, name, environment }) => (
                <Group key={id} gap="xs" mt={6}>
                  <Text c="dimmed" fz="sm">
                    {name} is deployed to {environment}, but its database there is not listed.
                  </Text>
                  <Button size="compact-xs" variant="default" onClick={() => setEditing({ start: { projects: [id], environment, host: hostOf(environment) } })}>
                    Add it…
                  </Button>
                </Group>
              ))}
          </CollapsibleGroup>
        )
      })}

      {editing && (
        <TargetDialog
          config={config}
          target={config.mysqlTargets.find(({ name }) => name === editing.name)}
          start={editing.start}
          onClose={() => setEditing(undefined)}
        />
      )}
      <ConfirmDialog
        opened={!!removing}
        title={`Remove ${removing?.name}`}
        confirmLabel="Remove"
        danger
        onClose={() => setRemoving(undefined)}
        onConfirm={() => remove.mutateAsync(removing!.name)}
      >
        The target is taken out of the config, also from its projects. The database itself and its dumps stay as they are.
      </ConfirmDialog>
    </Panel>
  )
}
