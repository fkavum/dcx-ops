import { Alert, Badge, Button, Group, Menu, Switch, Text } from '@mantine/core'
import { useState } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { useProjectChange } from '../../../api/projects'
import type { AppConfig, LogAlertConfig, ProjectConfig } from '../../../api/types'
import { DataTable, type Column } from '../../../components/DataTable'
import { ErrorNote } from '../../../components/ErrorNote'
import { Page } from '../../../components/Page'
import { Panel } from '../../../components/Panel'
import { describeMute } from '../../notifications/mute'
import { MuteControl } from '../../notifications/MuteControl'
import { RemoveDialog } from '../../projects/RemoveDialog'
import { formatAge } from '../../status/states'
import { useNow } from '../../status/useNow'
import { AlertDialog } from './AlertDialog'
import { describeScope, useAlertChanges, useAlerts, type AlertOverview, type RuleState } from './api'
import { MatchesDialog } from './MatchesDialog'
import { WatchedLogs } from './WatchedLogs'

/** The log alerts of one project, or of all. Links open something with ?matches=<name> or ?edit=<name>. */
export default function AlertsPage({ config, project }: { config: AppConfig; project?: ProjectConfig }) {
  const overview = useAlerts()
  const { pause } = useAlertChanges()
  const projects = project ? [project] : config.projects
  const nameOf = (id: string) => config.projects.find((candidate) => candidate.id === id)?.name ?? id
  const some = projects.filter(({ logAlerts }) => logAlerts.length > 0)

  return (
    <Page
      title="Log alerts"
      actions={
        <>
          <MuteControl project={project?.id} />
          {overview.data && (
            <Button variant={overview.data.paused ? 'light' : 'default'} color={overview.data.paused ? 'orange' : undefined} loading={pause.isPending} title="For all projects: no log is followed meanwhile, and what happens is not told later" onClick={() => pause.mutate(!overview.data.paused)}>
              {overview.data.paused ? 'Watching is paused · Go on' : 'Pause watching'}
            </Button>
          )}
          <Button component={Link} to={project ? `/projects/${project.id}/logs` : '/general/logs'} variant="default">
            Back to Logs
          </Button>
        </>
      }
    >
      <ErrorNote error={overview.error ?? pause.error} />
      {overview.data?.isOff && (
        <Alert color="orange" py="xs">
          This instance was started with DCX_OPS_BACKGROUND=off: it follows no log by itself, so there are no alerts.
        </Alert>
      )}
      {(project ? projects : some).map((owner) => (
        <RulesPanel key={owner.id} config={config} project={owner} overview={overview.data} withName={!project} />
      ))}
      {!project && some.length === 0 && (
        <Panel title="No alerts yet">
          <Text fz="sm">Alerts belong to a project: open its Logs page, then Alerts.</Text>
        </Panel>
      )}
      {overview.data && some.length > 0 && <WatchedLogs overview={overview.data} project={project?.id} nameOf={nameOf} />}
    </Page>
  )
}

