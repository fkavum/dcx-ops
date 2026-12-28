import { ActionIcon, Badge, Button, Group, Menu, Text, Tooltip } from '@mantine/core'
import { useLocalStorage } from '@mantine/hooks'
import { useState, type ReactNode } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import type { AppConfig, ProjectConfig } from '../../api/types'
import { CollapsibleGroup } from '../../components/CollapsibleGroup'
import { ConfirmDialog } from '../../components/ConfirmDialog'
import { DataTable, type Column } from '../../components/DataTable'
import { EnvironmentTag } from '../../components/EnvironmentTag'
import { findEnvironment, sortEnvironments } from '../../components/environments'
import { ErrorNote } from '../../components/ErrorNote'
import { formatTime } from '../../components/format'
import { Panel } from '../../components/Panel'
import { stateOf, useCheck, type StatusEntry } from '../status/api'
import { NotifyBell } from '../status/NotifyBell'
import { formatAge, worstState } from '../status/states'
import { StatusDot } from '../status/StatusDot'
import { StatusReason } from '../status/StatusReason'
import { useNow } from '../status/useNow'
import { useBucket, useTargetChanges, type TargetInfo } from './api'
import { useBackupChanges, useBackups } from './backups/api'
import { BackupCell } from './backups/BackupCell'
import { BackupDialog } from './backups/BackupDialog'
import { isBlocked, statusIdOf, useTargetChecks, useTargetStates } from './state'
import { TargetDialog, type TargetStart } from './TargetDialog'
import { TargetState } from './TargetState'
import { browseUrl } from './viewer/links'

interface TargetsPanelProps {
  config: AppConfig
  /** Missing: all projects, with a column for them. */
  project?: ProjectConfig
  /** URL of the page. */
  base: string
  targets: TargetInfo[]
  onDump: (target: TargetInfo) => void
  /** tryAnyway: although the last check says that it does not work. */
  onRestore: (target: TargetInfo, tryAnyway: boolean) => void
}

const isSame = (a: string, b: string) => a.toLowerCase() === b.toLowerCase()

