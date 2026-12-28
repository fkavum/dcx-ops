import { Anchor, Button, Group, Stack, Text } from '@mantine/core'
import { useLocalStorage } from '@mantine/hooks'
import { Link } from 'react-router-dom'
import type { AppConfig } from '../../api/types'
import { Panel } from '../../components/Panel'

/** The way from an empty config to a project that can be started and watched. Disappears when all is done. */
export function GettingStarted({ config }: { config: AppConfig }) {
  const [hidden, setHidden] = useLocalStorage({ key: 'dcx-ops.projects.started', defaultValue: false, getInitialValueInEffect: false })
  const { projects } = config
  const services = projects.flatMap((project) => project.services)
  const hasLogs = services.some(({ environments }) => environments.some(({ logSources }) => logSources.length > 0))
  const hasScripts = projects.some(({ scripts }) => scripts.length > 0)
  // The one that has got furthest.
  const project = projects.find((item) => item.services.length > 0) ?? projects[0]
  const base = project && `/projects/${project.id}`

  const steps = [
    { title: 'Say where your projects are', text: 'The folder on this PC that holds them. All other paths are relative to it.', done: !!config.projectsRoot, to: '/general/settings#projects-root', action: 'Set the projects root' },
    { title: 'Add a project', text: 'A name and its folder. It gets a tab of its own.', done: projects.length > 0, to: '/general/projects/new', action: 'Add project' },
    { title: 'Add a service', text: 'One part of the project that runs on this PC: with docker compose or any command. Then it can be started and stopped here.', done: services.length > 0, to: base && `${base}/services/edit/new`, action: 'Add a service' },
    {
      title: 'Add a log source or a script',
      text: 'Follow a container or a log file live, or get a button for a script you run often.',
      done: hasLogs || hasScripts,
      to: base && `${base}/logs/edit?add=local`,
      action: 'Add a log source',
      other: base && { to: `${base}/scripts`, label: 'or a script' },
    },
  ]
  const next = steps.findIndex(({ done }) => !done)
  if (next === -1 || (hidden && projects.length > 0)) return null

  return (
    <Panel
      title="Getting started"
      hint={`${steps.filter(({ done }) => done).length} of ${steps.length} done`}
      actions={
        projects.length > 0 && (
          <Button size="compact-xs" variant="subtle" color="gray" onClick={() => setHidden(true)}>
            Hide
          </Button>
        )
      }
    >
      <Stack gap="md" component="ol" m={0} pl={0} style={{ listStyle: 'none' }}>
        {steps.map(({ title, text, done, to, action, other }, index) => (
          <Group key={title} component="li" gap="sm" align="flex-start" wrap="nowrap" aria-current={index === next ? 'step' : undefined}>
            <Text w={22} ta="center" fw={700} c={done ? 'teal' : index === next ? undefined : 'dimmed'} aria-label={done ? 'done' : `step ${index + 1}`}>
              {done ? '✓' : index + 1}
            </Text>
            <div style={{ flex: 1 }}>
              <Text fz="sm" fw={600} c={done ? 'dimmed' : undefined}>
                {title}
              </Text>
              <Text fz="xs" c="dimmed">
                {text}
              </Text>
            </div>
            {!done && to && (
              <Group gap="xs" wrap="nowrap">
                <Button component={Link} to={to} variant={index === next ? 'filled' : 'default'}>
                  {action}
                </Button>
                {other && (
                  <Anchor component={Link} to={other.to} fz="xs">
                    {other.label}
                  </Anchor>
                )}
              </Group>
            )}
          </Group>
        ))}
      </Stack>
      {projects.length === 0 && (
        <Text fz="xs" c="dimmed" mt="md">
          Used DCX Ops on another PC?{' '}
          <Anchor component={Link} to="/general/settings/import" inherit>
            Import its export
          </Anchor>
          . Does a repository bring a dcx-ops.project.json?{' '}
          <Anchor component={Link} to="/general/projects/adopt" inherit>
            Adopt it
          </Anchor>
          .
        </Text>
      )}
    </Panel>
  )
}
