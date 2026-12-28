import { Anchor, Box, Button, Group, Text, Tooltip } from '@mantine/core'
import { useLocalStorage } from '@mantine/hooks'
import { Link } from 'react-router-dom'
import type { AppConfig, LogSourceConfig, ProjectConfig } from '../../api/types'
import { CollapsibleGroup } from '../../components/CollapsibleGroup'
import { stateOf, useAutoCheck, useCheck, useStatus } from '../status/api'
import { stateLabels } from '../status/states'
import { StatusDot } from '../status/StatusDot'
import { StatusReason } from '../status/StatusReason'
import type { LogGroup } from './api'
import { EnvironmentTag } from '../../components/EnvironmentTag'
import { describe, findSource, type LogRef } from './selection'

interface SourceGroupsProps {
  config: AppConfig
  project: ProjectConfig
  groups: LogGroup[]
  isOpen: (ref: LogRef) => boolean
  onOpen: (refs: LogRef[]) => void
  onClose: (ref: LogRef) => void
}

/** The sources of a project by where they run. Give it the project as key: what is closed is remembered per project. */
export function SourceGroups({ config, project, groups, isOpen, onOpen, onClose }: SourceGroupsProps) {
  const [closed, setClosed] = useLocalStorage<string[]>({
    key: `dcx-ops.logs.closed-groups.${project.id}`,
    defaultValue: [],
    getInitialValueInEffect: false,
  })
  // By name: a host without a log source of the project is not one the project uses, and would not be checked with it.
  useAutoCheck({ ids: groups.flatMap(({ host }) => (host ? [`host/${host}`] : [])) })

  return groups.map((group) => (
    <SourceGroup
      key={group.name}
      config={config}
      project={project}
      group={group}
      opened={!closed.includes(group.name)}
      onToggle={() => setClosed(closed.includes(group.name) ? closed.filter((name) => name !== group.name) : [...closed, group.name])}
      isOpen={isOpen}
      onOpen={onOpen}
      onClose={onClose}
    />
  ))
}

interface SourceGroupProps extends Omit<SourceGroupsProps, 'groups'> {
  group: LogGroup
  opened: boolean
  onToggle: () => void
}

function SourceGroup({ config, project, group, opened, onToggle, isOpen, onOpen, onClose }: SourceGroupProps) {
  const check = useCheck()
  const host = useStatus().data?.find(({ item }) => item.id === `host/${group.host}`)
  const state = host && stateOf(host)
  // Without an answer yet, trying is allowed.
  const unreachable = state === 'offline' || state === 'degraded'
  const problem = group.problem ?? (unreachable ? host?.result?.message : null)

  const placeOf = (service: string) =>
    project.services.find(({ name }) => name === service)?.environments.find(({ environment }) => environment.toLowerCase() === group.name.toLowerCase())
  const sources = group.sources.flatMap(({ service, source }) => {
    const ref = { project: project.id, service, environment: placeOf(service)?.environment ?? group.name, source }
    const found = findSource(config, ref)
    return found ? [{ service, source: found.source, place: found.place, ref }] : []
  })
  const services = [...new Set(sources.map(({ service }) => service))]
  const missing = sources.filter(({ ref }) => !isOpen(ref)).map(({ ref }) => ref)

  return (
    <CollapsibleGroup
      title={<EnvironmentTag name={group.name} look={group} />}
      count={sources.length}
      opened={opened}
      onToggle={onToggle}
      state={
        <Text span c="dimmed" fz="xs" truncate>
          {group.host ? (
            <>
              <StatusDot state={group.problem ? 'notConfigured' : (state ?? 'unknown')} checking={host?.checking} /> host {group.host}{' '}
              {group.problem ? 'not set up' : stateLabels[state ?? 'unknown']}
            </>
          ) : group.isThisPc ? (
            'this PC'
          ) : (
            'no host chosen'
          )}
        </Text>
      }
      actions={
        sources.length > 0 && (
          <Button size="compact-xs" variant="default" disabled={!!problem || missing.length === 0} aria-label={`Open all ${group.name} logs`} onClick={() => onOpen(missing)}>
            Open all
          </Button>
        )
      }
    >
      {problem && (
        <Box mb={sources.length > 0 ? 6 : 0}>
          {unreachable && !group.problem ? (
            <StatusReason message={problem} problem={host!.result?.problem} item={host!.item} color="red">
              <Button size="compact-xs" variant="subtle" loading={host!.checking} onClick={() => check.mutate({ ids: [host!.item.id] })}>
                Check again
              </Button>
            </StatusReason>
          ) : (
            <Text fz="sm" c="orange">
              {problem}{' '}
              <Anchor component={Link} to="/general/hosts" fz="xs">
                Hosts / SSH
              </Anchor>
            </Text>
          )}
        </Box>
      )}
      {sources.length === 0 ? (
        <Text c="dimmed" fz="sm">
          No log sources.{!group.deployed && ' Not deployed yet, says the config.'}{' '}
          <Anchor component={Link} to={`/projects/${project.id}/logs/edit?add=${encodeURIComponent(group.name)}`} inherit>
            Add one…
          </Anchor>
        </Text>
      ) : (
        <Group gap="8px 20px">
          {services.map((service) => (
            <Group key={service} gap={4} wrap="nowrap">
              <Text fz="sm" fw={500} mr={4}>
                {service}
              </Text>
              {sources
                .filter((source) => source.service === service)
                .map(({ source, place, ref }) => (
                  <SourceButton key={source.name} source={source} hint={describe(source, place, group.host)} open={isOpen(ref)} blocked={!!problem} onClick={() => (isOpen(ref) ? onClose(ref) : onOpen([ref]))} />
                ))}
            </Group>
          ))}
        </Group>
      )}
    </CollapsibleGroup>
  )
}

function SourceButton({ source, hint, open, blocked, onClick }: { source: LogSourceConfig; hint: string; open: boolean; blocked: boolean; onClick: () => void }) {
  return (
    <Tooltip label={hint}>
      <Button size="compact-xs" variant={open ? 'filled' : 'default'} aria-pressed={open} disabled={blocked && !open} onClick={onClick}>
        {source.name}
      </Button>
    </Tooltip>
  )
}