/** The targets by environment, like the logs. */
export function TargetsPanel({ config, project, base, targets, onDump, onRestore }: TargetsPanelProps) {
  const { remove } = useTargetChanges()
  const [params, setParams] = useSearchParams()
  // Other pages link to the form of a target with ?edit=.
  const [editing, setEditing] = useState<{ name?: string; start?: TargetStart } | undefined>()
  const linked = targets.find(({ name }) => name === params.get('edit'))?.name
  const form = linked ? { name: linked, start: undefined } : editing
  const closeForm = () => {
    setEditing(undefined)
    if (linked) setParams({}, { replace: true })
  }
  const backups = useBackups()
  const bucket = useBucket().data
  const { run } = useBackupChanges()
  // The list of background tasks links to a schedule with ?backup=.
  const [scheduling, setScheduling] = useState<string>()
  const linkedSchedule = targets.find(({ name }) => name === params.get('backup'))?.name
  const scheduled = targets.find(({ name }) => name === (linkedSchedule ?? scheduling))
  const scheduledConfig = config.mysqlTargets.find(({ name }) => name === scheduled?.name)
  const closeSchedule = () => {
    setScheduling(undefined)
    if (linkedSchedule) setParams({}, { replace: true })
  }
  const stateOfTarget = useTargetStates()
  const check = useCheck()
  const now = useNow()
  const [tried, setTried] = useState<string[]>([])
  useTargetChecks(targets.map(({ name }) => name))
  const entriesOf = (items: TargetInfo[]) => items.flatMap(({ name }) => stateOfTarget(name) ?? [])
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
          .filter((environment) => environment.deployed && environment.kind !== 'local' && !targets.some((target) => target.projects.includes(id) && isSame(target.environment, environment.name)))
          .map((environment) => ({ id, name, environment: environment.name })),
  )
  const groups = sortEnvironments(config, [...targets.map(({ environment }) => environment), ...missing.map(({ environment }) => environment)])
  const hostOf = (id: string, environment: string) => findEnvironment(config, environment, [id])?.host ?? undefined

  const reasonOf = (target: TargetInfo, use: 'browse' | 'dump') => {
    const entry = stateOfTarget(target.name)
    return isBlocked(entry, use) && !tried.includes(target.name) ? entry!.result!.message : null
  }

  const columns: (Column<TargetInfo> | false)[] = [
    {
      key: 'name',
      title: 'Target',
      width: 170,
      render: (target) => (
        <>
          <Group gap={6}>
            <Text fz="sm" fw={600}>
              {target.name}
            </Text>
            {target.protected && <Badge color="orange" tt="none">restore locked</Badge>}
          </Group>
        </>
      ),
    },
    {
      key: 'state',
      title: 'State',
      render: (target) => {
        const entry = stateOfTarget(target.name)
        const result = entry?.result
        const isTried = tried.includes(target.name)
        return (
          <>
            <Group gap={8} wrap="nowrap">
              <TargetState entry={entry} />
              {result && (
                <Text c="dimmed" fz="xs" truncate title={`${result.message}\nChecked ${formatTime(result.checkedAt)}`}>
                  {[result.latencyMs !== null && `${result.latencyMs} ms`, formatAge(result.checkedAt, now)].filter(Boolean).join(' · ')}
                </Text>
              )}
              <ActionIcon
                size="xs"
                aria-label={`Check ${target.name} again`}
                title="Check again"
                loading={entry?.checking}
                onClick={() => check.mutate({ ids: [statusIdOf(target.name)] })}
              >
                ↻
              </ActionIcon>
              <NotifyBell
                id={statusIdOf(target.name)}
                title={`Database ${target.name}`}
                projects={target.projects}
                note="About the database itself. Whether you are told about its backups is set in the column “Backups”."
              />
            </Group>
            {result && result.state !== 'online' && (
              <StatusReason message={result.message} problem={result.problem} item={entry.item} databases={base} size="xs">
                {isBlocked(entry, 'dump') && !isTried && (
                  <Button size="compact-xs" variant="subtle" color="gray" title="Enables the buttons although the last check failed" onClick={() => setTried([...tried, target.name])}>
                    Try anyway
                  </Button>
                )}
              </StatusReason>
            )}
            {(target.browseProblem ?? target.problem) && (
              <Text c="orange" fz="xs">
                {target.browseProblem ?? `Dump and restore: ${target.problem}`}
              </Text>
            )}
          </>
        )
      },
    },
    {
      key: 'database',
      title: 'Database',
      width: 170,
      render: (target) => (
        <>
          {target.database}
          <Text c="dimmed" fz="xs">
            {target.where}
          </Text>
        </>
      ),
    },
    {
      key: 'backups',
      title: 'Backups',
      width: 210,
      render: ({ name }) => (
        <BackupCell
          info={backups.data?.targets.find((info) => info.target === name)}
          isOff={backups.data?.isOff ?? false}
          now={now}
          base={base}
          isStarting={run.isPending && run.variables === name}
          onEdit={() => setScheduling(name)}
          onRun={() => run.mutate(name)}
        />
      ),
    },
    !project && {
      key: 'project',
      title: 'Project',
      width: 90,
      render: (target) => target.projects.map((id) => config.projects.find((item) => item.id === id)?.name ?? id).join(', '),
    },
    {
      key: 'actions',
      width: 270,
      align: 'right',
      render: (target) => (
        <Group gap={6} justify="flex-end" wrap="nowrap">
          <Blocked reason={target.browseProblem ?? reasonOf(target, 'browse')}>
            {(blocked) =>
              blocked ? (
                <Button size="compact-xs" disabled aria-label={`Browse ${target.name}`}>
                  Browse
                </Button>
              ) : (
                <Button size="compact-xs" component={Link} to={browseUrl(base, target.name)} state={{ tryAnyway: tried.includes(target.name) }} aria-label={`Browse ${target.name}`}>
                  Browse
                </Button>
              )
            }
          </Blocked>
          <Blocked reason={target.problem ?? reasonOf(target, 'dump')}>
            {(blocked) => (
              <Button size="compact-xs" variant="light" disabled={blocked} aria-label={`Dump ${target.name}`} onClick={() => onDump(target)}>
                Dump…
              </Button>
            )}
          </Blocked>
          <Blocked reason={target.protected ? 'Locked: “Protected” is set for this target' : (target.problem ?? reasonOf(target, 'dump'))}>
            {(blocked) => (
              <Button size="compact-xs" variant="light" color="red" disabled={blocked} aria-label={`Restore ${target.name}`} onClick={() => onRestore(target, tried.includes(target.name))}>
                Restore…
              </Button>
            )}
          </Blocked>
          <Menu position="bottom-end">
            <Menu.Target>
              <Button size="compact-xs" variant="default" aria-label={`More for ${target.name}`}>
                More
              </Button>
            </Menu.Target>
            <Menu.Dropdown>
              <Menu.Item onClick={() => setEditing({ name: target.name })}>Edit…</Menu.Item>
              <Menu.Item onClick={() => setScheduling(target.name)}>Scheduled backups…</Menu.Item>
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
          <Button
            size="compact-xs"
            variant="default"
            disabled={targets.length === 0}
            loading={entriesOf(targets).some(({ checking }) => checking)}
            onClick={() => check.mutate({ ids: targets.map(({ name }) => statusIdOf(name)) })}
          >
            Check all
          </Button>
          <Button size="compact-xs" variant="default" component={Link} to={`${base}/compare`}>
            Compare…
          </Button>
          <Button size="compact-xs" onClick={() => setEditing({ start: { projects: project ? [project.id] : [] } })}>
            Add target…
          </Button>
        </>
      }
    >
      <ErrorNote error={backups.error ?? run.error} />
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
            title={<EnvironmentTag name={group} projects={project && [project.id]} />}
            count={own.length}
            state={own.length > 0 && <RollUp count={own.length} entries={entriesOf(own)} />}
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
                  <Button size="compact-xs" variant="default" onClick={() => setEditing({ start: { projects: [id], environment, host: hostOf(id, environment) } })}>
                    Add it…
                  </Button>
                </Group>
              ))}
          </CollapsibleGroup>
        )
      })}

      {form && (
        <TargetDialog
          key={form.name}
          config={config}
          target={config.mysqlTargets.find(({ name }) => name === form.name)}
          start={form.start}
          onClose={closeForm}
        />
      )}
      {scheduled && scheduledConfig && <BackupDialog key={scheduled.name} target={scheduledConfig} info={scheduled} bucket={bucket} onClose={closeSchedule} />}
      <ConfirmDialog
        opened={!!removing}
        title={`Remove ${removing?.name}`}
        confirmLabel="Remove"
        danger
        onClose={() => setRemoving(undefined)}
        onConfirm={() => remove.mutateAsync(removing!.name)}
      >
        The target is taken out of the config, also from its projects, and its backup schedule ends. The database itself and its dumps stay as they are.
      </ConfirmDialog>
    </Panel>
  )
}

/** A disabled button does not say why; its wrapper does. */
function Blocked({ reason, children }: { reason: string | null; children: (blocked: boolean) => ReactNode }) {
  return (
    <Tooltip label={reason} disabled={!reason} multiline maw={420}>
      <span>{children(!!reason)}</span>
    </Tooltip>
  )
}

function RollUp({ count, entries }: { count: number; entries: StatusEntry[] }) {
  const online = entries.filter((entry) => stateOf(entry) === 'online').length
  const isKnown = entries.some(({ result }) => result)
  return (
    <Text span c="dimmed" fz="xs" truncate>
      <StatusDot state={online === count ? 'online' : worstState(entries.filter((entry) => stateOf(entry) !== 'online'))} checking={entries.some(({ checking }) => checking)} />{' '}
      {isKnown ? `${online} of ${count} online` : 'not checked yet'}
    </Text>
  )
}