function RulesPanel({ config, project, overview, withName }: { config: AppConfig; project: ProjectConfig; overview?: AlertOverview; withName: boolean }) {
  const [params, setParams] = useSearchParams()
  const [adding, setAdding] = useState(false)
  const [removing, setRemoving] = useState<string>()
  const change = useProjectChange()
  const now = useNow(5000)

  const linked = withName ? undefined : params
  const find = (name: string | null | undefined) => project.logAlerts.find((rule) => rule.name === name)
  const [chosen, setChosen] = useState<{ edit?: string; matches?: string }>({})
  const edited = find(chosen.edit ?? linked?.get('edit'))
  const listed = find(chosen.matches ?? linked?.get('matches'))
  const close = () => {
    setChosen({})
    if (linked && linked.size > 0) setParams({}, { replace: true })
  }

  const stateOf = (rule: LogAlertConfig) => overview?.rules.find((state) => state.project === project.id && state.rule === rule.name)
  const columns: Column<LogAlertConfig>[] = [
    {
      key: 'on',
      title: 'On',
      width: 60,
      render: (rule) => (
        <Switch
          aria-label={`${rule.name} on or off`}
          checked={rule.enabled}
          disabled={change.isPending}
          onChange={(event) => change.mutate({ project: project.id, place: ['logAlerts', rule.name], do: 'update', form: { enabled: event.currentTarget.checked ? null : false } })}
        />
      ),
    },
    {
      key: 'name',
      title: 'Alert',
      render: (rule) => (
        <>
          <Text fz="sm" fw={500}>
            {rule.name}
          </Text>
          <Text fz="xs" c="dimmed">
            {describeScope(rule)}
          </Text>
        </>
      ),
    },
    {
      key: 'pattern',
      title: 'Looks for',
      width: '28%',
      render: ({ pattern, regex, matchCase, ignore }) => (
        <Text fz="xs" style={{ overflowWrap: 'anywhere' }}>
          <Text span inherit ff="monospace">
            {pattern}
          </Text>
          <Text span inherit c="dimmed">
            {regex && ' (expression)'}
            {matchCase && ' (case)'}
          </Text>
          {ignore && (
            <>
              <br />
              but not{' '}
              <Text span inherit ff="monospace">
                {ignore}
              </Text>
            </>
          )}
        </Text>
      ),
    },
    {
      key: 'when',
      title: 'Message',
      width: 190,
      render: ({ count, withinMinutes, cooldownMinutes, notify }) => (
        <Text fz="xs">
          {count === 1 ? 'at every line' : `at ${count} lines within ${withinMinutes} min`}, then {cooldownMinutes} min silent
          {!notify?.enabled && (
            <Text span inherit c="orange">
              <br />
              no messages, only the list
            </Text>
          )}
        </Text>
      ),
    },
    {
      key: 'matches',
      title: 'Matches',
      width: 130,
      render: (rule) => {
        const state = stateOf(rule)
        return (
          <>
            <Button size="compact-xs" variant="subtle" aria-label={`Matches of ${rule.name}`} onClick={() => setChosen({ matches: rule.name })}>
              {state?.lastMatch ? `last ${formatAge(state.lastMatch, now)}` : 'none yet'}
            </Button>
            {state?.muted && (
              <Badge color="orange" tt="none" title={`Muted ${describeMute(state.muted)}`}>
                muted
              </Badge>
            )}
          </>
        )
      },
    },
    {
      key: 'actions',
      width: 190,
      align: 'right',
      render: (rule) => (
        <Group gap={4} justify="flex-end" wrap="nowrap">
          <MuteRule project={project.id} rule={rule.name} state={stateOf(rule)} />
          <Button size="compact-xs" variant="subtle" aria-label={`Edit ${rule.name}`} onClick={() => setChosen({ edit: rule.name })}>
            Edit…
          </Button>
          <Button size="compact-xs" variant="subtle" color="red" aria-label={`Remove ${rule.name}`} onClick={() => setRemoving(rule.name)}>
            Remove…
          </Button>
        </Group>
      ),
    },
  ]

  return (
    <Panel
      flush
      title={withName ? project.name : 'Alerts'}
      hint="A message when a line of a log matches"
      actions={
        <Button size="compact-xs" onClick={() => setAdding(true)}>
          Add alert…
        </Button>
      }
    >
      <ErrorNote error={change.error} />
      <DataTable columns={columns} rows={project.logAlerts} rowKey={({ name }) => name} empty="No alerts yet. Add one, or search in an open log and choose “Alert…” there." />
      {adding && <AlertDialog config={config} project={project.id} onClose={() => setAdding(false)} />}
      {edited && <AlertDialog key={edited.name} config={config} project={project.id} rule={edited} onClose={close} />}
      {listed && <MatchesDialog project={project.id} rule={listed.name} onClose={close} />}
      {removing && (
        <RemoveDialog project={project.id} place={['logAlerts', removing]} what={`the alert ${removing}`} onClose={() => setRemoving(undefined)}>
          Its list of matches goes too. The logs are not touched.
        </RemoveDialog>
      )}
    </Panel>
  )
}

const muteChoices = [
  { label: 'For 1 hour', minutes: 60 },
  { label: 'For 8 hours', minutes: 8 * 60 },
  { label: 'For 7 days', minutes: 7 * 24 * 60 },
  { label: 'Until I unmute', minutes: undefined },
]

function MuteRule({ project, rule, state }: { project: string; rule: string; state?: RuleState }) {
  const { mute } = useAlertChanges()
  if (state?.muted) {
    return (
      <Button size="compact-xs" variant="light" color="orange" aria-label={`Unmute ${rule}`} loading={mute.isPending} onClick={() => mute.mutate({ project, rule, muted: false })}>
        Unmute
      </Button>
    )
  }
  return (
    <Menu position="bottom-end" withinPortal>
      <Menu.Target>
        <Button size="compact-xs" variant="subtle" color={mute.isError ? 'red' : 'gray'} title={mute.error?.message ?? 'Matches are listed, but nothing is sent'} aria-label={`Mute ${rule}`} loading={mute.isPending}>
          Mute
        </Button>
      </Menu.Target>
      <Menu.Dropdown>
        {muteChoices.map(({ label, minutes }) => (
          <Menu.Item key={label} fz="sm" onClick={() => mute.mutate({ project, rule, muted: true, minutes })}>
            {label}
          </Menu.Item>
        ))}
      </Menu.Dropdown>
    </Menu>
  )
}
