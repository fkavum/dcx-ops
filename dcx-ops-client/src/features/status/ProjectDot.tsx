import { useStatus } from './api'
import { formatAge, stateLabels, worstState } from './states'
import { StatusDot } from './StatusDot'
import { useNow } from './useNow'

const TOO_OLD_MS = 30 * 60_000

/** For the project tabs: how the deployed parts are. What is stopped on this PC is no alarm. Nothing when unknown or old. */
export function ProjectDot({ project }: { project: string }) {
  const now = useNow(30_000)
  const deployed = (useStatus().data ?? []).filter(
    ({ item, result }) => item.group === 'endpoint' && item.projects.includes(project) && result && now - Date.parse(result.checkedAt) < TOO_OLD_MS,
  )
  const state = worstState(deployed)
  if (state === 'unknown' || state === 'notConfigured') return null
  const oldest = deployed.map(({ result }) => result!.checkedAt).sort()[0]
  return (
    <span title={`Deployed: ${stateLabels[state]}, checked ${formatAge(oldest, now)}`} style={{ marginLeft: 6 }}>
      <StatusDot state={state} label={`deployed parts ${stateLabels[state]}`} />
    </span>
  )
}
