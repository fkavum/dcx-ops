import { Button } from '@mantine/core'
import { Link } from 'react-router-dom'
import { useAlerts } from './api'

/** Leads to the alerts, and says on the way whether they are watching. */
export function AlertsButton({ project }: { project?: string }) {
  const overview = useAlerts().data
  const logs = overview?.logs.filter((log) => !project || log.project === project) ?? []
  const connected = logs.filter(({ state }) => state === 'connected').length
  const isTroubled = logs.some(({ state }) => state === 'waiting' || state === 'failed')
  const text = overview?.paused ? 'paused' : logs.length === 0 ? '' : `watching ${connected === logs.length ? connected : `${connected} of ${logs.length}`} log${logs.length === 1 ? '' : 's'}`
  return (
    <Button component={Link} to={project ? `/projects/${project}/logs/alerts` : '/general/logs/alerts'} variant="default" title="Messages when a line of a log matches">
      Alerts
      {text && <span style={{ marginLeft: 6, color: `var(--mantine-color-${overview?.paused || isTroubled ? 'orange' : 'teal'}-text)` }}>{text}</span>}
    </Button>
  )
}
