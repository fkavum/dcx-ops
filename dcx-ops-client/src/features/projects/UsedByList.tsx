import { Anchor, List, Text } from '@mantine/core'
import { Link } from 'react-router-dom'

/** What still needs something that is to be removed ("scripts/deploy"), with a link to where that is changed. */
export function UsedByList({ project, usedBy, removing, onLeave }: { project: string | null; usedBy: string[]; /** The list it is in: "modes". */ removing?: string; onLeave?: () => void }) {
  return (
    <List fz="sm">
      {usedBy.map((user) => (
        <List.Item key={user}>
          {describe(project, user, removing).map(({ label, to }, index) => (
            <span key={to}>
              {index > 0 && ' · '}
              <Anchor component={Link} to={to} inherit onClick={onLeave}>
                {label}
              </Anchor>
            </span>
          ))}
          <Text span c="dimmed" fz="xs">
            {' '}
            {user}
          </Text>
        </List.Item>
      ))}
    </List>
  )
}

function describe(project: string | null, user: string, removing?: string): { label: string; to: string }[] {
  const [kind, ...rest] = user.split('/')
  const name = rest.join('/')
  const base = project === null ? '/general' : `/projects/${project}`
  switch (kind) {
    case 'services':
      return [
        { label: `Service ${name}`, to: `${base}/services/edit/${encodeURIComponent(name)}` },
        ...(removing === 'modes' ? [] : [{ label: 'log sources', to: `${base}/logs/edit` }]),
      ]
    case 'scripts':
      return [{ label: `Script ${name}`, to: `${base}/scripts/${encodeURIComponent(name)}` }]
    case 'logAlerts':
      return [{ label: `Log alert ${name}`, to: `${base}/logs/alerts?${new URLSearchParams({ edit: name })}` }]
    case 'databases':
      return [{ label: `Database ${name}`, to: `${base}/databases?${new URLSearchParams({ edit: name })}` }]
    case 'modes':
      return [{ label: `Way to start ${name}`, to: `${base}/services/edit` }]
    case 'stop':
      return [{ label: 'Stopping the whole project', to: `${base}/services/edit` }]
    case 'projects':
      return [{ label: `Project ${rest[0]}`, to: `/projects/${rest[0]}/settings` }]
    default:
      return [{ label: user, to: base }]
  }
}
